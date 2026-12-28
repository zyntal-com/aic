using System.Text;
using System.Text.RegularExpressions;
using AiCoding.Agents;
using AiCoding.Engine;

namespace AiCoding.Memory;

/// <summary>
/// Long-term memory: short lines in readable text files. What the user likes everywhere is kept with the app,
/// what belongs to one project is kept in the project. Edit or delete them freely.
/// </summary>
/// <param name="withUser">False leaves out what is remembered about the user, so that tests are the same for everybody.</param>
sealed class LongTermMemory(Workspace workspace, bool withUser = true)
{
    const int Most = 80;
    readonly Lock _lock = new();

    public static string UserFile => Path.Combine(Options.UserFolder, "data", "preferences.md");
    public string ProjectFile => Path.Combine(workspace.DataFolder, "memory.md");

    static List<string> Read(string file) => File.Exists(file)
        ? [.. File.ReadAllLines(file).Where(l => l.StartsWith("- ")).Select(l => l[2..].Trim()).Where(l => l != "")] : [];

    /// <summary>Everything remembered, numbered from 1 in this order.</summary>
    public List<(string Text, bool Project)> All { get { lock (_lock) return [.. (withUser ? Read(UserFile) : []).Select(t => (t, false)), .. Read(ProjectFile).Select(t => (t, true))]; } }

    /// <returns>False when it was already known.</returns>
    /// <param name="replaces">The words of what this comes instead of. Not its number, which may have moved in the meantime.</param>
    public bool Add(string text, bool project, string? replaces = null)
    {
        text = Regex.Replace(text, @"\s+", " ").Trim().TrimStart('-', ' ');
        if (text.Length is < 4 or > 400) return false;
        lock (_lock)
        {
            if (replaces != null) Forget(replaces);
            else if (All.Any(m => Alike(m.Text, text))) return false;
            var file = project ? ProjectFile : UserFile;
            Save(file, [.. Read(file).TakeLast(Most - 1), text]);
            return true;
        }
    }

    public string? Forget(int number)
    {
        lock (_lock)
        {
            var all = All;
            if (number < 1 || number > all.Count) return null;
            var (text, project) = all[number - 1];
            var file = project ? ProjectFile : UserFile;
            var lines = Read(file);
            lines.RemoveAt(project ? number - 1 - all.Count(m => !m.Project) : number - 1);
            Save(file, lines);
            return text;
        }
    }

    /// <summary>Forgets by the words themselves, as a number may have moved in the meantime.</summary>
    public string? Forget(string text) { lock (_lock) return All.FindIndex(m => m.Text == text) is >= 0 and var at ? Forget(at + 1) : null; }

    static void Save(string file, IEnumerable<string> lines) =>
        Files.WriteSafely(file, $"# What to remember {(file == UserFile ? "about how the user likes to work" : "about this project")}\n\n{string.Concat(lines.Select(l => $"- {l}\n"))}");

    static bool Alike(string a, string b)
    {
        static HashSet<string> Words(string text) => [.. Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\d#+]{2,}").Select(m => m.Value)];
        var (x, y) = (Words(a), Words(b));
        return x.Count > 0 && x.SetEquals(y);
    }

    /// <summary>
    /// Words that the user does not want in some kind of file. They stand behind a wish as [avoid `var` in .cs], also when typed by hand.
    /// The program itself checks them, as a small model overlooks its own habits.
    /// </summary>
    public IEnumerable<(string Word, string Wish)> Avoided(string file)
    {
        var extension = Path.GetExtension(file);
        foreach (var (text, _) in All)
            if (Avoid.Match(text) is { Success: true } m && m.Groups[2].Value.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries).Contains(extension, StringComparer.OrdinalIgnoreCase))
                yield return (m.Groups[1].Value, text[..m.Index].Trim());
    }

    static readonly Regex Avoid = new(@"\[avoid `([^`]+)` in ([.\w, ]+)\]");

    /// <summary>For in the instructions of the agents.</summary>
    public string Describe()
    {
        var all = All;
        if (all.Count == 0) return "";
        return "# What the user wants, learned earlier. This goes before any general advice\n" + string.Concat(all.Select(m => $"- {m.Text}\n"));
    }
}

/// <summary>Quietly picks up lasting preferences from what the user says. Uses its own lane, so nobody waits for it.</summary>
sealed class NoteTaker(ModelEngine engine, Lane lane, LongTermMemory memory)
{
    readonly SemaphoreSlim _busy = new(1);

