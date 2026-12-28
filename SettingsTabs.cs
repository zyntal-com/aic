using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using AiCoding.Engine;
using AiCoding.Memory;
using AiCoding.Ui;

namespace AiCoding;

/// <summary>What is on the settings screen: every option, in tabs and groups. Changes are saved at once.</summary>
sealed class SettingsTabs(Options options, Models models, StyleGuide style, LongTermMemory memory, Library library, Action onChange)
{
    bool _styleHere;

    /// <summary>The options that have a place on the screen. A test makes sure that none is forgotten.</summary>
    public HashSet<string> Covered { get; } = [];

    static readonly (string, string)[] OnOff = [("on", ""), ("off", "")];
    static readonly (string, string)[] Levels = [("auto", "decided for every task, by how difficult it is"), ("off", "the fastest"), ("minimum", "a short thought"), ("medium", "good for ordinary work"), ("max", "for difficult problems, slow")];

    public List<SettingTab> Build() =>
    [
        new("Model",
        [
            new("Model",
            [
                Text(nameof(Options.Model), "Model") with
                {
                    AsList = true, Value = () => Online.Catalog.Find(options.Model) is { } online ? $"{online.Name} (online)" : models.Find(options.Model)?.Name ?? $"{options.Model} (not found)",
                    Choices = [.. models.All().Select(m => (m.Name, $"{m.SizeGb:F1} GB{(Bench.Results().TryGetValue(m.Name, out var r) ? "   " + r.Describe() : "")}"))],
                },
                Switch(nameof(Options.LoadModelAtStart), "Load it at start"),
                Choice(nameof(Options.ToolCalls), "Way of calling tools", ("auto", "what did best"), ("own", "as its makers taught it"), ("common", "the way of Qwen")),
                Text(nameof(Options.ModelFolders), "Folders with models"),
                Text(nameof(Options.DownloadFolder), "Downloads go to"),
                Number(nameof(Options.Temperature), "Creativity", 0, 2) with { Mark = () => options.Temperature == 0 ? "  (what the makers advise)" : "" },
            ]),
            new("Context",
            [
                Choice(nameof(Options.ContextSize), "Size", ("32768", "32k"), ("65536", "64k"), ("131072", "128k"), ("262144", "256k"), ("524288", "512k, only for models that support it")) with { AsList = true, Mark = () => $"  ({options.ContextSize / 1024}k)" },
                Choice(nameof(Options.ContextPrecision), "Precision", ("q8", ""), ("f16", "")),
                Choice(nameof(Options.ReadStep), "Read step", ("256", "least memory"), ("512", ""), ("1024", "faster, almost 1 GB more"), ("2048", "takes over 2 GB more")) with { AsList = true },
                Choice(nameof(Options.InNormalMemory), "Part in normal memory", ("0", "everything on the graphics card, the fastest"), ("10", "a little"), ("25", ""), ("50", "slow"), ("75", ""), ("100", "the slowest")) with { AsList = true, Mark = () => options.InNormalMemory == 0 ? "%" : "%  (slower)" },
                Number(nameof(Options.MaxVramGb), "Memory limit in GB", 1, 1000),
            ]),
            new("Compression of long conversations",
            [
                Choice(nameof(Options.Compression), "Way", ("smart", ""), ("summary", ""), ("off", "")),
                Number(nameof(Options.CompressAt), "Begins at percent of the context", 5, 95),
            ]),
        ]),
        new("Agents",
        [
            new("Team",
            [
                Choice(nameof(Options.ParallelTasks), "Coding agents at the same time", ("1", ""), ("2", ""), ("3", ""), ("4", "")) with { AsList = true },
                Choice(nameof(Options.Questions), "When in doubt", ("ask", ""), ("auto", "")),
                Switch(nameof(Options.CodeMap), "Map of the code"),
                Switch(nameof(Options.SelfCheck), "Check own work at the end"),
                Number(nameof(Options.MaxSteps), "Most steps per task", 5, 1000),
            ]),
            new("Thinking", [Choice(nameof(Options.Thinking), "Everybody", Levels) with { AsList = true }, .. library.All("roles").Select(r => r.Name).Prepend("coordinator").Select(Thinking)]),
        ]),
        new("Online",
        [
            new("Who uses what", [.. options.ModelPerRole.Keys.Select(RoleModel)]),
            new("Use",
            [
                Choice(nameof(Options.OnlineEffort), "How much they think", ("auto", "medium, and more for the roles that think the most"), ("low", "the cheapest"), ("medium", ""), ("high", ""), ("xhigh", ""), ("max", "the most expensive")) with { AsList = true },
                Choice(nameof(Options.OnlineCompressAt), "Summarise from", ("60000", "60k, the cheapest"), ("100000", "100k"), ("150000", "150k"), ("300000", "300k, remembers more details"), ("600000", "600k, expensive")) with { AsList = true, Mark = () => $"  ({options.OnlineCompressAt / 1000}k tokens)" },
                Number(nameof(Options.SpendingLimit), "Ask at this many dollars", 0, 10000),
                Text(nameof(Options.OnlineServer), "Your own server"),
                Text(nameof(Options.KeysFromEnvironment), "Use keys from"),
            ]),
        ]),
        new("Permissions",
        [
            new("What the agents may do", [.. options.Permissions.Keys.Select(Permission)]),
            new("Commands",
            [
                Text(nameof(Options.AllowedCommands), "Never ask for"),
                Text(nameof(Options.DeniedCommands), "Always refuse"),
                Number(nameof(Options.CommandTimeout), "Stop after seconds", 5, 1800),
            ]),
        ]),
        new("Style",
        [
            new("Where it counts", [new("Save choices for", "A choice for this project goes before the one for all projects.", () => _styleHere ? "this project" : "all projects", v => _styleHere = v == "this project", [("all projects", ""), ("this project", "")]), AllAtOnce("All languages at once", style.All())]),
            .. style.All().Select(l => new SettingGroup(l.Title, [AllAtOnce("All at once", [l]), .. l.Options.Select(o => Style(l, o))])),
        ]),
        new("Git & docs",
        [
            new("Git", [Choice(nameof(Options.GitCommits), "Commit after the work", ("off", ""), ("ask", ""), ("auto", ""))]),
            new("Documents",
            [
                Choice(nameof(Options.Changelog), "Always write the changelog", ("off", ""), ("keep", ""), ("dated", "")),
                Open("Style of README.md", "The default style that /init and /readme follow. Opens in Notepad.", Path.Combine("skills", "readme.md")),
            ]),
        ]),
        new("Memory",
        [
            new("Learning", [Switch(nameof(Options.LearnPreferences), "Learn from what you say"), new("Remember something", "One clear wish for all your projects. Start with project: for only this one.", () => "", Remember)]),
            new("Conversations", [Switch(nameof(Options.ResumeAtStart), "Go on with the last one at start"), Text(nameof(Options.SessionFolder), "Kept in")]),
            new("What is remembered", [.. memory.All.Select(m => new Setting(m.Text, m.Project ? "For this project. Choose forget to remove it." : "For all projects. Choose forget to remove it.", () => "keep", v => { if (v == "forget") memory.Forget(m.Text); }, [("keep", ""), ("forget", "removes it for good")]) { AsList = true })]),
        ]),
        new("Look",
        [
            new("Colours and movement",
            [
                Choice(nameof(Options.Theme), "Theme", [.. Theme.All.Select(t => (t.Name, $"{t.Frames[^1]}  {t.Description}"))]) with { AsList = true, Preview = Theme.Use },
                Switch(nameof(Options.Splash), "Logo at the start"),
                Switch(nameof(Options.Animations), "Animations"),
            ]),
            new("Screen", [Choice(nameof(Options.Layout), "Header and input", ("fixed", ""), ("flowing", ""))]),
            new("This PC",
            [
                Switch(nameof(Options.SystemStats), "Meters in the status line"),
                Switch(nameof(Options.SystemWarnings), "Warn when almost full"),
                Number(nameof(Options.RedFrom), "Red from percent", 30, 98),
            ]),
            new("Work", [Choice(nameof(Options.Output), "How much you see", ("quiet", ""), ("normal", ""), ("detailed", ""))]),
        ]),
        new("Tools",
        [
            new("Check a file after every change", Commands(nameof(Options.Checks), options.Checks)),
            new("Format a file after every change", Commands(nameof(Options.Formatters), options.Formatters)),
            new("MCP servers", Servers()),
            new("Updates", [Choice(nameof(Options.Updates), "New versions of aic", ("notify", ""), ("auto", ""), ("off", ""))]),
            new("File", [Open("options.json", "All settings are in this file. Changes in Notepad count after a restart.", Path.Combine(Options.UserFolder, "options.json"))]),
        ]),
    ];

