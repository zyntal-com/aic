using System.Text.RegularExpressions;

namespace AiCoding.Agents;

/// <summary>
/// An audit: the team studies the project and one report in Markdown comes out of it. The model writes the findings; where the
/// report goes, what it is called and whether its findings point at lines that exist is for the program.
/// </summary>
sealed partial class Audit(string target, string scope, string model)
{
    public const int MostAreas = 12;

    /// <summary>The file the report goes to.</summary>
    public string Target => target;
    /// <summary>The part that is audited, in the words of the user. Empty for the whole project.</summary>
    public string Scope => scope;
    /// <summary>Whether the findings were sent back once already. A second time they are marked instead.</summary>
    public bool SentBack { get; set; }
    /// <summary>Whether the coordinator was asked once to hand in a report that it only gave as an answer.</summary>
    public bool Asked { get; set; }
    /// <summary>How often the coordinator was told to start the auditors that it only announced.</summary>
    public int Reminded { get; set; }
    /// <summary>The last answer of the coordinator that looks like the report.</summary>
    public string? LastAnswer { get; set; }

    /// <summary>A name that is free in this folder: audit-2026-12-28.md, and audit-2026-12-28-2.md for the next one of that day.</summary>
    public static string FreeName(string folder, DateTime day)
    {
        var name = $"audit-{day:yyyy-MM-dd}";
        for (var n = 1; ; n++)
            if (Path.Combine(folder, n == 1 ? $"{name}.md" : $"{name}-{n}.md") is var file && !File.Exists(file) && !Directory.Exists(file)) return file;
    }

    /// <summary>What the user typed as the place: a file when it ends in .md, otherwise a folder that gets a file with the usual name.</summary>
    public static string Place(string typed, string from, DateTime day)
    {
        var full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(typed.Trim().Trim('"')), from);
        if (!full.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || Directory.Exists(full)) return FreeName(full, day);
        if (!File.Exists(full)) return full;
        // Never over a file that is there.
        var (folder, name) = (Path.GetDirectoryName(full)!, Path.GetFileNameWithoutExtension(full));
        for (var n = 2; ; n++) if (Path.Combine(folder, $"{name}-{n}.md") is var file && !File.Exists(file)) return file;
    }

    /// <summary>The parts of a project to give to one auditor each: its folders with files in them, the largest first.</summary>
    public static (int Files, List<string> Areas) Size(Workspace workspace)
    {
        var files = workspace.Infos().Select(f => workspace.Relative(f.FullName)).ToList();
        var areas = files.GroupBy(f => f.Contains('/') ? f[..f.IndexOf('/')] : ".").OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();
        return (files.Count, areas);
    }

    /// <summary>What the coordinator is asked. It begins with the words that keep every task from changing anything.</summary>
    public static string Assignment(string scope, int atOnce, string earlier) => $"""
        Only look, and change nothing: this is an audit of {(scope == "" ? "the whole project" : $"this part of the project: {scope}")}. The result is one report, that you hand in with write_report.

        1. Look at the map of the code and the folders, and divide {(scope == "" ? "the project" : "that part")} into areas that belong together, at most {MostAreas}. For a small part, such as one file or folder, one area is enough. Do not read the files yourself: that is the work of the auditors, and three or four looks are enough to divide it.
        2. Start one task of the role auditor for every area, with the files or folders of that area in the instructions and what the area is for. Up to {atOnce} work at the same time; the others wait their turn by themselves. Do not audit an area yourself.
        3. Tell the user in a few lines which areas you chose, and stop. The reports come as messages.
        4. When all reports are there: put them together. Drop findings that say the same, and order them by how bad they are. Leave out what an auditor was not sure of, unless it could be serious: then say that it is uncertain.
        5. Hand in the report with write_report, and after that tell the user in two or three sentences what to repair first. Do not repeat the report.

        The report is Markdown in exactly this form, and the program adds the title, the date and the model itself:

        ## Summary
        Three sentences at most, and then the three things to repair first.

        ## High
        ### A short name for the finding
        `path/to/file.cs:123` · sure, likely or uncertain
        What goes wrong, and a concrete situation in which it does.
        **Proposal:** what to change.

        ## Medium
        (the same form)

        ## Low
        (the same form)

        ## Looked at and found in order
        - area: what was read

        ## Not looked at
        - what, and why (too large, not text, no time). Write "Nothing." when everything was read.

        A level without findings gets the line "None." Every finding names one file and line that really exist: the program checks that.
        {(earlier == "" ? "" : $"\nAn earlier audit of this conversation follows. Say in the summary what of it is repaired and what is new, and do not report again what is unchanged without saying so.\n\n{earlier}")}
        """;

    /// <summary>The places a report points at that are not there: a file that does not exist, or a line beyond its end.</summary>
    public static List<string> WrongPlaces(string report, Workspace workspace)
    {
        var wrong = new List<string>();
        var lengths = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var place in Places().Matches(report).Select(m => (File: m.Groups["file"].Value, Line: int.Parse(m.Groups["line"].Value), Text: m.Value.Trim('`'))).DistinctBy(p => p.Text))
        {
            if (!lengths.TryGetValue(place.File, out var lines))
            {
                try { lines = File.Exists(workspace.Resolve(place.File)) ? File.ReadLines(workspace.Resolve(place.File)).Count() : -1; }
                catch (Exception e) when (e is ToolException or IOException or UnauthorizedAccessException) { lines = -1; }
                lengths[place.File] = lines;
            }
            if (lines < 0) wrong.Add($"{place.Text} (there is no such file)");
            else if (place.Line < 1 || place.Line > lines) wrong.Add($"{place.Text} (the file has {lines} lines)");
        }
        return wrong;
    }

    /// <summary>How many findings there are at each level.</summary>
    public static (int High, int Medium, int Low) Count(string report)
    {
        var (level, counts) = ("", new Dictionary<string, int> { ["high"] = 0, ["medium"] = 0, ["low"] = 0 });
        foreach (var line in report.Split('\n').Select(l => l.Trim()))
            if (line.StartsWith("## ")) level = line[3..].Trim().ToLowerInvariant();
            else if (line.StartsWith("### ") && counts.ContainsKey(level)) counts[level]++;
        return (counts["high"], counts["medium"], counts["low"]);
    }

    /// <summary>The report as it is kept: with a head that the program knows better than the model.</summary>
    public string Finished(string report, Workspace workspace, IReadOnlyList<string> notChecked)
    {
        var (high, medium, low) = Count(report);
        var doubts = notChecked.Count == 0 ? "" : $"\n\n## Not checked\nThese places are named above, but they are not in the project. Read the findings that name them with care.\n{string.Concat(notChecked.Select(p => $"- {p}\n"))}";
        return $"""
            # Audit of {Path.GetFileName(workspace.Root)}

            {DateTime.Now:yyyy-MM-dd HH:mm} · {(scope == "" ? "the whole project" : scope)} · model {model} · {high} high, {medium} medium, {low} low

            Made by aic with a language model on this PC. It read the code, but it can be wrong: check a finding before you act on it.

            {Unfenced().Replace(report.Trim(), "").Trim()}{doubts}

            """;
    }

    // A file with a line, in the way the report is asked to write it. A version such as 1.2:3 or a time is none.
    [GeneratedRegex(@"`(?<file>[\w./\\\-]+\.[A-Za-z]\w*):(?<line>\d+)(?:-\d+)?`")]
    private static partial Regex Places();
    // Some models put the whole report in a block of code.
    [GeneratedRegex(@"^```(?:markdown|md)?\s*\n|\n```\s*$")]
    private static partial Regex Unfenced();
}
