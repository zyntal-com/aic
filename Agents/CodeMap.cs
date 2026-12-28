using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace AiCoding.Agents;

/// <param name="Kind">class, method, function and so on.</param>
/// <param name="Signature">The declaration itself, on one line.</param>
/// <param name="Parent">The class or namespace around it, or empty.</param>
/// <param name="About">The first line of its documentation.</param>
sealed record Symbol(string Kind, string Name, string Signature, int Line, int LastLine, string Parent, string About)
{
    public bool IsType => Kind is "class" or "struct" or "interface" or "enum" or "record" or "trait" or "type" or "object" or "table";
}

/// <summary>
/// Knows where everything is in the project: which classes, methods and functions there are, on which lines, and who uses them.
/// The program reads this from the code itself, so it costs no tokens and cannot be made up. Before every question only the files
/// that changed are read again, so it is never out of date.
/// </summary>
sealed partial class CodeMap(Workspace workspace, Options options)
{
    sealed record Known(long Time, long Size, List<Symbol> Symbols, HashSet<string> Words);

    const int LargestFile = 1_000_000, MostFiles = 30000;
    readonly ConcurrentDictionary<string, Known> _files = new(StringComparer.OrdinalIgnoreCase);
    readonly Lock _refreshing = new();
    readonly ConcurrentDictionary<string, string> _names = new(StringComparer.Ordinal);

    /// <summary>For every name in the map in how many files it occurs. Counted once after a change, as there can be many thousands of both.</summary>
    Dictionary<string, int>? _used;
    /// <summary>Code in languages that are not read: name and number of files.</summary>
    Dictionary<string, int> _others = [];

    public bool IsOn => options.CodeMap;

    /// <summary>Whether the map is of any use in this project. Otherwise the agents do not get to see it, and search as usual.</summary>
    public bool Works { get { if (!IsOn) return false; Refresh(); return Problem == ""; } }

    /// <summary>Why the map does not work here, or empty.</summary>
    public string Problem
    {
        get
        {
            if (_files.IsEmpty) return _others.Count == 0 ? "" : $"The map cannot read {NotRead}, so the agents use the normal search in this project.";
            // Files that are large enough to have something in them.
            var real = _files.Where(f => f.Value.Size > 3000).ToList();
            return real.Count >= 5 && real.Count(f => f.Value.Symbols.Count > 0) * 5 < real.Count ? "The map finds hardly anything in the code of this project, so the agents use the normal search." : "";
        }
    }

    /// <summary>What is not in the map, such as "Ruby (12 files)".</summary>
    public string NotRead => string.Join(", ", _others.OrderByDescending(o => o.Value).Take(4).Select(o => $"{o.Key} ({o.Value} files)"));

