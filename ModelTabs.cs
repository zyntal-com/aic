using AiCoding.Agents;
using AiCoding.Engine;
using AiCoding.Online;
using AiCoding.Ui;

namespace AiCoding;

/// <summary>The screen of /model: what is on this PC, what we advise, a search on Hugging Face, and the downloads.</summary>
/// <param name="unload">Takes the model that is in use out of memory. False when that cannot be done now, because work is going on.</param>
sealed class ModelTabs(Options options, Models models, Downloads downloads, Screen screen, string current, Func<bool>? unload = null, Access? access = null, OnlineClient? client = null)
{
    /// <summary>A model that was tried with aic, or that is a sensible choice.</summary>
    sealed record Advice(string Name, string Repository, string File, double SizeGb, string About);

    static readonly Advice[] Advised =
    [
        new("MiniCPM5 15B (IQ3_M)", "bartowski/MiniCPM5-15B-A2.5B-GGUF", "MiniCPM5-15B-A2.5B-IQ3_M.gguf", 7.46, "The best in our tests, and the fastest: only 2.5 of its 15 billion parameters work at a time. 256k of context in 11.3 GB. Best with thinking off."),
        new("Gemma 4 12B (QAT Q4_0)", "lmstudio-community/gemma-4-12B-it-QAT-GGUF", "gemma-4-12B-it-QAT-Q4_0.gguf", 6.50, "Writes neat code and explains well, but sometimes gets stuck in long tasks. 256k of context in 10.5 GB."),
        new("Qwen 3.5 9B (Q4_K_M)", "unsloth/Qwen3.5-9B-GGUF", "Qwen3.5-9B-Q4_K_M.gguf", 5.29, "Small, with 256k of context in 10.1 GB. Follows formats well, but failed more of our programming tasks."),
        new("Qwen 3.5 4B (Q4_K_M)", "unsloth/Qwen3.5-4B-GGUF", "Qwen3.5-4B-Q4_K_M.gguf", 2.55, "For cards with 8 GB: 256k of context in 7.8 GB. Good for questions and small changes. Not tested on programming tasks."),
        new("MiniCPM5 15B (Q8_0)", "openbmb/MiniCPM5-15B-A2.5B-GGUF", "MiniCPM5-15B-A2.5B-Q8_0.gguf", 14.87, "The same model in almost full precision, for cards with 24 GB. Not tested."),
    ];

    string _sort = "downloads", _wanted = "", _message = "Type what you look for, such as: qwen coder, or a model as owner/name.";
    bool _onlyWorking = true;
    List<RemoteModel> _found = [];
    (string Repository, List<RemoteFile> Files, Gguf? About)? _open;
    string? _template;   // of the model that is open; the ones on this PC do not need it
    CancellationTokenSource _search = new();
    // The versions of what was found, asked for after the search. Null: there is nothing that can be used, or it could not be asked.
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, List<RemoteFile>?> _versions = new();

    /// <summary>What the user chose to use.</summary>
    public ModelFile? Chosen { get; private set; }

    public List<SettingTab> Build() =>
    [
        new("Installed", [new("On this PC", Installed()), new("Folders", [Folder()])]),
        new("Recommended", [new("Tried with aic", [.. Advised.Select(Recommended)])]),
        .. access == null || client == null ? (SettingTab[])[] : [new("Online", Online(access, client))],
        new("Search", SearchTab()),
        new("What works", Guide()),
        new($"Downloads{(downloads.All.Count(d => d.State is DownloadState.Busy or DownloadState.Waiting) is > 0 and var n ? $" ({n})" : "")}", [new("Downloads", DownloadRows()), new("Where", [Folder()])]),
    ];

    // ---- Installed ----

    /// <summary>Whether it fits, in a few words that stand below each other.</summary>
    string Room(double memory) => memory > options.MaxVramGb + 0.05 ? $"needs about {memory,4:F1} GB  ✗ over your {options.MaxVramGb:0.#}" : $"needs about {memory,4:F1} GB  ✓ fits";

    static string Tested(string name) => Bench.Results().TryGetValue(name, out var r) ? $"  ·  {r.Passed}/{r.Of} in the test" : "";

