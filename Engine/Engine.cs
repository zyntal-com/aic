using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;

namespace AiCoding.Engine;

enum StopReason { Finished, Stopped, TooLong, ContextFull }

record Generation(string Text, StopReason Reason, int Tokens, double Seconds);

record Sampling(float Temperature, int TopK, float TopP, float MinP);

/// <summary>One conversation in the model's memory. Lanes run side by side and share the context window.</summary>
sealed class Lane(int id)
{
    public int Id { get; } = id;

    /// <summary>Everything in this conversation, including what the graphics card has not read yet.</summary>
    internal readonly List<LLamaToken> Tokens = [];
    internal int Read;
    internal Work? Work;

    /// <summary>When it was told to make room by writing a summary. The others wait for it.</summary>
    internal long MakesRoomSince;

    public int Length => Tokens.Count;

    /// <summary>Tokens per second over the last reply.</summary>
    public double Speed { get; internal set; }

    /// <summary>How much is waiting to be read, for the status line.</summary>
    public int Unread => Math.Max(0, Tokens.Count - Read);
}

sealed class Work
{
    public required ISamplingPipeline Sampler;
    public required StreamingTokenDecoder Decoder;
    public required int MaxTokens;
    public required bool MayUseReserve;
    public required Func<string, bool>? OnText;
    public required CancellationToken Cancel;
    public readonly StringBuilder Text = new();
    public readonly TaskCompletionSource<Generation> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int Written;
    public long Started;
}

/// <summary>
/// The language model, running in-process on the graphics card through llama.cpp and Vulkan.
/// One thread owns the model and advances all active lanes together in shared batches,
/// which is much faster than letting them take turns.
/// </summary>
sealed class ModelEngine : IDisposable
{
    const int BatchSize = 2048;
    const int Reserve = 8192;       // kept free, so a full lane can still write its summary

    // Kept in fields so the garbage collector cannot free callbacks that native code still uses.
    static NativeLogConfig.LLamaLogCallback? _log;
    static readonly Lock LogLock = new();
    static readonly List<string> LoadLog = [];

    readonly LLamaWeights _model;
    readonly LLamaContext _context;
    readonly Lane[] _lanes;
    readonly Queue<Action> _chores = [];
    readonly object _gate = new();
    readonly Thread _thread;
    readonly int _readStep;
    bool _failedBefore;
    bool _closing;

    public ModelFile File { get; }
    public ChatFormat Format { get; }
    public int ContextSize { get; }
    public int TrainedContext { get; }
    public string Device { get; } = "the CPU (no usable graphics card was found, see logs\\engine.log)";
    public double VramGb { get; }
    public double FreeVramGb { get; }
    public Sampling Advised { get; }

    /// <summary>How many tokens are in use by all lanes together.</summary>
    public int Used => _lanes.Sum(l => l.Length);

