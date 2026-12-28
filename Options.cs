using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AiCoding;

/// <summary>Describes an option. It becomes a comment in options.json.</summary>
[AttributeUsage(AttributeTargets.Property)]
sealed class AboutAttribute(string text) : Attribute
{
    public string Text { get; } = text;
}

/// <summary>
/// Every setting. Lives in options.json next to the app and can be edited by hand.
/// To add an option, add a property here: the file and its comments follow by themselves.
/// </summary>
sealed class Options
{
    [About("The model to start with: (part of) a file name. Empty takes the first one found. /model changes it.")]
    public string Model { get; set; } = "MiniCPM5-15B-A2.5B-IQ3_M";
    [About("Folders to search for .gguf models. Relative paths start at the folder with this file.")]
    public string[] ModelFolders { get; set; } = ["models", @"%USERPROFILE%\.lmstudio\models"];
    [About("Where models from Hugging Face are kept. One model is several GB, so choose another disk when this one is full.")]
    public string DownloadFolder { get; set; } = DataFolders.Models;
    [About("Size of the context window in tokens. All tasks share it, and a single task may use all of it. A model that supports less gets its own maximum.")]
    public int ContextSize { get; set; } = 262144;
    [About("How the context is stored on the graphics card: q8 (half the memory, practically no loss) or f16 (exact).")]
    public string ContextPrecision { get; set; } = "q8";
    [About("Automatic compression of long conversations. smart: shortens old tool results and thoughts first, and summarises when that is not enough. summary: only summarises. off: only when the whole context is full.")]
    public string Compression { get; set; } = "smart";
    [About("How much of the context one conversation may fill before it is compressed, in percent. Lower is faster, as reading slows down with everything that is already there. Higher remembers more details.")]
    public int CompressAt { get; set; } = 40;
    [About("How many tokens the graphics card reads in one go, 128 to 2048. 1024 reads long texts about 20 percent faster than 512, but takes almost 1 GB more memory.")]
    public int ReadStep { get; set; } = 512;
    [About("How much of the model is kept in the normal memory of the PC instead of on the graphics card, in percent. 0 is the fastest. Raise it a little at a time for a model that just does not fit, or for a smaller card: every step is slower. Costs the least with models made of experts, such as MiniCPM5, as only the experts move.")]
    public int InNormalMemory { get; set; }
    [About("Warns when a model with its context needs more graphics memory than this, in GB.")]
    public double MaxVramGb { get; set; } = 12;
    [About("How many coding agents work at the same time, 1 to 4. More tasks than this wait their turn. Also with /agents.")]
    public int ParallelTasks { get; set; } = 4;
    [About("How much the workers think before they act. auto: decided for every task, by how difficult it is. off, minimum, medium, max: always that much. More thinking can help with difficult work and is much slower. MiniCPM5 did better with off in our tests.")]
    public string Thinking { get; set; } = "off";
    [About("Thinking per role, which goes before the setting above: the coordinator, and every worker role such as coder or reviewer. \"same\" follows the setting above. The coordinator does not think unless you choose it here, so that it answers quickly.")]
    public Dictionary<string, string> ThinkingPerRole { get; set; } = new() { ["coordinator"] = "off", ["coder"] = "same", ["explorer"] = "same", ["reviewer"] = "max", ["tester"] = "same" };
    [About("Creativity. 0 uses what the makers of the model advise.")]
    public double Temperature { get; set; }
    [About("Lets every worker compare its finished files with your request and your wishes before it may stop. Takes a little longer and catches many mistakes.")]
    public bool SelfCheck { get; set; } = true;
    [About("Keeps a map of the code: which classes, methods and functions there are, on which lines, and who uses them. The agents look things up in it instead of reading whole files. It keeps itself up to date, costs no tokens, and turns itself off in a project whose language it cannot read.")]
    public bool CodeMap { get; set; } = true;
    [About("The most steps (replies with tool calls) a worker may take for one task.")]
    public int MaxSteps { get; set; } = 80;
    [About("Seconds before a command is stopped, unless the worker asks for more.")]
    public int CommandTimeout { get; set; } = 180;
    [About("What the workers may do: allow, ask or deny. edit = change files in the project (always undoable with /undo), command = run commands, web = read web pages, mcp = use tools of the MCP servers below.")]
    public Dictionary<string, string> Permissions { get; set; } = new() { ["edit"] = "allow", ["command"] = "ask", ["web"] = "ask", ["mcp"] = "ask" };
    [About("Always write every change to CHANGELOG.md. off: no. keep: in the style of keepachangelog.com, with Added, Changed, Fixed and so on below Unreleased. dated: a list per day. A worker cannot finish before it has said what changed.")]
    public string Changelog { get; set; } = "off";
    [About("Git commits when the work on your request is done. off: only with /commit. ask: proposes one. auto: commits by itself. Only the files of the work are committed, and nothing is ever pushed.")]
    public string GitCommits { get; set; } = "off";
    [About("What happens when something is really in doubt. ask: you get a question with choices. auto: it decides by itself and tells you what it chose.")]
    public string Questions { get; set; } = "ask";
    [About("Commands that never need approval: everything that starts with one of these. Chained commands always ask. Building, testing and looking at git are always allowed.")]
    public string[] AllowedCommands { get; set; } = [];
    [About("Commands that are always refused, also in auto mode: everything that contains one of these.")]
    public string[] DeniedCommands { get; set; } = ["git push", "git reset --hard", "git clean", "format-volume", "shutdown", "restart-computer"];
    [About("Checks a file right after a worker changed it, by extension. {file} is the file. Mistakes go straight back to the worker. Skipped when the program is not installed. JSON, XML and PowerShell are always checked.")]
    public Dictionary<string, string> Checks { get; set; } = new() { [".php"] = "php -l {file}", [".js"] = "node --check {file}", [".mjs"] = "node --check {file}", [".cjs"] = "node --check {file}", [".py"] = "python -I -c \"import sys,ast;ast.parse(open(sys.argv[1],encoding='utf-8').read(),sys.argv[1])\" {file}" };
    [About("Formats a file right after a worker changed it, by extension. For example: \".css\": \"npx prettier --write {file}\"")]
    public Dictionary<string, string> Formatters { get; set; } = [];
    [About("MCP servers whose tools the workers can use. For example: \"docs\": { \"command\": \"C:\\\\tools\\\\docs-mcp.exe\", \"arguments\": [\"--stdio\"] }")]
    public Dictionary<string, McpServer> McpServers { get; set; } = [];
    [About("The colours and the animation. /theme shows them all.")]
    public string Theme { get; set; } = "ember";
    [About("fixed: the header stays at the top and the input at the bottom, and only the middle moves (PgUp, PgDn or the mouse wheel). flowing: everything moves down with the text, as in an ordinary terminal.")]
    public string Layout { get; set; } = "fixed";
    [About("Shows the logo in large pixels while the model loads. Any key goes on to the app.")]
    public bool Splash { get; set; } = true;
    [About("Moving signs and travelling light while work is going on.")]
    public bool Animations { get; set; } = true;
    [About("Shows the processor, memory, graphics card and disk in the status line: green is fine, yellow is getting full, red is almost full.")]
    public bool SystemStats { get; set; } = true;
    [About("Warns in the conversation, with advice, when the memory, the graphics memory or a disk is almost full.")]
    public bool SystemWarnings { get; set; } = true;
    [About("From how many percent memory counts as almost full (red). Yellow begins 15 lower. The graphics memory gets 5 more, as the model fills a large part of it on purpose. A disk is red below 15 GB of free space.")]
    public int RedFrom { get; set; } = 90;
    [About("How much of the work you see. quiet: only answers, results and problems. normal: also every step of the workers. detailed: also the changes in the code and the output of commands. Tab always shows everything of one agent.")]
    public string Output { get; set; } = "normal";
    [About("Where the conversations and what you typed are kept, per project folder. Counts after a restart.")]
    public string SessionFolder { get; set; } = DataFolders.Conversations;
    [About("Models per role, which go before the model above: the coordinator, and every worker role such as coder or reviewer. \"same\" uses the model above. Otherwise the name of an online model, such as claude:claude-opus-5-6. /model, tab Online, sets them.")]
    public Dictionary<string, string> ModelPerRole { get; set; } = new() { ["coordinator"] = "same", ["coder"] = "same", ["explorer"] = "same", ["reviewer"] = "same", ["tester"] = "same", ["auditor"] = "same" };
    [About("How much the online models think: auto (medium, and more for the roles that think the most), low, medium, high, xhigh or max. More costs more. A model that does not know a level takes the nearest one.")]
    public string OnlineEffort { get; set; } = "auto";
    [About("From how many tokens a conversation with an online model is summarised, 20000 to 900000. Lower is cheaper, as every step pays for reading all of it. Higher remembers more details. Never beyond the length from which a model costs more, and at most 70 percent of what the model can read.")]
    public int OnlineCompressAt { get; set; } = 150000;
    [About("What the online models may cost in one conversation, in US dollars. At this limit aic stops and asks. It counts with the prices of our list, so the bill can be a little different. 0: no limit.")]
    public double SpendingLimit { get; set; } = 2;
    [About("The address of your own server for models, such as LM Studio (http://localhost:1234/v1), Ollama (http://localhost:11434/v1), llama-server or vLLM. On this PC or on another one of yours.")]
    public string OnlineServer { get; set; } = "http://localhost:1234/v1";
    [About("Names of environment variables with a key that aic may use, such as OPENAI_API_KEY. It asks before it adds one. Keys from /login are not here: Windows keeps those.")]
    public string[] KeysFromEnvironment { get; set; } = [];
    [About("How a model is asked to call tools. auto: what did best in our tests. own: always in the way its makers taught it. common: always in the way of Qwen, explained to it. Try another one when a model does not use its tools well.")]
    public string ToolCalls { get; set; } = "auto";
    [About("On: aic loads the model of the last time when it starts, without asking. Off: it asks first, and you can take the last one, another one, or download a new one.")]
    public bool LoadModelAtStart { get; set; }
    [About("Goes on with the last conversation in the folder when aic starts.")]
    public bool ResumeAtStart { get; set; }
    [About("New versions of aic. notify: looks once a day and tells you. auto: also installs them, for the next start. off: never looks. /update always works.")]
    public string Updates { get; set; } = "notify";
    [About("Learns your lasting preferences from what you say. Turn off to only remember with /remember.")]
    public bool LearnPreferences { get; set; } = true;

