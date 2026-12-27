using System.Text.RegularExpressions;

namespace AiCoding.Agents;

/// <summary>The files that belong to one task: names, folders and patterns such as src/**/*.cs.</summary>
sealed class Territory
{
    readonly Workspace _workspace;
    // Replaced as a whole, as the screen and other tasks read it at any moment.
    volatile (string Name, Regex? Pattern)[] _parts = [];

    public Territory(Workspace workspace, string? files = null)
    {
        _workspace = workspace;
        // Not at the comma in {a,b}.
        foreach (var part in Regex.Split(files ?? "", @"\r?\n|[,;](?![^{}]*\})").Select(p => p.Trim().Trim('"', '\'', '`')).Where(p => p != ""))
            foreach (var one in Expand(part).Take(50)) Add(one);
    }

    /// <summary>{src,lib}/*.cs stands for src/*.cs and lib/*.cs.</summary>
    static IEnumerable<string> Expand(string pattern) =>
        Regex.Match(pattern, @"\{([^{}]*)\}") is { Success: true } set ? set.Groups[1].Value.Split(',').SelectMany(choice => Expand(pattern[..set.Index] + choice.Trim() + pattern[(set.Index + set.Length)..])) : [pattern];

    public bool IsEmpty => _parts.Length == 0;

    public void Add(string path)
    {
        var isFolder = path.EndsWith('/') || path.EndsWith('\\');
        var full = _workspace.Resolve(path.TrimEnd('/', '\\') is { Length: > 0 } trimmed ? trimmed : ".");
        var name = _workspace.Relative(full);
        if (name == ".") name = "**";
        else if ((isFolder || Directory.Exists(full)) && !name.EndsWith("**")) name += "/**";
        if (_parts.All(p => !p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) _parts = [.. _parts, (name, name.AsSpan().ContainsAny("*?") ? Workspace.GlobToRegex(name) : null)];
    }

    /// <param name="name">Relative to the project folder.</param>
    public bool Covers(string name) => _parts.Any(p => Covers(p, name));

    // A plain name may also be a folder that is still to be made.
    static bool Covers((string Name, Regex? Pattern) part, string name) =>
        part.Pattern?.IsMatch(name) ?? (name.StartsWith(part.Name, StringComparison.OrdinalIgnoreCase) && (name.Length == part.Name.Length || name[part.Name.Length] == '/'));

    public bool Overlaps(Territory other) => _parts.Any(mine => other._parts.Any(theirs =>
        theirs.Pattern == null && mine.Pattern == null ? Covers(mine, theirs.Name) || Covers(theirs, mine.Name)
        : theirs.Pattern == null ? Covers(mine, theirs.Name)
        : mine.Pattern == null ? Covers(theirs, mine.Name)
        // Two patterns may meet in a file that does not exist yet. They cannot when they want another kind of file, and otherwise the folders where they begin decide.
        : !(Kind(mine.Name) is { } one && Kind(theirs.Name) is { } two && !one.Equals(two, StringComparison.OrdinalIgnoreCase))
            && (Start(mine.Name).StartsWith(Start(theirs.Name), StringComparison.OrdinalIgnoreCase) || Start(theirs.Name).StartsWith(Start(mine.Name), StringComparison.OrdinalIgnoreCase))));

    /// <summary>The extension that a pattern asks for, such as .cs in src/**/*.cs, or null.</summary>
    static string? Kind(string pattern) => Regex.Match(pattern, @"\*(\.[\w.]+)$") is { Success: true } m ? m.Groups[1].Value : null;

    static string Start(string pattern) => pattern[..(pattern[..pattern.AsSpan().IndexOfAny("*?")].LastIndexOf('/') + 1)];

    public override string ToString() => string.Join(", ", _parts.Select(p => p.Name == "**" ? "the whole project" : p.Name));
}
