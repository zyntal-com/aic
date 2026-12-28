using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using AiCoding.Engine;
using AiCoding.Memory;
using AiCoding.Ui;

namespace AiCoding.Agents;

enum State { Waiting, Running, Done, Failed, Stopped }

/// <summary>A task that the coordinator gave to a worker.</summary>
sealed class WorkItem(int id, string title, string instructions, Document role, int[] after, int thinkingBudget, FileSession files, Territory territory)
{
    public int Id { get; } = id;
    public string Title { get; } = title;
    public string Instructions { get; } = instructions;
    public Document Role { get; } = role;
    public int[] After { get; } = after;
    public int ThinkingBudget { get; } = thinkingBudget;
    public FileSession Files { get; } = files;
    /// <summary>The files it changes or depends on. Tasks that would meet in one of them take turns.</summary>
    public Territory Territory { get; } = territory;
    public bool CanWrite { get; } = role.Get("tools") != "read";
    /// <summary>The task that has to finish first, or 0.</summary>
    public volatile int WaitsFor;
    public Activity Activity { get; } = new();
    public CancellationTokenSource Cancel { get; } = new();
    public volatile State State = State.Waiting;
    public string Report = "";
    public bool Reported;
    public bool Committed;
    public Agent? Agent;
    public Toolbox? Toolbox;
    public Stopwatch Clock { get; } = new();
    public bool IsOver => State is State.Done or State.Failed or State.Stopped;

    /// <summary>They would get in each other's way. Two that only read never do.</summary>
    public bool Meets(WorkItem other) => (CanWrite || other.CanWrite) && Territory.Overlaps(other.Territory);
}

/// <summary>
/// The coordinator and its workers. The coordinator talks with the user, divides the work into tasks and reports back.
/// Up to four workers carry them out at the same time, each with its own conversation.
/// </summary>
sealed partial class Team : IDisposable
{
    readonly Seats _seats;
    readonly Options _options;
    readonly Workspace _workspace;
    readonly Library _library;
    readonly LongTermMemory _memory;
    readonly StyleGuide _style;
    readonly Git _git;
    readonly Changelog _changelog;
    readonly CodeMap _map;
    readonly Permissions _permissions;
    readonly Session _session;
    readonly Screen _screen;
    readonly List<McpConnection> _servers;
    readonly NoteTaker _notes;
    readonly Agent _coordinator;
    readonly Toolbox _looking;
    readonly FileSession _lookingAt;
    readonly List<WorkItem> _tasks = [];
    readonly Stack<int> _freeLanes = [];
    readonly Channel<string> _inbox = Channel.CreateUnbounded<string>();
    readonly CancellationTokenSource _closing = new();
    readonly Task _loop;
    readonly Lock _lock = new();
    CancellationTokenSource? _answering;
    int _pending, _tasksBefore;
    bool _reminded;
    int _refused;       // how often a task was refused in this turn, as it is being done already
    string _lastGit = "", _lastSurroundings = "";

    public Activity Activity { get; } = new() { Doing = "" };
    public Agent Coordinator => _coordinator;
    public string? Plan { get; private set; }
    public bool CoordinatorBusy { get; private set; }
    /// <summary>The coordinator could not answer, for whoever is not at the screen.</summary>
    public bool CoordinatorFailed { get; private set; }

    public WorkItem[] Tasks { get { lock (_lock) return [.. _tasks]; } }

    /// <summary>Nothing is running, waiting or being answered.</summary>
    public bool IsIdle { get { lock (_lock) return Volatile.Read(ref _pending) == 0 && !CoordinatorBusy && _tasks.All(t => t.IsOver && t.Reported); } }

    /// <summary>How many tasks can work at the same time. Every one needs room for its instructions, a few files and a summary.</summary>
    public static int MostAtOnce(Options options, int contextSize) => MostAtOnce(options.ParallelTasks, contextSize);

    /// <summary>How many of the wanted coding agents really work at the same time: each needs room of its own in the context.</summary>
    public static int MostAtOnce(int wanted, int contextSize) => Math.Clamp((contextSize - 8192) / 20480, 1, Math.Max(1, wanted));

    public static int LanesFor(Options options) => options.ParallelTasks + 3;   // also the coordinator, the notes and /btw

    /// <param name="earlier">Tasks of before a new conversation or another model. They are over, but can still be undone and committed.</param>
    public Team(Seats seats, Options options, Workspace workspace, Library library, LongTermMemory memory, StyleGuide style, Git git, Permissions permissions, Session session, Screen screen, List<McpConnection> servers, CodeMap map, Team? earlier = null)
    {
        (_seats, _options, _workspace, _library, _memory, _style, _git, _permissions, _session, _screen, _servers) = (seats, options, workspace, library, memory, style, git, permissions, session, screen, servers);
        (_changelog, _map) = (new Changelog(workspace, options), map);
        if (earlier != null)
        {
            _tasks.AddRange(earlier.Tasks.Where(t => t.IsOver));
            foreach (var task in _tasks) task.Reported = true;
            ChangedBefore = earlier.ChangedBefore;
        }
        for (var i = options.ParallelTasks; i >= 1; i--) _freeLanes.Push(i);
        _notes = new NoteTaker(seats.For("", options.ParallelTasks + 1), memory);
        var looking = _looking = new Toolbox(_lookingAt = new FileSession(workspace), permissions, options, library, memory, style, git, _changelog, _map, screen, "The coordinator", text => screen.Print("", text, Color.Dim, 1));
        var leads = seats.For("coordinator", 0);
        _coordinator = new Agent(leads, CoordinatorInstructions(session.Recall()), [.. looking.Reading(), .. CoordinatorTools(), .. McpTools("The coordinator", "", Color.Dim, onlyLooking: true)], Activity)
        {
            Thinking = options.ThinkingBudget("coordinator", null) > 0, ThinkingBudget = options.ThinkingBudget("coordinator", null), MaxSteps = 40, Compression = options.Compression, CompressAt = (leads.CompressAt(options)),
            // Some models repeat the information that the app puts in front of a message.
            OnText = text => { if (WithoutMarks(text) is var clean && (clean.Trim() != "" || text.Trim() == "")) screen.Print("", clean, Color.Text); },
            BeforeFinish = answer =>
            {
                if (ReportIsDue(answer) is { } due) return due;
                // Some models only announce the work, or ask whether they may begin.
                if (_permissions.Mode == Mode.Plan || _onlyLook || _reminded || Tasks.Length > _tasksBefore || !OnlyAnnounces(answer)) return null;
                _reminded = true;
                return $"{_permissions.Mode} mode is on, not plan mode: the user already said what they want and expects the work itself, not a plan or a question whether to begin. Call start_task now for every part.";
            },
            OnNotice = text => screen.Print("", text, Color.Dim),
            // It keeps asking for what is being done already. The report brings it back, so nothing is lost by stopping here.
            EndNow = () =>
            {
                if (_refused < 2 || Tasks.All(t => t.IsOver)) return null;
                const string waits = "The work is going on. You hear from me when it is finished.";
                screen.Print("", waits, Color.Text);
                return waits;
            },
        };
        _side = new(() => new SideChat(seats.For("", options.ParallelTasks + 2), options, SideInstructions(),
            say => new Toolbox(new FileSession(workspace), permissions, options, library, memory, style, git, _changelog, _map, null, "/btw", say).Reading(), Situation));
        Docker.Prepare();
        _loop = Task.Run(Listen);
    }

