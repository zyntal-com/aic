using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AiCoding.Engine;

record RemoteModel(string Id, long Downloads, int Likes, DateTimeOffset Updated, bool Gated, string Architecture, int Context, double Parameters, string? Template)
{
    public Fit Fit => ModelKind.Judge(Architecture, Template);
}

/// <param name="Name">The file, or the first one of a model that comes in parts.</param>
/// <param name="Size">Of all parts together.</param>
record RemoteFile(string Name, long Size);

/// <summary>A download that will not work the next time either.</summary>
sealed class RefusedException(string message) : IOException(message);

/// <summary>Finds models on Hugging Face. Public models need no account.</summary>
static class HuggingFace
{
    static readonly HttpClient Web = new(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = Timeout.InfiniteTimeSpan };

    public static async Task<HttpResponseMessage> Get(string address, long? from, long? to, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        if (from != null) request.Headers.Range = new RangeHeaderValue(from, to);
        // Only needed for models that ask for an account. It is not sent along when the site refers to another one.
        if (Environment.GetEnvironmentVariable("HF_TOKEN") is { Length: > 0 } token) request.Headers.Authorization = new("Bearer", token);
        var response = await Web.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        if (response.IsSuccessStatusCode) return response;
        var code = response.StatusCode;
        response.Dispose();
        var text = code switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "This model asks for an account. Accept its terms on huggingface.co, make a token there, and put it in the environment variable HF_TOKEN.",
            HttpStatusCode.NotFound => "Hugging Face does not know this model.",
            HttpStatusCode.TooManyRequests => "Hugging Face asks to wait a moment.",
            _ => $"Hugging Face answered {(int)code}.",
        };
        // Being busy passes. A model that does not exist, or needs an account, stays that way.
        throw (int)code is 429 or >= 500 ? new IOException(text) : new RefusedException(text);
    }

    static async Task<JsonDocument> Json(string address, CancellationToken cancel)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await Get(address, null, null, limit.Token);
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(limit.Token), cancellationToken: limit.Token);
    }

    /// <param name="sort">downloads, likes or lastModified.</param>
    public static async Task<List<RemoteModel>> Search(string text, string sort, CancellationToken cancel)
    {
        using var json = await Json($"https://huggingface.co/api/models?search={Uri.EscapeDataString(text)}&filter=gguf&sort={sort}&direction=-1&limit=40&expand[]=downloads&expand[]=likes&expand[]=lastModified&expand[]=gated&expand[]=gguf", cancel);
        return [.. json.RootElement.EnumerateArray().Select(m =>
        {
            var gguf = m.TryGetProperty("gguf", out var g) && g.ValueKind == JsonValueKind.Object ? g : default;
            double Number(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
            return new RemoteModel(m.GetProperty("id").GetString()!, (long)Number(m, "downloads"), (int)Number(m, "likes"),
                m.TryGetProperty("lastModified", out var t) && t.TryGetDateTimeOffset(out var time) ? time : default,
                m.TryGetProperty("gated", out var gated) && gated.ValueKind != JsonValueKind.False,
                gguf.ValueKind == JsonValueKind.Object && gguf.TryGetProperty("architecture", out var a) ? a.GetString() ?? "" : "", (int)Number(gguf, "context_length"), Number(gguf, "total"),
                gguf.ValueKind != JsonValueKind.Object ? null : gguf.TryGetProperty("chat_template", out var c) ? c.GetString() : "");
        })];
    }

    public static bool IsRepository(string text) => Regex.IsMatch(text, @"^[\w.\-]+/[\w.\-]+$");

    /// <summary>The versions of a model that can be used here, the smallest first.</summary>
    public static async Task<List<RemoteFile>> Versions(string repository, CancellationToken cancel)
    {
        if (!IsRepository(repository)) throw new ArgumentException("Write the model as owner/name, as on huggingface.co.");
        using var json = await Json($"https://huggingface.co/api/models/{repository}/tree/main?recursive=true", cancel);
        return Together([.. json.RootElement.EnumerateArray().Select(f => new RemoteFile(f.GetProperty("path").GetString()!, f.TryGetProperty("size", out var size) ? size.GetInt64() : 0))]);
    }

    /// <summary>The models among these files, the smallest first. One in parts is one model, and only when all its parts are there.</summary>
    internal static List<RemoteFile> Together(List<RemoteFile> files)
    {
        var sizes = files.GroupBy(f => f.Name).ToDictionary(g => g.Key, g => g.First().Size);
        return [.. files.Where(f => Models.IsModel(f.Name) && !f.Name.Contains("imatrix", StringComparison.OrdinalIgnoreCase))
            .Select(f => (File: f, Parts: ModelFile.PartsOf(f.Name))).Where(f => f.Parts.All(sizes.ContainsKey))
            .Select(f => new RemoteFile(f.File.Name, f.Parts.Sum(p => sizes[p]))).OrderBy(f => f.Size)];
    }

    /// <summary>The fingerprint (SHA-256) that Hugging Face keeps of a large file, or null when it cannot be asked now.</summary>
    public static async Task<string?> Fingerprint(string repository, string file, CancellationToken cancel)
    {
        try
        {
            using var json = await Json($"https://huggingface.co/api/models/{repository}/tree/main?recursive=true", cancel);
            foreach (var f in json.RootElement.EnumerateArray())
                if (f.TryGetProperty("path", out var path) && path.GetString() == file)
                    return f.TryGetProperty("lfs", out var large) && large.TryGetProperty("oid", out var oid) && oid.GetString() is { Length: 64 } sum ? sum : null;
            return null;
        }
        catch (Exception e) when (e is IOException or HttpRequestException or JsonException or InvalidOperationException || e is OperationCanceledException && !cancel.IsCancellationRequested) { return null; }
    }

    public static string Address(string repository, string file) => $"https://huggingface.co/{repository}/resolve/main/{string.Join('/', file.Split('/').Select(Uri.EscapeDataString))}";

    /// <summary>Reads what a model says about itself, without downloading it.</summary>
    public static async Task<Gguf?> Look(string repository, string file, CancellationToken cancel)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await Get(Address(repository, file), 0, (1 << 20) - 1, limit.Token);
        var start = new MemoryStream();
        var buffer = new byte[1 << 16];
        await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
        for (int count; start.Length < 1 << 20 && (count = await stream.ReadAsync(buffer, limit.Token)) > 0;) start.Write(buffer, 0, count);
        start.Position = 0;
        return Gguf.Read(start);
    }
}