    // ---- The kinds of rows ----

    PropertyInfo Property(string name) { Covered.Add(name); return typeof(Options).GetProperty(name)!; }
    static string About(PropertyInfo p) => p.GetCustomAttribute<AboutAttribute>()?.Text ?? "";
    static string Show(object? value) => value switch { bool on => on ? "on" : "off", string[] list => string.Join("; ", list), IFormattable number => number.ToString(null, CultureInfo.InvariantCulture), _ => $"{value}" };

    void Save(Action change)
    {
        change();
        options.Save();
        onChange();
    }

    /// <summary>The model of one role: the one of everybody, or an online one.</summary>
    Setting RoleModel(string role)
    {
        Property(nameof(Options.ModelPerRole));
        return new(char.ToUpperInvariant(role[0]) + role[1..], $"The model for the {role}. \"same\" is the one that everybody uses. More models, and those of your own server, are in /model, tab Online.",
            () => Online.Catalog.Find(options.ModelPerRole[role])?.Name ?? options.ModelPerRole[role], v => Save(() => options.ModelPerRole[role] = v),
            [("same", "the model that everybody uses"), .. Online.Service.All.Where(s => s != Online.Service.ChatGpt).SelectMany(Online.Catalog.Of).Select(m => (m.Key, m.Name)),
             .. Online.Catalog.IsOnline(options.ModelPerRole[role]) && Online.Catalog.Find(options.ModelPerRole[role]) is { Price: null } own ? ((string, string)[])[(own.Key, own.Name)] : []]) { AsList = true };
    }