    readonly Lazy<SideChat> _side;

    /// <summary>The conversation beside the work. It begins when it is used for the first time.</summary>
    public SideChat Side => _side.Value;

    string SideInstructions() => $"""
        You are an experienced developer who talks with a colleague, the user, beside the work. A team of AI programmers works on the project in the meantime, in the same console app. You are not part of that team and it does not hear you.

        - Answer questions, explain code and choices, compare ways to do something, give your honest opinion, and say so when you do not know.
        - You can look into the project with your functions, and you cannot change or run anything. When the user wants a change, say how you would do it, and that they can close this window and ask the team for it.
        - Look things up before you say something about this project. Read no more than you need: the answer should come quickly.
        - The window is narrow. Keep it short, in plain text without tables, with small pieces of code only where they help.
        - Answer in the language of the user.

        {_library.ProjectRules()}
        # The project: {_workspace.Root}
        {_workspace.Overview(Math.Clamp(_seats.ContextOf("") / 2000, 20, 80))}
        """;

    /// <summary>What was said to the coordinator and what the tasks are doing.</summary>
    string Situation()
    {
        var tasks = string.Join('\n', Tasks.TakeLast(8).Select(t => $"- Task {t.Id}, {t.Title} ({t.Role.Name}): {t.State.ToString().ToLowerInvariant()}{(t.State == State.Running && t.Toolbox?.OpenSteps is { Length: > 0 } open ? $". Still to do: {open.Replace('\n', ' ')}" : "")}{(t.Files.Changed.Any() ? $". Changed: {string.Join(", ", t.Files.Changed.Take(12))}" : "")}"));
        var said = _session.Recall(Math.Min(8000, _seats.ContextOf("") / 8));
        return $"{(tasks == "" ? "No tasks." : tasks)}{(said.Trim() == "" ? "" : $"\n\nThe end of the conversation between the user and the coordinator:\n{said}")}";
    }

    string CoordinatorInstructions(string earlier)
    {
        var roles = string.Concat(_library.All("roles").Select(r => $"- {r.Name}: {r.Get("description")}\n"));
        return $"""
            You are the coordinator of a small team of programmers, in a console app on the user's Windows PC. You talk with the user, decide what has to be done, and give the work to your workers. Up to {_options.ParallelTasks} of them work at the same time.

            # How you work
            - Questions about the project: look with {(_map.Works ? "find_code, code_map, " : "")}list_files, search and read_file, and answer yourself. Questions about programming in general: just answer.
            - Anything that changes files or runs something: use start_task. You cannot change files yourself, so never say that you did.
            - Look at the project first when that helps you to write good instructions. Do not read more than you need.
            - A worker knows nothing about this conversation. Put everything it needs in the instructions: the goal, the files, the names and interfaces to use, what the user asked for in their own words, and how to know that it works.
            - One coherent change is one task. A new class together with the code that uses it is one task. Only split work into several tasks when the parts are independent and touch different files. When parts depend on each other, either make it one task, or use "after" and state the exact names they share.
            - Every file has one owner at a time. Name the files of every task in "files"; tasks that share a file take turns by themselves. Never start a second task for work that is already given out: to add something use tell_task, and to replace it use stop_task first.
            - The user says that something does not work: that is one task for the coder, and not first one to investigate. Tell it to make the mistake happen in a small test, find the cause, repair it, and prove with the same test that it is gone. Give it the words of the user, and say that the program must still do everything it is meant to do: taking away a rule or a feature is no repair.
            - A program that only starts was not tested. Say in the instructions what the user must be able to do with it, and let that be tested.
            - For big work: a task of the reviewer role after the others is worthwhile. For small work it is not.
            - After you have started the tasks, tell the user in one sentence what happens now, and stop. You get a message when they are finished. Do not wait or check.
            - When reports come in: tell the user briefly what was done and what they need to know, including what failed or was not tested. Never say that a task did something before its report is there. Only claim what a report says or what you looked up in the files. Do not start more work that nobody asked for, except to repair something that failed.
            - {(_options.Questions != "auto" && _screen.Interactive ? "If a request can be understood in very different ways, or an important decision is open (which database, which design, replace or keep), use ask_user before you start tasks: one question with 2 to 5 choices, the one you advise first. Do not ask about small things; choose and say what you chose. Never ask what the user already said. An empty project is no question: it means that you begin from nothing." : "Nobody can answer questions now. Choose what is most sensible, and say what you chose.")}
            {McpAdvice()}- Git: messages say how the repository stands when that changed. Look at the log or the diff when that explains something. Never commit or push; the user has /commit for that. Mention it when files that were already changed by the user are changed again.
            - When the user states a lasting wish about how they want to work, use remember.
            - Every message starts with lines between square brackets, such as the mode. They come from the app and not from the user: use them, but never repeat them. In build and auto mode, start the work directly. Only in plan mode nothing may be changed: study the project, ask what you need to know, and then use save_plan with a concrete plan: the steps, the files, the decisions and how it will be tested.
            - Answer in the language of the user, short and to the point. The console shows plain text, so avoid tables.

            # Roles for workers
            {roles}
            {_memory.Describe()}
            {_library.ProjectRules()}
            {CodeRules()}
            # The project: {_workspace.Root}
            {_workspace.Overview(Math.Clamp(_seats.ContextOf("coordinator") / 1000, 20, 150))}{Core()}
            {(earlier == "" ? "" : $"\n# The conversation so far, from before a restart. All tasks in it are over\n{earlier}")}
            """;
    }

    /// <summary>What a worker or the coordinator should know about the languages of this project, whatever the words of a task are. In a new project that can be any.</summary>
    List<Document> PracticesOfProject()
    {
        var all = _library.All("practices");
        var used = _workspace.Files().Take(5000).Select(Path.GetExtension).Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(e => _library.PracticesFor("x" + e)).Select(p => p.Name).ToHashSet();
        return used.Count == 0 ? all : [.. all.Where(p => p.Get("always") == "true" || used.Contains(p.Name))];
    }

