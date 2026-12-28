using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using AiCoding.Engine;
using AiCoding.Memory;
using AiCoding.Ui;

namespace AiCoding.Agents;

/// <summary>The tools of one agent.</summary>
sealed class Toolbox(FileSession files, Permissions permissions, Options options, Library library, LongTermMemory memory, StyleGuide style, Git git, Changelog changelog, CodeMap map, Screen? screen, string who, Action<string> report, Action<string>? detail = null)
{
    readonly HashSet<string> _advised = [];
    readonly List<string> _unchecked = [];

    Workspace Workspace => files.Workspace;

    /// <summary>Changed since the last command ran, so nobody knows yet whether it works.</summary>
    public IReadOnlyList<string> Unchecked => _unchecked;

    readonly WorkPlan _plan = new();

    /// <summary>The steps the agent planned for itself.</summary>
    public IReadOnlyList<PlanStep> Plan => _plan.Steps;

    /// <summary>What this task wrote to the changelog.</summary>
    public List<Changelog.Entry> Entries { get; } = [];

    public bool NeedsChangelog => changelog.IsOn && Entries.Count == 0 && Changelog.IsNeeded(files.Changed);

    /// <summary>The changelog has its own tool, which keeps the form right.</summary>
    void NotTheChangelog(string full)
    {
        if (changelog.IsOn && Workspace.Relative(full).Equals(changelog.FileName, StringComparison.OrdinalIgnoreCase)) throw new ToolException("Use add_to_changelog for this file.");
    }

    /// <summary>The changed files as they are now, for the check at the end.</summary>
    public string Results()
    {
        var text = new StringBuilder();
        foreach (var name in files.Changed)
        {
            var full = Path.Combine(Workspace.Root, name);
            if (!File.Exists(full)) { text.Append($"\n{name}: deleted\n"); continue; }
            // A picture or a font says nothing as text.
            if (Workspace.IsBinary(full)) { text.Append($"\n{name}: not a text file, {new FileInfo(full).Length} bytes\n"); continue; }
            var content = File.ReadAllText(full);
            text.Append(text.Length + content.Length > 40000 ? $"\n{name}: too long to show here, read it again\n" : $"\n=== {name} ===\n{content}\n");
        }
        return text.ToString();
    }

    public string OpenSteps => _plan.Open;

    int _changesSincePlan, _commandsSinceChange;

    string UpdatePlan(string text)
    {
        var (answer, news) = _plan.Update(text);
        foreach (var line in news) report(line);
        _changesSincePlan = 0;
        return answer;
    }

    /// <summary>Holds the agent to its plan: reminds it when it works on without keeping track.</summary>
    string Reminder() => Plan.Count > 0 && ++_changesSincePlan % 6 == 0 && OpenSteps != "" ? $"\n\n(Open steps of your plan:\n{OpenSteps}\nUpdate the plan if some are done.)" : "";

    public void AlreadyKnows(IEnumerable<Document> practices) { foreach (var p in practices) _advised.Add(p.Name); }

    /// <summary>Tools that only look.</summary>
    public List<Tool> Reading() =>
    [
        new("list_files", "Lists the files in the project. Build output and packages are left out.",
            [new("pattern", "Optional filter such as src/**/*.cs or *.php", Required: false)], (a, _) => Task.FromResult(List(a))),
        .. !map.Works ? (Tool[])[] :
        [
            new("find_code", "Finds where a class, method or function is made, with its exact lines, and where it is used. The quickest way to find code: use this before search, and then read only those lines with read_file.",
                [new("name", "The name, such as CreateInvoice or Invoice.Create. A part of a name works too")], (a, c) => Task.Run(() => { report($"looks for {a["name"].Trim()} in the map"); return map.Find(a["name"]); }, c)),
            new("code_map", "Shows the classes and methods in a folder or file, with their lines, without reading the code itself. Good to get to know a large project: begin without a path and go deeper.",
                [new("path", "Optional folder or file", Required: false)], (a, c) => Task.Run(() => { report($"looks at the map{(a.Optional("path") is { } p ? $" of {p.Trim()}" : "")}"); return map.Show(a.Optional("path")); }, c)),
        ],
        new("search", "Searches the contents of the files in the project with a regular expression. Returns the matching lines with file name and line number.",
            [new("pattern", "The regular expression (.NET syntax, ignores case)"), new("files", "Optional filter such as src/**/*.cs", Required: false)], (a, c) => Task.Run(() => Search(a, c), c)),
        new("read_file", "Reads a file. Every line starts with its number and a bar, which are not part of the file.",
            [new("path", "Path relative to the project folder"), new("start_line", "First line to read, for long files", "integer", false), new("line_count", "How many lines to read, at most 1500", "integer", false)], (a, _) => Task.FromResult(Read(a))),
        .. !git.IsRepository ? (Tool[])[] : [new("look_in_git", "Looks in the git repository: what changed, when and why. Useful to understand code and to review changes.",
            [new("what", "status, diff (everything that is not committed), log (recent commits), commit (one commit in full) or blame (who wrote which line)", Choices: ["status", "diff", "log", "commit", "blame"]), new("target", "Optional: a file or folder, or for commit its hash", Required: false)], async (a, _) =>
            {
                report($"git {a["what"].Trim()} {a.Optional("target")}".TrimEnd());
                return await git.Look(a["what"], a.Optional("target")?.Trim());
            })],
        .. options.Questions == "auto" || screen is not { Interactive: true } ? (Tool[])[] : [new("ask_user", "Asks the user a question with choices, and waits for the answer. Only when you are really in doubt about what the user wants, when the choices lead to clearly different results, and when you cannot find the answer in the project.",
            [new("question", "One short, clear question"), new("choices", "2 to 5 choices, one per line, as: name: what it means. Put the one you advise first")], AskUser)],
        new("web_search", "Searches the internet, and gives titles, addresses and a short description. Use it for what may have changed since you learned it, such as versions, addresses and documentation, or when you do not know something.", [new("words", "What to search for")], SearchWeb),
        new("read_web_page", "Reads a web page as text, for example documentation.", [new("url", "The full address")], ReadWeb),
        .. library.All("skills").Count == 0 ? (Tool[])[] : [new("read_skill", "Reads a skill: instructions for a certain kind of work.", [new("name", "The name of the skill")], (a, _) =>
            Task.FromResult(library.Find("skills", a["name"].Trim())?.Text ?? throw new ToolException("There is no such skill.")))],
    ];