    public ModelEngine(ModelFile file, Options options, int lanes)
    {
        StartNative();
        lock (LogLock) LoadLog.Clear();
        File = file;

        var cacheType = options.ContextPrecision == "f16" ? GGMLType.GGML_TYPE_F16 : GGMLType.GGML_TYPE_Q8_0;
        var settings = new ModelParams(file.Path)
        {
            ContextSize = (uint)options.ContextSize, GpuLayerCount = 999, BatchSize = BatchSize, UBatchSize = (uint)Math.Clamp(options.ReadStep, 128, BatchSize),
            SeqMax = (uint)lanes,
            KVUnified = true,       // one pool for all lanes, instead of a fixed slice for each
            FlashAttention = true,  // needed to store the context in 8 bits
            TypeK = cacheType, TypeV = cacheType,
            SwaFull = false,        // Gemma: nothing is ever rewound here, so the full history of its short-sighted layers is a waste
        };
        if (options.InNormalMemory > 0 && Gguf.Read(file.Path) is { Layers: > 0 } about && (int)Math.Round(about.Layers * options.InNormalMemory / 100.0) is > 0 and var there)
        {
            // The last ones. With experts, only those: they are large, and few of them are used at a time.
            if (about.HasExperts) settings.TensorBufferOverrides.Add(new($@"blk\.({string.Join('|', Enumerable.Range(about.Layers - there, there))})\.ffn_(up|down|gate|gate_up)_(ch)?exps", "CPU"));
            else settings.GpuLayerCount = Math.Max(0, about.Layers - there);
        }
        _model = LLamaWeights.LoadFromFile(settings);
        TrainedContext = _model.ContextSize;
        settings.ContextSize = (uint)Math.Min(options.ContextSize, TrainedContext);
        try { _context = _model.CreateContext(settings); }
        catch { _model.Dispose(); throw; }
        ContextSize = (int)_context.ContextSize;
        _readStep = (int)settings.UBatchSize;
        _lanes = [.. Enumerable.Range(0, lanes).Select(i => new Lane(i))];
        Format = ChatFormat.For(_model, options.ToolCalls);
        Advised = AdvisedSampling(options);

        lock (LogLock)
        {
            var log = string.Concat(LoadLog);
            if (Regex.Match(log, @"using device \w+ \((.+?)\).*? - (\d+) MiB free") is { Success: true } m) (Device, FreeVramGb) = (m.Groups[1].Value, int.Parse(m.Groups[2].Value) / 1024.0);
            // What was really allocated, as llama.cpp reports it. The working buffer is sized more than once: the last one counts.
            var buffers = Regex.Matches(log, @"(?:Vulkan|CUDA)\d+ +(\w+) buffer size = +([\d.]+) MiB").Select(b => (Kind: b.Groups[1].Value, Size: double.Parse(b.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture))).ToArray();
            VramGb = (buffers.Where(b => b.Kind != "compute").Sum(b => b.Size) + buffers.LastOrDefault(b => b.Kind == "compute").Size) / 1024;
        }
        // Without its driver everything would silently run on the processor, far too slow to use.
        if (IsCuda && Device == "")
        {
            _context.Dispose();
            _model.Dispose();
            throw new InvalidOperationException("The CUDA engine found no NVIDIA card. Install the newest driver from NVIDIA, or go back to Vulkan with setup.ps1 -Backend vulkan.");
        }
        _thread = new Thread(Loop) { IsBackground = true, Name = "model" };
        _thread.Start();
    }

    public Lane this[int lane] => _lanes[lane];

    static bool _started;

    /// <summary>Whether the engine for NVIDIA cards was put beside the ordinary one, with setup.ps1 -Backend cuda.</summary>
    static bool IsCuda { get; } = System.IO.File.Exists(Path.Combine(Options.Home, "native", "cuda", "bin", "llama.dll"));
    static string Folder => Path.Combine(Options.Home, "native", IsCuda ? "cuda" : "vulkan", "bin");

    static unsafe void StartNative()
    {
        if (_started) return;
        var dir = Folder;
        if (!System.IO.File.Exists(Path.Combine(dir, "llama.dll"))) throw new FileNotFoundException($"The Vulkan engine is missing from {dir}. Run setup.ps1 first.");
        Environment.SetEnvironmentVariable("PATH", dir + ";" + Environment.GetEnvironmentVariable("PATH"));

        var logs = Directory.CreateDirectory(Path.Combine(Options.UserFolder, "logs")).FullName;
        // Several copies of the app may run at once; each needs its own log.
        TextWriter writer;
        try { writer = new StreamWriter(new FileStream(Path.Combine(logs, "engine.log"), FileMode.Create, FileAccess.Write, FileShare.Read)) { AutoFlush = true }; }
        catch (IOException) { writer = new StreamWriter(Path.Combine(logs, $"engine-{Environment.ProcessId}.log")) { AutoFlush = true }; }
        _log = (_, line) =>
        {
            lock (LogLock)
            {
                writer.Write(line);
                if (LoadLog.Count < 20000) LoadLog.Add(line);
            }
        };
        NativeLibraryConfig.LLama.WithLibrary(Path.Combine(dir, "llama.dll")).WithLogCallback(_log);
        NativeApi.llama_empty_call();

        // The GPU backend is a plugin DLL that has to be registered explicitly.
        var ggml = NativeLibrary.Load(Path.Combine(dir, "ggml.dll"));
        var loadBackends = (delegate* unmanaged[Cdecl]<byte*, void>)NativeLibrary.GetExport(ggml, "ggml_backend_load_all_from_path");
        fixed (byte* path = Encoding.UTF8.GetBytes(dir + "\0")) loadBackends(path);
        _started = true;
    }