    Setting Text(string name, string label)
    {
        var p = Property(name);
        return new(label, About(p), () => Show(p.GetValue(options)), v => Save(() => p.SetValue(options, p.PropertyType == typeof(string[]) ? v.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            : p.PropertyType == typeof(int) ? int.Parse(v, CultureInfo.InvariantCulture) : p.PropertyType == typeof(bool) ? v == "on" : v)));
    }

    Setting Choice(string name, string label, params (string, string)[] choices) => Text(name, label) with { Choices = choices };

    Setting Switch(string name, string label) => Choice(name, label, OnOff);

    Setting Number(string name, string label, double least, double most)
    {
        var p = Property(name);
        return new(label, $"{About(p)} ({Show(least)} to {Show(most)})", () => Show(p.GetValue(options)), v =>
        {
            if (!double.TryParse(v.Replace(',', '.'), CultureInfo.InvariantCulture, out var number) || number < least || number > most || p.PropertyType == typeof(int) && number != Math.Floor(number))
                throw new ArgumentException($"Type a{(p.PropertyType == typeof(int) ? " whole" : "")} number from {Show(least)} to {Show(most)}.");
            Save(() => p.SetValue(options, p.PropertyType == typeof(int) ? (int)number : number));
        });
    }

    Setting Thinking(string role)
    {
        Property(nameof(Options.ThinkingPerRole));
        var isCoordinator = role == "coordinator";
        return new(role, isCoordinator ? "The coordinator talks with you, so off answers the quickest. A change starts it again; it still knows the conversation." : $"The {role} {library.Find("roles", role)?.Get("description")}.",
            () => options.ThinkingPerRole.GetValueOrDefault(role, "same") is var own && Options.ThinkingLevels.Contains(own) ? own : isCoordinator ? "off" : "same",
            v => Save(() => options.ThinkingPerRole[role] = v),
            isCoordinator ? [.. Levels.Skip(1)] : [("same", "as everybody"), .. Levels]) { AsList = true, Mark = () => options.ThinkingPerRole.GetValueOrDefault(role) == "same" ? $" ({options.ThinkingOf(role)})" : "" };
    }