    /// <summary>Tools that change files or run things.</summary>
    public List<Tool> Working() =>
    [
        .. library.All("starters") is not { Count: > 0 } starters ? (Tool[])[] : [new("use_starter", $"Puts the files of a tested, working starter into the project, to build on. Much better than beginning from nothing. There are: {string.Join("; ", starters.Select(s => $"{s.Name} ({s.Get("description")})"))}",
            [new("name", "The name of the starter"), new("folder", "Optional folder in the project to put it in", Required: false)], UseStarter)],
        new("write_file", "Creates a file, or replaces the whole content of an existing file. To change a part of a file use edit_file.",
            [new("path", "Path relative to the project folder"), new("content", "The complete content"), new("temporary", "true for a file that only serves to try something. It is removed by itself when you finish, so never delete it yourself", "boolean", false)], Write),
        new("edit_file", "Replaces a piece of text in a file. Read the file first.",
            [new("path", "Path relative to the project folder"), new("old_text", "The exact text to replace, with enough lines around it to occur only once"), new("new_text", "The text to put in its place"), new("replace_all", "true to replace every occurrence", "boolean", false)], Edit),
        new("download_file", "Downloads one file from the internet into the project, such as a library, a font or a picture. Packages from npm are at addresses such as https://cdn.jsdelivr.net/npm/bootstrap@5/dist/css/bootstrap.min.css. Never write such a file yourself from memory.",
            [new("url", "The address of the file itself, beginning with https://"), new("path", "Where to save it in the project, with its name")], DownloadFile),
        new("delete_file", "Deletes a file.", [new("path", "Path relative to the project folder")], async (a, c) =>
        {
            var full = Workspace.Resolve(a["path"], forWriting: true);
            files.Claim(full);
            // Said once. Whoever then still wants it has a reason.
            if (File.Exists(full) && !files.IsTemporary(full) && IsAbout(_assignment, full) && _warnedToKeep.Add(full))
                throw new ToolException($"Not deleted: the assignment is about {Path.GetFileName(full)}, so the result has to be in that file. Change it with edit_file, and put a test in a temporary file of its own. If it really has to go, call delete_file once more.");
            await permissions.Demand(who, "edit", "delete " + Workspace.Relative(full), c);
            files.Delete(full);
            Changed(full, $"deleted {Workspace.Relative(full)}");
            return "Deleted.";
        }),
        new("run_command", "Runs a command in PowerShell (not bash) in the project folder and returns its output. Use it to build, test and check. It cannot answer questions. It waits until the command ends: for a website or another server that keeps running, use start_server.",
            [new("command", "The command"), new("timeout", "Seconds before it is stopped", "integer", false)], RunCommand),
        new("start_server", "Starts a program that keeps running, such as a website, in the background and without a window, and returns when it answers. Then look at its pages with read_web_page. One at a time. It is stopped by itself when your task ends.",
            [new("command", "The command that starts it, such as: dotnet run --project MyWebApp --urls http://localhost:5000"), new("url", "The address it will answer on, such as http://localhost:5000. Give the port in the command too, so that you know it", Required: false)], StartServer),
        new("stop_server", "Stops the server that start_server started, and returns what it printed, such as errors of the pages you asked for.", [], (_, _) => Task.FromResult(StopServer() is { } said ? $"Stopped. What it printed:\n{Shell.Shorten(said, 6000)}" : "No server is running.")),
        .. !changelog.IsOn ? (Tool[])[] : [new("add_to_changelog", "Writes one change to CHANGELOG.md, in the right place and form. The only way to change that file. Use it once for every change that a user of the project notices, when the work is done.",
            [new("kind", "What kind of change it is", Choices: Changelog.Kinds), new("text", "One sentence for the users of the project: what is different for them now, and not which files or functions changed")], (a, _) =>
            {
                if (!files.Changed.Any()) throw new ToolException("You have not changed anything yet. Do the work first.");
                if (Entries.Count >= 6) throw new ToolException("That is enough for one task.");
                var entry = changelog.Add(a["kind"], a["text"]);
                if (!Entries.Contains(entry)) Entries.Add(entry);
                report($"changelog, {entry.Kind.ToLowerInvariant()}: {entry.Text}");
                return Task.FromResult("Written.");
            })],
        new("update_plan", "Keeps your plan: the numbered steps of this task, which the user sees live. Make it before you change anything, and send it again whenever a step starts or is done. The steps are fixed once the plan is made: you can only change their marks, and add new steps at the end.",
            [new("steps", "One step per line, in order, starting with [ ] for open, [~] for the one you are busy with, or [x] for done. A step that turns out to be unnecessary: [-] the step | the reason")], (a, _) => Task.FromResult(UpdatePlan(a.Lines("steps")))),
    ];