    /// <returns>What was learned.</returns>
    public async Task<List<string>> Listen(string said, CancellationToken cancel)
    {
        // Only talk about how to work is interesting. This keeps the graphics card free for the real work.
        if (said.Length > 6000 || !Lasting.IsMatch(said)) return [];
        await _busy.WaitAsync(cancel);
        try
        {
            var known = memory.All;
            await engine.Clear(lane);
            engine.Append(lane, [.. engine.Format.System($"""
                You take notes for a coding assistant. Read what the user said and find lasting preferences: rules about coding style, naming, tools,
                languages, libraries or ways of working that also apply to future work. Ignore everything that is only about the current task.
                Most messages contain no lasting preference. Then the answer is: none
                For each preference write one line:
                user | replaces | quote | preference | avoid
                - the first word is user when it applies to all their projects, project when it is only about this project
                - replaces is the number of the known preference that it changes or contradicts, or 0
                - quote is the user's own words, copied exactly
                - preference is one short, clear instruction that can be understood on its own
                - avoid is only for a word or symbol that may never appear in code of one language: write it between backquotes with the file extension. In all other cases: none

                Known preferences:
                {(known.Count == 0 ? "(none)" : string.Join('\n', known.Select((m, i) => $"{i + 1}. {m.Text}")))}

                Example. The user says: Add a login page. Oh and never use var in C#, I hate that.
                user | 0 | never use var in C# | In C#, write the explicit type instead of var. | `var` in .cs
                Example. The user says: Use tabs in PHP from now on.
                user | 0 | Use tabs in PHP from now on | In PHP, indent with tabs. | none
                Example. The user says: Make the header blue and use a grid here.
                none
                """, [], false), .. engine.Format.User(said, false)]);
            var answer = (await engine.Generate(lane, 400, null, cancel, 0.1f, """
                root ::= "none" | line ("\n" line){0,3}
                line ::= ("user" | "project") " | " [0-9]{1,2} " | " [^|\n]{4,200} " | " [^|\n]{6,250} " | " avoid
                avoid ::= "none" | "`" [^`|\n]{1,30} "` in ." [a-z]{1,6}
                """, mayUseReserve: true)).Text;

            var learned = new List<string>();
            foreach (Match m in Regex.Matches(answer, @"^(user|project) \| (\d+) \| (.+?) \| (.+?) \| (.+)$", RegexOptions.Multiline))
            {
                // It has to show its evidence, and that is checked here. A small model otherwise invents preferences.
                if (!IsLasting(m.Groups[3].Value, said)) continue;
                var replaces = int.Parse(m.Groups[2].Value);
                var wish = m.Groups[4].Value.Trim();
                // The word has to come from the user too.
                if (Regex.Match(m.Groups[5].Value, "^`(.+)` in (\\.[a-z]+)") is { Success: true } avoid && Regex.IsMatch(said, $@"(?<!\w){Regex.Escape(avoid.Groups[1].Value)}(?!\w)")) wish += $" [avoid {avoid.Value}]";
                int? old = replaces >= 1 && replaces <= known.Count && learned.Count == 0 ? replaces : null;
                // Said too when something else makes place for it: a small model may point at the wrong one.
                if (memory.Add(wish, m.Groups[1].Value == "project", old is { } at ? known[at - 1].Text : null)) learned.Add(old is { } number ? $"{wish}  (instead of: {known[number - 1].Text})" : wish);
            }
            return learned;
        }
        finally
        {
            await engine.Clear(lane);
            _busy.Release();
        }
    }

    /// <summary>Writes a short text in the lane of the note taker, outside of all conversations.</summary>
    public async Task<string> Write(string instruction, string input, CancellationToken cancel)
    {
        await _busy.WaitAsync(cancel);
        try
        {
            await engine.Clear(lane);
            engine.Append(lane, [.. engine.Format.System(instruction, [], false), .. engine.Format.User(input, false)]);
            return engine.Format.Parse((await engine.Generate(lane, 400, null, cancel, 0.3f, mayUseReserve: true)).Text, false).Visible;
        }
        finally
        {
            await engine.Clear(lane);
            _busy.Release();
        }
    }

    // Words that make a wish last longer than the task at hand. English and Danish.
    static readonly Regex Lasting = new(@"\b(always|never|from now on|in (the )?future|prefer|by default|in general|generally|every time|each time|whenever|remember|i (really )?(like|love|hate|dislike)|i (don'?t|do not) (like|want to see)|my (style|convention|preference)|altid|aldrig|fremover|foretrækker|som standard|generelt|hver gang|husk|jeg (hader|elsker)|jeg kan (ikke )?(godt )?lide|min stil)\b", RegexOptions.IgnoreCase);

    /// <summary>
    /// Whether the quoted words stand in a sentence that says something lasting. Without this, a small model takes
    /// every detail of a task for a preference.
    /// </summary>
    public static bool IsLasting(string quote, string said) =>
        // A point in the middle of a word, as in site.css, does not end a sentence.
        Regex.Split(said, @"(?<=[.!?;])\s+|\n+|\s(?=\d+\)\s)").Any(sentence => Lasting.IsMatch(sentence) && IsQuoted(quote, sentence));

    static bool IsQuoted(string quote, string source)
    {
        static string[] Words(string text) => [.. Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\d#+]+").Select(m => m.Value)];
        var there = Words(source).ToHashSet();
        var words = Words(quote);
        return words.Length > 0 && words.Count(there.Contains) >= words.Length * 0.8;
    }
}
