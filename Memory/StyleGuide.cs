using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AiCoding.Agents;

namespace AiCoding.Memory;

/// <summary>
/// How the user wants code to look, chosen from a menu per language. The choices are described in the styles folder.
/// Every choice becomes a rule for the workers. Many also have a check, which the program does itself on every new line.
/// </summary>
/// <param name="withUser">False leaves out the choices for all projects, so that tests are the same for everybody.</param>
sealed class StyleGuide(Workspace workspace, bool withUser = true)
{
    public sealed record Language(string Title, List<string> Extensions, List<Option> Options) { public string Name { get; set; } = ""; }
    /// <param name="Recommended">The name of the choice that is usual for this language. Null when there is none.</param>
    public sealed record Option(string Key, string Label, List<Choice> Choices, string? Recommended = null);
    public sealed record Choice(string Name, string Rule = "", Rule? Check = null);

    /// <param name="Forbid">No new line may look like this.</param>
    /// <param name="Lines">Lines like this need something before or after them.</param>
    /// <param name="Before">What the line before it has to look like. Attributes in between are skipped.</param>
    /// <param name="After">What the first line of its body has to look like.</param>
    /// <param name="File">What has to be somewhere in the file.</param>
    /// <param name="What">What is missing, in words.</param>
    public sealed record Rule(string? Forbid = null, string? Lines = null, string? Before = null, string? After = null, string? File = null, int MaxLine = 0, string What = "")
    {
        public void Validate() { foreach (var pattern in new[] { Forbid, Lines, Before, After, File }) if (pattern != null) _ = new Regex(pattern); }
    }

    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);
    readonly Lock _lock = new();

    static string UserFile => Path.Combine(Options.UserFolder, "data", "style.json");
    string ProjectFile => Path.Combine(workspace.DataFolder, "style.json");

    List<Language>? _languages;

    public List<Language> All() => _languages ??= [.. Directory.GetFiles(Path.Combine(Options.Home, "styles"), "*.json").Select(f =>
    {
        var language = JsonSerializer.Deserialize<Language>(File.ReadAllText(f), Json) ?? throw new InvalidOperationException($"{f} is empty.");
        language.Name = Path.GetFileNameWithoutExtension(f);
        return language;
    }).OrderBy(l => l.Name != "general").ThenBy(l => l.Title)];

    readonly Dictionary<string, (DateTime Time, Dictionary<string, string> Choices)> _read = [];

    /// <summary>The choices in a file. Asked for all the time, so it is only read again when it changed.</summary>
    Dictionary<string, string> Read(string file)
    {
        var time = File.GetLastWriteTimeUtc(file);   // long ago when it does not exist
        if (_read.TryGetValue(file, out var known) && known.Time == time) return known.Choices;
        Dictionary<string, string> choices;
        try { choices = File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file), Json) ?? [] : []; }
        catch (JsonException) { choices = []; }
        _read[file] = (time, choices);
        return choices;
    }

    public Choice Chosen(Language language, Option option)
    {
        lock (_lock)
        {
            var key = $"{language.Name}.{option.Key}";
            var name = Read(ProjectFile).GetValueOrDefault(key) ?? (withUser ? Read(UserFile).GetValueOrDefault(key) : null);
            return option.Choices.FirstOrDefault(c => c.Name == name) ?? option.Choices[0];
        }
    }

    public void Set(Language language, Option option, string choice, bool here)
    {
        lock (_lock)
        {
            var file = here ? ProjectFile : UserFile;
            var all = new Dictionary<string, string>(Read(file));
            var key = $"{language.Name}.{option.Key}";
            // "free" for one project has to be written down, as it may overrule a choice for all projects.
            if (choice == option.Choices[0].Name && !here) all.Remove(key); else all[key] = choice;
            // Otherwise the choice for all projects would seem to do nothing here.
            if (!here && new Dictionary<string, string>(Read(ProjectFile)) is var own && own.Remove(key)) Files.WriteSafely(ProjectFile, JsonSerializer.Serialize(own, Json));
            Files.WriteSafely(file, JsonSerializer.Serialize(all, Json));
            // Two changes right after each other can have the same time on the file.
            _read.Remove(file);
            _read.Remove(ProjectFile);
        }
    }

    public const string Usual = "recommended", Rest = "fill in the rest", Free = "free";

    /// <summary>Sets every choice of a language in one go.</summary>
    /// <param name="how">Usual: what is recommended for all of them. Rest: only for those that are free now. Free: none at all.</param>
    public void SetAll(Language language, string how, bool here)
    {
        foreach (var option in language.Options)
        {
            var free = option.Choices[0].Name;
            if (how == Free) Set(language, option, free, here);
            else if (option.Recommended is { } usual && option.Choices.Any(c => c.Name == usual) && (how == Usual || Chosen(language, option).Name == free)) Set(language, option, usual, here);
        }
    }

    /// <summary>How the choices of these languages stand, in a few words.</summary>
    public string Standing(IEnumerable<Language> languages)
    {
        var all = languages.SelectMany(l => l.Options.Select(o => (Option: o, Chosen(l, o).Name))).ToList();
        var chosen = all.Count(o => o.Name != o.Option.Choices[0].Name);
        return chosen == 0 ? "free" : all.All(o => o.Name == (o.Option.Recommended ?? o.Option.Choices[0].Name)) ? Usual : $"{chosen} of {all.Count} chosen";
    }

    /// <summary>The rules for one language, for in the instructions of a worker.</summary>
    public string Rules(string language)
    {
        if (All().FirstOrDefault(l => l.Name == language) is not { } found) return "";
        var rules = found.Options.Select(o => Chosen(found, o).Rule).Where(r => r != "").ToList();
        return rules.Count == 0 ? "" : $"\n### The user's style for {found.Title}. These rules are strict and go before everything else\n{string.Concat(rules.Select(r => $"- {r}\n"))}";
    }

    /// <summary>What in the new lines of a file goes against the chosen style, for the worker to repair.</summary>
    public string Check(string path, string name, IReadOnlySet<int> newLines)
    {
        var extension = Path.GetExtension(path);
        var result = new StringBuilder();
        foreach (var language in All().Where(l => l.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase)))
            foreach (var choice in language.Options.Select(o => Chosen(language, o)).Where(c => c.Check != null))
            {
                List<(int Number, string Text)> wrong;
                try { wrong = Find(choice.Check!, File.ReadAllText(path).ReplaceLineEndings("\n").Split('\n'), newLines); }
                catch (RegexMatchTimeoutException) { continue; }   // a strange file; the rule itself still counts
                if (wrong.Count == 0) continue;
                result.Append($"{name} goes against the user's style: {choice.Rule}{(choice.Check!.What != "" ? $" Missing: {choice.Check.What}." : "")} Repair every one of these lines now:\n");
                foreach (var (number, text) in wrong.Take(30)) result.Append($"{number}|{text}\n");
                if (wrong.Count > 30) result.Append($"... and {wrong.Count - 30} more\n");
            }
        return result.ToString();
    }

    static List<(int, string)> Find(Rule rule, string[] lines, IReadOnlySet<int> newLines)
    {
        static bool Is(string text, string pattern) => Regex.IsMatch(text, pattern, RegexOptions.None, Limit);
        var wrong = new List<(int, string)>();
        if (rule.File != null && !Is(string.Join('\n', lines), rule.File)) wrong.Add((1, lines[0]));
        for (var i = 0; i < lines.Length; i++)
        {
            if (!newLines.Contains(i + 1)) continue;
            var line = lines[i];
            var bad = rule.MaxLine > 0 && line.Length > rule.MaxLine && !line.Contains("://")
                || rule.Forbid != null && Is(WithoutText(line), rule.Forbid)
                || rule.Lines != null && Is(line, rule.Lines) && (rule.Before != null && !Is(Before(i), rule.Before) || rule.After != null && !Is(After(i), rule.After));
            if (bad) wrong.Add((i + 1, line));
        }
        return wrong;

        string Before(int i)
        {
            while (--i >= 0 && Is(lines[i], @"^\s*(\[.*\]|#\[.*\]|@\w+.*)\s*$")) { }
            return i < 0 ? "" : lines[i];
        }

        string After(int i)
        {
            while (i < lines.Length && !Is(lines[i], @":\s*(#.*)?$")) i++;   // the end of a definition over several lines
            while (++i < lines.Length && lines[i].Trim() == "") { }
            return i < lines.Length ? lines[i] : "";
        }
    }

    /// <summary>Empties texts and removes comments at the end of a line, so a word in there does not count.</summary>
    static string WithoutText(string line) => Regex.Replace(Regex.Replace(line, @"""(\\.|[^""\\])*""", "\"\"", RegexOptions.None, Limit), @"(?<=[;{}\s])//(?!/).*$", "", RegexOptions.None, Limit).TrimEnd();
}