    int _asked;

    /// <summary>The last message of the user, whose answer must not be asked for once more.</summary>
    public string UserSaid { get; set; } = "";

    /// <summary>Whether a choice only repeats what the user asked for. Short choices, such as "JSON file", say too little to know.</summary>
    internal static bool IsAlreadySaid(string choice, string said)
    {
        static HashSet<string> Words(string text) => [.. Regex.Matches(text.ToLowerInvariant(), @"\w{2,}|\d").Select(m => m.Value)];
        var (words, known) = (Words(choice), Words(said));
        return words.Count >= 5 && words.Count(known.Contains) >= words.Count * 0.7;
    }

    async Task<string> AskUser(ToolArguments a, CancellationToken cancel)
    {
        if (++_asked > 4) throw new ToolException("You have asked enough. Choose what is most sensible, and mention it in the end.");
        var choices = a.Lines("choices").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(c => Regex.Replace(c, @"^(?:[-*]|\d+[.)])\s*", "").Trim('*')).Where(c => c != "")
            .Select(c => c.Split(':', 2, StringSplitOptions.TrimEntries) is [var label, var description] ? (label.Trim('*'), description) : (c, "")).Take(6).ToList();
        if (choices.Count < 2) throw new ToolException("Give at least two choices, each on its own line.");
        if (choices.FirstOrDefault(c => IsAlreadySaid(c.Item1, UserSaid)).Item1 is { } known) throw new ToolException($"Not asked: the user already said this in the message: \"{known}\". Do that now. Choose the details yourself and say what you chose.");
        return $"The user answers: {await screen!.Ask($"{who} asks: {a["question"].Trim()}", choices, cancel)}";
    }

    string List(ToolArguments a)
    {
        var pattern = a.Optional("pattern");
        if (pattern == null) return Workspace.Overview(400);
        var found = Workspace.Files(pattern).Take(401).Select(Workspace.Relative).ToList();
        return found.Count == 0 ? "No files match." : string.Join('\n', found.Take(400)) + (found.Count > 400 ? "\n... and more. Use a narrower pattern." : "");
    }

    string Search(ToolArguments a, CancellationToken cancel)
    {
        var infos = Workspace.Infos(a.Optional("files")).Where(f => f.Length <= 4_000_000).ToList();
        // With much to read the pattern is made into a program first: that takes a moment, and then every line goes faster.
        var how = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | (infos.Count > 300 ? RegexOptions.Compiled : RegexOptions.None);
        Regex pattern;
        try { pattern = new(a["pattern"], how, TimeSpan.FromSeconds(2)); }
        catch (ArgumentException) { pattern = new(Regex.Escape(a["pattern"]), how); }
        var found = new StringBuilder();
        var count = 0;
        try
        {
            // Several files at the same time, and still in the order of the list.
            foreach (var lines in infos.AsParallel().AsOrdered().WithCancellation(cancel).WithDegreeOfParallelism(Math.Clamp(Environment.ProcessorCount / 2, 1, 8)).Select(f => Matches(f, pattern)))
                foreach (var line in lines)
                {
                    if (++count > MostFound) return found + "... and more. Search for something more specific.";
                    found.Append(line);
                }
        }
        catch (AggregateException e) when (e.Flatten().InnerExceptions.Any(inner => inner is RegexMatchTimeoutException)) { throw new ToolException("This pattern takes too long. Use a simpler one."); }
        report($"searched \"{a["pattern"]}\": {count} found");
        return count == 0 ? "Nothing found." : found.ToString();
    }

    const int MostFound = 200;