    /// <summary>Reads what is new or changed, and forgets what is gone.</summary>
    /// <returns>How many files were read.</returns>
    public int Refresh()
    {
        lock (_refreshing)
        {
            var all = workspace.Infos().ToList();
            _others = all.Select(f => CodeReader.Other(f.Extension)).OfType<string>().CountBy(n => n).ToDictionary();
            var here = all.Where(f => f.Length <= LargestFile && CodeReader.Knows(f.Extension)).Take(MostFiles).ToDictionary(f => workspace.Relative(f.FullName), StringComparer.OrdinalIgnoreCase);
            var gone = _files.Keys.Where(k => !here.ContainsKey(k)).ToList();
            foreach (var file in gone) _files.TryRemove(file, out _);
            var read = here.Where(f => !_files.TryGetValue(f.Key, out var known) || known.Time != f.Value.LastWriteTimeUtc.Ticks || known.Size != f.Value.Length).ToList();
            Parallel.ForEach(read, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, f =>
            {
                try
                {
                    var text = File.ReadAllText(f.Value.FullName);
                    var words = new HashSet<string>(StringComparer.Ordinal);
                    // The same names stand in many files, and are kept only once.
                    var names = _names.GetAlternateLookup<ReadOnlySpan<char>>();
                    foreach (var word in Word().EnumerateMatches(text))
                    {
                        var span = text.AsSpan(word.Index, word.Length);
                        if (!names.TryGetValue(span, out var name)) name = _names.GetOrAdd(span.ToString(), n => n);
                        words.Add(name);
                    }
                    List<Symbol> symbols;
                    try { symbols = CodeReader.Read(text, f.Value.Extension); }
                    catch (RegexMatchTimeoutException) { symbols = []; }   // too strange to read; search still finds it
                    _files[f.Key] = new(f.Value.LastWriteTimeUtc.Ticks, f.Value.Length, symbols, words);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* in use now, so it is tried again the next time */ }
            });
            if (_used == null || read.Count > 0 || gone.Count > 0)
            {
                var used = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var file in _files.Values) foreach (var s in file.Symbols) if (s.IsType) used[s.Name] = 0;
                foreach (var file in _files.Values) foreach (var word in file.Words) if (used.TryGetValue(word, out var n)) used[word] = n + 1;
                _used = used;
            }
            return read.Count;
        }
    }

    public (int Files, int Symbols) Count => (_files.Count, _files.Values.Sum(f => f.Symbols.Count));

    /// <summary>In how many files a type occurs. What is used everywhere is what somebody new has to know first.</summary>
    int UsedIn(string type) => _used?.GetValueOrDefault(type) ?? 0;

    /// <summary>Tests and code of others come after the code of the project itself.</summary>
    static bool IsAside(string file) => Aside().IsMatch(file);

    [GeneratedRegex(@"(^|/)(tests?|specs?|__tests__|benchmarks?|examples?|samples?|3rdparty|third[-_]?party|external|vendors?)/|\.(test|spec|min)\.", RegexOptions.IgnoreCase)]
    private static partial Regex Aside();

    // ---- Questions ----

    /// <summary>What there is below a folder or in a file, with as much detail as fits.</summary>
    public string Show(string? path, int room = 12000)
    {
        Refresh();
        var name = path == null || path.Trim() is "" or "." or "/" ? "" : workspace.Relative(workspace.Resolve(path)).TrimEnd('/');
        if (_files.TryGetValue(name, out var one)) return $"{name}\n{Outline(one.Symbols, true)}";
        var files = _files.Where(f => name == "" || f.Key.StartsWith(name + "/", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count == 0) return name == "" ? "There is no code in this project that the map can read." : $"The map knows nothing about {name}. Use list_files or search.";

        // First everything, then without the members, and at last only the folders.
        foreach (var way in new Func<KeyValuePair<string, Known>, string>[] { f => $"{f.Key}\n{Outline(f.Value.Symbols, false)}", f => $"{f.Key}: {Types(f.Value.Symbols)}\n" })
        {
            var text = new StringBuilder();
            foreach (var file in files) { if (text.Length > room) break; text.Append(way(file)); }
            if (text.Length <= room) return text.ToString().TrimEnd();
        }
        var depth = name == "" ? 0 : name.Split('/').Length;
        string Folder(string file) => file.Split('/') is var parts && parts.Length > depth + 1 ? string.Join('/', parts.Take(depth + 1)) + "/" : file;
        var folders = files.GroupBy(f => Folder(f.Key)).Select(g => $"{g.Key}  {g.Count()} files, {g.Sum(f => f.Value.Symbols.Count(s => s.IsType))} types: {string.Join(", ", g.SelectMany(f => f.Value.Symbols.Where(s => s.IsType).Select(s => s.Name)).Distinct().OrderByDescending(UsedIn).Take(6))}");
        return Shell.Shorten(string.Join('\n', folders), room) + "\nAsk for one of these folders to see more.";
    }

    static string Types(List<Symbol> symbols)
    {
        var types = symbols.Where(s => s.IsType).Select(s => s.Name).Distinct().ToList();
        return types.Count > 0 ? string.Join(", ", types.Take(12)) + (types.Count > 12 ? ", ..." : "") : $"{symbols.Count} functions";
    }

    static string Outline(List<Symbol> symbols, bool full)
    {
        var text = new StringBuilder();
        foreach (var s in symbols)
        {
            if (!full && s.Kind is "property" or "field" or "constant" or "rule") continue;
            text.Append(s.Parent == "" ? "  " : "    ").Append(s.Signature).Append(s.LastLine > s.Line ? $"  :{s.Line}-{s.LastLine}" : $"  :{s.Line}").Append(full && s.About != "" ? $"  // {s.About}" : "").Append('\n');
        }
        return text.ToString();
    }

    /// <summary>Where something is made, and where it is used.</summary>
    /// <param name="name">Such as CreateInvoice, or Invoice.Create. A part of a name works too.</param>
    public string Find(string name)
    {
        name = name.Trim().Trim('`', '"', '\'').TrimEnd('(', ')').Replace("::", ".").Replace("->", ".");
        if (name.Length < 2) throw new ToolException("Give a name of at least two characters.");
        Refresh();
        var (parent, last) = name.LastIndexOf('.') is > 0 and var dot ? (name[..dot].Split('.')[^1], name[(dot + 1)..]) : ("", name);
        var all = _files.SelectMany(f => f.Value.Symbols.Select(s => (File: f.Key, Symbol: s))).ToList();
        List<(string File, Symbol Symbol)> Those(Func<Symbol, bool> match) => [.. all.Where(s => match(s.Symbol))];
        var found = Those(s => s.Name == last && (parent == "" || s.Parent.Equals(parent, StringComparison.OrdinalIgnoreCase)));
        if (found.Count == 0) found = Those(s => s.Name.Equals(last, StringComparison.OrdinalIgnoreCase));
        var isExact = found.Count > 0;
        if (!isExact) found = [.. Those(s => s.Name.Contains(last, StringComparison.OrdinalIgnoreCase)).OrderBy(s => s.Symbol.Name.Length)];
        if (found.Count == 0) return $"There is no class, method or function named like \"{name}\" in the code. Use search for other text{(_others.Count > 0 ? $", and for {NotRead}, which the map cannot read" : "")}.";

        var text = new StringBuilder(isExact ? "" : $"Nothing is named exactly \"{name}\". These come close:\n");
        foreach (var (file, s) in found.OrderBy(f => IsAside(f.File)).ThenByDescending(f => f.Symbol.IsType).Take(20))
            text.Append($"{file}:{s.Line}{(s.LastLine > s.Line ? $"-{s.LastLine}" : "")}  {(s.Parent == "" ? "" : $"[{s.Parent}] ")}{s.Signature}{(s.About == "" ? "" : $"  // {s.About}")}\n");
        if (found.Count > 20) text.Append($"... and {found.Count - 20} more\n");
        return isExact ? text + Uses(found[0].Symbol.Name, [.. found.Select(f => (f.File, f.Symbol.Line))]) : text.ToString();
    }

    string Uses(string name, HashSet<(string, int)> made)
    {
        var pattern = new Regex($@"(?<!\w){Regex.Escape(name)}(?!\w)");
        var text = new StringBuilder();
        var (count, shown, files) = (0, 0, 0);
        foreach (var file in _files.Where(f => f.Value.Words.Contains(name)).Select(f => f.Key).OrderBy(IsAside).ThenBy(f => f, StringComparer.OrdinalIgnoreCase))
            try
            {
                var (number, here) = (0, 0);
                foreach (var line in File.ReadLines(Path.Combine(workspace.Root, file)))
                {
                    number++;
                    if (!line.Contains(name, StringComparison.Ordinal) || !pattern.IsMatch(line) || made.Contains((file, number)) || line.AsSpan().TrimStart() is var bare && (bare.StartsWith("//") || bare.StartsWith("* "))) continue;
                    count++;
                    // A few of every file say more than all of the first.
                    if (++here > 3 || shown >= 40) continue;
                    shown++;
                    var trimmed = line.Trim();
                    text.Append($"  {file}:{number}  {(trimmed.Length > 160 ? trimmed[..160] + "..." : trimmed)}\n");
                }
                if (here > 0) files++;
            }
            catch (IOException) { /* just removed */ }
        return count == 0 ? "Not used anywhere else in the code.\n" : $"Used {count} times in {files} files{(count > shown ? $", of which {shown} are shown" : "")}:\n{text}";
    }

    /// <summary>The types that most of the project leans on, for a first impression. Empty when the map is off or of no use here.</summary>
    public string Core(int most = 30)
    {
        if (!IsOn) return "";
        // Looked once, also for whether the map works: going through all folders takes a moment in a large project.
        Refresh();
        if (Problem != "") return "";
        var types = _files.SelectMany(f => f.Value.Symbols.Where(s => s.IsType && s.Name.Length > 2).Select(s => (File: f.Key, Symbol: s))).Where(t => !IsAside(t.File)).DistinctBy(t => t.Symbol.Name).ToList();
        var core = types.Where(t => UsedIn(t.Symbol.Name) > 2).OrderByDescending(t => UsedIn(t.Symbol.Name)).Take(most).ToList();
        return core.Count == 0 ? "" : string.Join('\n', core.Select(t => $"{t.Symbol.Name}  {t.File}:{t.Symbol.Line}  used in {UsedIn(t.Symbol.Name) - 1} files{(t.Symbol.About == "" ? "" : $"  // {t.Symbol.About}")}"));
    }

    [GeneratedRegex(@"[A-Za-z_]\w{2,}")]
    private static partial Regex Word();
}
