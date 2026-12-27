using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using AiCoding.Agents;

namespace AiCoding.Memory;

/// <summary>One line of a session file.</summary>
/// <param name="Who">User, Assistant, Plan, Task 1 (coder), Report of task 1: Done, and so on.</param>
record SessionEntry(DateTimeOffset At, string Who, string Text);

/// <summary>What stands on the first line of a session file.</summary>
record SessionHead(string Folder, DateTimeOffset Started, int Version = 1);

/// <summary>
/// Short-term memory: the conversations, and what the user typed. Every project folder has its own place in %TEMP%\AIC:
///   project.json            which folder it belongs to
///   history.jsonl           what was typed, for the up arrow
///   sessions\(time).jsonl   one conversation, with one message per line
/// Every message is added at once, so that nothing is lost when the app or the PC stops.
/// </summary>
sealed class SessionStore
{
    public const int MostHistory = 500;

    internal static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    readonly string _root, _workspace;
    static readonly Lock Writing = new();

    /// <summary>The place of this project.</summary>
    public string Folder { get; }

    public SessionStore(Workspace workspace, Options options)
    {
        _root = Path.GetFullPath(Environment.ExpandEnvironmentVariables(options.SessionFolder), Options.UserFolder);
        _workspace = workspace.Root;
        // The name is for people; the code behind it keeps two folders with the same name apart.
        var name = Regex.Replace(Path.GetFileName(workspace.Root) is { Length: > 0 } last ? last : "drive", @"[^\w\-.]", "_");
        Folder = Path.Combine(_root, $"{(name.Length > 40 ? name[..40] : name)}-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(workspace.Root.ToLowerInvariant())))[..8].ToLowerInvariant()}");
        try { Import(workspace); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the old files stay where they are */ }
    }

    void Prepare()
    {
        var file = Path.Combine(Folder, "project.json");
        if (!File.Exists(file)) Files.WriteSafely(file, JsonSerializer.Serialize(new { folder = _workspace }, Json) + "\n");
    }

    public Session Start() => new(Path.Combine(Folder, "sessions", $"{DateTime.Now:yyyy-MM-dd HH.mm.ss.fff}.jsonl"), _workspace, Prepare);

    /// <summary>The conversations in this folder, the latest first.</summary>
    public List<Session> All() => Of(Folder, _workspace);

    /// <summary>The conversations in all folders, the latest first.</summary>
    public List<Session> Everywhere() => !Directory.Exists(_root) ? [] :
        [.. Directory.GetDirectories(_root).SelectMany(d => ReadFolder(d) is { } folder ? Of(d, folder) : []).OrderByDescending(s => s.Changed)];

    static string? ReadFolder(string place)
    {
        try { using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(place, "project.json"))); return json.RootElement.GetProperty("folder").GetString(); }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    static List<Session> Of(string place, string folder) => Directory.Exists(Path.Combine(place, "sessions"))
        ? [.. Directory.GetFiles(Path.Combine(place, "sessions"), "*.jsonl").Select(f => new Session(f, folder)).OrderByDescending(s => s.Changed)] : [];

    // ---- What was typed ----

    string HistoryFile => Path.Combine(Folder, "history.jsonl");

    /// <summary>What was typed in this folder, the latest last, without doubles.</summary>
    public List<string> History()
    {
        var typed = Read<string>(HistoryFile);
        typed.Reverse();
        var latest = typed.Distinct().Take(MostHistory).ToList();
        latest.Reverse();
        return latest;
    }

    public void Remember(string typed)
    {
        Prepare();
        Append(HistoryFile, typed);
        // Now and then without the doubles and the oldest part.
        if (new FileInfo(HistoryFile).Length > 1_000_000) lock (Writing) Files.WriteSafely(HistoryFile, string.Concat(History().Select(t => JsonSerializer.Serialize(t, Json) + "\n")));
    }

    // ---- Files with one piece of JSON per line ----

    internal static void Append<T>(string file, T item)
    {
        lock (Writing)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            // Shared, as the app may be open twice in the same folder.
            using var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            stream.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(item, Json) + "\n"));
        }
    }

    internal static List<T> Read<T>(string file, int skip = 0)
    {
        if (!File.Exists(file)) return [];
        var items = new List<T>();
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        while (reader.ReadLine() is { } line)
            if (skip-- <= 0)
                // A line that was only half written when the PC stopped is left out.
                try { if (JsonSerializer.Deserialize<T>(line, Json) is { } item) items.Add(item); } catch (JsonException) { }
        return items;
    }

    /// <summary>Earlier versions kept the conversations as text in the project itself.</summary>
    void Import(Workspace workspace)
    {
        var old = Path.Combine(workspace.DataFolder, "sessions");
        if (!Directory.Exists(old)) return;
        foreach (var file in Directory.GetFiles(old, "*.md"))
        {
            var target = Path.Combine(Folder, "sessions", Path.GetFileNameWithoutExtension(file) + ".jsonl");
            if (File.Exists(target)) continue;
            Prepare();
            var time = new DateTimeOffset(File.GetLastWriteTime(file));
            Append(target, new SessionHead(_workspace, time));
            foreach (var part in Regex.Split(File.ReadAllText(file).ReplaceLineEndings("\n"), @"^### (?=(?:User|Assistant|Plan|Task \d+ \(|Report of task \d+))", RegexOptions.Multiline).Skip(1))
                if (part.Split('\n', 2) is [var who, var text]) Append(target, new SessionEntry(time, who.Trim(), text.Trim()));
            File.SetLastWriteTime(target, time.DateTime);
        }
    }
}

/// <summary>One conversation. It can be picked up again after a restart, also with another model.</summary>
sealed class Session(string file, string folder, Action? prepare = null)
{
    readonly Lock _lock = new();

    public string Name => Path.GetFileNameWithoutExtension(file);
    /// <summary>The project folder it belongs to.</summary>
    public string Folder => folder;
    public DateTime Changed => File.Exists(file) ? File.GetLastWriteTime(file) : DateTime.Now;

    public List<SessionEntry> Entries { get { lock (_lock) return SessionStore.Read<SessionEntry>(file, skip: 1); } }

    /// <summary>The first thing the user said, and how much was said.</summary>
    public (string Title, int Messages) Summary()
    {
        var entries = Entries;
        return (Regex.Replace(entries.FirstOrDefault(e => e.Who == "User")?.Text ?? "(empty)", @"\s+", " "), entries.Count(e => e.Who is "User" or "Assistant"));
    }

    public void Log(string who, string text)
    {
        lock (_lock)
        {
            // The file only comes when there is something to keep.
            if (!File.Exists(file)) { prepare?.Invoke(); SessionStore.Append(file, new SessionHead(folder, DateTimeOffset.Now)); }
            SessionStore.Append(file, new SessionEntry(DateTimeOffset.Now, who, text.Trim()));
        }
    }

    /// <summary>Keeps what a worker thought and did, to look at later.</summary>
    public void SaveLog(int task, string log)
    {
        if (File.Exists(file)) File.WriteAllText(Path.ChangeExtension(file, null) + $" task {task}.log", log);
    }

    /// <summary>The conversation as the coordinator should remember it, without the oldest part if it is very long.</summary>
    public string Recall(int most = 40000)
    {
        var parts = new List<string>();
        var length = 0;
        var entries = Entries;
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            var part = $"### {entries[i].Who}\n{entries[i].Text}\n";
            if ((length += part.Length) > most && parts.Count > 0) { parts.Add("(the oldest part is left out)\n"); break; }
            parts.Add(part.Length > most ? part[^most..] : part);
        }
        parts.Reverse();
        return string.Join('\n', parts);
    }
}