    /// <summary>The lines of one file that match, as they are shown. The file is opened once.</summary>
    List<string> Matches(FileInfo file, Regex pattern)
    {
        var found = new List<string>();
        try
        {
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            var start = new byte[4096];
            if (Workspace.IsBinary(start.AsSpan(0, stream.Read(start)))) return found;
            stream.Position = 0;
            using var reader = new StreamReader(stream);
            var name = Workspace.Relative(file.FullName);
            for (var number = 1; found.Count <= MostFound && reader.ReadLine() is { } line; number++)
            {
                if (!pattern.IsMatch(line)) continue;
                var text = line.Trim();
                found.Add($"{name}:{number}: {(text.Length > 240 ? text[..240] + "..." : text)}\n");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* in use or not ours to read */ }
        return found;
    }

    /// <summary>The most characters to read in one go. With a small context a large bite would leave no room for the work itself.</summary>
    internal static int Bite(int contextSize) => Math.Min(60000, contextSize / 3);

    string Read(ToolArguments a)
    {
        var full = Workspace.Resolve(a["path"]);
        var lines = Workspace.Lines(files.Read(full)).Split('\n');
        var start = Math.Clamp(a.Number("start_line", 1), 1, lines.Length);
        var count = Math.Clamp(a.Number("line_count", 1500), 1, 1500);
        var text = new StringBuilder();
        var next = start;
        for (; next < start + count && next <= lines.Length && text.Length < Bite(options.ContextSize); next++)
        {
            var line = lines[next - 1];
            text.Append(next).Append('|').Append(line.Length > 2000 ? line[..2000] + "... (long line)" : line).Append('\n');
        }
        report($"read {Workspace.Relative(full)}{(start > 1 || next <= lines.Length ? $" {start}-{next - 1}" : "")}");
        if (next <= lines.Length) text.Append($"... {lines.Length - next + 1} more lines. Continue with start_line {next}.\n");
        return text.ToString() + Advice(full);
    }

    /// <summary>The best practices for this kind of file, the first time the agent meets one.</summary>
    string Advice(string full)
    {
        var fresh = library.PracticesFor(full).Where(p => _advised.Add(p.Name)).ToList();
        return fresh.Count == 0 ? "" : "\n\n(Best practices for this kind of file. The style of the project and the wishes of the user go first.)\n" + string.Join("\n\n", fresh.Select(p => p.Text + style.Rules(p.Name)));
    }

    /// <summary>A name such as _check_levels2.py or _debug.js, which nobody gives to a file that has to stay.</summary>
    internal static bool IsScratch(string path) => Regex.IsMatch(Path.GetFileName(path), @"^_+(check|test|try|tmp|temp|debug|diagnos\w*|verify|sim\w*|scratch|probe)([_\-\d][\w\-]*)?\.\w+$", RegexOptions.IgnoreCase);

    // The files of the starter that this task began with, and the lines that say something.
    readonly Dictionary<string, HashSet<string>> _started = new(StringComparer.OrdinalIgnoreCase);

    static IEnumerable<string> TellingLines(string text) => text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 15);

    /// <summary>The file that a new one is mostly a copy of, or null. Small models like to write everything once more under another name, and lose what worked.</summary>
    internal static string? CopyOf(string content, IReadOnlyDictionary<string, HashSet<string>> started)
    {
        var lines = TellingLines(content).ToList();
        return lines.Count < 30 ? null : started.Where(s => lines.Count(s.Value.Contains) >= lines.Count * 0.2).Select(s => s.Key).FirstOrDefault();
    }

    /// <summary>Puts a starter into the project before the work begins.</summary>
    /// <returns>What the worker has to know about it.</returns>
    public Task<string> Begin(Document starter, CancellationToken cancel) => UseStarter(new(new() { ["name"] = starter.Name }), cancel);

    async Task<string> UseStarter(ToolArguments a, CancellationToken cancel)
    {
        var starter = library.Find("starters", a["name"].Trim()) is { } found && Directory.Exists(found.Folder) ? found : throw new ToolException("There is no such starter.");
        var parts = Directory.GetFiles(starter.Folder).Order().Select(f => (From: f, To: Workspace.Resolve(Path.Combine(a.Optional("folder")?.Trim() ?? "", Path.GetFileName(f)), forWriting: true))).ToList();
        if (parts.FirstOrDefault(f => File.Exists(f.To)).To is { } there) throw new ToolException($"{Workspace.Relative(there)} exists already, so nothing was changed. Choose another folder, or go on with what is there.");
        foreach (var (_, to) in parts) files.Claim(to);
        await permissions.Demand(who, "edit", $"starter {starter.Name}: {string.Join(", ", parts.Select(f => Workspace.Relative(f.To)))}", cancel);
        foreach (var (from, to) in parts)
        {
            files.Write(to, File.ReadAllText(from));
            _started[Workspace.Relative(to)] = [.. TellingLines(File.ReadAllText(from))];
            Changed(to, $"created {Workspace.Relative(to)} from the starter {starter.Name}");
        }
        return $"These files are in the project now: {string.Join(", ", parts.Select(f => Workspace.Relative(f.To)))}. Read them before you change them.\n\n{starter.Text}";
    }

