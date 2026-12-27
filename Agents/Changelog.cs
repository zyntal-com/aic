using System.Text;
using System.Text.RegularExpressions;

namespace AiCoding.Agents;

/// <summary>
/// The CHANGELOG.md of the project. Workers only say what changed; this class writes it down. So the form is always right,
/// and workers that finish at the same moment do not get in each other's way.
/// </summary>
sealed class Changelog(Workspace workspace, Options options)
{
    public sealed record Entry(string Kind, string Text);

    // The kinds and their order come from keepachangelog.com.
    public static readonly string[] Kinds = ["Added", "Changed", "Deprecated", "Removed", "Fixed", "Security"];
    static readonly Lock Writing = new();

    string FilePath => workspace.Resolve(FileName, forWriting: true);   // refuses a link to somewhere else
    public string FileName => Directory.EnumerateFiles(workspace.Root, "*.md").Select(f => Path.GetFileName(f)!).FirstOrDefault(f => f.Equals("CHANGELOG.md", StringComparison.OrdinalIgnoreCase)) ?? "CHANGELOG.md";

    public bool IsOn => options.Changelog != "off";
    bool Dated => options.Changelog == "dated";

    /// <summary>Whether these changes belong in a changelog. Texts for programmers alone do not.</summary>
    public static bool IsNeeded(IEnumerable<string> changed) => changed.Any(f => !f.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && Path.GetFileName(f) is not (".gitignore" or ".editorconfig"));

    /// <returns>The entry as it was written.</returns>
    public Entry Add(string kind, string text)
    {
        kind = Kinds.FirstOrDefault(k => k.Equals(kind.Trim(), StringComparison.OrdinalIgnoreCase)) ?? throw new ToolException($"The kind is one of: {string.Join(", ", Kinds)}.");
        text = Regex.Replace(text, @"\s+", " ").Trim().TrimStart('-', '*', ' ');
        if (text.Length is < 8 or > 160) throw new ToolException("Write one short sentence of at most 160 characters, for the users of the project. Leave out how it works inside.");
        if (text[^1] is not ('.' or '!' or '?' or ')')) text += ".";
        var entry = new Entry(kind, char.ToUpperInvariant(text[0]) + text[1..]);
        Edit(lines => Insert(lines, entry));
        return entry;
    }

    /// <summary>Takes entries out again, when the work itself is undone.</summary>
    public void Remove(IEnumerable<Entry> entries) => Edit(lines =>
    {
        foreach (var entry in entries)
        {
            var at = lines.IndexOf(Line(entry));
            if (at < 0) continue;   // reworded by the user, so it is theirs now
            lines.RemoveAt(at);
            // A heading without anything below it goes too.
            if (at > 0 && lines[at - 1].StartsWith("### ") && (at == lines.Count || lines[at].Trim() == "")) { lines.RemoveAt(at - 1); if (at - 1 < lines.Count && lines[at - 1].Trim() == "") lines.RemoveAt(at - 1); }
        }
    });

    /// <summary>Gives the open changes a version and today's date.</summary>
    public bool Release(string version)
    {
        var done = false;
        Edit(lines =>
        {
            var at = lines.FindIndex(IsOpen);
            var end = at < 0 ? -1 : lines.FindIndex(at + 1, l => l.StartsWith("## "));
            if (at < 0 || !lines[(at + 1)..(end < 0 ? lines.Count : end)].Any(l => l.StartsWith("- "))) return;
            lines[at] = $"## [{version}] - {DateTime.Now:yyyy-MM-dd}";
            lines.InsertRange(at, ["## [Unreleased]", ""]);
            done = true;
        });
        return done;
    }

    static bool IsOpen(string line) => Regex.IsMatch(line, @"^##\s+\[?unreleased\]?\s*$", RegexOptions.IgnoreCase);

    string Line(Entry entry) => Dated ? $"- **{entry.Kind}**: {entry.Text}" : $"- {entry.Text}";

    void Insert(List<string> lines, Entry entry)
    {
        if (lines.Count == 0)
            lines.AddRange(Dated ? ["# Changelog", ""] : ["# Changelog", "", "All notable changes to this project are written down in this file.", "",
                "The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).", ""]);
        var heading = $"## {DateTime.Now:yyyy-MM-dd}";
        var section = lines.FindIndex(l => Dated ? l.Trim() == heading : IsOpen(l));
        if (section < 0)
        {
            // The newest is on top, below the introduction.
            section = lines.FindIndex(l => l.StartsWith("## "));
            if (section < 0) { while (lines.Count > 0 && lines[^1].Trim() == "") lines.RemoveAt(lines.Count - 1); lines.Add(""); section = lines.Count; }
            lines.InsertRange(section, [Dated ? heading : "## [Unreleased]", ""]);
        }
        int End() => lines.FindIndex(section + 1, l => l.StartsWith("## ")) is >= 0 and var next ? next : lines.Count;
        if (lines[section..End()].Contains(Line(entry))) return;
        if (Dated) { Put(section, End()); return; }

        var kind = lines.FindIndex(section, End() - section, l => l.Trim().Equals("### " + entry.Kind, StringComparison.OrdinalIgnoreCase));
        if (kind < 0)
        {
            // In the usual order: before the first kind that comes later.
            kind = lines.FindIndex(section, End() - section, l => l.StartsWith("### ") && Array.IndexOf(Kinds, l[4..].Trim()) > Array.IndexOf(Kinds, entry.Kind));
            if (kind < 0)
            {
                kind = End();
                while (kind > section + 1 && lines[kind - 1].Trim() == "") kind--;
                lines.Insert(kind++, "");
            }
            lines.InsertRange(kind, [$"### {entry.Kind}", Line(entry), .. kind < lines.Count && lines[kind].Trim() == "" ? (string[])[] : [""]]);
            return;
        }
        Put(kind, lines.FindIndex(kind + 1, l => l.StartsWith('#')) is >= 0 and var after ? after : lines.Count);

        void Put(int from, int to)
        {
            // Behind the last entry of the list.
            var last = lines.FindLastIndex(to - 1, to - from, l => l.StartsWith("- ") || l.StartsWith("  "));
            if (last >= 0) { lines.Insert(last + 1, Line(entry)); return; }
            // Double empty lines are removed at the end.
            lines.InsertRange(from + 1, Dated ? ["", Line(entry), ""] : [Line(entry), ""]);
        }
    }

    void Edit(Action<List<string>> change)
    {
        lock (Writing)
        {
            var path = FilePath;
            var before = File.Exists(path) ? File.ReadAllText(path) : "";
            var lines = before == "" ? [] : before.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n').ToList();
            change(lines);
            var after = string.Join('\n', lines).TrimEnd('\n') + "\n";
            after = Regex.Replace(after, @"\n{3,}", "\n\n");
            if (before.Contains("\r\n")) after = after.ReplaceLineEndings("\r\n");
            if (after != before && after.Trim() != "") File.WriteAllText(path, after, new UTF8Encoding(false));
        }
    }
}