enum DownloadState { Waiting, Busy, Paused, Failed, Done }

/// <summary>One download. It can be paused, and goes on where it was, also after a restart.</summary>
sealed class Download(string repository, string file, string target)
{
    public string Repository => repository;
    public string File => file;
    public string Target => target;
    public string Name => Path.GetFileNameWithoutExtension(target);
    public volatile DownloadState State = DownloadState.Waiting;
    public long Have, Total;
    /// <summary>Bytes per second.</summary>
    public double Speed;
    public string Problem = "";
    internal CancellationTokenSource? Cancel;

    public string Describe()
    {
        const double gb = 1 << 30;
        var part = Total > 0 ? Have / (double)Total : 0;
        var full = (int)(part * 14);
        return State switch
        {
            DownloadState.Done => $"done, {Total / gb:F1} GB",
            DownloadState.Failed => $"failed at {part:P0}: {Problem}",
            _ => $"{new string('▰', full)}{new string('▱', 14 - full)} {part:P0}  {Have / gb:F1} of {Total / gb:F1} GB" + State switch
            {
                DownloadState.Busy when Speed > 0 => $"  {Speed / 1e6:F0} MB/s  {TimeSpan.FromSeconds(Math.Min((Total - Have) / Speed, 86400)):h\\:mm\\:ss} left",
                DownloadState.Paused => "  paused", DownloadState.Waiting => "  waiting", _ => "",
            },
        };
    }
}

/// <summary>Downloads models one after the other, in the background.</summary>
sealed class Downloads(Options options)
{
    readonly List<Download> _all = [];
    readonly Lock _lock = new();
    bool _running;

    /// <summary>Called when something begins, ends or fails.</summary>
    public Action<Download>? OnChange { get; set; }

    public static string FolderOf(Options options) => Path.GetFullPath(Environment.ExpandEnvironmentVariables(options.DownloadFolder), Options.UserFolder);
    public string Folder => FolderOf(options);

    public Download[] All { get { lock (_lock) return [.. _all]; } }
    public Download? Current => All.FirstOrDefault(d => d.State == DownloadState.Busy);

    sealed record Note(string Repository, string File, long Total);