    async Task<string> Write(ToolArguments a, CancellationToken cancel)
    {
        var full = Workspace.Resolve(a["path"], forWriting: true);
        var content = a["content"];
        NotTheChangelog(full);
        files.Claim(full);
        await permissions.Demand(who, "edit", Workspace.Relative(full), cancel);
        var isNew = !File.Exists(full);
        if (!isNew && files.Holds(full, content)) return "Nothing changed: the file already has exactly this content, so writing it is done. Do not write it again. Go on with the next step, or give your final report when everything is done. Only when a test says that something is wrong, change that part.";
        // Some models forget to say that it is only for trying, and leave a row of these behind.
        var isScratch = isNew && IsScratch(full);
        if (isNew && CopyOf(content, _started) is { } original) throw new ToolException($"Not written: this is {original} once more under another name, and that one works already. Change {original} with edit_file, one part at a time. The name of the file does not matter, also when your instructions say another one.");
        files.Write(full, content);
        if (a.Flag("temporary") || isScratch) files.MarkTemporary(full);
        if (files.IsTemporary(full))
        {
            report($"tries something with {Workspace.Relative(full)}");
            return $"Written, as a temporary file.{await CheckSyntax(full, cancel)}";
        }
        Changed(full, $"{(isNew ? "created" : "rewrote")} {Workspace.Relative(full)} ({content.AsSpan().Count('\n') + 1} lines)");
        detail?.Invoke(string.Join('\n', content.Trim('\n').Split('\n').Select(l => "+ " + l)));
        return $"Written.{await Check(full, cancel)}{Advice(full)}{Reminder()}";
    }

    async Task<string> Edit(ToolArguments a, CancellationToken cancel)
    {
        var full = Workspace.Resolve(a["path"], forWriting: true);
        NotTheChangelog(full);
        files.Claim(full);
        await permissions.Demand(who, "edit", Workspace.Relative(full), cancel);
        var before = Workspace.Lines(files.Read(full));
        var (oldText, newText) = (WithoutNumbers(Workspace.Lines(a["old_text"])), WithoutNumbers(Workspace.Lines(a["new_text"])));
        var after = Replace(before, oldText, newText, a.Flag("replace_all"));
        files.Write(full, after);
        Changed(full, $"edited {Workspace.Relative(full)} (+{newText.Split('\n').Length} -{oldText.Split('\n').Length})");
        detail?.Invoke(string.Join('\n', oldText.Trim('\n').Split('\n').Select(l => "- " + l).Concat(newText.Trim('\n').Split('\n').Select(l => "+ " + l))));
        return $"Changed.{await Check(full, cancel)}{Advice(full)}{Reminder()}";
    }

    /// <summary>Removes line numbers that were copied along from read_file.</summary>
    static string WithoutNumbers(string text) =>
        text.Split('\n') is var lines && lines.All(l => l == "" || Regex.IsMatch(l, @"^\d+\|")) && lines.Any(l => l != "") ? string.Join('\n', lines.Select(l => Regex.Replace(l, @"^\d+\|", ""))) : text;

    public static string Replace(string text, string oldText, string newText, bool all)
    {
        if (oldText.Trim() == "") throw new ToolException("old_text is empty. To add text, take the line next to it as old_text, and repeat that line in new_text.");
        if (oldText == newText) throw new ToolException("old_text and new_text are the same.");
        var count = Regex.Count(text, Regex.Escape(oldText));
        if (count > 1 && !all) throw new ToolException($"old_text occurs {count} times. Include more lines around it, or set replace_all to true.");
        if (count >= 1) return text.Replace(oldText, newText);

        // Not found literally. Usually only the indentation or spaces at the end of a line are off.
        var (lines, wanted) = (text.Split('\n'), oldText.Trim('\n').Split('\n'));
        var hits = Enumerable.Range(0, Math.Max(0, lines.Length - wanted.Length + 1)).Where(i => wanted.Select((w, k) => lines[i + k].Trim() == w.Trim()).All(same => same)).ToList();
        if (hits.Count > 1 && !all) throw new ToolException($"old_text occurs {hits.Count} times. Include more lines around it, or set replace_all to true.");
        // From the end to the beginning, so that the places before it stay where they are. Places that overlap are left.
        for (var hit = hits.Count - 1; hit >= 0; hit--)
        {
            var at = hits[hit];
            if (hit < hits.Count - 1 && at + wanted.Length > hits[hit + 1]) continue;
            static string Indent(string line) => line[..(line.Length - line.TrimStart().Length)];
            var first = Array.FindIndex(wanted, w => w.Trim() != "");
            var (has, should) = (Indent(wanted[first]), Indent(lines[at + first]));
            // The deeper lines have to follow too, when the model wrote spaces in a file with tabs.
            var unit = should.Length > 0 && has.Length % should.Length == 0 && has.Length > 0 ? has.Length / should.Length : 4;
            string Deeper(string rest) => should.StartsWith('\t') && rest.StartsWith(' ') ? new string('\t', Indent(rest).Length / unit) + rest.TrimStart(' ') : rest;
            var moved = newText.Trim('\n').Split('\n').Select(l => l.Trim() == "" ? "" : l.StartsWith(has) ? should + Deeper(l[has.Length..]) : l);
            lines = [.. lines[..at], .. moved, .. lines[(at + wanted.Length)..]];
        }
        if (hits.Count > 0) return string.Join('\n', lines);

        var anchor = wanted.OrderByDescending(w => w.Trim().Length).First().Trim();
        var near = Array.FindIndex(lines, l => l.Contains(anchor, StringComparison.Ordinal));
        throw new ToolException("old_text was not found in the file. " + (near < 0 ? "Read the file again and copy the text exactly."
            : $"The file has this near line {near + 1}:\n{string.Join('\n', lines[Math.Max(0, near - 3)..Math.Min(lines.Length, near + wanted.Length + 3)])}"));
    }