    /// <summary>
    /// How many characters of a report the coordinator gets. What is cut out it has to look up again, which takes far longer than reading it.
    /// Together the reports of one moment take at most about an eighth of what it can read.
    /// </summary>
    internal static int ReportRoom(int context, int reports) => Math.Clamp(context / 8 * 3 / Math.Max(1, reports), 6000, 60000);

    /// <summary>The style that the user chose, for every language.</summary>
    string StyleRules() => string.Concat(_style.All().Select(l => _style.Rules(l.Name)));

    string _toldStyle = "";

    /// <summary>
    /// The rules for code, for an online coordinator. It has room for them, and pays for them once as the service keeps them.
    /// On the graphics card they would only take room from the work: there the workers have them, who write the code.
    /// </summary>
    string CodeRules()
    {
        if (!_seats.IsOnline("coordinator")) return "";
        _toldStyle = StyleRules();
        return $"""
            # Rules for the code
            Every worker gets these by itself, so do not repeat them in your instructions. Use them when you decide, answer questions and judge reports, and never ask for something that goes against them.
            The wishes of the user go first, then the style of the project, then these.

            {string.Join("\n\n", PracticesOfProject().Select(p => p.Text))}
            {_toldStyle}

            """;
    }

    List<Tool> CoordinatorTools() =>
    [
        new("start_task", "Gives a task to a worker. Returns at once; the report comes later.",
        [
            new("title", "A few words for the status line"),
            new("instructions", "Everything the worker has to know"),
            new("files", "The files it will change or test, separated by commas. Folders and patterns are fine, such as src/api/**. Be exact: no other task can work on them at the same time. Leave it out only for a role that just looks", Required: false),
            new("role", "Who does it. The default is coder", Required: false, Choices: [.. _library.All("roles").Select(r => r.Name)]),
            new("thinking", "How much thought it needs: minimum for a small and clear change, medium for ordinary work, max for tricky logic, a mistake with an unknown cause, or design. The default is medium", Required: false, Choices: ["off", "minimum", "medium", "max"]),
            new("after", "Numbers of tasks that must be finished first, such as 1,2", Required: false),
        ], (a, _) => Task.FromResult(StartTask(a["title"].Trim(), a["instructions"], a.Optional("files") == null ? null : a.Lines("files"), a.Optional("role"), a.Optional("after"), a.Optional("thinking")))),
        new("tell_task", "Tells a running worker something, such as a change of plan.", [new("task", "The number of the task", "integer"), new("message", "What to tell")],
            (a, _) => Task.FromResult(Tell(a.Number("task", 0), a["message"]) ? "Told." : "Error: that task is not running.")),
        new("stop_task", "Stops a task.", [new("task", "The number of the task", "integer")], (a, _) => Task.FromResult(Stop(a.Number("task", 0)) ? "Stopped." : "Error: that task is not running.")),
        new("remember", "Remembers a lasting wish of the user, for all future work.", [new("text", "One short, clear instruction"), new("only_this_project", "true if it is only about this project", "boolean", false)], (a, _) =>
        {
            if (!_memory.Add(a["text"], a.Flag("only_this_project"))) return Task.FromResult("That was already known.");
            _screen.Print("", $"remembered: {a["text"].Trim()}", Color.Memory);
            return Task.FromResult("Remembered.");
        }),
        new("write_report", "Hands in the report of an audit, after /audit. The program checks it and saves it.", [new("report", "The whole report in Markdown, in the form that was asked for")], (a, _) => Task.FromResult(WriteReport(a["report"]))),
        new("save_plan", "Shows a plan to the user for approval, in plan mode.", [new("title", "A few words"), new("plan", "The complete plan in Markdown")], (a, _) =>
        {
            if (_permissions.Mode != Mode.Plan) throw new ToolException("Plan mode is off, so the user expects the work itself and no plan. Use start_task now.");
            Plan = $"# {a["title"].Trim()}\n\n{a["plan"].Trim()}";
            var name = string.Concat(a["title"].Trim().ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-')).Trim('-');
            var file = Path.Combine("plans", $"{DateTime.Now:yyyy-MM-dd HH.mm} {(name.Length > 50 ? name[..50] : name)}.md");
            _workspace.WriteData(file, Plan + "\n");
            _session.Log("Plan", Plan);
            _screen.PrintBox("plan", Plan, Color.Plan);
            _screen.Print("", $"Saved as .aicoding/{file.Replace('\\', '/')}. Type /go to carry it out, or say what should be different.", Color.Dim);
            return Task.FromResult("The user sees the plan now, and decides. Stop here with one short sentence; do not repeat the plan.");
        }),
    ];

    /// <summary>Puts the files of a task back as they were, or forward again, together with what it wrote in the changelog.</summary>
    public (List<string> Restored, List<string> Skipped) Swap(WorkItem task, bool undo)
    {
        var result = task.Files.Swap(undo);
        if (result.Restored.Count == 0 || task.Toolbox?.Entries is not { Count: > 0 } entries) return result;
        if (undo) _changelog.Remove(entries); else foreach (var entry in entries) _changelog.Add(entry.Kind, entry.Text);
        result.Restored.Add(_changelog.FileName);
        return result;
    }

    /// <summary>Files that were already changed before the work began, so that a commit can say so.</summary>
    public HashSet<string> ChangedBefore { get; private set; } = [];

    /// <summary>The files that were changed since the last commit through here, by tasks that succeeded.</summary>
    public string[] ToCommit() { lock (_lock) return [.. _tasks.Where(t => t.IsOver && !t.Committed).SelectMany(t => t.Toolbox?.Entries.Count > 0 ? t.Files.Changed.Append(_changelog.FileName) : t.Files.Changed).Distinct(StringComparer.OrdinalIgnoreCase)]; }

    public void Committed() { lock (_lock) foreach (var task in _tasks.Where(t => t.IsOver)) task.Committed = true; }

    /// <summary>Writes a commit message for a change.</summary>
    public Task<string> CommitMessage(string diff, string recent) => _notes.Write($"""
        Write the message for a git commit. The first line says what the change does, in the imperative, at most 70 characters. Only if it needs explaining: an empty line and then one to three lines about why. No quotes, no Markdown, nothing else.
        Follow the form and the language of the earlier messages:
        {(recent == "" ? "(there are none)" : recent)}
        """, $"What was asked: {string.Join("; ", Tasks.Where(t => t.IsOver && !t.Committed).Select(t => t.Title))}\n\nThe change:\n{Shell.Shorten(diff, 24000)}", _closing.Token);

    /// <summary>The audit that is going on, when the user asked for one with /audit.</summary>
    public Audit? Auditing { get => _auditing; set => (_auditing, _tasksBeforeAudit) = (value, Tasks.Length); }
    Audit? _auditing;
    int _tasksBeforeAudit;
    /// <summary>Told when a report was saved, with the file.</summary>
    public Action<string>? OnReport { get; set; }

    /// <summary>
    /// Some models give the report as their answer and forget to hand it in. Asked once more, and when that does not help the
    /// program takes the answer for the report, so that the work of the auditors is never lost.
    /// </summary>
    string? ReportIsDue(string answer)
    {
        if (Auditing is not { } audit || Tasks.Any(t => !t.IsOver)) return null;
        if (!Tasks.Skip(_tasksBeforeAudit).Any(t => t.Role.Name == "auditor"))
        {
            // It said that it starts the auditors, and did not. Told once, and then the program starts them itself: by folder, which is
            // less clever than a division by the model, but an audit that never begins is worth nothing.
            if (audit.Reminded++ < 1) return "No auditor works yet: you only said so. Call start_task now, with the role auditor, once for every area. Give the files or folders of the area in the instructions.";
            var areas = audit.Scope != "" ? [audit.Scope] : Audit.Size(_workspace).Areas.Take(Audit.MostAreas).Select(a => a == "." ? "the files in the root of the project, not its folders" : a + "/").ToList();
            try { foreach (var area in areas) StartTask($"Audit {Shell.Shorten(area, 40)}", $"Audit this area of the project: {area}\nReport as your role says: every finding with its file and line as `path/file.ext:123`, how bad it is (high, medium or low), how sure you are, a concrete situation, and a proposal. Then what you read, and what you did not read and why.", null, "auditor", null, null); }
            catch (ToolException e)
            {
                Auditing = null;
                _screen.Print("", $"The audit did not start: {e.Message}", Color.Warning);
                return null;
            }
            return $"The auditors are started for you, one for each of: {string.Join(", ", areas)}. Tell the user that in one sentence and stop. Their reports come as messages; then write the report and hand it in with write_report.";
        }
        if (answer.Contains("## High", StringComparison.OrdinalIgnoreCase)) audit.LastAnswer = answer;
        if (!audit.Asked)
        {
            audit.Asked = true;
            return "The report is not handed in yet, so the user has no file. Call write_report now with the whole report, in the form that was asked for.";
        }
        answer = audit.LastAnswer ?? answer;
        audit.SentBack = true;
        try { WriteReport(answer); } catch (ToolException e) { Auditing = null; _screen.Print("", $"The audit gave no report that could be saved: {e.Message}", Color.Warning); }
        return null;
    }

    internal string WriteReport(string report)
    {
        if (Auditing is not { } audit) throw new ToolException("There is no audit going on. The user starts one with /audit. Answer in the conversation instead.");
        if (Tasks.Any(t => !t.IsOver)) throw new ToolException("Tasks are still working. Wait for their reports, and hand in the report after that.");
        if (Audit.Count(report) is (0, 0, 0) && !report.Contains("## High", StringComparison.OrdinalIgnoreCase)) throw new ToolException("The report has not the form that was asked for: the parts ## High, ## Medium and ## Low, with ### for every finding. Write it again in that form.");
        var wrong = Audit.WrongPlaces(report, _workspace);
        if (wrong.Count > 0 && !audit.SentBack)
        {
            audit.SentBack = true;
            throw new ToolException($"Not saved yet. These places are not in the project:\n{string.Join('\n', wrong.Take(30))}\nLook each of them up with read_file or search. Correct the file and line, or leave the finding out when you cannot confirm it. Then call write_report again with the whole report.");
        }
        try
        {
            var auditors = Tasks.Skip(_tasksBeforeAudit).ToList();
            var counted = Audit.Counted(_workspace, audit.Scope, auditors.SelectMany(t => t.Files.Seen).Concat(_lookingAt.Seen),
                [.. auditors.Where(t => t.State != State.Done).Select(t => $"The task \"{t.Title}\" did not end well, so its part may be missing here: {Outcome(t.State, t.Report, false) switch { ("failed", var why) => why, var (word, _) => word }}")]);
            Directory.CreateDirectory(Path.GetDirectoryName(audit.Target)!);
            File.WriteAllText(audit.Target, audit.Finished(report, _workspace, wrong, counted));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { throw new ToolException($"The report could not be saved as {audit.Target}: {e.Message} Tell the user, and give the report in your answer instead."); }
        Auditing = null;
        var (high, medium, low) = Audit.Count(report);
        _session.Log("Audit", $"Saved as {audit.Target}: {high} high, {medium} medium, {low} low.");
        _screen.PrintBox("audit", $"{high} high, {medium} medium, {low} low{(wrong.Count > 0 ? $", and {wrong.Count} places that could not be checked" : "")}\n{audit.Target}\n/audit open shows it.", Color.Good);
        OnReport?.Invoke(audit.Target);
        return $"Saved as {audit.Target}. Tell the user in two or three sentences what to repair first. Do not repeat the report.";
    }

    string StartTask(string title, string instructions, string? files, string? roleName, string? after, string? thinking)
    {
        var role = _library.Find("roles", roleName?.Trim() ?? "coder") ?? throw new ToolException($"There is no role \"{roleName}\".");
        if (_permissions.Mode == Mode.Plan && role.Get("tools") != "read") throw new ToolException("Plan mode is on. Only roles that read are possible, such as explorer. Make a plan with save_plan instead.");
        if (_onlyLook && role.Get("tools") != "read") throw new ToolException("Not started: the user asked to only look and to change nothing. That also means no report files. Answer with what you know, or look further yourself or with an explorer.");
        var territory = new Territory(_workspace, files);
        if (territory.IsEmpty && role.Get("tools") != "read") throw new ToolException("Not started: say in \"files\" which files this task will change or test, such as src/login.php, src/api/**. Then no other task gets in its way.");
        WorkItem task = null!;
        var changed = _git.IsRepository && Tasks.All(t => t.IsOver) && ToCommit().Length == 0 ? _git.Uncommitted().Result : null;
        lock (_lock)
        {
            if (changed != null) ChangedBefore = changed;
            var first = System.Text.RegularExpressions.Regex.Matches(after ?? "", @"\d+").Select(m => int.Parse(m.Value)).Where(n => n > 0).Distinct().ToArray();
            if (first.FirstOrDefault(n => _tasks.All(t => t.Id != n)) is var unknown and not 0) throw new ToolException($"There is no task {unknown} to wait for. Start that one first.");
            task = new(_tasks.Count + 1, title, instructions, role, first, _options.ThinkingBudget(role.Name, thinking), new FileSession(_workspace, full => Claim(task, full)), territory);
            if (Double(task) is { } same && ++_refused > 0) throw new ToolException(same.IsOver
                ? $"Not started: task {same.Id} ({same.Title}) just finished this kind of work on the same files. Its report comes as soon as you stop. End your turn now with one sentence, and decide after you have read it."
                : $"Not started: task {same.Id} ({same.Title}) is already {(same.State == State.Running ? "busy with" : "waiting to work on")} {(same.Territory.IsEmpty ? "this" : same.Territory)}. If this is the same work, do nothing: end your turn now with one sentence, and the report will come. If it is more work on the same files, {(same.State == State.Running ? $"use tell_task {same.Id}, or start it with after: {same.Id}" : $"stop task {same.Id} and start one task that does both")}.");
            _tasks.Add(task);
        }
        _screen.Print("", $"task {task.Id} for the {role.Name}: {title}{(task.After.Length > 0 ? $" (after {string.Join(", ", task.After)})" : "")}{(_options.ThinkingOf(role.Name) == "auto" && thinking != null ? $" (thinking: {thinking.Trim()})" : "")}", Color.Task(task.Id));
        _session.Log($"Task {task.Id} ({role.Name})", title);
        Schedule();
        return $"Task {task.Id} is {(task.State == State.Running ? "running" : task.WaitsFor > 0 ? $"waiting for task {task.WaitsFor}, and starts by itself after that" : "waiting for its turn")}.";
    }

    /// <summary>An earlier task that this one seems to repeat: the same role, on the same files, and its report was not read yet. Some models start the same work again and again.</summary>
    WorkItem? Double(WorkItem task)
    {
        // What it says it comes after, also by way of others, is a next step and no repetition.
        HashSet<int> before = [.. task.After];
        foreach (var earlier in Enumerable.Reverse(_tasks)) if (before.Contains(earlier.Id)) before.UnionWith(earlier.After);
        return _tasks.FirstOrDefault(t => !(t.IsOver && t.Reported) && !t.Cancel.IsCancellationRequested && t.Role.Name == task.Role.Name
            && (t.Meets(task) || t.Title.Equals(task.Title, StringComparison.OrdinalIgnoreCase) || task.Territory.IsEmpty && t.Territory.IsEmpty && ReadsTheSame(t, task))
            // One step may wait behind the one that runs. More of them pile up.
            && (!before.Contains(t.Id) || t.State == State.Waiting));
    }

    /// <summary>Two tasks that only look: whether they are about the same files, in nearly the same words.</summary>
    static bool ReadsTheSame(WorkItem one, WorkItem other) => IsSameReading(one.Title, one.Instructions, other.Title, other.Instructions);

    internal static bool IsSameReading(string title, string instructions, string otherTitle, string otherInstructions)
    {
        static HashSet<string> Names(string text) => [.. System.Text.RegularExpressions.Regex.Matches(text, @"[\w\-]+\.[a-zA-Z]\w{0,5}\b").Select(m => m.Value.ToLowerInvariant())];
        // The title says what it is about; the instructions often name others in passing.
        var (a, b) = (Names(title), Names(otherTitle));
        if (a.Count == 0 || b.Count == 0) (a, b) = (Names(title + " " + instructions), Names(otherTitle + " " + otherInstructions));
        return a.Count > 0 && a.SetEquals(b) && WorkPlan.Alike(title, otherTitle);
    }

    /// <summary>Gives a file to a task that wants to change it, unless another running task has it.</summary>
    void Claim(WorkItem task, string full)
    {
        var name = _workspace.Relative(full);
        lock (_lock)
        {
            if (_tasks.FirstOrDefault(t => t != task && t.State == State.Running && t.CanWrite && t.Territory.Covers(name)) is { } owner)
                throw new ToolException($"{name} belongs to task {owner.Id} ({owner.Title}), which is working now. Leave it alone, also with commands. Do the rest of your task, and say in your report what should change in it.");
            if (!task.Territory.Covers(name)) task.Territory.Add(name);
        }
    }

    /// <summary>Starts every task that can start now.</summary>
    void Schedule()
    {
        // Said after the lock is given back: the screen may be waiting for that lock, while it holds the one that printing needs.
        List<(string Task, string Text)> said = [];
        lock (_lock)
        {
            // Again when something was given up, as others may have waited for that.
            for (var again = true; again;)
            {
                again = false;
                foreach (var task in _tasks.Where(t => t.State == State.Waiting))
                {
                    var before = _tasks.Where(t => task.After.Contains(t.Id)).ToArray();
                    if (before.FirstOrDefault(t => t.State is State.Failed or State.Stopped) is { } broken)
                    {
                        (task.Report, task.State) = ($"Not started, because task {broken.Id} did not succeed.", State.Failed);
                        said.Add(($"{task.Id}", task.Report));
                        again = true;
                        continue;
                    }
                    // Also behind an earlier task that still waits, so that nobody is passed over.
                    var first = before.FirstOrDefault(t => !t.IsOver) ?? _tasks.FirstOrDefault(t => t != task && !t.IsOver && (t.State == State.Running || t.Id < task.Id) && t.Meets(task));
                    task.WaitsFor = first?.Id ?? 0;
                    if (first != null || !HasRoom(task) || !_freeLanes.TryPop(out var lane)) continue;
                    task.State = State.Running;
                    _ = Task.Run(() => Work(task, lane, before));
                }
            }
            if (_tasks.All(t => t.IsOver) && _tasks.Any(t => !t.Reported)) Post("");
        }
        foreach (var (task, text) in said) _screen.Print(task, text, Color.Error);
    }

    /// <summary>Whether one more can work. On the graphics card they share the context, and online everybody has a full one.</summary>
    bool HasRoom(WorkItem task) => _seats.IsOnline(task.Role.Name) || _seats.Engine is { } engine
        && _tasks.Count(t => t.State == State.Running && !_seats.IsOnline(t.Role.Name)) < MostAtOnce(_options, engine.ContextSize);

    async Task Work(WorkItem task, int lane, WorkItem[] before)
    {
        task.Clock.Start();
        var seat = _seats.For(task.Role.Name, lane);
        void Report(string text)
        {
            if (text.StartsWith("plan:\n")) _screen.PrintBox($"{task.Id} · plan", text[6..], Color.Task(task.Id), level: 1);
            else _screen.Print($"{task.Id}", text, Color.Task(task.Id), 1);
        }
        void Detail(string text)
        {
            var lines = Shell.Shorten(text, 4000).Split('\n');
            List<(string, string)> shown = [.. lines.Take(40).Select(line => (line, line.StartsWith("+ ") ? Color.Good : line.StartsWith("- ") ? Color.Error : Color.Dim))];
            if (lines.Length > 40) shown.Add(($"… {lines.Length - 40} more lines, Tab shows them all", Color.Dim));
            _screen.PrintLines($"{task.Id}", shown, 2);
        }
        try
        {
            await Docker.Known(task.Cancel.Token);
            var box = task.Toolbox = new Toolbox(task.Files, _permissions, _options, _library, _memory, _style, _git, _changelog, _map, _screen, $"Task {task.Id}", Report, Detail);
            var practices = _library.PracticesIn(task.Instructions + " " + task.Title);
            // On the graphics card the others follow when it touches such a file. Online there is room for them from the beginning.
            if (seat.IsOnline) practices = [.. practices.Concat(PracticesOfProject()).DistinctBy(p => p.Name)];
            box.AlreadyKnows(practices);
            var assignment = task.Instructions + string.Concat(before.Select(b => $"\n\nReport of task {b.Id} ({b.Title}), which came before yours:\n{b.Report}\nChanged files: {string.Join(", ", b.Files.Changed)}"));
            // Said once more at the end, where the model pays the most attention.
            var wishes = _memory.Describe() + string.Concat(practices.Select(p => _style.Rules(p.Name)));
            if (wishes != "") assignment += $"\n\n{wishes}";
            if (StarterOf(task) is { } starter)
                try
                {
                    var told = await box.Begin(starter, task.Cancel.Token);
                    // In the words of the user, and not with the files and folders that the coordinator thought up before these were there.
                    assignment = $"""
                        The user asked for this:
                        {_looking.UserSaid}

                        The app has put a tested, working beginning into the project already: {starter.Name}, {starter.Get("description")}. {told}

                        Your task: change these files with edit_file, in small steps, until they are what the user asked for. Everything that is not mentioned stays as it is, as it works. Make no other files and folders for the same thing. Run the test after every change. Say in your report how it is started, what was there already, and what you changed.{(wishes == "" ? "" : $"\n\n{wishes}")}
                        """;
                }
                catch (ToolException) { /* the user does not want these files, so it begins from nothing */ }
            var checkedItself = false;
            string? WhatIsLeft(Toolbox box)
            {
                CleanUp(box);
                // Small models like to call it done too early.
                if (box.OpenSteps != "") return $"Your plan still has open steps:\n{box.OpenSteps}\nDo them now, or update the plan: [x] if they are done, or [-] with the step, a | and the reason if they are not needed after all.";
                if (_options.SelfCheck && !checkedItself && task.Files.Changed.Any())
                {
                    checkedItself = true;
                    return $"""
                        Before you finish, check your own work like a strict colleague. This was the assignment:

                        {assignment}

                        These are the files as they are now:
                        {box.Results()}
                        Go through the assignment and every wish of the user one by one, and compare them with what the files really say. Follow the code with a few ordinary and a few unusual inputs, and see whether the result is right.
                        Repair everything that is wrong with edit_file and test again. When all is well, give your final report.
                        """;
                }
                if (box.Unwanted() is { Length: > 0 } unwanted) return unwanted;
                if (box.NeedsChangelog && !box.Unchecked.Any(NeedsTest)) return "The user wants every change in the changelog. Use add_to_changelog now, once for every change that a user of the project notices. Then give your final report.";
                return box.Unchecked.Any(NeedsTest) ? $"You changed {string.Join(", ", box.Unchecked)} and have not run anything since. Build, test or try it now, and repair what is wrong. If that is really impossible here, say why and finish." : null;
            }
            // Who may only look, gets of the servers only what they say changes nothing.
            var (own, hidden) = box.For($"{task.Title}\n{task.Instructions}", task.CanWrite);
            if (hidden.Count > 0) assignment += $"\n\n(Not needed for this task, so not among your functions: {string.Join(", ", hidden)}. If you turn out to need one, say so in your report.)";
            List<Tool> tools = [.. own, .. McpTools($"Task {task.Id}", $"{task.Id}", Color.Task(task.Id), onlyLooking: !task.CanWrite)];
            var progress = new Progress();
            task.Agent = new Agent(seat, WorkerInstructions(task, practices), tools, task.Activity)
            {
                Thinking = task.ThinkingBudget > 0, ThinkingBudget = task.ThinkingBudget, MaxSteps = _options.MaxSteps, Assignment = assignment, AfterStep = step => progress.After(step, box.Plan.Count(p => p.IsOver)),
                Compression = _options.Compression, CompressAt = seat.CompressAt(_options),
                Temperature = float.TryParse(task.Role.Get("temperature"), System.Globalization.CultureInfo.InvariantCulture, out var temperature) ? temperature : null,
                OnNotice = Report,
                BeforeFinish = _ => WhatIsLeft(box),
            };
            task.Report = await task.Agent.Run(assignment, task.Cancel.Token);
            if (task.Agent.Unheard is { Length: > 0 } late) task.Report += $"\n\n(This came too late for the worker, so it was not done: {late})";
            task.State = State.Done;
        }
        catch (OperationCanceledException) { (task.Report, task.State) = ("Stopped by the user before it was finished.", State.Stopped); }
        catch (Exception e) { (task.Report, task.State) = ($"Failed: {e.Message}", State.Failed); }
        task.Clock.Stop();
        try
        {
            if (task.Toolbox != null) CleanUp(task.Toolbox);
            if (task.Agent != null) _session.SaveLog(task.Id, task.Agent.Log);
            await seat.Clear();   // gives its context to the others
            var changed = task.Files.Changed.ToList();
            var (word, why) = Outcome(task.State, task.Report, changed.Count > 0);
            _screen.PrintBox($"{task.Id} · {word} in {task.Clock.Elapsed:m\\:ss}", $"{task.Title}{(why == "" ? "" : $"\n{why}")}{(changed.Count > 0 ? $"\nchanged: {string.Join(", ", changed)}" : "")}", task.State == State.Done ? Color.Good : word == "stopped early" ? Color.Warning : Color.Error);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { Report($"Something could not be kept of this task: {e.Message}"); }
        finally
        {
            // Whatever happened: without this, others would wait for ever.
            lock (_lock) _freeLanes.Push(lane);
            if (!_closing.IsCancellationRequested) Schedule();
        }

        void CleanUp(Toolbox box)
        {
            try { box.CleanUp(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Report($"Could not remove a temporary file: {e.Message}"); }
        }
    }

    /// <summary>How a task ended, in words for the user, and why when it did not end well.</summary>
    internal static (string Word, string Why) Outcome(State state, string report, bool changed)
    {
        if (state != State.Failed) return (state.ToString().ToLowerInvariant(), "");
        var why = Shell.Shorten(report.StartsWith("Failed: ") ? report[8..].Split('\n')[0] : report.Split('\n')[0], 300);
        // Stopped by aic after it had made something. That is often complete, so it is no plain failure.
        return changed && System.Text.RegularExpressions.Regex.IsMatch(why, "^It (got stuck|did not finish)") ? ("stopped early", $"{why.Replace(" Its own report:", "")} What it made is kept: look whether it is complete.") : ("failed", why);
    }

    /// <summary>In a large project: what the rest leans on.</summary>
    string Core() => _map.Core(25) is { Length: > 0 } core ? $"\n\nUsed the most in this project (find_code tells more):\n{core}" : "";

    // Style sheets and texts cannot be run, and neither can code without its program.
    static bool NeedsTest(string file) => !(file.EndsWith(".php", StringComparison.OrdinalIgnoreCase) && Shell.Find("php") == null) && Path.GetExtension(file).ToLowerInvariant() is not (".md" or ".txt" or ".css" or ".scss" or ".html" or ".json" or ".xml" or ".svg" or ".yml" or ".yaml" or ".gitignore" or ".editorconfig" or "");

    string WorkerInstructions(WorkItem task, List<Document> practices) => $"""
        {task.Role.Text}

        # Your surroundings
        - Windows 11. Commands run in {(Shell.Program.EndsWith("pwsh.exe", StringComparison.OrdinalIgnoreCase) ? "PowerShell 7" : "Windows PowerShell 5.1, which has no && and no ternary operator")}, in the project folder {_workspace.Root}. All paths are relative to it.
        - {Surroundings} Do not install anything yourself, and do not look for programs elsewhere on this PC.
        - Others may be working in the same project at the same time. Only change the files that belong to your task{(task.Territory.IsEmpty ? "" : $": {task.Territory}")}. {string.Concat(Tasks.Where(t => t != task && t.State == State.Running && t.CanWrite).Select(t => $"Task {t.Id} ({t.Title}) has {t.Territory} now. "))}If a build fails because of a file that is not yours, wait a moment and try again; do not repair it.
        - {(_git.IsRepository ? "This is a git repository. Use look_in_git to see why code is the way it is, or what changed. Do not commit, switch branches or throw changes away; the user does that." : "This project has no git repository.")}
        - Today is {DateTime.Now:d MMMM yyyy}.

        {_memory.Describe()}
        {_library.ProjectRules()}
        {_library.SkillList()}
        # Best practices
        The wishes of the user go first, then the style of the project, then these.

        {string.Join("\n\n", practices.Select(p => p.Text + _style.Rules(p.Name)))}

        # The project
        {_workspace.Overview(Math.Clamp(_seats.ContextOf(task.Role.Name) / 1000, 20, 150))}{Core()}
        """;

    /// <summary>A tested beginning for this task, as long as nothing of it is in the project yet.</summary>
    Document? StarterOf(WorkItem task) => task.CanWrite && _library.StarterFor(_looking.UserSaid) is { } starter
        && _workspace.Files().Take(10).Count() < 10 && !Directory.GetFiles(starter.Folder).Any(f => _workspace.Files(Path.GetFileName(f)).Any()) ? starter : null;

    /// <summary>What can be used on this PC. Known to the app, so nobody has to look for it.</summary>
    static string Surroundings => $"Installed: {string.Join(", ", Known.Where(p => Shell.Find(p) != null))}. Not installed: {string.Join(", ", Known.Where(p => Shell.Find(p) == null))}. {(Docker.Advice is { Length: > 0 } docker ? docker : "Docker cannot be used now.")}";

    static readonly string[] Known = ["dotnet", "php", "composer", "node", "npm", "python", "git"];

    IEnumerable<Tool> McpTools(string who, string tag, string color, bool onlyLooking) => _servers.SelectMany(server => server.Tools.Where(tool => !onlyLooking || server.OnlyLooks(tool)).Select(tool => new Tool(tool, async (a, cancel) =>
    {
        await _permissions.Demand(who, "mcp", $"{tool.Name} {Shell.Shorten(string.Join(", ", a.All.Select(p => $"{p.Key}: {p.Value}")), 300)}", cancel);
        _screen.Print(tag, tool.Name, color, 1);
        return await server.Call(tool, a.All, cancel);
    })));

    /// <summary>What the coordinator has to know about the servers: otherwise it never gives out work that needs them.</summary>
    string McpAdvice()
    {
        var servers = _servers.Where(s => s.Tools.Count > 0).ToList();
        if (servers.Count == 0) return "";
        var own = servers.SelectMany(s => s.Tools.Where(s.OnlyLooks)).Any();
        return "- Extra tools from MCP servers that the user connected: " + string.Join("; ", servers.Select(s => $"{s.Name} ({Shell.Shorten(string.Join(", ", s.Tools.Select(t => t.Name)), 400)})"))
            + $". Workers of the coder and tester roles have all of them, so say in the instructions which one to use.{(own ? " The ones that only look are yours too, and those of the workers that only read." : " You cannot use them yourself.")}\n";
    }

    /// <summary>Whether the user said that nothing may be changed. Small models forget that halfway, so the program holds them to it.</summary>
    internal static bool AsksToOnlyLook(string text) => OnlyLook().IsMatch(text);

    // Only when it is about everything: "do not change the header" is part of an ordinary assignment.
    [System.Text.RegularExpressions.GeneratedRegex(@"\b(only|just) look(ing)?\b(?! (like|as|good|nice|better))|\b((change|modify|edit|touch) nothing|(do not|don'?t|without|not) (chang|modify|edit|touch)\w* (anything|any files?|any code|files|the code))\s*($|[.,;:!?)\n]|and\b|but\b)|\bkig (kun|bare)\b|\b(bare|kun) kig\w*\b|\b(ændr|ret) (intet|ikke noget)\s*($|[.,;:!?)\n])|\buden at (ændre|rette) (noget|filer)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex OnlyLook();
    volatile bool _onlyLook;

    static string WithoutMarks(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"^\s*\[(mode|git|busy|(plan|build|auto)( mode)?)\b[^\]\n]*\] ?", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Multiline);

    /// <summary>True for an answer that promises work or asks for a go-ahead, instead of doing it.</summary>
    public static bool OnlyAnnounces(string answer) => System.Text.RegularExpressions.Regex.IsMatch(answer,
        @"\bplan mode\b|^#+ *(the |my )?plan\b|\b(please )?confirm\b|\b(shall|should|may|can) i (start|begin|proceed|go ahead|continue)\b|\bi('ll| will) (now )?(start|begin|run|create|launch|give)\b|\blet me (start|create)\b|\bdo you want me to\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Multiline);

    /// <summary>Something the user says to the coordinator.</summary>
    public void Say(string text)
    {
        _session.Log("User", text);
        if (_options.LearnPreferences) _ = Learn(text);
        _onlyLook = AsksToOnlyLook(text);
        _looking.UserSaid = text;
        Post(text);
    }

    async Task Learn(string text)
    {
        try { foreach (var learned in await _notes.Listen(text, _closing.Token)) _screen.Print("", $"learned: {learned}  (/memory to change)", Color.Memory); }
        catch (Exception e) when (e is OperationCanceledException or InvalidOperationException) { /* the next message is another chance */ }
    }

    void Post(string text)
    {
        Interlocked.Increment(ref _pending);
        if (!_inbox.Writer.TryWrite(text)) Interlocked.Decrement(ref _pending);
    }

    async Task Listen()
    {
        try
        {
            await foreach (var first in _inbox.Reader.ReadAllAsync(_closing.Token))
            {
                var messages = new List<string> { first };
                var count = 1;
                while (_inbox.Reader.TryRead(out var more)) { messages.Add(more); count++; }
                CoordinatorBusy = true;
                Interlocked.Add(ref _pending, -count);
                try { await Answer(string.Join("\n\n", messages.Where(m => m != ""))); }
                // The next message has to be heard, whatever went wrong with this one.
                catch (Exception e) when (e is not OperationCanceledException || !_closing.IsCancellationRequested) { CoordinatorFailed = true; _screen.Print("", $"This message could not be answered: {e.Message}", Color.Error); }
                finally { CoordinatorBusy = false; Activity.Doing = ""; }
            }
        }
        catch (OperationCanceledException) { /* closing */ }
    }

    async Task Answer(string said)
    {
        WorkItem[] news, busy;
        lock (_lock)
        {
            news = [.. _tasks.Where(t => t.IsOver && !t.Reported)];
            busy = [.. _tasks.Where(t => !t.IsOver)];
            foreach (var task in news) task.Reported = true;
        }
        if (said == "" && news.Length == 0) return;
        var message = new StringBuilder($"[Mode: {_permissions.Mode switch { Mode.Plan => "plan, so only study and plan", var m when _onlyLook => $"{m.ToString().ToLowerInvariant()}, but the user wants you to only look: find it out, answer yourself, and change nothing", var m => $"{m.ToString().ToLowerInvariant()}, so start the work at once" }}]");
        if (await _git.Summary() is var git && git != _lastGit) message.Append(' ').Append(_lastGit = git);
        // Told once, and again when Docker was started in the meantime.
        if (Surroundings is var here && here != _lastSurroundings) message.Append($"\n[This PC: {_lastSurroundings = here} Never start a task to find this out.]\n");
        if (busy.Length > 0) message.Append($" [Busy: {string.Join("; ", busy.Select(t => $"task {t.Id}, {t.Title}{(t.Territory.IsEmpty ? "" : $" ({t.Territory})")}"))}]");
        foreach (var task in news)
        {
            message.Append($"\n\nReport of task {task.Id} ({task.Title}): {task.State}\n{Shell.Shorten(task.Report, ReportRoom(_seats.ContextOf("coordinator"), news.Length))}{(task.State == State.Failed ? "\n(This task did not end well. Say that to the user first, and why. What the worker says about its own work was not checked: look at the changed files before you call something done.)" : "")}\nChanged files: {(task.Files.Changed.Any() ? string.Join(", ", task.Files.Changed) : "none")}");
            _session.Log($"Report of task {task.Id}: {task.State}", Shell.Shorten(task.Report, 12000));
        }
        // Behind the rest, and never by changing what it read at the start: that would cost the whole conversation again.
        if (_seats.IsOnline("coordinator") && StyleRules() is var style && style != _toldStyle) message.Append($"\n\n[The user changed the style for code. From now on only this counts:\n{(_toldStyle = style) switch { "" => "no rules of their own", var rules_ => rules_ }}]");
        // The coordinator read the rules when it started, so new ones have to be told.
        if (_library.RulesFile() is { } rules && news.Any(t => t.Files.Changed.Contains(rules, StringComparer.OrdinalIgnoreCase))) message.Append($"\n\n{rules} was changed. From now on this counts:\n{_library.ProjectRules()}");
        message.Append(said != "" ? $"\n\nThe user says:\n{said}" : "\n\nTell the user the outcome.");
        using var answering = _answering = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        // After a report there is nothing to start, so only a message from the user counts.
        (_tasksBefore, _reminded, _refused) = (Tasks.Length, said == "", 0);
        try
        {
            var answer = await _coordinator.Run(message.ToString(), answering.Token);
            if (WithoutMarks(answer) is { Length: > 0 } clean) _session.Log("Assistant", clean);
        }
        catch (OperationCanceledException) { _screen.Print("", "(interrupted)", Color.Dim); }
        catch (Exception e) { CoordinatorFailed = true; _screen.Print("", $"The coordinator got stuck: {e.Message}", Color.Error); }
        finally { _answering = null; }
    }

    /// <summary>Interrupts the coordinator. Workers go on.</summary>
    public bool Interrupt()
    {
        if (_answering is not { } answering) return false;
        try { answering.Cancel(); return true; } catch (ObjectDisposedException) { return false; }
    }

    public bool Tell(int id, string message)
    {
        if (Tasks.FirstOrDefault(t => t.Id == id) is not { State: State.Running, Agent: { } agent }) return false;
        agent.Tell(message);
        return true;
    }

    public bool Stop(int id)
    {
        if (Tasks.FirstOrDefault(t => t.Id == id) is not { IsOver: false } task) return false;
        lock (_lock) if (task.State == State.Waiting) (task.Report, task.State) = ("Stopped by the user before it started.", State.Stopped);
        task.Cancel.Cancel();
        Schedule();
        return true;
    }

    public async Task Compact() => await _coordinator.Shrink(_closing.Token);

    public void Dispose()
    {
        _closing.Cancel();
        if (_side.IsValueCreated) _side.Value.Dispose();
        foreach (var task in Tasks.Where(t => !t.IsOver)) task.Cancel.Cancel();
        _inbox.Writer.TryComplete();
        try { _loop.Wait(3000); } catch (AggregateException) { }
        // Give the workers a moment to stop their commands properly.
        SpinWait.SpinUntil(() => Tasks.All(t => t.IsOver || t.State == State.Waiting), 3000);
    }
}