    Sampling AdvisedSampling(Options options)
    {
        float Read(string key, float fallback) =>
            _model.Metadata.TryGetValue("general.sampling." + key, out var text) && float.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : fallback;
        var usual = Usual(_model.Metadata.GetValueOrDefault("general.architecture", ""));
        return new(options.Temperature > 0 ? (float)options.Temperature : Read("temp", usual.Temperature), (int)Read("top_k", usual.TopK), Read("top_p", usual.TopP), Read("min_p", usual.MinP));
    }

    /// <summary>What the makers publish beside their model, for a model file that does not say it itself.</summary>
    internal static Sampling Usual(string architecture) => architecture switch
    {
        "mistral3" => new(0.15f, 40, 0.95f, 0),
        "gpt-oss" => new(1, 0, 1, 0),
        "minimax-m2" => new(1, 40, 0.95f, 0),
        "glm4moe" or "seed_oss" => new(1, 0, 0.95f, 0),
        "deepseek2" => new(0.6f, 0, 0.95f, 0),
        "llama" => new(0.6f, 40, 0.9f, 0),
        "qwen2" or "qwen2moe" or "qwen3moe" or "qwen3next" => new(0.7f, 20, 0.8f, 0),
        // What Qwen advises for precise coding work. It suits most others too.
        _ => new(0.6f, 20, 0.95f, 0),
    };

    /// <summary>Adds text to a lane. It is read when the next reply is generated.</summary>
    public void Append(Lane lane, IEnumerable<Part> parts)
    {
        foreach (var part in parts)
            // Only our own markup may contain control tokens. A file that happens to contain them must not end the conversation.
            if (part.Text != "")
            {
                var isFirst = lane.Tokens.Count == 0;
                var tokens = _model.Tokenize(part.Text, add_bos: isFirst, special: part.Markup, Encoding.UTF8);
                // Some families write the first mark themselves, and the model file may add it as well. Twice confuses a model.
                lane.Tokens.AddRange(isFirst && tokens.Length > 1 && tokens[0] == tokens[1] && tokens[0] == _model.Vocab.BOS ? tokens[1..] : tokens);
            }
    }

    /// <summary>Adds what was in a lane before, exactly as it was.</summary>
    public void Append(Lane lane, IEnumerable<LLamaToken> tokens) => lane.Tokens.AddRange(tokens);

    /// <summary>What was added to a lane since it had this length.</summary>
    public LLamaToken[] Since(Lane lane, int length) => [.. lane.Tokens.Skip(length)];

    long _written;

    /// <summary>All tokens written since the start, by everybody together.</summary>
    public long Written => Interlocked.Read(ref _written);

    public int Count(string text) => _model.Tokenize(text, false, false, Encoding.UTF8).Length;

