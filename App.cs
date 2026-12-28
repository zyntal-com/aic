using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using AiCoding.Agents;
using AiCoding.Engine;
using AiCoding.Memory;
using AiCoding.Online;
using AiCoding.Ui;

namespace AiCoding;

/// <summary>Ties everything together: loads the model, reads what the user types and carries out the commands.</summary>
sealed partial class App : IDisposable
{
    record Command(string Name, string Hint, string Description, Func<string, Task> Run, Func<IEnumerable<Suggestion>>? Values = null);

    readonly Options _options;
    readonly Workspace _workspace;
    readonly Library _library;
    readonly LongTermMemory _memory;
    readonly StyleGuide _style;
    readonly Git _git;
    readonly CodeMap _map;
    readonly Permissions _permissions;
    readonly Models _models;
    readonly Downloads _downloads;
    readonly SystemStats? _stats;
    readonly Screen _screen;
    readonly List<McpConnection> _servers = [];
    readonly List<Command> _commands;
    readonly SessionStore _sessions;
    Session _session;
    ModelEngine? _engine;
    Team? _team;
    string _shellOutput = "";
    bool _leaving;
    (long At, List<string> Files) _fileList;
    int _listing;

    /// <summary>Something to say at the start.</summary>
    public string News { get; init; } = "";

    public App(Options options, string folder, bool interactive)
    {
        _options = options;
        _workspace = new Workspace(folder);
        _library = new Library(_workspace);
        _memory = new LongTermMemory(_workspace);
        _style = new StyleGuide(_workspace);
        _git = new Git(_workspace);
        _map = new CodeMap(_workspace, options);
        _models = new Models(options);
        _downloads = new Downloads(options) { OnChange = DownloadChanged };
        _downloads.FindUnfinished();
        _sessions = new SessionStore(_workspace, options);
        _session = _sessions.Start();
        _access = new(options, _session.Store);
        _screen = new Screen(interactive) { Tasks = TaskLines, Status = StatusLine, Mode = ModeLine, Header = Header, Suggest = Suggest, Pages = Pages, OnTyped = Remember };
        _ledger = new(options, interactive ? async (question, cancel) => await _screen.Ask(question, cancel) != Answer.No : null);
        _online = new(options, _access, _ledger);
        _permissions = new Permissions(options, _screen.Ask, _screen.Interactive, () => _git.IsPlain);
        _screen.OnEscape = () => { if (_userCommand is { } mine) { try { mine.Cancel(); } catch (ObjectDisposedException) { } return; } if (_team?.Interrupt() != true && _team?.Tasks.Any(t => !t.IsOver) == true) Say("Workers go on. Use /stop to stop them.", Color.Dim); };
        _screen.OnSwitchMode = () => _permissions.Mode = (Mode)(((int)_permissions.Mode + 1) % 3);
        _commands = Commands();
        Theme.Use(options.Theme);
        Theme.Animated = options.Animations;
        // With only a question to ask, there is nobody to look at it.
        if (options.Splash) _screen.ShowSplash(() => _models.Find(options.Model) is { } file ? $"loading {file.Name}" : "one moment");
        ApplyLook();
        if (_screen.Interactive) _stats = new SystemStats(options, [_workspace.Root, _downloads.Folder], text => _screen.PrintBox("almost full", text, Color.Error));
    }

    void Remember(string typed)
    {
        try { _sessions.Remember(typed); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say($"This could not be kept for the up arrow: {e.Message}", Color.Warning); }
    }

    void ApplyLook()
    {
        Theme.Use(_options.Theme);
        Theme.Animated = _options.Animations;
        _screen.Fixed = _options.Layout != "flowing";
        _screen.Level = _options.Output switch { "quiet" => 0, "detailed" => 2, _ => 1 };
    }

    /// <summary>The coordinator and all tasks, for Tab.</summary>
    List<Page> Pages()
    {
        if (_team is not { } team) return [];
        return [new("coordinator", "coordinator", Color.Accent, () => [($"{(team.CoordinatorBusy ? Theme.Frame(Environment.TickCount64 / 1000.0) + " " + team.Activity.Doing : "listening")}", team.CoordinatorBusy ? Color.Busy : Color.Dim)], team.Coordinator.Recent, Ask),
            .. team.Tasks.Reverse().Select(t => new Page($"{t.Id}", $"{(t.State switch { State.Done => "✓", State.Running => "●", State.Waiting => "○", _ => "✗" })} {t.Id} {t.Title}", Color.Task(t.Id),
                () => Head(t), () => t.Agent?.Recent() ?? (0, () => "\n── asked ──\n" + t.Instructions, ""), text => { if (!team.Tell(t.Id, text)) Say($"Task {t.Id} is over, so it does not hear this: {text}", Color.Warning); }))];

        static IEnumerable<(string, string)> Head(WorkItem t)
        {
            yield return ($"{(t.State == State.Running ? Theme.Frame(Environment.TickCount64 / 1000.0) + " " + t.Activity.Doing : t.State.ToString().ToLowerInvariant())} · {t.Role.Name} · step {t.Activity.Steps} · {Time(t.Clock.Elapsed)} · {(t.Activity.Seat?.Length ?? 0) / 1000.0:F1}k context{(t.Activity.Seat?.Speed > 0 ? $" · {t.Activity.Seat.Speed:F0} t/s" : "")}{(t.Files.Changed.Any() ? $" · changed {string.Join(", ", t.Files.Changed)}" : "")}", t.State == State.Running ? Color.Busy : Color.Dim);
            var plan = t.Toolbox?.Plan ?? [];
            var current = plan.ToList().FindIndex(p => !p.IsOver);
            for (var i = 0; i < plan.Count; i++) yield return ($"  {plan[i].Mark(i == current)} {i + 1}. {plan[i].Shown}", plan[i].IsOver ? Color.Dim : i == current ? Color.Task(t.Id) : Color.Text);
        }
    }

    void Say(string text, string color = Color.Text) => _screen.Print("", text, color);

    // ---- Starting ----