    static string Known(string name) => Advised.FirstOrDefault(a => a.File.Equals(name + ".gguf", StringComparison.OrdinalIgnoreCase))?.About ?? "";

    string About(Gguf? model, string name, string? template = null) => model == null ? "This file could not be read." :
        $"{Known(name)}{(Known(name) == "" ? "" : " ")}Kind: {model.Architecture}{(model.Word("general.size_label") is { Length: > 0 } size ? $", {size}" : "")}. Made for up to {model.Context / 1024}k of context{(model.Context < options.ContextSize ? $", less than the {options.ContextSize / 1024}k you want" : "")}."
        + $"{(model.Word("general.license") is { Length: > 0 } license ? $" License: {license}." : "")} {ModelKind.Explain(ModelKind.Judge(model.Architecture, template), model.Architecture)}";

    void Unload()
    {
        if (unload == null || !unload()) throw new InvalidOperationException("Work is still going on with this model. Wait for it, or use /stop first.");
        current = "";
    }

    List<Setting> Installed()
    {
        var all = models.All();
        if (all.Count == 0) return [new("No models yet", "Go to Recommended with the right arrow, and press Enter on one.", () => "", _ => { }) { Run = () => { } }];
        return [.. all.Select(m =>
        {
            var info = Gguf.Read(m.Path);
            var mine = m.Path.StartsWith(downloads.Folder, StringComparison.OrdinalIgnoreCase);
            return new Setting((m.Name == current ? "● " : "  ") + m.Name, About(info, m.Name), () => $"{(info == null ? "✗" : ModelKind.Sign(ModelKind.Judge(info.Architecture, null)))} {m.SizeGb,4:F1} GB  {(info == null ? "" : Room(info.Memory(m.Size, options)))}{Tested(m.Name)}", choice =>
            {
                if (choice == "use it") { Chosen = m; screen.ClosePanel(); }
                else if (choice == "unload it") Unload();
                else if (choice == "delete it")
                {
                    // A file that is in use cannot be deleted, so the model goes out of memory first.
                    if (m.Name == current) Unload();
                    try { foreach (var file in m.Files) File.Delete(file); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"It could not be deleted: {e.Message} Is another aic or another program using it?"); }
                }
            }, [
                .. m.Name == current ? ((string, string)[])[("unload it", $"takes it out of memory and frees the graphics card. /model loads one again"), ("use it", "it is in use now")] : [("use it", "loads it now, and keeps the conversation")],
                ("delete it", $"deletes {m.Path} for good and gives back {m.SizeGb:F1} GB{(m.Name == current ? ". It is in use now, so it is unloaded first" : "")}{(mine ? "" : ". This file was not downloaded by aic: other programs may use it too")}"),
            ]) { AsList = true };
        })];
    }

    Setting Folder() => new("Downloads go to", "One model is several GB, so choose another disk when this one is full. Models that are there already are not moved.", () => options.DownloadFolder, v =>
    {
        if (v == "") throw new ArgumentException("Type a folder.");
        options.DownloadFolder = v;
        options.Save();
    });

    // ---- Online ----

    /// <summary>What the user chose to use online, and for whom: everybody, coordinator or workers.</summary>
    public (string Name, string Who)? ChosenOnline { get; private set; }

    List<OnlineClient.ServerModel>? _onServer;
    string _server = "";      // what is known about the own server, or why nothing is
    bool _askedServer;

    List<SettingGroup> Online(Access access, OnlineClient client)
    {
        if (!_askedServer)
        {
            _askedServer = true;
            _ = Task.Run(async () =>
            {
                try { _onServer = await client.ServerModels(CancellationToken.None); if (_onServer.Count == 0) _server = "The server has no models."; }
                catch (Exception e) when (e is not OutOfMemoryException) { _server = e.Message; }
                screen.RefreshPanel();
            });
        }
        string UsedBy(string key)
        {
            var roles = options.ModelPerRole.Keys.Append("coder").Distinct().Where(r => Seats.ModelOf(options, r).Equals(key, StringComparison.OrdinalIgnoreCase)).ToList();
            var all = options.ModelPerRole.Keys.Append("coder").Distinct().Count();
            return roles.Count == 0 ? "" : roles.Count == all ? "● everybody" : roles is ["coordinator"] ? "● coordinator" : roles.Count == all - 1 && !roles.Contains("coordinator") ? "● workers" : $"● {string.Join(", ", roles)}";
        }
        void Choose(string key, string who) { ChosenOnline = (key, who); screen.ClosePanel(); }
        (string, string)[] who = [("everybody", "the coordinator and all workers. Nothing runs on the graphics card then"), ("coordinator", "it talks with you and divides the work; the workers keep their model"), ("workers", "they write the code; the coordinator keeps its model")];
        Setting Row(string key, string name, string about, Func<string> value) => new(name, about, () => UsedBy(key) is { Length: > 0 } used ? $"{used}  {value()}" : value(), choice => Choose(key, choice), who) { AsList = true };
        static string Money(OnlineModel m) => m.PriceNow(0, DateOnly.FromDateTime(DateTime.Now)) is { } p ? $"${p.Input:0.##} in, ${p.Output:0.##} out" : "";

        List<SettingGroup> groups =
        [
            new("Who uses what",
            [
                new("Coordinator", "\"same\" is the model that everybody uses.", () => options.ModelPerRole.GetValueOrDefault("coordinator", Seats.Same), _ => Choose(Seats.Same, "coordinator"), [("same", "the model that everybody uses")]) { AsList = true },
                new("Workers", "\"same\" is the model that everybody uses. /settings, tab Online, sets every role apart.", () => string.Join(", ", options.ModelPerRole.Where(r => r.Key != "coordinator").Select(r => r.Value).Distinct()), _ => Choose(Seats.Same, "workers"), [("same", "the model that everybody uses")]) { AsList = true },
            ]),
        ];
        foreach (var service in Service.All.Where(s => s != Service.Server))
            groups.Add(new($"{service.Name}  ·  {access.KeyFrom(service)}  ·  your code goes to {service.Company}",
            [
                .. Catalog.Of(service).Select(m => Row(m.Key, m.Name, $"{m.About} {(service == Service.ChatGpt ? "Paid from your ChatGPT plan. Not every plan has every model." : $"Prices of {Catalog.Checked}, for a million tokens.")}", () => Money(m))),
                new("Another model", $"Type the name that {service.Company} uses for it. For one that is newer than this list; its price is then not known.", () => "", v =>
                {
                    if (v.Trim() is not { Length: > 0 } id || id.Any(char.IsWhiteSpace)) throw new ArgumentException("Type the name of a model, without spaces.");
                    Choose($"{service.Id}:{id}", "everybody");
                }),
            ]));
        groups.Add(new($"Your own server  ·  {options.OnlineServer}",
        [
            .. _onServer is { Count: > 0 } there ? there.Select(m => Row($"{Service.Server.Id}:{m.Id}", m.Name, $"{(m.KnowsTools ? "" : "It was not taught to use tools, so it will not work well. ")}{(m.IsLoaded ? "It is loaded now." : "The server loads it when you choose it.")}",
                () => $"{(m.Context > 0 ? $"{m.Context / 1024}k" : m.MostContext > 0 ? $"up to {m.MostContext / 1024}k" : "")}{(m.IsLoaded && m.Context > 0 ? ", loaded" : "")}"))
                : (Setting[])[new(_server == "" ? "Looking for a server..." : "No server found", _server == "" ? "" : _server, () => " ", _ => { }) { Run = () => { (_askedServer, _server) = (false, ""); screen.RefreshPanel(); } }],
            new("Address", "LM Studio: http://localhost:1234/v1. Ollama: http://localhost:11434/v1. Or that of another computer.", () => options.OnlineServer, v =>
            {
                if (!Uri.TryCreate(v.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) throw new ArgumentException("Type an address that begins with http:// or https://.");
                options.OnlineServer = v.Trim();
                options.Save();
                (_askedServer, _server, _onServer) = (false, "", null);
            }),
        ]));
        return groups;
    }

    // ---- Recommended ----

    Setting Recommended(Advice a) => Row(a.Name, $"{a.About} From huggingface.co/{a.Repository}.", () => State(a.File) ?? $"{a.SizeGb,4:F1} GB  press Enter to download", a.File, () => Get(a.Repository, a.File, (long)(a.SizeGb * (1 << 30))));

    /// <summary>Whether a file is here already, or on its way.</summary>
    string? State(string file)
    {
        var name = Path.GetFileName(file);
        if (models.All().Any(m => Path.GetFileName(m.Path).Equals(name, StringComparison.OrdinalIgnoreCase))) return "✓ on this PC";
        return downloads.All.FirstOrDefault(d => Path.GetFileName(d.Target).Equals(name, StringComparison.OrdinalIgnoreCase)) is { State: not DownloadState.Done } d ? d.Describe() : null;
    }

    void Get(string repository, string file, long size)
    {
        if (models.Find(Path.GetFileNameWithoutExtension(file)) is { } here && Path.GetFileName(here.Path).Equals(Path.GetFileName(file), StringComparison.OrdinalIgnoreCase)) { Chosen = here; screen.ClosePanel(); return; }
        downloads.Start(repository, file, size);
    }

    // ---- Search ----

    public void Look(string wanted)
    {
        _wanted = System.Text.RegularExpressions.Regex.Replace(wanted.Trim(), "^https://huggingface.co/", "").TrimEnd('/');
        if (_wanted == "") return;
        if (HuggingFace.IsRepository(_wanted)) Open(_wanted);
        else Background($"Searching for {_wanted}...", async cancel =>
        {
            (_open, _found) = (null, await HuggingFace.Search(_wanted, _sort, cancel));
            _message = _found.Count == 0 ? "Nothing found. Try fewer or other words." : "";
            _ = Sizes(_found, cancel);
        });
    }

    /// <summary>
    /// Asks how large the files of every result are: the search itself only tells how many parameters a model has, and that
    /// says little about whether it fits. A few at a time, and the list fills in as the answers come.
    /// </summary>
    async Task Sizes(List<RemoteModel> found, CancellationToken cancel)
    {
        try
        {
            await Parallel.ForEachAsync(found.Where(m => !_versions.ContainsKey(m.Id)), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancel }, async (m, stop) =>
            {
                try { _versions[m.Id] = await HuggingFace.Versions(m.Id, stop); }
                catch (Exception e) when (e is IOException or HttpRequestException or System.Text.Json.JsonException or KeyNotFoundException or ArgumentException or InvalidOperationException) { _versions[m.Id] = null; }
                if (!stop.IsCancellationRequested) screen.RefreshPanel();
            });
        }
        catch (OperationCanceledException) { /* another search took over */ }
    }

    /// <summary>How large the versions of a model are, and whether any can fit: a file larger than the limit never does.</summary>
    internal static (string Shown, string Told) Size(List<RemoteFile>? files, bool known, double limitGb)
    {
        const double gb = 1 << 30;
        if (!known) return ("…", "Its size is being asked.");
        if (files == null || files.Count == 0) return ("no file", "There is no version here that aic can use (.gguf in one file), or its size could not be asked.");
        var (least, most) = (files.Min(f => f.Size) / gb, files.Max(f => f.Size) / gb);
        var small = files.Count(f => f.Size / gb <= limitGb);
        var range = most - least < 0.05 ? $"{least:F1} GB" : $"{least:F1}-{most:F1} GB";
        return small == 0
            ? ($"{range} ✗ too big", $"Too big: its smallest version is {least:F1} GB, more than your limit of {limitGb:0.#} GB of graphics memory.")
            : (range, $"{(files.Count == 1 ? "One version" : $"{files.Count} versions")}, {small} of {files.Count} smaller than your limit of {limitGb:0.#} GB. A model also needs room for its context: Enter shows what each needs.");
    }

    void Open(string repository) => Background($"Opening {repository}...", async cancel =>
    {
        var files = await HuggingFace.Versions(repository, cancel);
        _template = _found.FirstOrDefault(m => m.Id == repository)?.Template;
        if (files.Count == 0) throw new IOException("There is no version here that aic can use (.gguf in one file).");
        // All versions are the same model, so the smallest one tells enough.
        Gguf? about = null;
        try { about = await HuggingFace.Look(repository, files[0].Name, cancel); } catch (IOException) when (!cancel.IsCancellationRequested) { /* then without the estimate */ }
        (_open, _message) = ((repository, files, about), "");
    });

    /// <summary>Does something on the internet while the screen stays alive.</summary>
    void Background(string message, Func<CancellationToken, Task> work)
    {
        _search.Cancel();
        var search = _search = new();
        _message = message;
        _ = Task.Run(async () =>
        {
            try { await work(search.Token); }
            catch (Exception e) when (e is IOException or HttpRequestException or ArgumentException or System.Text.Json.JsonException or OperationCanceledException or KeyNotFoundException)
            {
                if (search != _search) return;   // a newer search took over
                _message = e is OperationCanceledException ? "Hugging Face takes too long to answer." : e is HttpRequestException ? "Hugging Face cannot be reached. Is there internet?" : e.Message;
            }
            if (search == _search) screen.RefreshPanel();
        });
    }

    static string Many(double number) => number switch { >= 1e9 => $"{number / 1e9:0.#}B", >= 1e6 => $"{number / 1e6:0.#}M", >= 1e3 => $"{number / 1e3:0}k", _ => $"{number:0}" };

    List<SettingGroup> SearchTab()
    {
        var groups = new List<SettingGroup>
        {
            new("Search on Hugging Face",
            [
                new("Look for", "Words from the name, such as: qwen coder, gemma 12b. Or a model as owner/name. No account is needed.", () => _wanted, Look),
                new("Ideas", "Words that find useful models. Choose one to search for it.", () => ModelKind.Ideas.Any(i => i.Words == _wanted) ? _wanted : "choose", Look, ModelKind.Ideas) { AsList = true },
                new("Show", "★ aic speaks its language   ✓ should work   ? cannot use tools   ✗ does not work here", () => _onlyWorking ? "only what works" : "everything", v => _onlyWorking = v == "only what works", [("only what works", ""), ("everything", "")]),
                new("Order", "Which ones come first.", () => _sort switch { "likes" => "most liked", "lastModified" => "newest", _ => "most downloaded" }, v => { _sort = v switch { "most liked" => "likes", "newest" => "lastModified", _ => "downloads" }; if (_open == null) Look(_wanted); }, [("most downloaded", ""), ("most liked", ""), ("newest", "")]),
            ]),
        };
        if (_message != "") groups.Add(new(_message, []));
        if (_open is { } open)
            groups.Add(new($"Versions of {open.Repository}",
            [
                new("‹ back to the results", "", () => "", _ => { }) { Run = () => { _open = null; if (_found.Count == 0) _message = "Type what you look for."; } },
                .. open.Files.Select(f => Row(Path.GetFileNameWithoutExtension(f.Name), $"{About(open.About, Path.GetFileNameWithoutExtension(f.Name), _template)} A larger version of the same model is more precise; Q4 is a good balance.",
                    () => State(f.Name) ?? $"{f.Size / (double)(1 << 30),4:F1} GB  {(open.About == null ? "" : Room(open.About.Memory(f.Size, options)))}", f.Name, () =>
                    {
                        if (open.About is { } about && ModelKind.Judge(about.Architecture, _template) == Fit.No) throw new InvalidOperationException(ModelKind.Explain(Fit.No, about.Architecture));
                        Get(open.Repository, f.Name, f.Size);
                    })),
            ]));
        else if (_found.Count > 0)
        {
            var shown = _found.Where(m => !_onlyWorking || m.Fit is Fit.Fluent or Fit.Works).ToList();
            var hidden = _found.Count - shown.Count;
            groups.Add(new($"Found for \"{_wanted}\"{(hidden > 0 ? $"  ({hidden} hidden that do not work here)" : "")}", [.. shown.Select(m => new Setting(m.Id,
                $"{Size(_versions.GetValueOrDefault(m.Id), _versions.ContainsKey(m.Id), options.MaxVramGb).Told} {ModelKind.Explain(m.Fit, m.Architecture)} Kind: {(m.Architecture == "" ? "unknown" : m.Architecture)}, {(m.Parameters > 0 ? $"{Many(m.Parameters)} parameters" : "size unknown")}, up to {m.Context / 1024}k of context{(m.Context < options.ContextSize ? $" (you want {options.ContextSize / 1024}k)" : "")}, changed on {m.Updated:yyyy-MM-dd}.{(m.Gated ? " Asks for a Hugging Face account." : "")} Enter shows its versions, and whether they fit.",
                () => $"{ModelKind.Sign(m.Fit)} {Size(_versions.GetValueOrDefault(m.Id), _versions.ContainsKey(m.Id), options.MaxVramGb).Shown,-23} {m.Context / 1024,4}k  ↓ {Many(m.Downloads),-6}{(m.Template?.Contains("tool") == true ? " tools" : "")}{(m.Gated ? " account" : "")}", _ => { }) { Run = () => Open(m.Id) })]));
        }
        return groups;
    }

    // ---- What works ----

    List<SettingGroup> Guide()
    {
        SettingGroup Group(string title, Fit fit) => new(title, [.. ModelKind.Families.Where(f => ModelKind.Judge(f.Architecture, null) == fit).Select(f =>
            new Setting(f.Name, $"{f.About} Enter searches for \"{f.Search}\".", () => $"search: {f.Search}", _ => { }) { Run = () => { Look(f.Search); screen.GoToTab("Search"); } })]);
        return [.. new[] { Group("★ aic speaks their language", Fit.Fluent), Group("✓ Should work: aic explains its tools to them", Fit.Works), Group("✗ Not with this engine", Fit.No) }.Where(g => g.Settings.Count > 0),
            new("Good to know",
            [
                Info("The file must be .gguf in one piece", "That is the form our engine reads. Search only shows such models."),
                Info("Look for \"instruct\", \"it\" or \"coder\"", "Models without such a word are often unfinished: they continue text, but do not follow instructions."),
                Info("Not usable: images, sound, search", "Models that make pictures, understand speech or only compare texts (embedding) cannot program."),
                Info("Q4 is a good balance", "Q2 and Q3 are smaller and make more mistakes, Q5 to Q8 are larger and a little more precise."),
            ])];

        static Setting Info(string label, string about) => new(label, about, () => " ", _ => { }) { Run = () => { } };
    }

    // ---- Downloads ----

    void Act(Download d, string choice)
    {
        switch (choice)
        {
            case "use it": Chosen = new(d.Target); screen.ClosePanel(); break;
            case "pause": downloads.Pause(d); break;
            case "go on": downloads.Start(d.Repository, d.File, d.Total); break;
            case "cancel the download" or "take off this list": downloads.Remove(d); break;
        }
    }

    static (string, string)[] Choices(Download d) => d.State switch
    {
        DownloadState.Done => [("use it", "loads it now"), ("take off this list", "the model stays")],
        DownloadState.Busy or DownloadState.Waiting => [("pause", "goes on later where it was"), ("cancel the download", "stops it and deletes what came so far")],
        _ => [("go on", "from where it was"), ("cancel the download", "deletes what came so far")],
    };

    /// <summary>
    /// A row for a model that can be downloaded. While it is on its way, Enter on the same row pauses or cancels it:
    /// nobody should have to look for another tab to stop what they just started.
    /// </summary>
    Setting Row(string label, string about, Func<string> value, string file, Action get) =>
        downloads.All.FirstOrDefault(d => d.State != DownloadState.Done && Path.GetFileName(d.Target).Equals(Path.GetFileName(file), StringComparison.OrdinalIgnoreCase)) is { } d
            ? new Setting(label, $"{about} It is being downloaded: Enter pauses or cancels it.", value, choice => Act(d, choice), Choices(d)) { AsList = true }
            : new Setting(label, about, value, _ => { }) { Run = get };

    List<Setting> DownloadRows() => downloads.All is { Length: > 0 } all ? [.. all.Select(d => new Setting(d.Name, $"From huggingface.co/{d.Repository}. It goes on in the background, also when you close this screen.", d.Describe, choice =>
Act(d, choice), Choices(d)) { AsList = true })] : [new("Nothing yet", "Choose a model on Recommended or Search.", () => "", _ => { }) { Run = () => { } }];
}