    /// <summary>Empties a lane and frees its share of the context.</summary>
    public Task Clear(Lane lane)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_closing) return Task.CompletedTask;
            _chores.Enqueue(() =>
            {
                // Whoever waits for this always hears how it went.
                try
                {
                    if (lane.Work is { } work) Finish(lane, work, StopReason.Stopped);
                    _context.NativeHandle.MemorySequenceRemove((LLamaSeqId)lane.Id, -1, -1);
                    lane.Tokens.Clear();
                    (lane.Read, lane.MakesRoomSince) = (0, 0);
                    done.TrySetResult();
                }
                catch (Exception e) { done.TrySetException(e); }
            });
            Monitor.PulseAll(_gate);
        }
        return done.Task;
    }

    /// <summary>Takes back the end of a lane that was not read yet, from this length on.</summary>
    public void Truncate(Lane lane, int length)
    {
        if (lane.Work != null) throw new InvalidOperationException($"Lane {lane.Id} is busy.");
        var keep = Math.Max(length, lane.Read);   // what the graphics card has read cannot be taken back
        if (keep < lane.Tokens.Count) lane.Tokens.RemoveRange(keep, lane.Tokens.Count - keep);
    }

    /// <summary>True when the shared context is running out and this lane is the one that should make room.</summary>
    /// <param name="coming">About how many tokens will be added to it next.</param>
    public bool ShouldShrink(Lane lane, int coming = 0) => Used + coming > (ContextSize - Reserve) * 0.92 && lane.Length > 8000 && lane.Length >= _lanes.Max(l => l.Length) * 0.7;

    /// <summary>Writes the next reply in a lane.</summary>
    /// <param name="onText">Receives every new piece. Returns false to stop.</param>
    /// <param name="grammar">Optional GBNF grammar that the reply is forced to follow.</param>
    public Task<Generation> Generate(Lane lane, int maxTokens, Func<string, bool>? onText, CancellationToken cancel, float? temperature = null, string? grammar = null, bool mayUseReserve = false)
    {
        var work = new Work
        {
            Sampler = new DefaultSamplingPipeline
            {
                Temperature = temperature ?? Advised.Temperature, TopK = Advised.TopK, TopP = Advised.TopP, MinP = Advised.MinP,
                RepeatPenalty = 1,   // code repeats itself for good reasons
                Seed = (uint)Random.Shared.Next(), Grammar = grammar == null ? null : new Grammar(grammar, "root"),
            },
            Decoder = new StreamingTokenDecoder(_context) { DecodeSpecialTokens = true },
            MaxTokens = maxTokens, OnText = onText, Cancel = cancel, MayUseReserve = mayUseReserve,
        };
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closing, this);
            // Something has to be read to know what comes next. After a stop that is the last token written, which was never read back.
            if (lane.Unread == 0) throw new InvalidOperationException($"Lane {lane.Id} has nothing new to answer.");
            if (lane.Work != null) throw new InvalidOperationException($"Lane {lane.Id} is already busy.");
            lane.Work = work;
            if (!mayUseReserve) lane.MakesRoomSince = 0;
            Monitor.PulseAll(_gate);
        }
        return work.Done.Task;
    }

    void Loop()
    {
        var batch = new LLamaBatch();
        while (true)
        {
            Lane[] active;
            lock (_gate)
            {
                while (!_closing && _chores.Count == 0 && _lanes.All(l => l.Work == null)) Monitor.Wait(_gate);
                while (_chores.TryDequeue(out var chore))
                    // One that goes wrong must not end this thread: every conversation would wait for ever.
                    try { chore(); } catch (Exception e) { lock (LogLock) LoadLog.Add($"A chore failed: {e.Message}\n"); }
                if (_closing) break;
                active = [.. _lanes.Where(l => l.Work != null)];
            }
            try { Step(batch, active); _failedBefore = false; }
            catch (Exception e)
            {
                // The state on the graphics card is unknown now. Start clean; every lane still has its tokens and will be read again.
                try { _context.NativeHandle.MemoryClear(); } catch { /* the original error is the one that matters */ }
                foreach (var lane in _lanes) lane.Read = 0;
                // Everybody still has everything, so the first time it is simply tried again.
                if (!_failedBefore) { _failedBefore = true; continue; }
                _failedBefore = false;
                foreach (var lane in active)
                    if (lane.Work is { } work) { lane.Work = null; work.Sampler.Dispose(); work.Done.TrySetException(new InvalidOperationException($"The language model failed: {e.Message}. See logs\\engine.log.", e)); }
            }
        }
        foreach (var lane in _lanes)
            if (lane.Work is { } work) Finish(lane, work, StopReason.Stopped);
    }

    void Step(LLamaBatch batch, Lane[] lanes)
    {
        foreach (var lane in lanes)
            if (lane.Work!.Cancel.IsCancellationRequested) Finish(lane, lane.Work, StopReason.Stopped);
        MakeRoom(lanes);
        lanes = [.. lanes.Where(l => l.Work != null)];
        // While one lane makes room, the others wait with adding more. Otherwise all of them would run into the end, one after the other.
        if (ContextSize - Used < Reserve && IsMakingRoom())
        {
            lanes = [.. lanes.Where(l => l.Work!.MayUseReserve)];
            if (lanes.Length == 0) Thread.Sleep(5);   // its summary is just about to begin
        }
        if (lanes.Length == 0) return;

        batch.Clear();
        var ready = new List<(Lane Lane, int Index)>();
        var taken = new List<(Lane Lane, int Count)>();
        // Lanes that are writing need one token each and go first. The rest of the batch is shared by the lanes that still have to read.
        // While somebody is writing, reading goes in bites that the graphics card takes in one go, so that everybody keeps moving.
        var room = lanes.Any(l => l.Unread == 1) ? Math.Max(64, _readStep - lanes.Length) : BatchSize - lanes.Length;
        var readers = lanes.Count(l => l.Unread > 1);
        foreach (var lane in lanes.OrderBy(l => l.Unread))
        {
            var take = lane.Unread == 1 ? 1 : Math.Min(lane.Unread, room / readers--);
            if (lane.Unread > 1) room -= take;
            for (var i = 0; i < take; i++)
            {
                var last = lane.Read + i == lane.Tokens.Count - 1;
                if (last) ready.Add((lane, batch.TokenCount));
                batch.Add(lane.Tokens[lane.Read + i], lane.Read + i, (LLamaSeqId)lane.Id, last);
            }
            taken.Add((lane, take));
        }

        var result = _context.NativeHandle.Decode(batch);
        if (result == DecodeResult.NoKvSlot)
        {
            var biggest = lanes.MaxBy(l => l.Length)!;
            Finish(biggest, biggest.Work!, StopReason.ContextFull);
            return;
        }
        if (result != DecodeResult.Ok) throw new InvalidOperationException(result.ToString());
        foreach (var (lane, count) in taken) lane.Read += count;

        foreach (var (lane, index) in ready)
        {
            var work = lane.Work!;
            try { Write(lane, work, index); }
            // Something wrong with one reply is no reason to stop the others.
            catch (Exception e) { lane.Work = null; work.Sampler.Dispose(); work.Done.TrySetException(new InvalidOperationException($"The reply could not be written: {e.Message}", e)); }
        }
    }

    /// <summary>Chooses the next token of one lane.</summary>
    void Write(Lane lane, Work work, int index)
    {
        var token = work.Sampler.Sample(_context.NativeHandle, index);
        if (work.Written == 0) work.Started = Stopwatch.GetTimestamp();
        if (token.IsEndOfGeneration(_model.Vocab)) { Finish(lane, work, StopReason.Finished); return; }

        lane.Tokens.Add(token);
        work.Written++;
        Interlocked.Increment(ref _written);
        work.Decoder.Add(token);
        var piece = work.Decoder.Read();
        work.Text.Append(piece);
        if (work.Written % 16 == 0) lane.Speed = work.Written / Stopwatch.GetElapsedTime(work.Started).TotalSeconds;
        if (work.OnText?.Invoke(piece) == false) Finish(lane, work, StopReason.Stopped);
        else if (work.Written >= work.MaxTokens) Finish(lane, work, StopReason.TooLong);
    }

    /// <summary>Whether a lane was told to summarise and has not finished that yet.</summary>
    bool IsMakingRoom() => _lanes.Any(l => l.MakesRoomSince != 0 && (l.Work != null || Stopwatch.GetElapsedTime(l.MakesRoomSince).TotalSeconds < 5));

    /// <summary>When the shared context is full, the biggest lane has to stop and summarise.</summary>
    void MakeRoom(Lane[] lanes)
    {
        var busy = lanes.Where(l => l.Work != null).ToArray();
        var free = ContextSize - Used - busy.Length;
        // The one that is writing its summary is the last to be stopped, as that is what makes room.
        if (free <= 0 && busy.Length > 0) Finish(busy.OrderBy(l => l.Work!.MayUseReserve).ThenByDescending(l => l.Length).First(), StopReason.ContextFull);
        else if (free < Reserve && !IsMakingRoom() && busy.Where(l => !l.Work!.MayUseReserve).MaxBy(l => l.Length) is { } biggest) Finish(biggest, StopReason.ContextFull);
    }

    static void Finish(Lane lane, StopReason reason) => Finish(lane, lane.Work!, reason);

    static void Finish(Lane lane, Work work, StopReason reason)
    {
        lane.Work = null;
        if (reason == StopReason.ContextFull) lane.MakesRoomSince = Stopwatch.GetTimestamp();
        work.Sampler.Dispose();
        work.Done.TrySetResult(new(work.Text.ToString(), reason, work.Written, work.Written == 0 ? 0 : Stopwatch.GetElapsedTime(work.Started).TotalSeconds));
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_closing) return;
            _closing = true;
            Monitor.PulseAll(_gate);
        }
        _thread.Join();
        _context.Dispose();
        _model.Dispose();
    }
}
