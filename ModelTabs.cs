using AiCoding.Engine;
using AiCoding.Ui;

namespace AiCoding;

/// <summary>The screen of /model: what is on this PC, what we advise, a search on Hugging Face, and the downloads.</summary>
sealed class ModelTabs(Options options, Models models, Downloads downloads, Screen screen, string current)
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

    /// <summary>What the user chose to use.</summary>
    public ModelFile? Chosen { get; private set; }

    public List<SettingTab> Build() =>
    [
        new("Installed", [new("On this PC", Installed()), new("Folders", [Folder()])]),
        new("Recommended", [new("Tried with aic", [.. Advised.Select(Recommended)])]),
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
                else if (choice == "remove it")
                {
                    if (m.Name == current) throw new InvalidOperationException("This model is in use now. Choose another one first.");
                    File.Delete(m.Path);
                }
            }, [("use it", m.Name == current ? "it is in use now" : "loads it now, and keeps the conversation"), .. mine ? ((string, string)[])[("remove it", $"deletes the file and gives back {m.SizeGb:F1} GB")] : []]) { AsList = true };
        })];
    }

    Setting Folder() => new("Downloads go to", "In %TEMP% Windows may clean up models that were not used for a while. Choose another folder to keep them for good. Models that are there already are not moved.", () => options.DownloadFolder, v =>
    {
        if (v == "") throw new ArgumentException("Type a folder.");
        options.DownloadFolder = v;
        options.Save();
    });

    // ---- Recommended ----

    Setting Recommended(Advice a) => new(a.Name, $"{a.About} From huggingface.co/{a.Repository}.", () => State(a.File) ?? $"{a.SizeGb,4:F1} GB  press Enter to download", _ => { }) { Run = () => Get(a.Repository, a.File, (long)(a.SizeGb * (1 << 30))) };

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
        else Background($"Searching for {_wanted}...", async cancel => { (_open, _found) = (null, await HuggingFace.Search(_wanted, _sort, cancel)); _message = _found.Count == 0 ? "Nothing found. Try fewer or other words." : ""; });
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
                .. open.Files.Select(f => new Setting(Path.GetFileNameWithoutExtension(f.Name), $"{About(open.About, Path.GetFileNameWithoutExtension(f.Name), _template)} A larger version of the same model is more precise; Q4 is a good balance.",
                    () => State(f.Name) ?? $"{f.Size / (double)(1 << 30),4:F1} GB  {(open.About == null ? "" : Room(open.About.Memory(f.Size, options)))}", _ => { }) { Run = () =>
                    {
                        if (open.About is { } about && ModelKind.Judge(about.Architecture, _template) == Fit.No) throw new InvalidOperationException(ModelKind.Explain(Fit.No, about.Architecture));
                        Get(open.Repository, f.Name, f.Size);
                    } }),
            ]));
        else if (_found.Count > 0)
        {
            var shown = _found.Where(m => !_onlyWorking || m.Fit is Fit.Fluent or Fit.Works).ToList();
            var hidden = _found.Count - shown.Count;
            groups.Add(new($"Found for \"{_wanted}\"{(hidden > 0 ? $"  ({hidden} hidden that do not work here)" : "")}", [.. shown.Select(m => new Setting(m.Id,
                $"{ModelKind.Explain(m.Fit, m.Architecture)} Kind: {(m.Architecture == "" ? "unknown" : m.Architecture)}, {(m.Parameters > 0 ? $"{Many(m.Parameters)} parameters" : "size unknown")}, up to {m.Context / 1024}k of context{(m.Context < options.ContextSize ? $" (you want {options.ContextSize / 1024}k)" : "")}, changed on {m.Updated:yyyy-MM-dd}.{(m.Gated ? " Asks for a Hugging Face account." : "")} Enter shows its versions, and whether they fit.",
                () => $"{ModelKind.Sign(m.Fit)} {Many(m.Parameters),6}  {m.Context / 1024,4}k  ↓ {Many(m.Downloads),-6}{(m.Template?.Contains("tool") == true ? " tools" : "")}{(m.Gated ? " account" : "")}", _ => { }) { Run = () => Open(m.Id) })]));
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

    List<Setting> DownloadRows() => downloads.All is { Length: > 0 } all ? [.. all.Select(d => new Setting(d.Name, $"From huggingface.co/{d.Repository}. It goes on in the background, also when you close this screen.", d.Describe, choice =>
        {
            switch (choice)
            {
                case "use it": Chosen = new(d.Target); screen.ClosePanel(); break;
                case "pause": downloads.Pause(d); break;
                case "go on": downloads.Start(d.Repository, d.File, d.Total); break;
                case "stop and remove" or "take off this list": downloads.Remove(d); break;
            }
        }, d.State switch
        {
            DownloadState.Done => [("use it", "loads it now"), ("take off this list", "the model stays")],
            DownloadState.Busy or DownloadState.Waiting => [("pause", "goes on later where it was"), ("stop and remove", "")],
            _ => [("go on", "from where it was"), ("stop and remove", "")],
        }) { AsList = true })] : [new("Nothing yet", "Choose a model on Recommended or Search.", () => "", _ => { }) { Run = () => { } }];
}