    void Changed(string full, string what)
    {
        report(what);
        _commandsSinceChange = 0;
        var name = Workspace.Relative(full);
        if (!_unchecked.Contains(name)) _unchecked.Add(name);
    }

    /// <summary>Formats the file and checks it for mistakes, right after a change.</summary>
    async Task<string> Check(string full, CancellationToken cancel)
    {
        var unwanted = Unwanted(full);
        if (unwanted != "") { report($"goes against your wishes, sent back: {Workspace.Relative(full)}"); unwanted = "\n" + unwanted; }
        return await CheckSyntax(full, cancel) + unwanted;
    }

    /// <summary>Removes the temporary files. What was built with them has to be built once more.</summary>
    public void CleanUp()
    {
        StopServer();
        foreach (var file in files.CleanUp())
            if (Path.GetExtension(file).ToLowerInvariant() is ".cs" or ".java" or ".kt" or ".go" or ".rs" or ".cpp" or ".c" or ".ts" && files.Changed.Any()) _unchecked.Add($"(the temporary {Workspace.Relative(file)} was removed)");
    }

    /// <summary>What goes against the wishes of the user in all files that this task changed.</summary>
    public string Unwanted() => string.Join('\n', files.Changed.Select(f => Path.Combine(Workspace.Root, f)).Where(File.Exists).Select(Unwanted).Where(u => u != ""));