    /// <summary>Finds downloads that were not finished the last time.</summary>
    public void FindUnfinished()
    {
        if (!Directory.Exists(Folder)) return;
        foreach (var note in Directory.GetFiles(Folder, "*.part.json"))
            try
            {
                if (JsonSerializer.Deserialize<Note>(System.IO.File.ReadAllText(note)) is not { } n || !HuggingFace.IsRepository(n.Repository)) continue;
                var target = Path.Combine(Folder, Path.GetFileName(n.File));
                lock (_lock) if (_all.All(d => d.Target != target)) _all.Add(new(n.Repository, n.File, target) { State = DownloadState.Paused, Total = n.Total, Have = ModelFile.PartsOf(target).Sum(p => Length(p) + Length(p + ".part")) });
            }
            catch (Exception e) when (e is IOException or JsonException) { /* not ours, or broken; a new download makes it again */ }
    }

    public Download Start(string repository, string file, long size)
    {
        var target = Path.Combine(Folder, Path.GetFileName(file));
        Download download;
        lock (_lock)
        {
            download = _all.FirstOrDefault(d => d.Target.Equals(target, StringComparison.OrdinalIgnoreCase))!;
            if (download == null) _all.Add(download = new(repository, file, target) { Total = size });
            if (download.State is DownloadState.Busy or DownloadState.Done && System.IO.File.Exists(target)) return download;
            if (download.State != DownloadState.Busy) download.State = DownloadState.Waiting;
        }
        _ = Task.Run(Work);
        return download;
    }

    public void Pause(Download download)
    {
        if (download.State == DownloadState.Waiting) download.State = DownloadState.Paused;
        download.Cancel?.Cancel();
    }

    /// <summary>Stops a download and throws away what there is of it.</summary>
    public void Remove(Download download)
    {
        Pause(download);
        SpinWait.SpinUntil(() => download.State != DownloadState.Busy, 3000);
        lock (_lock) _all.Remove(download);
        if (download.State == DownloadState.Done) return;   // the finished model itself stays
        var parts = ModelFile.PartsOf(download.Target);
        foreach (var part in parts)
        {
            System.IO.File.Delete(part + ".part");
            // Without the others a part is of no use. A model in one file is only there when it is complete.
            if (parts.Length > 1) System.IO.File.Delete(part);
        }
        System.IO.File.Delete(download.Target + ".part.json");
    }

    static long Length(string file) => new FileInfo(file) is { Exists: true } info ? info.Length : 0;

    public void PauseAll() { foreach (var d in All) if (d.State is DownloadState.Busy or DownloadState.Waiting) Pause(d); }

    async Task Work()
    {
        lock (_lock) { if (_running) return; _running = true; }
        while (true)
        {
            Download? next;
            lock (_lock)
            {
                next = _all.FirstOrDefault(d => d.State == DownloadState.Waiting);
                if (next == null) { _running = false; return; }
                next.State = DownloadState.Busy;
                next.Cancel = new();
            }
            OnChange?.Invoke(next);
            try { await Fetch(next, next.Cancel.Token); next.State = DownloadState.Done; }
            catch (OperationCanceledException) { next.State = DownloadState.Paused; }
            // Whatever it is: the next one in the row has to begin.
            catch (Exception e) { (next.Problem, next.State) = (e.Message, DownloadState.Failed); }
            next.Speed = 0;
            OnChange?.Invoke(next);
        }
    }

