using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AiCoding.Agents;

/// <summary>A problem the model can solve by itself. The text is sent to it as the result of the tool.</summary>
sealed class ToolException(string message) : Exception(message);

/// <summary>The project folder. Nothing outside it can be read or written through here.</summary>
sealed class Workspace(string root)
{
    public string Root { get; } = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    // A whole disk keeps its backslash, as "C:" alone means something else.
    string Inside => Root.EndsWith('\\') ? Root : Root + "\\";

    static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase) { ".git", ".vs", ".idea", ".svn", ".aicoding", "node_modules", "bin", "obj", "vendor", "dist", "__pycache__", ".venv", "venv", ".next", ".nuget", "TestResults" };

    public string DataFolder => Path.Combine(Root, ".aicoding");

    /// <summary>Writes a file in the data folder, and keeps plans out of the user's repository.</summary>
    public void WriteData(string name, string text)
    {
        var ignore = Path.Combine(DataFolder, ".gitignore");
        if (!File.Exists(ignore)) AiCoding.Files.WriteSafely(ignore, "sessions/\nplans/\n.gitignore\n");
        AiCoding.Files.WriteSafely(Path.Combine(DataFolder, name), text);
    }

    /// <summary>The full path of a file in the project. Refuses everything outside of it, also through links.</summary>
    public string Resolve(string path, bool forWriting = false)
    {
        path = path.Trim().Trim('"', '\'', '`').Replace('/', '\\');
        string full;
        try { full = Path.GetFullPath(path is "" or "." ? Root : path, Root); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { throw new ToolException($"\"{path}\" is not a valid path."); }
        if (!IsInside(full)) throw new ToolException($"{path} is outside the project folder. Use a path relative to {Root}.");
        for (var part = full; part.Length > Root.Length; part = Path.GetDirectoryName(part)!)
            if (LeadsOutside(part)) throw new ToolException($"{path} is a link to somewhere outside the project folder.");
// After the letter of the disk, a colon means a hidden part of a file or folder. No project needs that, and it is a way around the names below.
        if (full.IndexOf(':', 2) >= 0) throw new ToolException($"\"{path}\" is not a valid path.");
        // At any depth, as a project may hold other repositories, and also by the short name that Windows gives them.
        if (forWriting && Relative(full).Split('/').Any(p => Regex.IsMatch(p.TrimEnd('.', ' '), @"^(\.git|\.aicoding|git~\d+|aicodi~\d+)$", RegexOptions.IgnoreCase))) throw new ToolException($"{path} is off limits.");
        return full;
    }

    /// <summary>Whether this is a link that ends outside the project. Also one whose end is not there yet: writing through it would make it.</summary>
    bool LeadsOutside(string part)
    {
        FileInfo info;
        // Asked of the link itself, which is there also when its end is not. A name that cannot exist, such as *.cs, is no link.
        try
        {
            info = new FileInfo(part);
            if ((int)info.Attributes == -1 || !info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
        try
        {
            if (File.ResolveLinkTarget(part, returnFinalTarget: true) is { } end) return !IsInside(end.FullName);
            return info.LinkTarget is { } next && !IsInside(Path.GetFullPath(next, Path.GetDirectoryName(part)!));
        }
        // A link that cannot be followed is not one to write through.
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    bool IsInside(string full) => full.Equals(Root, StringComparison.OrdinalIgnoreCase) || full.StartsWith(Inside, StringComparison.OrdinalIgnoreCase);

    public string Relative(string full) => Path.GetRelativePath(Root, full).Replace('\\', '/');

    /// <summary>All files that matter, without build output and packages.</summary>
    public IEnumerable<string> Files(string? glob = null) => Infos(glob).Select(f => f.FullName);

    /// <summary>The same, with size and time, which come along for free.</summary>
    public IEnumerable<FileInfo> Infos(string? glob = null)
    {
        var filter = string.IsNullOrWhiteSpace(glob) || glob is "." or "*" or "**" or "**/*" ? null : GlobToRegex(glob);
        var folders = new Stack<string>([Root]);
        while (folders.TryPop(out var folder))
        {
            FileSystemInfo[] found;
            try { found = new DirectoryInfo(folder).GetFileSystemInfos(); }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { continue; }
            // Links are not followed, as they may lead out of the project. Files that OneDrive keeps online are no links.
            var inside = found.Where(f => !f.Attributes.HasFlag(FileAttributes.ReparsePoint) || f is FileInfo && f.LinkTarget == null).ToList();
            // Another copy of the same project, made with "git worktree".
            if (folder != Root && inside.OfType<FileInfo>().FirstOrDefault(f => f.Name == ".git") is { } link && IsWorktree(link)) continue;
            foreach (var file in inside.OfType<FileInfo>().OrderBy(f => f.FullName, StringComparer.OrdinalIgnoreCase))
                if (filter == null || filter.IsMatch(Relative(file.FullName))) yield return file;
            foreach (var next in inside.Where(f => f is DirectoryInfo && !Skipped.Contains(f.Name) && !IsNuGet(f)).Select(f => f.FullName).OrderDescending(StringComparer.OrdinalIgnoreCase)) folders.Push(next);
        }
    }

    static bool IsWorktree(FileInfo link)
    {
        try { return link.Length < 2000 && File.ReadAllText(link.FullName).Replace('\\', '/').Contains("/worktrees/"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Many projects keep their own code in "packages". Only the one that NuGet fills does not matter.</summary>
    static bool IsNuGet(FileSystemInfo folder)
    {
        if (!folder.Name.Equals("packages", StringComparison.OrdinalIgnoreCase)) return false;
        try { return ((DirectoryInfo)folder).EnumerateDirectories().Take(5).Any(d => d.EnumerateFiles("*.nupkg").Any()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static Regex GlobToRegex(string glob)
    {
        glob = glob.Trim().Replace('\\', '/');
        if (glob.StartsWith("./")) glob = glob[2..];
        if (glob.EndsWith('/')) glob += "**";
        // "*.cs" means everywhere, and a plain folder name means everything in it.
        var anywhere = !glob.Contains('/');
        var pattern = Regex.Replace(Regex.Escape(glob), @"\\\*\\\*/|\\\*\\\*|\\\*|\\\?|\\\{[^}]*}", m => m.Value switch
        {
            @"\*\*/" => "(.*/)?", @"\*\*" => ".*", @"\*" => "[^/]*", @"\?" => "[^/]",
            var set => "(" + set[2..^1].Replace(",", "|") + ")",
        });
        return new($"^{(anywhere ? "(.*/)?" : "")}{pattern}(/.*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public static bool IsBinary(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Span<byte> start = stackalloc byte[4096];
        return IsBinary(start[..file.Read(start)]);
    }

    /// <param name="start">The first few thousand bytes of a file.</param>
    public static bool IsBinary(ReadOnlySpan<byte> start) => start.Contains((byte)0) && !(start.Length > 1 && start[0] is 0xFF or 0xFE);

    /// <summary>
    /// A text with only one kind of line ending. Nothing else is touched: a form feed or one of the rare line breaks of Unicode
    /// stands in a file on purpose, and has to survive a change somewhere else in it.
    /// </summary>
    public static string Lines(string text, string ending = "\n")
    {
        if (text.Contains('\r')) text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        return ending == "\n" ? text : text.Replace("\n", ending);
    }

    /// <summary>The start of the file list, for a first impression of the project.</summary>
    public string Overview(int most = 150)
    {
        var files = Files().Take(3000).Select(Relative).ToList();
        if (files.Count == 0) return "The project folder is empty.";
        if (files.Count <= most) return string.Join('\n', files);
        var folders = files.GroupBy(f => f.Contains('/') ? f[..f.LastIndexOf('/')] + "/" : "").Select(g => $"{(g.Key == "" ? "(root)" : g.Key)} {g.Count()} files: {string.Join(", ", g.Take(4).Select(Path.GetFileName))}{(g.Count() > 4 ? ", ..." : "")}");
        return $"{(files.Count == 3000 ? "More than 3000" : files.Count)} files, by folder:\n" + string.Join('\n', folders.Take(most));
    }
}

/// <summary>What one task did to the files: guards against overwriting the work of others, and makes undo possible.</summary>
/// <param name="claim">Called before a file is changed. Refuses with a ToolException when the file belongs to another task.</param>
sealed class FileSession(Workspace workspace, Action<string>? claim = null)
{
    readonly Dictionary<string, string> _seen = new(StringComparer.OrdinalIgnoreCase);       // path, fingerprint when this task last saw it
    readonly Dictionary<string, (byte[]? Before, byte[]? After)> _changes = new(StringComparer.OrdinalIgnoreCase);
    static readonly Lock Writing = new();

    readonly HashSet<string> _temporary = new(StringComparer.OrdinalIgnoreCase);

    public Workspace Workspace => workspace;

    /// <summary>Takes a file for this task, until the task is over.</summary>
    public void Claim(string full) => claim?.Invoke(full);

    public IEnumerable<string> Changed { get { lock (Writing) return [.. _changes.Where(c => !_temporary.Contains(c.Key) && !Same(c.Value.Before, c.Value.After)).Select(c => workspace.Relative(c.Key))]; } }

    /// <summary>The lines of a file that were not there before this task.</summary>
    public IEnumerable<(int Number, string Text)> NewLines(string full)
    {
        (byte[]? Before, byte[]? After) change;
        bool known;
        lock (Writing) known = _changes.TryGetValue(full, out change);
        var old = known && change.Before != null ? Workspace.Lines(Decode(change.Before, out _)).Split('\n').ToHashSet() : [];
        return Workspace.Lines(Decode(ReadShared(full), out _)).Split('\n').Select((text, i) => (i + 1, text)).Where(l => !old.Contains(l.text));
    }

    static string Fingerprint(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    static bool Same(byte[]? a, byte[]? b) => a == null ? b == null : b != null && a.AsSpan().SequenceEqual(b);

    public string Read(string full)
    {
        if (Directory.Exists(full)) throw new ToolException("That is a folder. Use list_files.");
        if (!File.Exists(full)) throw new ToolException($"{workspace.Relative(full)} does not exist.{Suggest(full)}");
        if (new FileInfo(full).Length > 8_000_000) throw new ToolException("This file is larger than 8 MB. Use search to look inside it.");
        if (Workspace.IsBinary(full)) throw new ToolException("This is a binary file.");
        var data = ReadShared(full);
        lock (_seen) _seen[full] = Fingerprint(data);
        return Decode(data, out _);
    }

    string Suggest(string full)
    {
        var similar = workspace.Files().Where(f => Path.GetFileName(f).Equals(Path.GetFileName(full), StringComparison.OrdinalIgnoreCase)).Take(3).Select(workspace.Relative).ToList();
        return similar.Count > 0 ? $" Did you mean {string.Join(" or ", similar)}?" : "";
    }

    /// <summary>Writes a file, unless somebody else changed it since this task read it.</summary>
    /// <summary>The files that were read here, as full paths.</summary>
    public string[] Seen { get { lock (_seen) return [.. _seen.Keys]; } }

    /// <summary>Whether a file has exactly this content already. Does not count as having read it.</summary>
    public bool Holds(string full, string text) => Workspace.Lines(Decode(ReadShared(full), out _)) == Workspace.Lines(text);

    public void Write(string full, string text)
    {
        lock (Writing)
        {
            var before = File.Exists(full) ? ReadShared(full) : null;
            lock (_seen)
            {
                if (before != null && !_seen.TryGetValue(full, out _)) throw new ToolException("This file already exists. Read it first, so nothing is lost by accident.");
                if (before != null && _seen[full] != Fingerprint(before)) throw new ToolException("This file was changed by somebody else after you read it. Read it again, then make your change to the new version.");
            }
            Encoding encoding = new UTF8Encoding(false);
            string newline;
            if (before != null)
            {
                var old = Decode(before, out encoding);
                newline = old.Contains("\r\n") ? "\r\n" : old.Contains('\n') ? "\n" : Environment.NewLine;
            }
            else
            {
                newline = NewlineFor(full);
                // Windows PowerShell reads scripts without this mark in the wrong encoding.
                if (Path.GetExtension(full).ToLowerInvariant() is ".ps1" or ".psm1" && !Ascii.IsValid(text)) encoding = new UTF8Encoding(true);
            }
            // An older file is kept in its own encoding, which knows only 256 characters. Any other would silently become a question mark.
            if (ReferenceEquals(encoding, Encoding.Latin1) && text.FirstOrDefault(c => c > 0xFF) is var strange and not '\0')
                throw new ToolException($"Not written: this file is not in UTF-8 but in an older encoding, which cannot hold the character \"{strange}\" (and perhaps others). Use plain characters in this file, or write such a character the way the language allows, such as an entity or an escape code.");
            byte[] after = [.. encoding.GetPreamble(), .. encoding.GetBytes(Workspace.Lines(text, newline))];
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, after);
            Remember(full, before, after);
        }
    }

    public bool IsTemporary(string full) { lock (Writing) return _temporary.Contains(full); }

    /// <summary>Only for a file that this task made itself.</summary>
    public void MarkTemporary(string full) { lock (Writing) if (_changes.TryGetValue(full, out var change) && change.Before == null) _temporary.Add(full); }

    /// <summary>Removes what was only made to try something.</summary>
    /// <returns>The files that were removed.</returns>
    public List<string> CleanUp()
    {
        lock (Writing)
        {
            var removed = _temporary.Where(File.Exists).ToList();
            foreach (var file in removed) { File.Delete(file); _changes[file] = (null, null); }
            _temporary.Clear();
            return removed;
        }
    }

    public void Delete(string full)
    {
        lock (Writing)
        {
            if (!File.Exists(full)) throw new ToolException("This file does not exist.");
            var before = ReadShared(full);
            File.Delete(full);
            Remember(full, before, null);
        }
    }

    /// <summary>After a formatter changed the file on our behalf.</summary>
    public void Refresh(string full)
    {
        lock (Writing) if (File.Exists(full) && _changes.TryGetValue(full, out var change)) Remember(full, change.Before, ReadShared(full));
    }

    /// <summary>Saves a file that was not there yet, exactly as it is.</summary>
    public void WriteNew(string full, byte[] data)
    {
        lock (Writing)
        {
            if (File.Exists(full)) throw new ToolException("This file already exists.");
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, data);
            Remember(full, null, data);
        }
    }

    /// <summary>The files that are there now, to see afterwards what a command made. Null in a project that is too large to look through every time.</summary>
    public HashSet<string>? Snapshot()
    {
        var all = workspace.Files().Take(MostToWatch + 1).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return all.Count > MostToWatch ? null : all;
    }

    const int MostToWatch = 20000, MostMade = 50, LargestMade = 1_000_000;

    /// <summary>
    /// Takes the files that a command made into this task, so that they are undone and committed with the rest.
    /// Many new files at once are the output of a build or an installation, and those are nobody's work.
    /// </summary>
    /// <param name="before">What <see cref="Snapshot"/> gave before the command.</param>
    /// <param name="wanted">Whether a file counts, by its name in the project. For what git ignores.</param>
    /// <returns>The names of the files that were taken.</returns>
    public List<string> Adopt(HashSet<string>? before, Func<string, bool>? wanted = null)
    {
        if (before == null) return [];
        var made = workspace.Infos().Take(MostToWatch + 1).Where(f => !before.Contains(f.FullName) && (wanted == null || wanted(workspace.Relative(f.FullName)))).Take(MostMade + 1).ToList();
        if (made.Count > MostMade) return [];
        var taken = new List<string>();
        foreach (var file in made)
            try
            {
                if (file.Length > LargestMade) continue;
                lock (Writing) if (_changes.ContainsKey(file.FullName)) continue;
                Claim(file.FullName);
                lock (Writing) Remember(file.FullName, null, ReadShared(file.FullName));
                taken.Add(workspace.Relative(file.FullName));
            }
            // Of another task, or gone again already.
            catch (Exception e) when (e is ToolException or IOException or UnauthorizedAccessException) { }
        return taken;
    }

    void Remember(string full, byte[]? before, byte[]? after)
    {
        _changes[full] = (_changes.TryGetValue(full, out var known) ? known.Before : before, after);
        lock (_seen) if (after == null) _seen.Remove(full); else _seen[full] = Fingerprint(after);
    }

    bool _undone;

    /// <summary>Puts every file back as it was before this task, or forward again. Leaves files alone that were changed since.</summary>
    public (List<string> Restored, List<string> Skipped) Swap(bool undo)
    {
        List<string> restored = [], skipped = [];
        if (_undone == undo) return (restored, skipped);
        lock (Writing)
            foreach (var (path, (before, after)) in _changes)
            {
                var (from, to) = undo ? (after, before) : (before, after);
                if (Same(from, to)) continue;
                if (!Same(File.Exists(path) ? ReadShared(path) : null, from)) { skipped.Add(workspace.Relative(path)); continue; }
                if (to == null) File.Delete(path);
                else { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, to); }
                restored.Add(workspace.Relative(path));
            }
        // When nothing could be changed, it stands as it stood, and can be tried again.
        if (restored.Count > 0 || skipped.Count == 0) _undone = undo;
        return (restored, skipped);
    }

    static byte[] ReadShared(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var data = new byte[file.Length];
        file.ReadExactly(data);
        return data;
    }

    static string Decode(byte[] data, out Encoding encoding)
    {
        using var reader = new StreamReader(new MemoryStream(data), new UTF8Encoding(false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: true);
        try
        {
            var text = reader.ReadToEnd();
            encoding = data.AsSpan().StartsWith((byte[])[0xEF, 0xBB, 0xBF]) ? new UTF8Encoding(true) : reader.CurrentEncoding is UTF8Encoding ? new UTF8Encoding(false) : reader.CurrentEncoding;
            return text;
        }
        catch (DecoderFallbackException)
        {
            encoding = Encoding.Latin1;   // older files; every byte survives the round trip
            return encoding.GetString(data);
        }
    }

    string NewlineFor(string full)
    {
        // Follow the neighbours. Without any, Windows formats get Windows line endings and the rest gets what the web uses.
        var extension = Path.GetExtension(full);
        var folder = Path.GetDirectoryName(full)!;
        if (Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*" + extension).FirstOrDefault() is { } neighbour)
            return Encoding.Latin1.GetString(ReadShared(neighbour)).Contains("\r\n") ? "\r\n" : "\n";
        return extension.ToLowerInvariant() is ".cs" or ".csproj" or ".sln" or ".slnx" or ".ps1" or ".psm1" or ".bat" or ".cmd" or ".xaml" ? "\r\n" : "\n";
    }
}
