using System.Text.RegularExpressions;

namespace AiCoding.Agents;

/// <summary>The files that belong to one task: names, folders and patterns such as src/**/*.cs.</summary>
sealed class Territory
{
    readonly Workspace _workspace;
    readonly List<(string Name, Regex? Pattern)> _parts = [];

    public Territory(Workspace workspace, string? files = null)
    {
        _workspace = workspace;
        // Not at the comma in {a,b}.
        foreach (var part in Regex.Split(files ?? "", @"\r?\n|[,;](?![^{}]*\})").Select(p => p.Trim().Trim('"', '\'', '`')).Where(p => p != "")) Add(part);
    }

    public bool IsEmpty => _parts.Count == 0;

    public void Add(string path)
    {
        var full = _workspace.Resolve(path);
        var name = _workspace.Relative(full);
        if (name == ".") name = "**";
        else if (Directory.Exists(full) || path.EndsWith('/') || path.EndsWith('\\')) name += "/**";
        if (_parts.All(p => !p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) _parts.Add((name, name.AsSpan().ContainsAny("*?{") ? Workspace.GlobToRegex(name) : null));
    }

    /// <param name="name">Relative to the project folder.</param>
    public bool Covers(string name) => _parts.Any(p => Covers(p, name));

    static bool Covers((string Name, Regex? Pattern) part, string name) => part.Pattern?.IsMatch(name) ?? part.Name.Equals(name, StringComparison.OrdinalIgnoreCase);

    public bool Overlaps(Territory other) => _parts.Any(mine => other._parts.Any(theirs =>
        theirs.Pattern == null ? Covers(mine, theirs.Name)
        : mine.Pattern == null ? Covers(theirs, mine.Name)
        // Two patterns may meet in a file that does not exist yet, so the folders where they begin decide.
        : Start(mine.Name).StartsWith(Start(theirs.Name), StringComparison.OrdinalIgnoreCase) || Start(theirs.Name).StartsWith(Start(mine.Name), StringComparison.OrdinalIgnoreCase)));

    static string Start(string pattern) => pattern[..(pattern[..pattern.AsSpan().IndexOfAny("*?{")].LastIndexOf('/') + 1)];

    public override string ToString() => string.Join(", ", _parts.Select(p => p.Name == "**" ? "the whole project" : p.Name));
}