    Setting Permission(string kind)
    {
        var p = Property(nameof(Options.Permissions));
        return new(kind switch { "edit" => "Change files", "command" => "Run commands", "web" => "Read web pages", "mcp" => "Use MCP tools", _ => kind }, About(p),
            () => options.Permissions[kind], v => Save(() => options.Permissions[kind] = v), [("allow", ""), ("ask", ""), ("deny", "")]);
    }

    /// <summary>One row that sets every choice of these languages.</summary>
    Setting AllAtOnce(string label, List<StyleGuide.Language> languages)
    {
        var usual = languages.Count > 1 ? "what is usual in every language" : string.Join(", ", languages[0].Options.Where(o => o.Recommended != null).Select(o => $"{o.Label}: {o.Recommended}"));
        return new(label, $"Sets everything below in one go. You can change single ones afterwards. Recommended means {usual}.", () => style.Standing(languages), how =>
        {
            foreach (var language in languages) style.SetAll(language, how, _styleHere);
            onChange();
        },
        [
            (StyleGuide.Usual, $"sets all of them: {usual}"),
            (StyleGuide.Rest, "keeps what you chose, and only sets the ones that are free"),
            (StyleGuide.Free, "takes all choices away: the agents follow the style of the project"),
        ]) { AsList = true };
    }

    Setting Style(StyleGuide.Language language, StyleGuide.Option option) =>
        new(option.Label, style.Chosen(language, option) is { Rule: not "" } now ? now.Rule + (now.Check != null ? " ✓ aic checks every new line itself, and sends mistakes back." : "") : "Free: the agents follow the style of the project.",
            () => style.Chosen(language, option).Name, v => { style.Set(language, option, v, _styleHere); onChange(); }, [.. option.Choices.Select(c => (c.Name, (c.Check != null ? "✓ " : "") + c.Rule))])
        { AsList = true, Mark = () => style.Chosen(language, option).Check != null ? "  ✓" : "" };

    void Remember(string text)
    {
        var here = text.StartsWith("project:", StringComparison.OrdinalIgnoreCase);
        if (!memory.Add(here ? text[8..] : text, here)) throw new ArgumentException("That was already known, or it is too short or too long.");
    }

    /// <summary>One row for every kind of file, and one to add another.</summary>
    List<Setting> Commands(string name, Dictionary<string, string> commands)
    {
        var about = About(Property(name));
        return
        [
            .. commands.Keys.Order().Select(k => new Setting(k, $"{about} Leave it empty to remove it.", () => commands.GetValueOrDefault(k, ""), v => Save(() => { if (v == "") commands.Remove(k); else commands[k] = v; }))),
            new("Add one", "Type the extension and the command, such as: .css npx prettier --write {file}", () => "", v =>
            {
                if (v.Split(' ', 2, StringSplitOptions.TrimEntries) is not [['.', _, ..] extension, { Length: > 0 } command] || !command.Contains("{file}")) throw new ArgumentException("For example: .css npx prettier --write {file}");
                Save(() => commands[extension.ToLowerInvariant()] = command);
            }),
        ];
    }

    List<Setting> Servers()
    {
        var about = About(Property(nameof(Options.McpServers)));
        return [.. options.McpServers.Select(s => new Setting(s.Key, $"{s.Value.Command} {string.Join(' ', s.Value.Arguments)}. Counts after /mcp reload, or a restart.", () => s.Value.Enabled ? "on" : "off", v => Save(() => s.Value.Enabled = v == "on"), OnOff)),
            Open("Add a server", about + " Opens options.json in Notepad; it counts after a restart.", Path.Combine(Options.UserFolder, "options.json"))];
    }

    static Setting Open(string label, string about, string file) => new(label, about, () => "", _ => { }) { Run = () => { using var notepad = Process.Start(new ProcessStartInfo("notepad.exe", [Path.IsPathRooted(file) ? file : Options.OwnCopy(file)])); } };
}