    string Unwanted(string full)
    {
        var result = new StringBuilder();
        foreach (var (word, wish) in memory.Avoided(full))
        {
            var pattern = new Regex($@"(?<!\w){Regex.Escape(word)}(?!\w)");
            // Only in lines that this task wrote, and not in texts and comments.
            var lines = files.NewLines(full).Where(l => pattern.IsMatch(Regex.Replace(l.Text, @"""(\\.|[^""\\])*""|'(\\.|[^'\\])*'|(//|#(?!\w)|\*).*$", ""))).ToList();
            if (lines.Count > 0) result.Append($"The user does not want `{word}` in {Workspace.Relative(full)}: {wish} Change every one of these lines now:\n{string.Concat(lines.Take(30).Select(l => $"{l.Number}|{l.Text}\n"))}");
        }
        return result.Append(style.Check(full, Workspace.Relative(full), files.NewLines(full).Select(l => l.Number).ToHashSet())).ToString().TrimEnd();
    }

    async Task<string> CheckSyntax(string full, CancellationToken cancel)
    {
        var extension = Path.GetExtension(full).ToLowerInvariant();
        if (options.Formatters.GetValueOrDefault(extension) is { } formatter && Command(formatter) is { } format)
        {
            var (code, output) = await Shell.Run(format, Workspace.Root, 60, cancel);
            files.Refresh(full);
            if (code != 0) return $"\nThe formatter reports a mistake:\n{Shell.Shorten(output, 3000)}";
        }
        var problem = extension switch
        {
            ".json" when Path.GetFileName(full) is not ("tsconfig.json" or "jsconfig.json") => Try(() => JsonDocument.Parse(File.ReadAllText(full), new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }).Dispose()),
            ".xml" or ".csproj" or ".props" or ".targets" or ".xaml" or ".resx" or ".svg" or ".slnx" => Try(() => { using var reader = XmlReader.Create(full, new() { DtdProcessing = DtdProcessing.Ignore }); while (reader.Read()) { } }),
            _ => null,
        };
        var checker = extension is ".ps1" or ".psm1"
            ? $"$e = $null; [void][System.Management.Automation.Language.Parser]::ParseFile({Quoted(full)}, [ref]$null, [ref]$e); if ($e) {{ $e | ForEach-Object {{ \"Line $($_.Extent.StartLineNumber): $($_.Message)\" }}; exit 1 }}"
            : options.Checks.GetValueOrDefault(extension) is { } check ? Command(check) : null;
        if (problem == null && checker != null && await Shell.Run(checker, Workspace.Root, 60, cancel) is (not 0, var text)) problem = text;
        if (problem == null) return "";
        report($"mistake in {Workspace.Relative(full)}, sent back");
        return $"\nBut the file has a mistake now. Fix it:\n{Shell.Shorten(problem, 3000)}";

        // Null when the program is not installed.
        // A program in a folder with spaces stands in quotes, and PowerShell then wants a sign that it is to be run.
        string? Command(string template)
        {
            var inQuotes = Regex.Match(template, @"^\s*([""'])(?<program>.+?)\1");
            var program = inQuotes.Success ? inQuotes.Groups["program"].Value : template.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            return Shell.Find(program) == null && !File.Exists(program) ? null : (inQuotes.Success ? "& " : "") + template.Replace("{file}", Quoted(full));
        }
        static string Quoted(string path) => $"'{path.Replace("'", "''")}'";
        static string? Try(Action action)
        {
            try { action(); return null; }
            catch (Exception e) when (e is JsonException or XmlException) { return e.Message; }
        }
    }

    /// <summary>
    /// The tools for one task. A small model chooses worse with every tool it sees, so what this task cannot need is left out:
    /// the web without a reason to look something up, a server in a project that has none, a starter where there is code already.
    /// </summary>
    /// <returns>The tools, and the names of what was left out.</returns>
    public (List<Tool> Tools, List<string> Hidden) For(string assignment, bool canWrite)
    {
        _assignment = assignment;
        List<Tool> all = [.. Reading(), .. canWrite ? Working() : []];
        var files = Workspace.Infos().Take(2000).Select(f => f.Name.ToLowerInvariant()).ToList();
        var site = Regex.IsMatch(assignment, @"\b(web ?site|web ?app|web ?page|site|server|api|endpoint|route|pages?|http|html|razor|blazor|mvc|asp\.?net|flask|django|fastapi|express|next\.?js|vite|react|vue|svelte|php|laravel|localhost|port|browser|frontend|backend|form|login)\b", RegexOptions.IgnoreCase)
            || files.Any(f => Regex.IsMatch(f, @"\.(cshtml|razor|html?|php|jsx|tsx|vue|svelte)$|^(package\.json|manage\.py|composer\.json|docker-compose\.ya?ml|dockerfile)$"));
        var web = Regex.IsMatch(assignment, @"\b(web|internet|online|download|url|https?|docs?|documentation|look ?up|search for|find out|newest|latest|current version|library|package|bootstrap|cdn|nuget|npm|pip)\b", RegexOptions.IgnoreCase);
        var starter = files.Count < 4 || library.StarterFor(assignment) != null;
        var hidden = all.Select(t => t.Info.Name).Where(name => name switch
        {
            "start_server" or "stop_server" => !site,
            "read_web_page" => !site && !web,
            "web_search" or "download_file" => !web,
            "use_starter" => !starter,
            _ => false,
        }).ToList();
        return ([.. all.Where(t => !hidden.Contains(t.Info.Name))], hidden);
    }

    string _assignment = "";
    readonly HashSet<string> _warnedToKeep = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the assignment is about this file, and does not speak of removing anything. A small model sometimes moves the code
    /// into its own test and deletes the file it came from.
    /// </summary>
    internal static bool IsAbout(string assignment, string file) =>
        Regex.IsMatch(assignment, $@"(?<![\w.\-]){Regex.Escape(Path.GetFileName(file))}(?![\w\-]|\.\w)", RegexOptions.IgnoreCase)
        && !Regex.IsMatch(assignment, @"\b(delete|remove|rename|move|merge|split|replace|get rid of|slet|fjern|omdøb|flyt)\b", RegexOptions.IgnoreCase);

    Shell.Server? _server;
    // Only for asking whether a site on this PC answers yet. A site under test has a certificate that nobody signed.
    static readonly HttpClient Local = new(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(5) };

    /// <summary>Stops the server of this task. Returns what it printed, or null when there was none.</summary>
    public string? StopServer()
    {
        if (Interlocked.Exchange(ref _server, null) is not { } server) return null;
        var said = server.Output;
        server.Dispose();
        report("  server stopped");
        return said;
    }

    async Task<string> StartServer(ToolArguments a, CancellationToken cancel)
    {
        var command = a["command"].Trim();
        if (Shell.NotPowerShell(command) is { } hint) throw new ToolException(hint);
        if (Shell.Missing(command) is { } missing) throw new ToolException($"Not started: {missing} is not installed on this PC. {Docker.Advice}");
        var url = a.Optional("url")?.Trim();
        if (url is { Length: > 0 } && !(Uri.TryCreate(url, UriKind.Absolute, out var given) && given.Scheme is "http" or "https" && given.IsLoopback)) throw new ToolException("The url has to be an address on this PC, such as http://localhost:5000.");
        await permissions.Demand(who, "command", command, cancel);
        StopServer();
        report($"$ {command}  (in the background)");
        var server = _server = new Shell.Server(command, Workspace.Root);
        var clock = Stopwatch.StartNew();
        try
        {
            // Building comes first, and that can take a while.
            while (clock.Elapsed.TotalSeconds < 120)
            {
                await Task.Delay(500, cancel);
                if (server.HasStopped)
                {
                    await Task.Delay(300, cancel);   // its last words
                    var said = StopServer() ?? "";
                    report("  it stopped by itself");
                    return $"Error: it did not keep running. Repair what it says, or use run_command when it is no server.\n{Shell.Shorten(said, 6000)}";
                }
                var answers = Shell.Listens(server.Output) is { } told ? (url is { Length: > 0 } ? url : told) : null;
                if (url is { Length: > 0 } && answers == null) answers = await Answers(url, cancel) ? url : null;
                // It said so, or it answered. With an address the answer is asked for, so that the first page does not come too early.
                if (answers == null || answers != "" && !await Answers(answers, cancel) && clock.Elapsed.TotalSeconds < 110) continue;
                _unchecked.Clear();
                report($"  runs{(answers == "" ? "" : $" at {answers}")} after {clock.Elapsed.TotalSeconds:F0} s");
                return $"It runs in the background{(answers == "" ? "" : $", at {answers}")}. Look at its pages with read_web_page{(answers == "" ? "" : $", such as {answers}/")}, and at every page that you made or changed. stop_server gives what it printed. It is stopped by itself when you finish.\nWhat it printed so far:\n{Shell.Shorten(server.Output, 3000)}";
            }
            var output = StopServer() ?? "";
            return $"Error: after two minutes it still did not answer{(url is { Length: > 0 } ? $" at {url}" : "")}, so it is stopped. Give the address it listens on as url, and the same port in the command.\n{Shell.Shorten(output, 6000)}";
        }
        catch (OperationCanceledException) { StopServer(); throw; }
    }

    static async Task<bool> Answers(string url, CancellationToken cancel)
    {
        // Any answer will do, also "not found": then it is there.
        try { using var response = await Local.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel); return true; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !cancel.IsCancellationRequested) { return false; }
    }

    async Task<string> RunCommand(ToolArguments a, CancellationToken cancel)
    {
        var command = a["command"].Trim();
        // Before the user is asked to approve something that cannot work.
        if (Shell.NotPowerShell(command) is { } hint) throw new ToolException(hint);
        if (Shell.Downloads(command)) throw new ToolException("Not run: use the tool download_file for this. It asks the user, checks what comes, and can be undone.");
        if (Shell.Missing(command) is { } missing) throw new ToolException($"Not run: {missing} is not installed on this PC, and looking for it does not help. {(Docker.Advice is { Length: > 0 } docker ? docker : "So it cannot be tested here. Read the code once more carefully instead, and say in your report that it was not tested.")}");
        if (Shell.SearchesTheDisk(command, Path.GetDirectoryName(Workspace.Root) ?? "")) throw new ToolException("Not run: this searches through the whole PC. Stay in the project folder. Which programs are installed stands in your instructions; what is not there is not there.");
        // There is a tool for this, which can be undone and needs no question.
        if (Regex.IsMatch(command, @"^(rm|del|erase|ri|Remove-Item)(\s+-(Force|f|Path|LiteralPath))*(\s*,?\s*(?!-)['""]?[\w./\\-]+\.\w+['""]?)+(\s+-Force)?$", RegexOptions.IgnoreCase)) throw new ToolException("Use the tool delete_file for this, once for every file. It needs no approval, and the user can undo it.");
        await permissions.Demand(who, "command", command, cancel);
        var there = files.Snapshot();
        var clock = Stopwatch.StartNew();
        report($"$ {command}");
        var (code, output) = await Shell.Run(command, Workspace.Root, Math.Clamp(a.Number("timeout", options.CommandTimeout), 5, 1800), cancel);
        _unchecked.Clear();
        if (output.Trim() != "") detail?.Invoke(output.Trim());
        report(code == 0 ? $"  done in {clock.Elapsed.TotalSeconds:F0} s" : $"  failed ({code})");
        // What the command made belongs to this task too: it is undone and committed with the rest. Not what git ignores, such as the output of a build.
        Func<string, bool>? counts = null;
        if (there != null && git.IsRepository) { var open = await git.Uncommitted(); counts = open.Contains; }
        if (files.Adopt(there, counts) is { Count: > 0 } made) report($"  made by this command: {string.Join(", ", made)}");
        // Some models go on testing for ever, also when there is nothing left to find.
        var enough = files.Changed.Any() && ++_commandsSinceChange >= 4 ? $"\n\n(This is command {_commandsSinceChange} since your last change to the project. If the work is good, finish now with your report. What cannot be tested here, you simply mention.)" : "";
        return $"Exit code {code}\n{Shell.Shorten(output)}{Reminder()}{enough}";
    }

    WebTools? _web;
    WebTools Internet => _web ??= new((subject, cancel) => permissions.Demand(who, "web", subject, cancel));

    async Task<string> ReadWeb(ToolArguments a, CancellationToken cancel)
    {
        var (from, text) = await Internet.Read(a["url"], cancel);
        report($"read {from.Host}{from.AbsolutePath}");
        return text;
    }

    async Task<string> SearchWeb(ToolArguments a, CancellationToken cancel)
    {
        report($"searches the web for: {a["words"].Trim()}");
        return await Internet.Search(a["words"], cancel);
    }

    async Task<string> DownloadFile(ToolArguments a, CancellationToken cancel)
    {
        var full = Workspace.Resolve(a["path"], forWriting: true);
        var name = Workspace.Relative(full);
        if (WebTools.IsProgram(full)) throw new ToolException("Programs and scripts for Windows are not downloaded. Tell the user in your report what is needed and where it is.");
        if (File.Exists(full)) throw new ToolException($"{name} exists already. Delete it first if it has to be replaced.");
        files.Claim(full);
        await permissions.Demand(who, "edit", name, cancel);
        var (from, data) = await Internet.Download(a["url"], name, cancel);
        files.WriteNew(full, data);
        Changed(full, $"downloaded {name} ({data.Length / 1024.0:F0} KB) from {from.Host}");
        _unchecked.Remove(name);   // there is nothing to test about it by itself
        return $"Saved as {name}, {data.Length} bytes, from {from}. {(Workspace.IsBinary(full) ? "" : "It begins with: " + Shell.Shorten(System.Text.Encoding.UTF8.GetString(data[..Math.Min(data.Length, 200)]), 200))}";
    }
}