    async Task Load()
    {
        // First what may be refused or missing, so that a model that works is not given up for it.
        var online = await PrepareOnline();
        ModelFile? file = null;
        if (!Catalog.IsOnline(_options.Model))
        {
            file = _models.Find(_options.Model);
            if (file == null)
            {
                if (_models.All() is not [var first, ..]) throw new InvalidOperationException("No model was found. Start aic without -p once: it helps you to get one. Or add your folder with models to modelFolders in options.json.");
                if (_options.Model != "") Say($"The model \"{_options.Model}\" was not found.", Color.Warning);
                file = first;
            }
        }
        var before = _unloaded = _team ?? _unloaded;
        _team?.Dispose();
        (_team, _seats) = (null, null);
        // Only the online models changed: what is on the graphics card can stay.
        var stays = file != null && _engine?.File.Path == file.Path && Needs.IsSameEngine(_loaded);
        if (!stays)
        {
            _engine?.Dispose();
            _engine = null;
        }
        if (file != null && !stays)
        {
            Say($"Loading {file.Name} ({file.SizeGb:F1} GB)...", Color.Dim);
            var clock = Stopwatch.StartNew();
            _loading = true;
            try { _engine = await Task.Run(() => new ModelEngine(file, _options, Team.LanesFor(_options))); }
            finally { _loading = false; }
            Say($"Ready in {clock.Elapsed.TotalSeconds:F0} s: {_engine.ContextSize / 1024}k context, {_engine.VramGb:F1} GB of graphics memory, on {_engine.Device}.", Color.Dim);
            foreach (var warning in Warnings(_engine, _options)) Say(warning, Color.Warning);
        }
        _seats = new(_options, _engine, _online, online);
        if (stays) await _seats.Clear();
        _unloaded = null;
        _team = NewTeam(before);
        (_loaded, _rolesBefore) = (Needs, new(_options.ModelPerRole));
        foreach (var model in online.Values)
            Say($"{model.Name}: {(_access.GoesTo(model.Service) is { Length: > 0 } place ? $"online, at {place}" : $"on this PC, at {_access.Server}")}{(model.PriceNow(0, DateOnly.FromDateTime(DateTime.Now)) is { } price ? $". A million tokens cost ${price.Input:0.##} to read and ${price.Output:0.##} to write; aic asks at ${_options.SpendingLimit:0.##}" : "")}.", Color.Dim);
        if (online.Count > 0) Say($"Works with: {WhoUsesWhat()}.", Color.Dim);
    }

    // Tasks of the team before stay, so that they can still be undone and committed.
    Team NewTeam(Team? before) => new(_seats!, _options, _workspace, _library, _memory, _style, _git, _permissions, _session, _screen, _servers, _map, before);

    /// <summary>The team, for what needs one. Without a model there is none.</summary>
    Team Working => _team ?? throw new InvalidOperationException("There is no model loaded. Choose one with /model, or change /settings.");

    /// <summary>What the model was loaded with. When this changes, it has to be loaded again.</summary>
    /// <param name="Roles">The online models per role, and the address of the own server.</param>
    sealed record Loaded(string Model, int Context, string Precision, int Step, int Tasks, int InNormalMemory, double Temperature, string ToolCalls, string Roles)
    {
        public bool IsSameEngine(Loaded? other) => other != null && this with { Roles = "" } == other with { Roles = "" };
    }

    Loaded Needs => new(_options.Model, _options.ContextSize, _options.ContextPrecision, _options.ReadStep, _options.ParallelTasks, _options.InNormalMemory, _options.Temperature, _options.ToolCalls,
        $"{System.Text.Json.JsonSerializer.Serialize(_options.ModelPerRole)}{_options.OnlineEffort}|{_options.OnlineServer}");
    Loaded? _loaded;
    Dictionary<string, string> _rolesBefore = [];

    public static IEnumerable<string> Warnings(ModelEngine engine, Options options)
    {
        if (engine.ContextSize < options.ContextSize) yield return $"This model only supports {engine.TrainedContext / 1024}k of context, less than the {options.ContextSize / 1024}k you want.";
        if (Team.MostAtOnce(options, engine.ContextSize) is var most && most < options.ParallelTasks) yield return $"With {engine.ContextSize / 1024}k of context, {(most == 1 ? "one coding agent works" : $"{most} coding agents work")} at a time instead of {options.ParallelTasks}, so that each has enough room. The other tasks wait for their turn.";
        if (engine.VramGb > options.MaxVramGb) yield return $"This is more than your limit of {options.MaxVramGb} GB. Choose a smaller version of this model, or a smaller context in /settings.";
        if (options.InNormalMemory > 0) yield return $"{options.InNormalMemory}% of the model is in normal memory, so it is slower. With 0 at \"Part in normal memory\" in /settings everything is on the graphics card.";
        if (engine.FreeVramGb > 0 && engine.VramGb > engine.FreeVramGb) yield return $"Only {engine.FreeVramGb:F1} GB was free, so a part went to normal memory and it will be slow. Close other programs that use the graphics card.";
    }

    /// <summary>All at the same time: one that is slow or broken does not keep the others waiting.</summary>
    async Task ConnectServers()
    {
        var opened = await Task.WhenAll(_options.McpServers.Where(s => s.Value.Enabled).Select(async s =>
        {
            try
            {
                var connection = await McpConnection.Open(s.Key, s.Value, _workspace.Root, CancellationToken.None);
                Say($"MCP server {s.Key}: {connection.Tools.Count} tools.", Color.Dim);
                return connection;
            }
            // Whatever a program of somebody else does wrong: the app starts without it.
            catch (Exception e) when (e is not OutOfMemoryException) { Say($"MCP server {s.Key} does not work: {e.Message}", Color.Warning); return null; }
        }));
        _servers.AddRange(opened.OfType<McpConnection>());
    }

    /// <summary>Shows the servers, or starts them again: one that stopped, or one that was switched on in the settings.</summary>
    async Task Mcp(string what)
    {
        if (what.Trim().ToLowerInvariant() is "reload" or "restart")
        {
            if (_team != null && !_team.IsIdle) { Say("Wait until everything is finished.", Color.Warning); return; }
            foreach (var server in _servers) server.Dispose();
            _servers.Clear();
            await ConnectServers();
            if (_team != null && _seats != null)
            {
                // The team knows its tools from the beginning, so it begins again, with what was said so far.
                _team.Dispose();
                await _seats.Clear();
                _team = NewTeam(_team);
            }
        }
        if (_servers.Count == 0) Say(_options.McpServers.Count == 0 ? "No MCP servers. Add one under Tools in /settings." : "No MCP server works now. /mcp reload tries again.", Color.Dim);
        else _screen.PrintBox("mcp", string.Join('\n', _servers.Select(s => $"{s.Name}: {(s.Tools.Count == 0 ? "no tools" : string.Join(", ", s.Tools.Select(t => t.Name[(t.Name.IndexOf('_') + 1)..] + (s.OnlyLooks(t) ? "" : "*"))))}")) + "\n* only for workers that may change things. /mcp reload starts them again.", Color.Accent);
    }

    /// <param name="goOn">Go on with the last conversation in this folder.</param>
    /// <param name="name">Or with the one of this name.</param>
    public async Task<int> Run(bool goOn = false, string? name = null)
    {
        _screen.LoadHistory(_sessions.History());
        // In the fixed layout the header already says all this.
        if (!_screen.Fixed) _screen.PrintPainted([.. Welcome(), "", Keys], Color.Accent);
        if (_options.Problem != "") Say(_options.Problem, Color.Warning);
        if (News != "") Say(News, Color.Dim);
        // Made ready while the model loads. It says so when it is of no use in this project.
        if (_map.IsOn) InBackground(() => { if (!_map.Works) Say(_map.Problem, Color.Dim); return Task.CompletedTask; });
        await ConnectServers();
        if (_models.All().Count == 0 && !Catalog.IsOnline(_options.Model))
        {
            await _screen.EndSplash();
            if (!await FirstModel()) return 0;
        }
        // A setting that does not work must not close the door to the settings.
        try
        {
            if (_options.LoadModelAtStart) await Load();
            else
            {
                await _screen.EndSplash();
                await ModelAtStart();
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Say($"The model could not be loaded: {e.Message}\nChoose another one with /model, or a smaller context in /settings.", Color.Error); }
        await _screen.EndSplash();
        _ = LookForUpdate();
        Say(_library.RulesFile() is { } rules ? $"Following {rules}." : "This project has no AGENTS.md yet. /init studies the project and writes one, which is then always read, and a README.md.", Color.Dim);
        if (_team != null && (name == null ? _sessions.All().FirstOrDefault() : _sessions.All().FirstOrDefault(s => s.Name == name)) is { } last)
        {
            if (goOn || _options.ResumeAtStart) await GoOn(last);
            else Say($"Last time here, {When(last.Changed)}: \"{Cut(last.Summary().Title, 70)}\". /resume picks it up again.", Color.Dim);
        }
        else if (goOn && _team != null) Say("There is no earlier conversation in this folder.", Color.Dim);
        while (!_leaving && _screen.ReadLine() is { } line)
            try { await Handle(line); }
            // One command that goes wrong is no reason to end everything that is going on.
            catch (Exception e) when (e is not OutOfMemoryException) { Say(e.Message, Color.Error); }
        return 0;
    }

    /// <summary>Asks which model to begin with. Comes back until one is loaded, so that a download can be waited for here.</summary>
    async Task ModelAtStart()
    {
        var at = 0;
        while (_team == null)
        {
            var last = Catalog.Find(_options.Model) is { } far ? (far.Name, About: $"The model of the last time, online at {(_access.GoesTo(far.Service) is { Length: > 0 } place ? place : "your own server")}.")
                : _models.Find(_options.Model) is { } near ? (near.Name, About: $"The model of the last time, {near.SizeGb:F1} GB.") : ((string Name, string About)?)null;
            var busy = _downloads.All.Count(d => d.State is DownloadState.Busy or DownloadState.Waiting);
            List<MenuItem> choices =
            [
                .. last == null ? (MenuItem[])[] : [new($"{(Catalog.IsOnline(_options.Model) ? "Use" : "Load")} {last.Value.Name}", "", last.Value.About)],
                new("Choose another model", "", "From the ones on this PC."),
                new(busy > 0 ? $"Look at the downloads ({busy})" : "Download a new model", "", busy > 0 ? "Choose \"use it\" there when it is here." : "The ones tried with aic, or search on Hugging Face."),
                new("Use an online model", "", "Claude, OpenAI, Gemini, your ChatGPT plan, or your own server such as LM Studio."),
                new("Start without a model", "", "For the settings, or to look around. /model loads one later."),
                new($"Coding agents: {_options.ParallelTasks}", "", $"Enter changes it, from 1 to 4. {AboutAgents(_options.ParallelTasks)}"),
            ];
            var chosen = _screen.Choose("Which model?", choices, at);
            // Escape is "not now".
            var choice = chosen < 0 ? 4 : chosen + (last == null ? 1 : 0);
            try
            {
                if (choice == 5)
                {
                    // Chosen here it costs nothing: the model is not loaded yet.
                    _options.ParallelTasks = _options.ParallelTasks % 4 + 1;
                    _options.Save();
                    at = chosen;
                }
                else if (choice == 0) await Load();
                else if (choice == 1) await OpenModels("Installed");
                else if (choice == 2) await OpenModels(busy > 0 ? "Downloads" : "Recommended");
                else if (choice == 3) await OpenModels("Online");
                else break;
            }
            // The list comes back, to choose another one.
            catch (Exception e) when (e is not OutOfMemoryException) { Say($"The model could not be loaded: {e.Message}", Color.Error); }
        }
        if (_team == null) Say("No model is loaded. Choose one with /model.", Color.Warning);
    }

    /// <summary>The first start: helps to get a model, and waits until it is there.</summary>
    /// <returns>False when the user wants to leave.</returns>
    async Task<bool> FirstModel()
    {
        _screen.PrintBox("welcome", """
            aic runs on your own graphics card, so it needs a model: one large file from Hugging Face. No account is needed.
            Choose a model below, and press Enter on the first one in the list. It is about 7.5 GB, and the best in our tests for a card with 12 GB or more.
            Do you have .gguf models already? Then add their folder.
            Without a good graphics card: an online model works too. That needs a key or a login, and your code goes to that company.
            """, Color.Accent);
        // A download of the last time goes on by itself.
        foreach (var d in _downloads.All.Where(d => d.State == DownloadState.Paused)) _downloads.Start(d.Repository, d.File, d.Total);
        while (_models.All().Count == 0 && !Catalog.IsOnline(_options.Model))
        {
            if (_downloads.All.All(d => d.State is not (DownloadState.Busy or DownloadState.Waiting)))
                switch (_screen.Choose("There is no model yet", [new("Choose a model", "", "aic starts by itself when it is downloaded."), new("Add a folder with models", "", "In the settings, at \"Folders with models\"."), new("Use an online model", "", "Claude, OpenAI, Gemini, your ChatGPT plan, or your own server."), new("Leave aic")]))
                {
                    case 0: await OpenModels("Recommended"); break;
                    case 1: _screen.OpenPanel("aic settings", new SettingsTabs(_options, _models, _style, _memory, _library, ApplyLook).Build, "Model"); break;
                    case 2: await OpenModels("Online"); break;
                    default: return false;
                }
            else if (_screen.Choose("Your model is on its way", [new("Wait for it", "", "aic starts by itself when it is here."), new("Look at the downloads"), new("Leave aic", "", "The download goes on by itself the next time.")]) is var choice && choice == 1) await OpenModels("Downloads");
            else if (choice == 2) return false;
            if (_downloads.All.All(d => d.State is not (DownloadState.Busy or DownloadState.Waiting))) continue;
            Say("aic starts by itself when the model is here. Esc shows what else you can do; the download goes on.", Color.Dim);
            while (_downloads.All.Any(d => d.State is DownloadState.Busy or DownloadState.Waiting))
            {
                if (Console.KeyAvailable && Console.ReadKey(intercept: true).Key == ConsoleKey.Escape) break;
                await Task.Delay(100);
            }
        }
        if (_downloads.All.FirstOrDefault(d => d.State == DownloadState.Done) is { } done) { _options.Model = done.Name; _options.Save(); }
        return true;
    }

    // ---- Updates ----

    async Task LookForUpdate()
    {
        if (_options.Updates == "off" || await Updater.CheckDaily() is not { } version) return;
        if (_options.Updates == "auto") await Update(version);
        else _screen.PrintBox("a new version", $"aic {version} is here; you have {Updater.Version}. Install it with /update.", Color.Good);
    }

    async Task Update(string? version = null)
    {
        try
        {
            if (Updater.Installation == null) { Say($"This is aic {Updater.Version}, run from the source. Update it with git pull and setup.ps1.", Color.Dim); return; }
            if ((version ??= await Updater.Check()) == null) { Say($"aic {Updater.Version} is the newest version.", Color.Dim); return; }
            await Updater.Install(version!, text => Say(text, Color.Dim));
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidOperationException or OperationCanceledException or UnauthorizedAccessException or InvalidDataException) { Say($"The update did not work: {e.Message}", Color.Error); }
    }

    /// <summary>Does one request without a user at the keyboard.</summary>
    public async Task<int> RunOnce(string request, bool auto, bool plan)
    {
        _permissions.Mode = auto ? Mode.Auto : plan ? Mode.Plan : Mode.Build;
        await ConnectServers();
        await Load();
        await Handle(request);
        while (!Working.IsIdle) await Task.Delay(100);
        await Task.Delay(300);
        while (!Working.IsIdle) await Task.Delay(100);
        return Working.CoordinatorFailed || Working.Tasks.Any(t => t.State != State.Done) ? 1 : 0;
    }

    async Task Handle(string line)
    {
        if (line.StartsWith('!')) { RunForUser(line[1..].Trim()); return; }
        if (Regex.Match(line, @"^/ ?([\w-]+)(?:\s+(.*))?$", RegexOptions.Singleline) is { Success: true } m)
        {
            var (name, rest) = (m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Value.Trim());
            if (_commands.FirstOrDefault(c => c.Name == name) is { } command) { await command.Run(rest); return; }
            if (_library.Find("commands", name) is { } custom)
            {
                var text = custom.Text.Contains("$ARGUMENTS") ? custom.Text.Replace("$ARGUMENTS", rest) : custom.Text + (rest == "" ? "" : "\n\n" + rest);
                // It never switches to auto, and one that came with the project can only make things safer: that may be from somebody else.
                if (Enum.TryParse<Mode>(custom.Get("mode"), true, out var wanted) && (wanted == Mode.Plan || wanted == Mode.Build && !custom.FromProject)) _permissions.Mode = wanted;
                Ask(text);
                return;
            }
            Say($"There is no command /{name}. Type / to see them all.", Color.Warning);
            return;
        }
        Ask(line);
    }

    void Ask(string text)
    {
        var files = Regex.Matches(text, @"(?<!\S)@(\S+)").Select(m => m.Groups[1].Value.TrimEnd('.', ',', ')', '?', '!')).Where(f => File.Exists(Path.Combine(_workspace.Root, f)) || Directory.Exists(Path.Combine(_workspace.Root, f))).Distinct().ToList();
        if (files.Count > 0) text += $"\n\n(The user points at: {string.Join(", ", files)}. Read what matters of it.)";
        if (_shellOutput != "") text = $"{_shellOutput}\n\n{text}";
        _shellOutput = "";
        Working.Say(text);
    }

    /// <summary>Opens the conversation beside the work. The team goes on, and does not hear it.</summary>
    void ByTheWay(string question)
    {
        var side = Working.Side;
        _screen.OpenAside(new("btw", "Ask anything: about the code, about what the team is doing, or about programming. This chat can look into your project, but it can change nothing, and the team does not hear it.\n\nEsc or ✕ closes it. /btw opens it again, with everything that was said.",
            () => side.Doing, () => (side.Version, () => side.Said.SelectMany(s => s.Kind switch
            {
                SideChat.Kind.User => [("", ""), ($"› {s.Text}", Color.Accent), ("", "")],
                SideChat.Kind.Step => [($"  {s.Text}", Color.Dim)],
                SideChat.Kind.Problem => [(s.Text, Color.Error)],
                _ => new (string, string)[] { (s.Text, Color.Text) },
            }).SkipWhile(l => l.Item1 == "")), side.Ask));
        if (question != "") side.Ask(question);
    }

    CancellationTokenSource? _userCommand;
    (string Text, long Since) _userRuns;

    /// <summary>Runs a command of the user in the background, so that the rest goes on. Esc stops it.</summary>
    void RunForUser(string command)
    {
        if (command == "") return;
        if (_userCommand != null) { Say("Your previous command is still running. Esc stops it.", Color.Warning); return; }
        var stop = _userCommand = new();
        _userRuns = (command, Stopwatch.GetTimestamp());
        InBackground(async () =>
        {
            try
            {
                var (code, output) = await Shell.Run(command, _workspace.Root, 600, stop.Token);
                Say(output.TrimEnd() + (code == 0 ? "" : $"\n(exit code {code})"));
                _shellOutput = $"(The user ran this command: {command}\nExit code {code}\n{Shell.Shorten(output, 8000)})";
            }
            catch (OperationCanceledException) { Say("Stopped.", Color.Dim); }
            finally { _userCommand = null; stop.Dispose(); }
        });
    }

    /// <summary>For what takes long: the input goes on, and what goes wrong is said.</summary>
    void InBackground(Func<Task> work) => _ = Task.Run(async () =>
    {
        try { await work(); }
        catch (Exception e) when (e is not OutOfMemoryException) { Say(e.Message, Color.Error); }
    });

    // ---- What the screen shows ----

    static readonly string[] Words = ["Tinkering", "Pondering", "Hammering", "Brewing", "Untangling", "Sketching", "Polishing", "Puzzling", "Assembling", "Soldering", "Percolating", "Refining", "Whittling", "Calibrating", "Forging", "Simmering", "Weaving", "Sharpening"];
    long _busySince, _writtenBefore;

    static string Time(TimeSpan time) => time.TotalMinutes < 1 ? $"{time.Seconds}s" : time.TotalHours < 1 ? $"{time.Minutes}m {time.Seconds}s" : $"{(int)time.TotalHours}h {time.Minutes}m";
    static string Amount(long tokens) => tokens < 1000 ? $"{tokens}" : (tokens / 1000.0).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + "k";

    /// <summary>What is going on right now: the waiting line, and every task with its plan.</summary>
    IEnumerable<(string Text, string Color)> TaskLines()
    {
        var download = _downloads.Current is { } d ? $"↓ {d.Name}  {d.Describe()}" : "";
        if (_userCommand != null) download = $"$ {Cut(_userRuns.Text, 60)}  {Time(Stopwatch.GetElapsedTime(_userRuns.Since))}, Esc stops it{(download == "" ? "" : $"   {download}")}";
        if (_team is not { } team || team.IsIdle && _busySince == 0)
        {
            if (download != "") yield return (download, Color.Accent);
            yield break;
        }
        if (team.IsIdle)
        {
            var (took, wrote) = (Stopwatch.GetElapsedTime(_busySince), Written - _writtenBefore);
            _busySince = 0;
            _ = Task.Run(CommitAfterWork);
            if (took.TotalSeconds > 5) _ = Task.Run(() => Say($"✻ Worked for {Time(took)} · {Amount(wrote)} tokens", Color.Dim));
            yield break;
        }
        if (_busySince == 0) (_busySince, _writtenBefore) = (Stopwatch.GetTimestamp(), Written);
        var busy = Stopwatch.GetElapsedTime(_busySince);
        // Those that wait come last, so that they do not push a plan out of view.
        var tasks = team.Tasks.Where(t => !t.IsOver).OrderBy(t => t.State == State.Waiting).ToList();
        var working = tasks.Count(t => t.State == State.Running);
        yield return ($"{Theme.Frame(busy.TotalSeconds)} {(_screen.IsAsking ? "Waiting for your answer" : Words[(int)((busy.TotalSeconds / 12 + _busySince % 1000) % Words.Length)] + "…")} ({Time(busy)} · ↓ {Amount(Written - _writtenBefore)} tokens{(team.CoordinatorBusy ? $" · coordinator {team.Activity.Doing}" : "")})", Color.Busy);
        if (download != "") yield return (download, Color.Accent);
        foreach (var task in tasks)
        {
            var color = Color.Task(task.Id);
            if (task.State == State.Waiting) { yield return ($"○ {task.Id} {Cut(task.Title, 50)}: waiting{(task.WaitsFor is > 0 and var other ? $" for task {other}" : "")}", Color.Dim); continue; }
            var (lane, plan) = (task.Activity.Seat, task.Toolbox?.Plan ?? []);
            yield return ($"● {task.Id} {Cut(task.Title, 40)}: {task.Activity.Doing}  {Time(task.Clock.Elapsed)}{(plan.Count > 0 ? $"  {plan.Count(p => p.IsOver)}/{plan.Count}" : "")}  {(lane?.Length ?? 0) / 1000.0:F1}k{(lane?.Speed > 0 ? $"  {lane.Speed:F0} t/s" : "")}", color);
            // With one or two tasks at work there is room for the whole plan, otherwise only for the step it is at.
            var current = Math.Max(0, plan.ToList().FindIndex(p => !p.IsOver));
            for (var i = 0; i < plan.Count; i++)
                if (working <= 2 || i == current)
                    yield return ($"    {plan[i].Mark(i == current)} {i + 1}. {plan[i].Shown}", plan[i].IsOver ? Color.Dim : i == current ? color : Color.Text);
        }
    }

    IEnumerable<string> Welcome()
    {
        var logo = Theme.Logo();
        yield return $"{logo.Top}   your team of programmers   {(Updater.IsDeveloperVersion ? $"{Color.Warning}*Developer* {Color.Dim}{Updater.Version.Replace("-dev.", " · ")}" : $"{Color.Dim}{Updater.Version} · highly experimental")}";
        yield return $"{logo.Bottom}   {Color.Dim}{Cut(_workspace.Root, 60)}";
    }

    static string Keys => string.Join("   ", new[] { ("Tab", "agents"), ("Shift+Tab", "mode"), ("/", "commands"), ("@", "files"), ("!", "PowerShell"), ("PgUp PgDn", "scroll") }.Select(k => $"{Color.Accent}{k.Item1}{Color.Dim} {k.Item2}"));

    /// <summary>Stays at the top. The keys are left out when the window is too narrow for them.</summary>
    IReadOnlyList<string> Header(int width) => [.. Frame.Box("", Welcome(), width, Color.Accent, Screen.VisibleWidth(Keys) < width - 6 ? Keys : "")];

    (string, string) ModeLine()
    {
        var (mode, color) = _permissions.Mode switch { Mode.Plan => ("plan · only looks", Color.Accent), Mode.Auto => ("auto · never asks", Color.Warning), _ => ("build", Color.Good) };
        // How many really work at the same time, which a small context can make fewer than was asked for.
        var agents = AgentsAtOnce;
        return ($"{mode} · {agents} {(agents == 1 ? "agent" : "agents")}", color);
    }

    string? _lastReport;
    volatile bool _loading;
    Team? _unloaded;

    /// <summary>Asks where the report goes, warns when it is the whole project, and gives the work to the coordinator.</summary>
    void StartAudit(string scope)
    {
        var audits = Path.Combine(_session.Store, "audits");
        if (scope.Trim().ToLowerInvariant() == "open")
        {
            var last = _lastReport ?? (Directory.Exists(audits) ? Directory.GetFiles(audits, "audit-*.md").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() : null);
            if (last == null || !File.Exists(last)) { Say("There is no report yet. /audit makes one.", Color.Dim); return; }
            using var notepad = Process.Start(new ProcessStartInfo("notepad.exe", [last]));
            Say(last, Color.Dim);
            return;
        }
        var team = Working;
        if (!Free()) return;
        scope = scope.Trim();
        if (scope == "" && _screen.Interactive)
        {
            // The whole project can be hours of work for the graphics card. The numbers are counted, not guessed.
            var (files, areas) = Audit.Size(_workspace);
            var parts = Math.Clamp(areas.Count, 1, Audit.MostAreas);
            switch (_screen.Choose($"This audits the whole project: about {files} files in {parts} {(parts == 1 ? "area" : "areas")}. It can take a long time{(_seats?.Online.Count > 0 ? $", and costs money for the online models; aic asks at ${_options.SpendingLimit:0.##}" : ", and keeps the graphics card busy")}.",
                [new("Start", "", "The team looks at everything and changes nothing."), new("Only a part", "", "You say which folder, file or subject."), new("Cancel")]))
            {
                case 0: break;
                case 1:
                    if (_screen.Prompt("What to audit", "") is not { Length: > 0 } part || part.Trim() == "") return;
                    scope = part.Trim();
                    break;
                default: return;
            }
        }
        var today = DateTime.Now;
        var target = Audit.FreeName(audits, today);
        if (_screen.Interactive)
            switch (_screen.Choose("Where does the report go?",
                [new("With this conversation", "", $"Outside the project, so nothing lands in git: {target}"), new("In the project", "", Audit.FreeName(_workspace.Root, today)), new("Somewhere else", "", "You type a folder, or a file that ends in .md.")]))
            {
                case 0: break;
                case 1: target = Audit.FreeName(_workspace.Root, today); break;
                case 2:
                    if (_screen.Prompt("Folder or file", audits) is not { Length: > 0 } typed || typed.Trim() == "") return;
                    try { target = Audit.Place(typed, _workspace.Root, today); }
                    catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException) { Say($"That is no place for a file: {e.Message}", Color.Warning); return; }
                    break;
                default: return;
            }
        string earlier;
        try { earlier = _lastReport != null && File.Exists(_lastReport) ? Shell.Shorten(File.ReadAllText(_lastReport), 8000) : ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { earlier = ""; }
        team.Auditing = new Audit(target, scope, WhoUsesWhat());
        team.OnReport = file => _lastReport = file;
        Say($"The report goes to {target}", Color.Dim);
        Ask(Audit.Assignment(scope, AgentsAtOnce, earlier));
    }

    /// <summary>What a number of coding agents means with this context, for in a list.</summary>
    string AboutAgents(int wanted)
    {
        if (Catalog.IsOnline(Seats.ModelOf(_options, "coder"))) return wanted == 1 ? "One at a time." : $"{wanted} work at the same time. Online that is as fast as one, and each costs its own tokens.";
        var context = _engine?.ContextSize ?? _options.ContextSize;
        var fit = Team.MostAtOnce(wanted, context);
        return fit < wanted ? $"Only {fit} {(fit == 1 ? "fits" : "fit")} in {context / 1024}k of context. Take a larger context in /settings for more."
            : wanted == 1 ? "One at a time, and the fastest each." : $"{wanted} work at the same time. They share the graphics card, so each is slower.";
    }

    /// <summary>Sets how many coding agents work at the same time, or asks.</summary>
    async Task SetAgents(string wanted)
    {
        if (!int.TryParse(wanted.Trim(), out var count))
        {
            if (wanted.Trim() != "") { Say("Give a number from 1 to 4, or nothing to choose from a list.", Color.Warning); return; }
            var chosen = _screen.Choose("How many coding agents at the same time?", [.. Enumerable.Range(1, 4).Select(n => new MenuItem($"{n}{(n == _options.ParallelTasks ? "  (now)" : "")}", "", AboutAgents(n)))], _options.ParallelTasks - 1);
            if (chosen < 0) return;
            count = chosen + 1;
        }
        if (count is < 1 or > 4) { Say("From 1 to 4. More than four would make all of them slow and short of room.", Color.Warning); return; }
        if (count == _options.ParallelTasks) { Say($"That is what it is: {AboutAgents(count)}", Color.Dim); return; }
        if (!Free()) return;
        _options.ParallelTasks = count;
        _options.Save();
        // Every agent has a place of its own in the model, so that is loaded again. The conversation stays.
        if (_team != null) await LoadOrGoBack();
        Say($"{_options.ParallelTasks} coding {(_options.ParallelTasks == 1 ? "agent" : "agents")}. {AboutAgents(_options.ParallelTasks)}", Color.Dim);
    }

    /// <summary>The model and its context on the left, and this PC on the right.</summary>
    (string, string) StatusLine(int room)
    {
        var online = OnlineLine();
        if (_engine is not { } engine)
        {
            if (_team == null) return ($"{Color.Dim}{(_loading ? "loading" : "no model · /model loads one")}", _stats?.Line(room - 30) ?? "");
            var line = $"{Color.Dim}{Cut(WhoUsesWhat(), Math.Max(12, room - 40))} · {(Used + 500) / 1000}k · {online}";
            return (line, _stats?.Line(room - Screen.VisibleWidth(line) - 2) ?? "");
        }
        var part = Math.Min(1, engine.Used / (double)engine.ContextSize);   // what still has to be read counts too, and may not fit
        const int bar = 10;
        var full = (int)Math.Ceiling(part * bar);
        var colour = part > 0.85 ? Color.Error : part > 0.6 ? Color.Warning : Color.Good;
        var context = $"{colour}{new string('▰', full)}{Color.Dim}{new string('▱', bar - full)} {(engine.Used + 500) / 1000}k of {engine.ContextSize / 1024}k{(online == "" ? "" : $"{Color.Dim} · {online}")}";
        var name = $"{Color.Dim}{Cut(engine.File.Name, Math.Max(12, room - 24))} · {context}";
        var stats = _stats?.Line(room - Screen.VisibleWidth(name) - 2) ?? "";
        return (stats == "" && Screen.VisibleWidth(name) + 24 < room ? $"{name}{Color.Dim} · {engine.VramGb:F1} GB · /help" : name, stats);
    }

    static string Cut(string text, int most) => text.Length <= most ? text : text[..(most - 1)] + "…";

    List<Suggestion> Suggest(string before)
    {
        if (Regex.Match(before, @"^/([\w-]*)$") is { Success: true } start)
            return [.. _commands.Select(c => new Suggestion($"/{c.Name}{(c.Hint == "" ? "" : " ")}", $"/{c.Name} {c.Hint}", c.Description))
                .Concat(_library.All("commands").Select(c => new Suggestion($"/{c.Name} ", $"/{c.Name}", c.Get("description"))))
                .Where(s => s.Insert.StartsWith(before, StringComparison.OrdinalIgnoreCase)).OrderBy(s => s.Insert)];
        if (Regex.Match(before, @"^/([\w-]+) (\S*)$") is { Success: true } value && _commands.FirstOrDefault(c => c.Name == value.Groups[1].Value)?.Values is { } values)
            return [.. values().Where(v => v.Insert.Contains(value.Groups[2].Value, StringComparison.OrdinalIgnoreCase))];
        if (Regex.Match(before, @"(?:^|\s)@(\S*)$") is { Success: true } file) return SuggestFiles(file.Groups[1].Value);
        return [];
    }

    /// <summary>Finds files by loosely typed letters: "usrctl" finds src/UserController.php.</summary>
    List<Suggestion> SuggestFiles(string typed)
    {
        void Look()
        {
            var files = _workspace.Files().Take(20000).Select(_workspace.Relative).ToList();
            _fileList = (Environment.TickCount64, [.. files, .. files.Where(f => f.Contains('/')).Select(f => f[..(f.LastIndexOf('/') + 1)]).Distinct()]);
        }
        // Only the first time the typing waits for it. After that the list of a moment ago serves while a new one is made:
        // the screen stands still for as long as this takes, and with it everything that wants to show something.
        if (_fileList.Files == null) Look();
        else if (Environment.TickCount64 - _fileList.At > 5000 && Interlocked.Exchange(ref _listing, 1) == 0)
            _ = Task.Run(() => { try { Look(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the old list stays */ } finally { Volatile.Write(ref _listing, 0); } });
        return [.. _fileList.Files!.Select(f => (File: f, Score: Score(f, typed))).Where(f => f.Score >= 0).OrderByDescending(f => f.Score).ThenBy(f => f.File.Length).Take(20)
            .Select(f => new Suggestion($"@{f.File} ", f.File))];

        static int Score(string file, string typed)
        {
            if (typed == "") return 0;
            var name = file[(file.TrimEnd('/').LastIndexOf('/') + 1)..];
            if (name.StartsWith(typed, StringComparison.OrdinalIgnoreCase)) return 1000;
            if (name.Contains(typed, StringComparison.OrdinalIgnoreCase)) return 800;
            if (file.Contains(typed, StringComparison.OrdinalIgnoreCase)) return 600;
            var (at, score, last) = (0, 300, -1);
            foreach (var letter in typed)
            {
                var next = file.IndexOf(letter.ToString(), at, StringComparison.OrdinalIgnoreCase);
                if (next < 0) return -1;
                score += next == last + 1 ? 3 : next == 0 || file[next - 1] is '/' or '.' or '_' or '-' || char.IsUpper(file[next]) ? 2 : -1;
                (last, at) = (next, next + 1);
            }
            return Math.Max(score, 0);
        }
    }

    // ---- Commands ----

    List<Command> Commands()
    {
        Task Done(Action action) { action(); return Task.CompletedTask; }
        IEnumerable<Suggestion> TaskIds() => _team?.Tasks.Select(t => new Suggestion($"{t.Id}", $"{t.Id}", t.Title)) ?? [];
        WorkItem Chosen(string rest) => (int.TryParse(rest, out var id) ? Working.Tasks.FirstOrDefault(t => t.Id == id) : rest == "" ? Working.Tasks.LastOrDefault(t => t.State != State.Waiting) : null)
            ?? throw new ToolException("There is no such task. /tasks shows them.");
        return
        [
            new("help", "", "What everything does", _ => Done(Help)),
            new("settings", "[tab]", "All settings, on one screen with tabs", r => OpenSettings(r), () => new[] { "Model", "Agents", "Permissions", "Style", "Git & docs", "Memory", "Look", "Tools" }.Select(t => new Suggestion(t, t))),
            new("think", "[role] [level]", "How much everybody thinks: the coordinator, the coders, the reviewers...", ChooseThinking, () => Options.ThinkingLevels.Concat(ThinkingRoles()).Select(l => new Suggestion(l, l))),
            new("theme", "[name]", "Choose colours and animation, with a preview", r => Done(() =>
            {
                var at = Array.FindIndex(Theme.All, t => t.Name.Equals(r, StringComparison.OrdinalIgnoreCase));
                if (at < 0) at = _screen.Choose("Theme", [.. Theme.All.Select(t => new MenuItem(t.Name, $"{t.Frames[^1]} {t.Description}"))], Array.IndexOf(Theme.All, Theme.Current), i => Theme.Use(Theme.All[i].Name));
                if (at >= 0) { _options.Theme = Theme.All[at].Name; _options.Save(); }
                ApplyLook();
            }), () => Theme.All.Select(t => new Suggestion(t.Name, t.Name, t.Description))),
            new("output", "[level]", "How much of the work you see: quiet, normal or detailed", r => Done(() =>
            {
                string[] levels = ["quiet", "normal", "detailed"];
                var at = Array.IndexOf(levels, r.ToLowerInvariant());
                if (at < 0) at = _screen.Choose("Output", [new("quiet", "only answers, results and problems"), new("normal", "also every step of the workers"), new("detailed", "also changes in the code and output of commands")], Array.IndexOf(levels, _options.Output));
                if (at < 0) return;
                _options.Output = levels[at];
                _options.Save();
                ApplyLook();
                Say($"Output: {_options.Output}.", Color.Dim);
            }), () => new[] { "quiet", "normal", "detailed" }.Select(l => new Suggestion(l, l))),
            new("style", "[language]", "How your code should look, per language", OpenStyle, () => _style.All().Select(l => new Suggestion(l.Name, l.Name, l.Title))),
            new("plan", "[request]", "Plan mode: study and plan, change nothing", r => Done(() => { SetMode(Mode.Plan); if (r != "") Ask(r); })),
            new("go", "", "Carry out the plan", r => Done(() =>
            {
                if (Working.Plan is not { } plan) { Say("There is no plan yet. Start with /plan and what you want.", Color.Warning); return; }
                if (_permissions.Mode == Mode.Plan) SetMode(Mode.Build);
                Ask($"I approve this plan. Carry it out now.{(r == "" ? "" : $" But: {r}")}\n\n{plan}");
            })),
            new("build", "[request]", "Build mode: changes files, asks before commands", r => Done(() => { SetMode(Mode.Build); if (r != "") Ask(r); })),
            new("auto", "[request]", "Auto mode: never asks anything", r => Done(() => { SetMode(Mode.Auto); if (r != "") Ask(r); })),
            new("model", "[name]", "All models: switch, search and download", ChooseModel, () => _models.All().Select(m => new Suggestion(m.Name, m.Name, $"{m.SizeGb:F1} GB"))),
            new("unload", "", "Take the model out of memory and free the graphics card", _ => Done(() => Unload())),
            new("get", "[words]", "Search for a model on Hugging Face and download it", r => OpenModels("Search", r)),
            new("tasks", "", "All tasks and what they changed", _ => Done(ShowTasks)),
            new("log", "[task]", "Everything a worker thought and did", r => Done(() => Say(Chosen(r).Agent?.Log ?? "Nothing yet.")), TaskIds),
            new("tell", "task text", "Tell a running worker something", r => Done(() =>
            {
                if (Regex.Match(r, @"^(\d+)\s+(.+)$", RegexOptions.Singleline) is not { Success: true } m) Say("For example: /tell 2 use PDO instead of mysqli", Color.Warning);
                else Say(int.TryParse(m.Groups[1].Value, out var task) && Working.Tell(task, m.Groups[2].Value) ? "It hears this after its current step." : "That task is not running.", Color.Dim);
            }), TaskIds),
            new("stop", "[task]", "Stop one task, or everything", r => Done(() =>
            {
                if (r != "" && r != "all") { Say(int.TryParse(r, out var id) && Working.Stop(id) ? "Stopping." : "That task is not running.", Color.Dim); return; }
                Working.Interrupt();
                foreach (var task in Working.Tasks) Working.Stop(task.Id);
                Say("Stopping everything.", Color.Dim);
            }), TaskIds),
            new("undo", "[task]", "Put back the files that a task changed", r => Done(() => Swap(Chosen(r), true)), TaskIds),
            new("redo", "[task]", "Take back an undo", r => Done(() => Swap(Chosen(r), false)), TaskIds),
            new("stats", "", "This PC: processor, memory, graphics card and disk", _ => Done(() => { if (_stats?.Meters.Count > 0) _screen.PrintPainted([.. _stats.Describe()], Color.Accent); else Say("The meters are off. Turn them on in /settings, tab Look.", Color.Dim); })),
            new("map", "[name, folder or save]", "The map of your code: what is where, and who uses it", r => Done(() => InBackground(() => ShowMap(r)))),
            new("diff", "[file]", "What changed since the last commit", async r => ShowDiff(await _git.Look("diff", r == "" ? null : r.TrimStart('@')))),
            new("commit", "[message]", "Commit the files of the work; without a message the AI writes one", r => Done(() => InBackground(() => Commit(r, false)))),
            new("changelog", "[on, off, dated or release 1.2.0]", "Always write changes to CHANGELOG.md", r => r == "" ? OpenSettings("Git & docs", "Documents") : Done(() => SetChangelog(r)), () => new[] { "on", "off", "dated", "release" }.Select(l => new Suggestion(l, l))),
            new("memory", "", "What is remembered about you and this project", _ => Done(ShowMemory)),
            new("remember", "text", "Remember a wish for all your projects (start with \"project:\" for only this one)", r => Done(() =>
            {
                var here = r.StartsWith("project:", StringComparison.OrdinalIgnoreCase);
                Say(_memory.Add(here ? r[8..] : r, here) ? "Remembered. It counts from the next task." : "That was already known, or it is too short or too long.", Color.Memory);
            })),
            new("forget", "number", "Forget something (see /memory for the numbers)", r => Done(() => Say(int.TryParse(r, out var n) && _memory.Forget(n) is { } gone ? $"Forgotten: {gone}" : "There is no such number. See /memory.", Color.Memory))),
            new("practices", "", "The best practices, roles, skills and commands in use", _ => Done(ShowLibrary)),
            new("btw", "[question]", "A chat beside the work, in a window on the left. It can only look and answer", r => Done(() => ByTheWay(r))),
            new("new", "", "Start a new conversation", _ => Restart(_sessions.Start(), "A new conversation.")),
            new("clear", "", "Empty the screen and start a new conversation; the old one stays in /resume", async _ =>
            {
                if (!Free()) return;
                _screen.Clear();
                await Restart(_sessions.Start(), "A new conversation. The one before is still there: /resume.");
            }),
            new("resume", "[last]", "Go on with an earlier conversation in this folder", r => Resume(r)),
            new("sessions", "", "The conversations in all your project folders", _ => Done(ShowSessions)),
            new("compact", "", "Summarise the conversation to free context", async _ =>
            {
                if (!Working.IsIdle) { Say("Wait until everything is finished.", Color.Warning); return; }
                var before = Used;
                await Working.Compact();
                Say($"From {before / 1000.0:F1}k to {Used / 1000.0:F1}k tokens.", Color.Dim);
            }),
            new("status", "", "The model, its memory use and the settings that matter", _ => Done(ShowStatus)),
            new("login", "[service]", "Enter a key for Claude, OpenAI or Gemini, or sign in with ChatGPT", async r => { if (ChosenService(r, "Log in where?") is { } service) await Login(service); }, () => Service.All.Select(x => new Suggestion(x.Id, x.Id, $"{x.Name}: {_access.KeyFrom(x)}"))),
            new("logout", "[service]", "Forget a key or a login", Logout, () => Service.All.Select(x => new Suggestion(x.Id, x.Id, $"{x.Name}: {_access.KeyFrom(x)}"))),
            new("agents", "[1-4]", "How many coding agents work at the same time", SetAgents, () => Enumerable.Range(1, 4).Select(n => new Suggestion($"{n}", $"{n}", AboutAgents(n)))),
            new("audit", "[what to look at, or open]", "Study the project and write a report in Markdown; changes nothing", r => Done(() => StartAudit(r))),
            new("mcp", "[reload]", "The MCP servers and their tools; reload starts them again", r => Mcp(r)),
            new("update", "", "Install the newest version of aic", _ => Done(() => InBackground(() => Update()))),
            new("exit", "", "Leave", _ => Done(() => _leaving = true)),
        ];
    }

    void SetMode(Mode mode)
    {
        _permissions.Mode = mode;
        Say(mode switch { Mode.Plan => "Plan mode: nothing is changed until you say /go.", Mode.Auto => "Auto mode: commands run without asking. Refused commands stay refused.", _ => "Build mode: changes files, asks before commands." }, Color.Dim);
    }

    void Help()
    {
        _screen.PrintBox("commands", string.Join('\n', _commands.Select(c => (Name: $"/{c.Name} {c.Hint}", c.Description)).Concat(_library.All("commands").Select(c => (Name: "/" + c.Name, Description: c.Get("description")))).OrderBy(c => c.Name)
            .Select(c => $"{(c.Name.Length > 24 && c.Name.Contains(' ') ? c.Name[..c.Name.IndexOf(' ')] : c.Name),-25}{c.Description}")), Color.Accent);
        Say("""

              @file                  point at a file; loose letters are enough
              !command               run a PowerShell command yourself; the coordinator sees the output
              Tab                    look into the agents live, one after the other; what you type there goes to that agent
              Shift+Tab              switch between build, plan and auto
              Esc                    interrupt the coordinator (workers go on, see /stop)
              Ctrl+Enter             a new line
              Ctrl+C                 empty the input; once more closes aic
            """, Color.Dim);
    }

    public static void PrintModels(Options options)
    {
        var results = Bench.Results();
        var number = 0;
        foreach (var model in new Models(options).All())
            Console.WriteLine($"{++number,2}  {model.Name,-42} {model.SizeGb,5:F1} GB  {(results.TryGetValue(model.Name, out var r) ? r.Describe() : "")}");
    }

    /// <summary>With a name it switches at once. Without one, the screen with all models opens.</summary>
    async Task ChooseModel(string wanted)
    {
        if (Catalog.IsOnline(wanted)) { await UseOnline(wanted, "everybody"); return; }
        if (wanted != "" && _models.Find(wanted) is { } found) { await Use(found); return; }
        await OpenModels(wanted == "" ? "Installed" : "Search", wanted);
    }

    async Task OpenModels(string tab, string search = "")
    {
        var tabs = new ModelTabs(_options, _models, _downloads, _screen, MainModel, () => Unload(quietly: true), _access, _online);
        if (search != "") tabs.Look(search);
        _screen.OpenPanel("aic models", tabs.Build, tab);
        if (tabs.Chosen is { } chosen && (chosen.Path != _engine?.File.Path || _team == null)) await Use(chosen);
        else if (tabs.ChosenOnline is var (name, who)) await UseOnline(name, who);
    }

    /// <summary>Takes the model out of memory, so that the graphics card is free for something else. The conversation is kept.</summary>
    /// <returns>False when work is going on.</returns>
    bool Unload(bool quietly = false)
    {
        if (_engine == null) { if (!quietly) Say("No model is loaded.", Color.Dim); return true; }
        if (_team?.IsIdle == false) { if (!quietly) Say("Work is still going on. Wait for it, or use /stop first.", Color.Warning); return false; }
        var name = _engine.File.Name;
        // The team of before knows the tasks that were done; the next one takes those over.
        _unloaded = _team;
        _team?.Dispose();
        _engine.Dispose();
        // Nothing is loaded now, so nothing is "the same as before" either.
        (_team, _seats, _engine, _loaded) = (null, null, null, null);
        Say($"{name} is unloaded, and its graphics memory is free. /model loads one again; the conversation is kept.", Color.Dim);
        return true;
    }

    /// <summary>Loads the model with the settings of now. When that does not work, the ones that did work come back.</summary>
    async Task LoadOrGoBack()
    {
        var (worked, roles) = (_loaded, _rolesBefore);
        try { await Load(); }
        catch (Exception e) when (e is not OutOfMemoryException && worked != null && Needs != worked)
        {
            Say($"This does not work: {e.Message}\nGoing back to the settings before.", Color.Error);
            (_options.Model, _options.ContextSize, _options.ContextPrecision, _options.ReadStep, _options.ParallelTasks, _options.InNormalMemory, _options.Temperature, _options.ToolCalls) =
                (worked.Model, worked.Context, worked.Precision, worked.Step, worked.Tasks, worked.InNormalMemory, worked.Temperature, worked.ToolCalls);
            _options.ModelPerRole = new(roles);
            _options.Save();
            // What was refused had not touched the team that was there.
            if (_team == null || Needs != _loaded) await Load();
        }
    }

    async Task Use(ModelFile file)
    {
        if (!Free()) return;
        _options.Model = file.Name;
        await LoadOrGoBack();
        _options.Save();
    }

    void DownloadChanged(Download d)
    {
        if (d.State == DownloadState.Busy) Say($"Downloading {d.Name} in the background. /model shows how far it is.", Color.Dim);
        else if (d.State == DownloadState.Done) _screen.PrintBox("downloaded", $"{d.Name} is here. Use it with: /model {d.Name}", Color.Good);
        else if (d.State == DownloadState.Failed) Say($"The download of {d.Name} failed: {d.Problem}. Go on with it in /model, tab Downloads.", Color.Error);
        _screen.RefreshPanel();
    }

    bool Free()
    {
        if (_team?.IsIdle != false) return true;
        Say("Work is still going on. Wait for it, or use /stop first.", Color.Warning);
        return false;
    }


    Task ShowMap(string wanted)
    {
        if (!_map.IsOn) { Say("The map is off. Turn it on in /settings, tab Agents.", Color.Dim); return Task.CompletedTask; }
        var clock = Stopwatch.StartNew();
        var read = _map.Refresh();
        var (files, symbols) = _map.Count;
        var state = $"{files} files with {symbols} classes, methods and functions{(read > 0 ? $"; {read} were new or changed, read in {clock.Elapsed.TotalSeconds:F1} s" : ", up to date")}{(_map.NotRead == "" ? "" : $". Not in it: {_map.NotRead}")}";
        if (_map.Problem != "") { Say(_map.Problem, Color.Warning); return Task.CompletedTask; }
        if (wanted == "save")
        {
            _workspace.WriteData("codemap.md", $"# Map of the code\n\n{state}. Made on {DateTime.Now:yyyy-MM-dd HH:mm} with /map save. aic itself does not need this file: its own map is always up to date.\n\n## Used the most\n\n{_map.Core(60)}\n\n## Everything\n\n{_map.Show(null, 2_000_000)}\n");
            Say($"Written to .aicoding/codemap.md: {state}.", Color.Dim);
            return Task.CompletedTask;
        }
        var path = Path.Combine(_workspace.Root, wanted);
        var text = wanted == "" ? $"{(_map.Core(15) is { Length: > 0 } core ? $"Used the most:\n{core}\n\n" : "")}{_map.Show(null, 5000)}" : File.Exists(path) || Directory.Exists(path) ? _map.Show(wanted) : _map.Find(wanted);
        _screen.PrintBox(wanted == "" ? "map" : $"map · {wanted}", text, Color.Accent);
        Say(state, Color.Dim);
        return Task.CompletedTask;
    }

    void ShowDiff(string diff)
    {
        foreach (var line in Shell.Shorten(diff, 30000).Split('\n'))
            Say(line, line.StartsWith('+') ? Color.Good : line.StartsWith('-') ? Color.Error : line.StartsWith("@@") ? Color.Accent : Color.Dim);
    }

    /// <summary>Commits what the tasks changed, or everything when they changed nothing.</summary>
    /// <param name="sure">Do not ask first.</param>
    /// <param name="onlyTheWork">Only the files of the tasks, and nothing when there are none: for a commit that the user did not ask for.</param>
    async Task Commit(string message, bool sure, bool onlyTheWork = false)
    {
        if (!_git.IsRepository) { Say("This project is not a git repository. Start one with: !git init", Color.Warning); return; }
        if (Working.Tasks.Any(t => !t.IsOver)) { Say("Tasks are still running.", Color.Warning); return; }
        var open = await _git.Uncommitted();
        var work = Working.ToCommit().Where(open.Contains).ToArray();
        if (work.Length == 0 && onlyTheWork) return;
        var files = work.Length > 0 ? work : [.. open];
        if (files.Length == 0) { Say("There is nothing to commit.", Color.Dim); return; }
        if (message == "")
        {
            Say("Writing a message...", Color.Dim);
            message = await Working.CommitMessage(await _git.Diff(files) is { Length: > 0 } diff ? diff : $"New files: {string.Join(", ", files)}", await _git.RecentMessages());
        }
        var mixed = files.Where(Working.ChangedBefore.Contains).ToArray();
        if (!sure || mixed.Length > 0)
        {
            var question = $"{message}\n\nCommit {files.Length} files with this message?\n{string.Join('\n', files.Take(10).Select(f => $"  {f}"))}{(files.Length > 10 ? $"\n  and {files.Length - 10} more" : "")}{(mixed.Length > 0 && work.Length > 0 ? $"\nNote: you had changes of your own in {string.Join(", ", mixed)}. They go along." : "")}";
            // Outside of the input loop, as that is what reads the answer.
            _ = Task.Run(async () =>
            {
                try
                {
                    var answer = await _screen.Ask(question, [("Commit", ""), ("Do not commit", "")], CancellationToken.None);
                    if (answer == "Do not commit") { Say("Not committed.", Color.Dim); return; }
                    await Finish(answer == "Commit" ? message : answer);
                }
                catch (Exception e) when (e is not OutOfMemoryException) { Say(e.Message, Color.Error); }
            });
            return;
        }
        await Finish(message);

        async Task Finish(string text)
        {
            var made = await _git.Commit(files, text);
            Working.Committed();
            Say($"Committed: {made}", Color.Good);
        }
    }

    /// <summary>When the work is done, and the settings say so.</summary>
    async Task CommitAfterWork()
    {
        try { if (_options.GitCommits != "off" && _screen.Interactive && Working.ToCommit().Length > 0 && Working.Tasks.All(t => t.State == State.Done || t.Committed || !t.Files.Changed.Any())) await Commit("", _options.GitCommits == "auto", onlyTheWork: true); }
        catch (Exception e) when (e is InvalidOperationException or IOException or OperationCanceledException) { Say(e.Message, Color.Error); }
    }

    void SetChangelog(string wanted)
    {
        var words = wanted.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var file = new Changelog(_workspace, _options);
        switch (words)
        {
            case ["release", var version] when Regex.IsMatch(version, @"^v?\d+(\.\d+){0,3}[\w.\-+]*$"):
                Say(file.Release(version.TrimStart('v')) ? $"The open changes are now version {version.TrimStart('v')} in {file.FileName}." : "There are no open changes in the changelog.", Color.Dim);
                return;
            case ["release", ..]: Say("For example: /changelog release 1.2.0", Color.Warning); return;
            case ["on"] or ["keep"]: _options.Changelog = "keep"; break;
            case ["dated"]: _options.Changelog = "dated"; break;
            case ["off"]: _options.Changelog = "off"; break;
            default: Say("Choose on, off, dated, or release with a version.", Color.Warning); return;
        }
        _options.Save();
        Say(_options.Changelog == "off" ? "No changelog." : $"From the next task, every change is written to {file.FileName}.", Color.Dim);
    }

    void ShowTasks()
    {
        if (Working.Tasks.Length == 0) Say("No tasks yet.", Color.Dim);
        foreach (var t in Working.Tasks) _screen.PrintBox($"task {t.Id}", $"  {t.State.ToString().ToLowerInvariant(),-8} {t.Clock.Elapsed:m\\:ss}  {t.Role.Name}: {t.Title}{string.Concat(t.Files.Changed.Select(f => $"\n     {f}"))}{string.Concat((t.Toolbox?.Plan ?? []).Select((p, i) => $"\n     {p.Mark(false)} {i + 1}. {p.Shown}"))}", Color.Task(t.Id));
    }

    void Swap(WorkItem task, bool undo)
    {
        if (!task.IsOver) { Say("This task is still working. Stop it first.", Color.Warning); return; }
        var (restored, skipped) = Working.Swap(task, undo);
        Say(restored.Count == 0 && skipped.Count == 0 ? "Nothing to change back." : $"{(undo ? "Undid" : "Redid")} task {task.Id}: {string.Join(", ", restored)}", Color.Dim);
        if (skipped.Count > 0) Say($"Left alone, because they were changed again later: {string.Join(", ", skipped)}", Color.Warning);
        if (restored.Count > 0) _shellOutput = $"(The user {(undo ? "undid" : "redid")} the changes of task {task.Id} in: {string.Join(", ", restored)})";
    }

    void ShowMemory()
    {
        var all = _memory.All;
        _screen.PrintBox("memory", all.Count == 0 ? "Nothing yet. Just say how you like things, or use /remember." : string.Join('\n', all.Select((m, i) => $"{i + 1,3}. {m.Text}{(m.Project ? "  (this project)" : "")}")), Color.Memory);
        Say($"Files: {LongTermMemory.UserFile} and {_memory.ProjectFile}", Color.Dim);
    }

    void ShowLibrary()
    {
        foreach (var kind in (string[])["practices", "roles", "skills", "commands", "starters"])
            Say($"{kind}: {string.Join(", ", _library.All(kind).Select(d => d.Name))}");
        Say($"They are text files in {Options.Home}. A file with the same name in {Options.UserFolder}\\<kind> goes before it, and one in .aicoding\\<kind> of your project goes first.", Color.Dim);
    }

    void ShowStatus()
    {
        if (_seats is not { } seats)
        {
            Say($"No model is loaded. Choose one with /model. MCP: {(_servers.Count == 0 ? "none" : string.Join(", ", _servers.Select(s => s.Name)))}. Session: {_session.Name}.", Color.Warning);
            return;
        }
        List<string> lines = [];
        void Line(string name, string value) => lines.Add($"{name,-11} {value}");
        if (_engine is { } e)
        {
            Line("model", $"{e.File.Name}, {e.File.SizeGb:F1} GB, on {e.Device}");
            Line("context", $"{e.Used} of {e.ContextSize} tokens in use, shared by all tasks ({_options.ContextPrecision})");
            Line("compression", $"{_options.Compression}, from {_options.CompressAt}% of the context per conversation");
            Line("memory", $"{e.VramGb:F1} GB of graphics memory, limit {_options.MaxVramGb} GB");
            Line("sampling", $"temperature {e.Advised.Temperature:0.##}, top-k {e.Advised.TopK}, top-p {e.Advised.TopP:0.##}");
        }
        if (seats.Online.Count > 0)
        {
            Line("works with", WhoUsesWhat());
            foreach (var m in seats.Online) Line("online", $"{m.Name}, {_access.KeyFrom(m.Service)}, up to {m.Context / 1000}k of context");
            Line("cost", $"{(_ledger.Told is { Length: > 0 } told ? told : "nothing yet")} in this conversation; {(_options.SpendingLimit > 0 ? $"asks at ${_options.SpendingLimit:0.##}" : "no limit")}; with the prices of {Catalog.Checked}");
        }
        Line("agents", $"up to {AgentsAtOnce} coding agents at the same time{(AgentsAtOnce < _options.ParallelTasks ? $" ({_options.ParallelTasks} asked for)" : "")}, thinking {_options.Thinking}, questions {_options.Questions}");
        Line("allowed", string.Join(", ", _options.Permissions.Select(p => $"{p.Key}: {p.Value}")));
        Line("mcp", _servers.Count == 0 ? "none" : string.Join(", ", _servers.Select(s => $"{s.Name} ({s.Tools.Count} tools)")));
        Line("session", _session.Name);
        _screen.PrintBox(Updater.IsDeveloperVersion ? "status · *Developer*" : "status", string.Join('\n', lines), Color.Accent);
    }

    async Task Restart(Session session, string text)
    {
        if (!Free()) return;
        // The same conversation with other settings goes on counting.
        if (session != _session) _ledger.Clear();
        _session = session;
        // Settings that were changed while work was going on count from now.
        if (_team == null || Needs != _loaded) await LoadOrGoBack();
        else
        {
            _team.Dispose();
            await _seats!.Clear();
            _team = NewTeam(_team);
        }
        Say(text, Color.Dim);
    }

    static string When(DateTime time) => (DateTime.Today - time.Date).Days switch { 0 => $"today {time:HH:mm}", 1 => $"yesterday {time:HH:mm}", < 7 => $"{time.ToString("dddd HH:mm", System.Globalization.CultureInfo.InvariantCulture)}", _ => $"{time:yyyy-MM-dd HH:mm}" };

    static MenuItem Row(Session session, bool withFolder)
    {
        var (title, messages) = session.Summary();
        return new($"{When(session.Changed)}{(withFolder ? $"  {Path.GetFileName(session.Folder)}" : "")}", Cut(title, 90), $"{messages} messages, in {session.Folder}");
    }

    async Task Resume(string wanted)
    {
        var all = _sessions.All().Where(s => s.Name != _session.Name).ToList();
        if (all.Count == 0) { Say("There is no earlier conversation in this folder. /sessions shows those in other folders.", Color.Dim); return; }
        var chosen = wanted == "last" ? 0 : _screen.Choose("Earlier conversations in this folder", [.. all.Select(s => Row(s, false))]);
        if (chosen >= 0) await GoOn(all[chosen]);
    }

    /// <summary>Picks up a conversation: the coordinator knows it again, and the user sees it again.</summary>
    async Task GoOn(Session session)
    {
        if (!Free()) return;
        var entries = session.Entries;
        const int most = 40;
        if (entries.Count > most) Say($"... {entries.Count - most} earlier messages", Color.Dim);
        foreach (var (at, who, text) in entries.TakeLast(most))
            if (who == "User") _screen.PrintBox($"you, {When(at.LocalDateTime)}", text, Color.Accent);
            else if (who == "Plan") _screen.PrintBox("plan", text, Color.Plan);
            else if (who == "Assistant") Say(text);
            else Say($"{who}{(who.StartsWith("Task") ? $": {text}" : "")}", Color.Dim);
        await Restart(session, "This is where you were. Just go on.");
    }

    void ShowSessions()
    {
        var all = _sessions.Everywhere().Take(200).ToList();
        if (all.Count == 0) { Say("There are no conversations yet.", Color.Dim); return; }
        var chosen = _screen.Choose("Conversations in all folders", [.. all.Select(s => Row(s, true))]);
        if (chosen < 0) return;
        // The agents may only work in the folder where aic was started, so this one needs its own window.
        if (all[chosen].Folder.Equals(_workspace.Root, StringComparison.OrdinalIgnoreCase)) Say("That one is in this folder: use /resume.", Color.Dim);
        else Say($"That conversation belongs to another folder. Open it in a new terminal with:\n  aic \"{all[chosen].Folder}\" --resume \"{all[chosen].Name}\"", Color.Accent);
    }

    // ---- Settings ----

    /// <summary>Opens the settings screen, and afterwards does what the changes need.</summary>
    async Task OpenSettings(string tab = "", string group = "")
    {
        // What the model itself depends on, and what the coordinator was told when it started.
        string Coordinator() => JsonSerializer.Serialize(new object[] { _options.Compression, _options.CompressAt, _options.Questions, _options.ThinkingOf("coordinator") });
        var (coordinator, model) = (Coordinator(), _options.Model);
        var tabs = new SettingsTabs(_options, _models, _style, _memory, _library, ApplyLook);
        _screen.OpenPanel("aic settings", tabs.Build, tab, group);
        ApplyLook();
        if (_team != null && Needs == _loaded && coordinator == Coordinator()) return;
        // Nothing was loaded yet because the user wants to choose: then looking at the settings does not choose for them.
        if (_team == null && _loaded == null && !_options.LoadModelAtStart && _options.Model == model) return;
        if (_team?.IsIdle == false) { Say("Saved. A part of it counts after /new or a restart, as work is going on now.", Color.Dim); return; }
        if (_team == null || Needs != _loaded) await LoadOrGoBack(); else await Restart(_session, "The coordinator starts again with the new settings, and still knows the conversation.");
    }

    IEnumerable<string> ThinkingRoles() => _library.All("roles").Select(r => r.Name).Prepend("coordinator");

    /// <summary>"/think max" is for everybody, "/think reviewer max" for one role, and without anything the settings open.</summary>
    async Task ChooseThinking(string wanted)
    {
        var before = _options.ThinkingOf("coordinator");
        var words = wanted.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        switch (words)
        {
            case []: await OpenSettings("Agents", "Thinking"); return;
            case [var all] when Options.ThinkingLevels.Contains(all): _options.Thinking = all; break;
            case [var role, var level] when ThinkingRoles().Contains(role) && (Options.ThinkingLevels.Contains(level) || level == "same"): _options.ThinkingPerRole[role] = level; break;
            default: Say("For example: /think max, or /think reviewer minimum. Levels: auto, off, minimum, medium, max.", Color.Warning); return;
        }
        _options.Save();
        Say($"Thinking: {string.Join(", ", ThinkingRoles().Select(r => $"{r} {_options.ThinkingOf(r)}"))}. Counts from the next task.", Color.Dim);
        // The coordinator has one long conversation, which has to begin again for this.
        if (_options.ThinkingOf("coordinator") == before) return;
        if (Working.IsIdle) await Restart(_session, "The coordinator starts again with this, and still knows the conversation."); else Say("For the coordinator it counts after /new or a restart, as work is going on now.", Color.Dim);
    }

    async Task OpenStyle(string wanted)
    {
        var language = _style.All().FirstOrDefault(l => l.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase) || l.Extensions.Contains("." + wanted.TrimStart('.'), StringComparer.OrdinalIgnoreCase));
        if (wanted != "" && language == null) Say($"There is no style for \"{wanted}\". There is: {string.Join(", ", _style.All().Select(l => l.Name))}", Color.Warning);
        else await OpenSettings("Style", language?.Title ?? "");
    }

    public void Dispose()
    {
        _stats?.Dispose();
        _screen.Close();
        _downloads.PauseAll();
        _team?.Dispose();
        _engine?.Dispose();
        foreach (var server in _servers) server.Dispose();
    }
}