    public sealed class McpServer
    {
        string[] _arguments = [];
        Dictionary<string, string> _environment = [];

        public string Command { get; set; } = "";
        // "null" in the file means nothing here too.
        public string[] Arguments { get => _arguments; set { if (value != null) _arguments = value; } }
        public Dictionary<string, string> Environment { get => _environment; set { if (value != null) _environment = value; } }
        public bool Enabled { get; set; } = true;

        // The names that most descriptions of MCP servers use. Read, and written back under our own names.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string[]? Args { get => null; set { if (value is { Length: > 0 }) _arguments = value; } }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, string>? Env { get => null; set { if (value is { Count: > 0 }) _environment = value; } }
    }

    public static readonly string[] ThinkingLevels = ["auto", "off", "minimum", "medium", "max"];

    /// <summary>The level that was set for a role: auto, off, minimum, medium or max.</summary>
    public string ThinkingOf(string role) => ThinkingPerRole.GetValueOrDefault(role, "same") is var own && ThinkingLevels.Contains(own) ? own : role == "coordinator" ? "off" : Thinking;

    /// <summary>The most tokens to think before each step. 0 is no thinking.</summary>
    /// <param name="advice">What was decided for this task, which counts when the setting is auto.</param>
    public int ThinkingBudget(string role, string? advice) =>
        (ThinkingOf(role) is var level and not "auto" ? level : advice?.Trim().ToLowerInvariant()) switch { "off" => 0, "minimum" => 500, "max" => 10000, _ => 3000 };

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };


    /// <summary>The app's own folder: the nearest one above the program that holds the engine.</summary>
    public static string Home { get; } = FindHome();

    /// <summary>
    /// Where the settings, the memory and the user's own texts are. Never in the program itself once it is installed, as an update
    /// replaces that. Whoever runs from the source keeps everything together.
    /// </summary>
    public static string UserFolder { get; } = File.Exists(Path.Combine(Home, "AiCoding.csproj")) ? Home : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AIC");

    internal static string FilePath { get; set; } = Path.Combine(UserFolder, "options.json");   // tests use another

    /// <summary>The user's own version of a file of the app, which goes before the original.</summary>
    public static string OwnCopy(string name)
    {
        var own = Path.Combine(UserFolder, name);
        if (!File.Exists(own) && File.Exists(Path.Combine(Home, name)))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(own)!);
            File.Copy(Path.Combine(Home, name), own);
        }
        return own;
    }

    static string FindHome()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "native", "vulkan"))) return dir.FullName;
        return AppContext.BaseDirectory;
    }

    /// <summary>What went wrong with the file, to tell the user.</summary>
    [JsonIgnore] public string Problem { get; private set; } = "";

    // How every option stood in the file when it was last read or written.
    readonly Dictionary<string, string> _inFile = [];
    string? _modelForNow;

    static PropertyInfo[] All { get; } = [.. typeof(Options).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetCustomAttribute<JsonIgnoreAttribute>() == null)];
    static string Write(PropertyInfo p, object? value) => JsonSerializer.Serialize(value, p.PropertyType, Json);

    /// <summary>Uses a model this time, without changing the settings.</summary>
    public void UseForNow(string model) => Model = _modelForNow = model;

    public static Options Load()
    {
        var options = new Options();
        if (File.Exists(FilePath))
            try { options = Read() ?? options; }
            catch (JsonException e)
            {
                File.Copy(FilePath, FilePath + ".broken", overwrite: true);
                options.Problem = $"options.json has a mistake ({e.Message}). The standard settings are used now; your version is kept as options.json.broken.";
            }
        foreach (var p in All) options._inFile[p.Name] = Write(p, p.GetValue(options));
        // Without -I, Python would run a file named ast.py of the project itself.
        if (options.Checks.GetValueOrDefault(".py")?.StartsWith("python -c \"import sys,ast;") == true) options.Checks[".py"] = new Options().Checks[".py"];
        options.ParallelTasks = Math.Clamp(options.ParallelTasks, 1, 4);
        if (options.Changelog is not ("keep" or "dated")) options.Changelog = "off";
        if (!ThinkingLevels.Contains(options.Thinking)) options.Thinking = "auto";
        options.InNormalMemory = Math.Clamp(options.InNormalMemory, 0, 100);
        options.RedFrom = Math.Clamp(options.RedFrom, 30, 98);
        options.CompressAt = Math.Clamp(options.CompressAt, 5, 95);
        options.ContextSize = Math.Max(options.ContextSize, 16384);
        if (options.OnlineEffort is not ("low" or "medium" or "high" or "xhigh" or "max")) options.OnlineEffort = "auto";
        options.OnlineCompressAt = Math.Clamp(options.OnlineCompressAt, 20000, 900000);
        options.SpendingLimit = Math.Max(0, options.SpendingLimit);
        if (options.ToolCalls is not ("own" or "common")) options.ToolCalls = "auto";
        options.MaxSteps = Math.Max(options.MaxSteps, 5);
        options.CommandTimeout = Math.Clamp(options.CommandTimeout, 5, 1800);
        options.Save();
        return options;
    }

    static Options? Read()
    {
        var options = JsonSerializer.Deserialize<Options>(File.ReadAllText(FilePath), Json);
        if (options == null) return null;
        // "null" for an option means nothing, so the standard one is used.
        var standard = new Options();
        foreach (var p in All) if (p.GetValue(options) == null) p.SetValue(options, p.GetValue(standard));
        return options;
    }

    public void Save()
    {
        // Somebody else may have changed the file: the user in Notepad, or another aic. What was not changed here is taken from there.
        Options? there = null;
        try { if (File.Exists(FilePath)) there = Read(); } catch (Exception e) when (e is JsonException or IOException) { /* half written; ours is complete */ }
        if (there != null)
            foreach (var p in All)
                if (_inFile.TryGetValue(p.Name, out var before) && Write(p, p.GetValue(this)) == before && Write(p, p.GetValue(there)) != before) p.SetValue(this, p.GetValue(there));
        var model = Model;
        if (_modelForNow != null && Model == _modelForNow) Model = there?.Model ?? new Options().Model;

        var text = new StringBuilder("{\n");
        var properties = All;
        foreach (var p in properties)
            text.Append($"  // {p.GetCustomAttribute<AboutAttribute>()?.Text}\n")
                .Append($"  \"{JsonNamingPolicy.CamelCase.ConvertName(p.Name)}\": {JsonSerializer.Serialize(p.GetValue(this), p.PropertyType, Json)}{(p == properties[^1] ? "" : ",")}\n");
        Files.WriteSafely(FilePath, text.Append("}\n").ToString());
        foreach (var p in All) _inFile[p.Name] = Write(p, p.GetValue(this));
        Model = model;
    }
}

static class Files
{
    /// <summary>Replaces a file in one go, so a crash never leaves half of it.</summary>
    public static void WriteSafely(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // With a name of its own: the app may be open twice, and both may save the same file at the same moment.
        var temp = $"{path}.{Environment.ProcessId}-{Guid.NewGuid():N}.new";
        try
        {
            File.WriteAllText(temp, text);
            File.Move(temp, path, overwrite: true);
        }
        catch { try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } throw; }
    }
}
