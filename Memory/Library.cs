using System.Text;
using System.Text.RegularExpressions;
using AiCoding.Agents;

namespace AiCoding.Memory;

/// <summary>A text file with optional settings at the top, between lines of three dashes.</summary>
record Document(string Name, string Text, Dictionary<string, string> Settings)
{
    /// <summary>It came with the project, and so perhaps from somebody else.</summary>
    public bool FromProject { get; init; }

    /// <summary>The folder with the same name beside it, for a kind that comes with files.</summary>
    public string Folder { get; init; } = "";

    public string Get(string setting, string fallback = "") => Settings.GetValueOrDefault(setting, fallback);

    public static Document Read(string path)
    {
        var text = File.ReadAllText(path).ReplaceLineEndings("\n");
        var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Regex.Match(text, @"\A---\n(.*?)\n---\n", RegexOptions.Singleline) is { Success: true } head)
        {
            foreach (var line in head.Groups[1].Value.Split('\n'))
                if (line.Split(':', 2) is [var key, var value]) settings[key.Trim()] = value.Trim();
            text = text[head.Length..];
        }
        return new(Path.GetFileNameWithoutExtension(path), text.Trim(), settings) { Folder = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path)) };
    }
}

/// <summary>
/// The texts that shape how the agents work: best practices per language, roles, skills and commands. All are plain files.
/// A file in the project's .aicoding folder goes before one in the user's folder, and that goes before the app's file with the same name.
/// New files are picked up by themselves.
/// </summary>
sealed class Library(Workspace workspace)
{
    /// <param name="kind">practices, roles, skills, commands or starters: the name of the folder.</param>
    public List<Document> All(string kind)
    {
        var files = new[] { Path.Combine(workspace.DataFolder, kind), Path.Combine(Options.UserFolder, kind), Path.Combine(Options.Home, kind) }.Where(Directory.Exists)
            .SelectMany(d => new DirectoryInfo(d).GetFiles("*.md")).DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
        // Asked for with every file that an agent reads and with every key in a command. The files are only read again when one of them changed.
        var state = string.Join('|', files.Select(f => $"{f.FullName}*{f.LastWriteTimeUtc.Ticks}*{f.Length}"));
        lock (_read)
        {
            if (!_read.TryGetValue(kind, out var known) || known.State != state)
                _read[kind] = known = (state, [.. files.Select(f => Document.Read(f.FullName) with { FromProject = f.FullName.StartsWith(workspace.DataFolder, StringComparison.OrdinalIgnoreCase) })]);
            return [.. known.Documents];
        }
    }

    readonly Dictionary<string, (string State, List<Document> Documents)> _read = [];

    public Document? Find(string kind, string name) => All(kind).FirstOrDefault(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    static bool Lists(Document practice, string setting, string value) =>
        practice.Get(setting).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Contains(value, StringComparer.OrdinalIgnoreCase);

    /// <summary>The practices for a file, by its extension.</summary>
    public IEnumerable<Document> PracticesFor(string path) => Path.GetExtension(path) is { Length: > 1 } extension ? All("practices").Where(p => Lists(p, "extensions", extension)) : [];

    /// <summary>The practices that a task will need, judging by its text. The rest follows when it touches such a file.</summary>
    public List<Document> PracticesIn(string task)
    {
        var words = Regex.Matches(task.ToLowerInvariant(), @"\.?[a-z][a-z+#]*").SelectMany(m => new[] { m.Value, m.Value.TrimEnd('.') }).ToHashSet();
        // "c#" and "asp.net" are not words to a computer.
        foreach (var special in (string[])["c#", ".net", "asp.net", "f#"]) if (task.Contains(special, StringComparison.OrdinalIgnoreCase)) words.Add(special);
        return [.. All("practices").Where(p => p.Get("always") == "true" || words.Any(w => Lists(p, w.StartsWith('.') && w != ".net" ? "extensions" : "words", w)))];
    }

    /// <summary>A tested beginning for what is asked, or null. A small model changes something that works much better than it begins from nothing.</summary>
    public Document? StarterFor(string task)
    {
        var words = Regex.Matches(task.ToLowerInvariant(), @"[a-zæøå]+(?:-[a-zæøå]+)*").Select(m => m.Value).ToHashSet();
        bool Any(Document d, string setting) => d.Get(setting).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Any(words.Contains);
        return All("starters").FirstOrDefault(s => Directory.Exists(s.Folder) && Any(s, "words") && (s.Get("needs") == "" || Any(s, "needs")));
    }

    /// <summary>The file with the rules of the project, or null. Written by /init, or by another AI tool.</summary>
    public string? RulesFile() => new[] { "AGENTS.md", "CLAUDE.md", ".github/copilot-instructions.md" }.FirstOrDefault(f => File.Exists(Path.Combine(workspace.Root, f)) && IsInside(f));

    /// <summary>False for a link to a file somewhere else, which the project has no business reading.</summary>
    bool IsInside(string name) { try { workspace.Resolve(name); return true; } catch (ToolException) { return false; } }

    /// <summary>What the project itself asks of whoever works on it.</summary>
    public string ProjectRules() =>
        RulesFile() is { } name ? $"# Rules of this project (from {name})\n{Shell.Shorten(File.ReadAllText(Path.Combine(workspace.Root, name)), 16000)}\n" : "";

    public string SkillList()
    {
        var skills = All("skills");
        return skills.Count == 0 ? "" : "# Skills\nBefore work that one of these covers, read it with read_skill:\n" + string.Concat(skills.Select(s => $"- {s.Name}: {s.Get("description")}\n"));
    }
}
