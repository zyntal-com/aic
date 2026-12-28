using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;

namespace AiCoding.Engine;

/// <summary>
/// What a model file says about itself. Reads only the beginning, so it also works on a model that is still on the internet.
/// </summary>
sealed class Gguf
{
    readonly Dictionary<string, object> _values = [];

    static readonly ConcurrentDictionary<(string, long), Gguf?> Known = new();

    /// <summary>Null when it is not a model file.</summary>
    public static Gguf? Read(string path) => Known.GetOrAdd((path, File.Exists(path) ? new FileInfo(path).Length : 0), _ =>
    {
        try { using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16); return Read(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    });

    /// <summary>Whether it is a model file at all, or a part of one. What it says about itself can come in any order, or stand in another part.</summary>
    public static bool IsGguf(Stream stream)
    {
        Span<byte> mark = stackalloc byte[4];
        return stream.ReadAtLeast(mark, 4, throwOnEndOfStream: false) == 4 && mark.SequenceEqual("GGUF"u8);
    }

    public static Gguf? Read(Stream stream)
    {
        var result = new Gguf();
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        try
        {
            if (reader.ReadUInt32() != 0x46554747) return null;   // "GGUF"
            _ = reader.ReadUInt32();
            _ = reader.ReadUInt64();
            var count = reader.ReadUInt64();
            for (ulong i = 0; i < Math.Min(count, 2000); i++)
            {
                var key = Text(reader);
                // After this come the words of the model: large, and not needed here.
                if (key.StartsWith("tokenizer.")) break;
                if (Value(reader, reader.ReadUInt32()) is { } value) result._values[key] = value;
            }
        }
        catch (Exception e) when (e is EndOfStreamException or InvalidDataException) { /* what was read so far still helps */ }
        return result._values.Count == 0 ? null : result;
    }

    static string Text(BinaryReader reader)
    {
        var length = reader.ReadUInt64();
        if (length > 1 << 20) throw new InvalidDataException();
        var bytes = reader.ReadBytes((int)length);
        return (ulong)bytes.Length < length ? throw new EndOfStreamException() : Encoding.UTF8.GetString(bytes);
    }

    static object? Value(BinaryReader r, uint type)
    {
        switch (type)
        {
            case 0: return (double)r.ReadByte();
            case 1: return (double)r.ReadSByte();
            case 2: return (double)r.ReadUInt16();
            case 3: return (double)r.ReadInt16();
            case 4: return (double)r.ReadUInt32();
            case 5: return (double)r.ReadInt32();
            case 6: return (double)r.ReadSingle();
            case 7: return r.ReadByte() != 0 ? 1.0 : 0.0;
            case 8: return Text(r);
            case 10: return (double)r.ReadUInt64();
            case 11: return (double)r.ReadInt64();
            case 12: return r.ReadDouble();
            case 9:
                var kind = r.ReadUInt32();
                var count = r.ReadUInt64();
                // A list of lists has no use here, and thousands of them inside each other would end the app.
                if (count > 1 << 20 || kind == 9) throw new InvalidDataException();
                var list = new List<double>();
                for (ulong i = 0; i < count; i++) if (Value(r, kind) is double number) list.Add(number);
                return list.ToArray();
            default: throw new InvalidDataException();
        }
    }

    public string Architecture => Word("general.architecture");
    public string Word(string key) => _values.GetValueOrDefault(key) as string ?? "";
    double Number(string key, double fallback = 0) => _values.GetValueOrDefault($"{Architecture}.{key}") switch { double n => n, double[] { Length: > 0 } list => list.Max(), _ => fallback };
    double[] List(string key, int length) => _values.GetValueOrDefault($"{Architecture}.{key}") switch { double[] list when list.Length >= length => list, double n => [.. Enumerable.Repeat(n, length)], _ => [] };

    /// <summary>The largest context the model was made for.</summary>
    public int Context => (int)Number("context_length");

    public int Layers => (int)Math.Clamp(Number("block_count"), 0, 1000);

    /// <summary>Whether the model is made of many experts, of which only a few work on every word.</summary>
    public bool HasExperts => Number("expert_count") > 1;

    /// <summary>
    /// About how much graphics memory it takes, in GB. Counted the way llama.cpp reserves it; on the models that were
    /// measured it is at most half a GB off.
    /// </summary>
    public double Memory(long fileSize, Options options)
    {
        const double gb = 1 << 30;
        var layers = (int)Math.Clamp(Number("block_count"), 0, 1000);   // what it says is not to be trusted
        var context = Context > 0 ? Math.Min(options.ContextSize, Context) : options.ContextSize;
        var heads = Number("attention.head_count", 1);
        var size = Number("embedding_length") / Math.Max(1, heads);
        var (key, value) = (Number("attention.key_length", size), Number("attention.value_length", size));
        var kv = List("attention.head_count_kv", layers);
        if (kv.Length == 0) kv = [.. Enumerable.Repeat(heads, layers)];
        var window = Number("attention.sliding_window");
        var sliding = List("attention.sliding_window_pattern", layers);
        // Models such as Qwen 3.5 look back over everything in only one of every few layers.
        var interval = (int)Number("full_attention_interval");
        // gpt-oss looks back only a little in every other layer, and does not say which ones.
        if (sliding.Length == 0 && window > 0 && Architecture == "gpt-oss") sliding = [.. Enumerable.Range(0, layers).Select(i => i % 2 == 0 ? 1.0 : 0)];
        // Layers with a memory of a fixed size (Granite 4, Nemotron): each conversation has its own, as whole numbers.
        var states = Number("ssm.state_size") * Number("ssm.inner_size") * 4 * Agents.Team.LanesFor(options) * kv.Count(k => k == 0);
        var numbers = 0.0;
        for (var i = 0; i < layers; i++)
            if (interval > 1 && (i + 1) % interval != 0) numbers += 0;
            else if (window > 0 && sliding.Length > 0 && sliding[i] != 0)
                numbers += kv[i] * (Number("attention.key_length_swa", key) + Number("attention.value_length_swa", value)) * Math.Min(context, window * Agents.Team.LanesFor(options) + 512);
            else numbers += kv[i] * (key + value) * context;
        var bytes = options.ContextPrecision == "f16" ? 2 : 34 / 32.0;
        // Of a model with experts nearly everything is in the experts, and only those move. Otherwise whole layers move, with their context.
        var there = Math.Round(layers * options.InNormalMemory / 100.0) / Math.Max(1, layers);
        var (weights, kept) = HasExperts ? (1 - there * 0.9, 1.0) : (1 - there, 1 - there);
        return fileSize / gb * weights + (numbers * bytes + states) * kept / gb + (interval > 1 ? 0.3 : 0) + 0.5 + Math.Max(0, options.ReadStep - 512) / 512.0 * 0.9;
    }

    static readonly Lazy<byte[]> Engine = new(() =>
    {
        try { return File.ReadAllBytes(Path.Combine(Options.Home, "native", "vulkan", "bin", "llama.dll")); } catch (IOException) { return []; }
    });
    static readonly ConcurrentDictionary<string, bool> Supported = new();

    /// <summary>
    /// Whether our engine knows this kind of model: then its name stands in the engine. The compiler keeps "qwen2" only as the
    /// end of "rwkv6qwen2", so what comes before the name does not count.
    /// </summary>
    public static bool IsSupported(string architecture) => architecture == "" || Engine.Value.Length == 0
        || Supported.GetOrAdd(architecture, a => Engine.Value.AsSpan().IndexOf(Encoding.ASCII.GetBytes(a + "\0")) >= 0);
}