    /// <summary>Gets all files of a model, one after the other. The note stays until the last one is there, so that it goes on after a restart.</summary>
    static async Task Fetch(Download d, CancellationToken cancel)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(d.Target)!);
        var (files, targets) = (ModelFile.PartsOf(d.File), ModelFile.PartsOf(d.Target));
        var whole = d.Total;
        if (files.Length > 1)
        {
            // Known beforehand here: better now than after three of the four parts.
            var missing = whole - targets.Sum(t => Length(t) + Length(t + ".part"));
            if (Room(d.Target) is var free && missing > free - (2L << 30)) throw new RefusedException($"there is not enough room on the disk ({free / (double)(1 << 30):F0} GB free)");
            Files.WriteSafely(d.Target + ".part.json", JsonSerializer.Serialize(new Note(d.Repository, d.File, whole)));
        }
        var before = 0L;
        for (var i = 0; i < files.Length; i++)
        {
            await FetchOne(d, files[i], targets[i], before, files.Length > 1 ? whole : 0, cancel);
            before += Length(targets[i]);
        }
        System.IO.File.Delete(d.Target + ".part.json");
    }

    // A folder on another PC does not say how much room it has.
    static long Room(string file) => Path.GetPathRoot(file) is { } root && !root.StartsWith(@"\\") ? new DriveInfo(root).AvailableFreeSpace : long.MaxValue;

    /// <param name="earlier">The size of the parts that are there already.</param>
    /// <param name="all">The size of all parts together, or 0 for a model in one file.</param>
    static async Task FetchOne(Download d, string file, string target, long earlier, long all, CancellationToken cancel)
    {
        if (System.IO.File.Exists(target)) return;
        var part = target + ".part";
        var (have, total) = (0L, all > 0 ? 0 : d.Total);
        void Tell() => (d.Have, d.Total) = (earlier + have, all > 0 ? all : total);
        var reached = 0L;
        for (var attempt = 1; ; attempt++)
            try
            {
                have = Length(part);
                Tell();
                if (total > 0 && have > total) { System.IO.File.Delete(part); have = 0; }
                // Of a part it is not known how large it has to be. Asking for what comes behind the end of a complete one is an error, so the last byte is asked for again.
                if (total == 0 && have > 0) { using (var open = new FileStream(part, FileMode.Open, FileAccess.Write)) open.SetLength(have - 1); have--; }
                if (total == 0 || have < total)
                {
                    using var response = await HuggingFace.Get(HuggingFace.Address(d.Repository, file), have > 0 ? have : null, null, cancel);
                    if (response.StatusCode != HttpStatusCode.PartialContent) have = 0;
                    total = have + (response.Content.Headers.ContentLength ?? throw new IOException("Hugging Face does not say how large it is."));
                    var free = Room(target);
                    if (total - have > free - (2L << 30)) throw new RefusedException($"there is not enough room on the disk ({free / (double)(1 << 30):F0} GB free)");
                    if (all == 0) Files.WriteSafely(part + ".json", JsonSerializer.Serialize(new Note(d.Repository, d.File, total)));

                    await using var output = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20);
                    await using var input = await response.Content.ReadAsStreamAsync(cancel);
                    var buffer = new byte[1 << 20];
                    var (clock, before) = (Stopwatch.StartNew(), have);
                    while (true)
                    {
                        // A connection that says nothing for a minute is broken.
                        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                        limit.CancelAfter(TimeSpan.FromMinutes(1));
                        int count;
                        try { count = await input.ReadAsync(buffer, limit.Token); }
                        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new IOException("the connection was lost"); }
                        if (count == 0) break;
                        await output.WriteAsync(buffer.AsMemory(0, count), cancel);
                        have += count;
                        Tell();
                        if (clock.ElapsedMilliseconds < 1000) continue;
                        var now = (have - before) / clock.Elapsed.TotalSeconds;
                        d.Speed = d.Speed == 0 ? now : d.Speed * 0.7 + now * 0.3;
                        (before, clock) = (have, Stopwatch.StartNew());
                    }
                }
                if (have != total) throw new IOException("the connection was lost");
                await using (var check = System.IO.File.OpenRead(part)) if (!Gguf.IsGguf(check)) throw new InvalidDataException();
                // A download that went on after a pause may hold a piece of another version, or a piece that broke on the way. The start of the file does not show that.
                if (await HuggingFace.Fingerprint(d.Repository, file, cancel) is { } wanted)
                {
                    bool same;
                    await using (var whole = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan | FileOptions.Asynchronous))
                        same = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(whole, cancel)).Equals(wanted, StringComparison.OrdinalIgnoreCase);
                    if (!same) { System.IO.File.Delete(part); throw new RefusedException("the file is not the same as the one on Hugging Face, so it was thrown away. Download it again"); }
                }
                System.IO.File.Move(part, target, overwrite: true);
                return;
            }
            catch (InvalidDataException) { System.IO.File.Delete(part); throw new RefusedException("the file is not a model"); }
            // A connection that breaks is normal for such large files. Every bit of progress gives new chances.
            catch (Exception e) when (e is not RefusedException && e is (IOException or HttpRequestException) && !cancel.IsCancellationRequested)
            {
                if (have > reached) (reached, attempt) = (have, 1);
                if (attempt >= 5) throw;
                d.Speed = 0;
                await Task.Delay(TimeSpan.FromSeconds(attempt * 3), cancel);
            }
    }
}
