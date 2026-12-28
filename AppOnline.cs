using AiCoding.Agents;
using AiCoding.Engine;
using AiCoding.Online;
using AiCoding.Ui;

namespace AiCoding;

/// <summary>The part of the app for the online models: logging in, agreeing to it, and who uses which model.</summary>
sealed partial class App
{
    readonly Access _access;
    readonly Ledger _ledger;
    readonly OnlineClient _online;
    Seats? _seats;

    /// <summary>The name of the main model: of the file, or of the online one.</summary>
    string MainModel => _seats == null ? "" : Catalog.Find(_options.Model)?.Key is { } key && Catalog.IsOnline(_options.Model) ? key : _engine?.File.Name ?? "";

    /// <summary>How many coding agents really work at the same time. Only the graphics card limits that.</summary>
    int AgentsAtOnce => _seats?.IsOnline("coder") == true || _seats == null && Catalog.IsOnline(Seats.ModelOf(_options, "coder")) ? _options.ParallelTasks : Team.MostAtOnce(_options, _engine?.ContextSize ?? _options.ContextSize);

    /// <summary>Everything that was written, on the graphics card and online.</summary>
    long Written => (_engine?.Written ?? 0) + _ledger.Written;

    /// <summary>How long all conversations are now.</summary>
    int Used => (_engine?.Used ?? 0) + (_team is { } team ? team.Tasks.Select(t => t.Activity.Seat).Append(team.Activity.Seat).OfType<OnlineSeat>().Distinct().Sum(s => s.Length) : 0);

    /// <summary>Makes the online models of the settings ready. Asks for what is missing when somebody is there.</summary>
    async Task<Dictionary<string, OnlineModel>> PrepareOnline()
    {
        var ready = new Dictionary<string, OnlineModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in Seats.OnlineIn(_options))
        {
            var model = Catalog.Find(name)!;
            if (!_access.HasKey(model.Service) && !await Login(model.Service)) throw new InvalidOperationException($"{model.Name} needs a {(model.Service == Service.ChatGpt ? "login" : "key")}: /login {model.Service.Id}.");
            if (!Agree(model)) throw new InvalidOperationException($"{model.Name} was not used, so nothing of this project was sent to {_access.GoesTo(model.Service)}.");
            if (model.Service == Service.Server) Say($"Asking {_access.Server} for {model.Id}. When it is not loaded there yet, that takes a moment...", Color.Dim);
            ready[name] = await _online.Prepare(model, CancellationToken.None);
        }
        return ready;
    }

    /// <summary>Asks once for every project whether it may go to somebody else.</summary>
    bool Agree(OnlineModel model)
    {
        if (_access.MayUse(model.Service)) return true;
        var place = _access.GoesTo(model.Service);
        if (!_screen.Interactive) return false;
        var chosen = _screen.Choose($"{model.Name} does not run on this PC. Everything it reads goes to {place}: your messages, the files it opens and what commands print. Is that all right for {Path.GetFileName(_workspace.Root)}?",
        [
            new($"Yes, this project may go to {place}", "", $"Asked once for this project and {place}. {(model.Service == Service.Server ? "It is another computer than this one." : "What they do with it is in their terms.")}"),
            new("No", "", "Nothing is sent. Choose a model on this PC with /model."),
        ], 1);
        if (chosen != 0) return false;
        _access.Agree(model.Service);
        return true;
    }

    /// <summary>Asks for a key, or signs in with ChatGPT.</summary>
    /// <returns>False when there is none now.</returns>
    async Task<bool> Login(Service service)
    {
        if (!_screen.Interactive) return false;
        if (service == Service.ChatGpt)
        {
            Say("Your browser opens. Sign in at ChatGPT there, and allow aic to use your plan. aic never sees your password. If no browser opens, use this address:", Color.Dim);
            var saved = await ChatGptLogin.SignIn(address => Say(address, Color.Dim), CancellationToken.None);
            Say($"Signed in as {saved.Email}. Work with these models now uses your ChatGPT plan. See and limit it at https://chatgpt.com/settings/usage.", Color.Good);
            return true;
        }
        if (_access.Offered(service) is { } variable)
            switch (_screen.Choose($"There is a key for {service.Name} in {variable}. May aic use it?", [new("Yes, use that one", "", "It costs money on that account."), new("No, I enter another one")]))
            {
                case 0:
                    _options.KeysFromEnvironment = [.. _options.KeysFromEnvironment, variable];
                    _options.Save();
                    return true;
                case 1: break;
                default: return false;
            }
        if (service.KeyPage != "") Say($"Make a key at {service.KeyPage}. {(service == Service.Claude ? "A Claude Pro or Max plan does not work here: Anthropic does not allow that in other apps. " : "")}Paste it here; it is not shown, and Windows keeps it for you.", Color.Dim);
        if (_screen.Prompt($"Key for {service.Name}", "", hidden: true)?.Trim() is not { Length: > 0 } key) return false;
        if (key.Any(c => c is < '!' or > '~')) throw new InvalidOperationException("That is no key: it holds a space or a strange character.");
        // Asked before it is kept. This costs nothing and sends nothing of the project.
        await _online.Try(service, key, CancellationToken.None);
        Online.Keys.Write(service.Id, key);
        Say($"The key for {service.Name} works, and is kept in the Credential Manager of Windows. /logout {service.Id} removes it.", Color.Good);
        return true;
    }

    Service? ChosenService(string wanted, string title)
    {
        if (Service.Find(wanted) is { } named) return named;
        if (wanted.Trim() != "") Say($"There is no service \"{wanted.Trim()}\". There are: {string.Join(", ", Service.All.Select(s => s.Id))}.", Color.Warning);
        var chosen = _screen.Choose(title, [.. Service.All.Select(s => new MenuItem(s.Name, _access.KeyFrom(s), s.Id switch
        {
            "chatgpt" => "The models of OpenAI, paid from your ChatGPT plan. Signs in with your browser.", "server" => $"Only when {_options.OnlineServer} asks for one.", _ => $"Paid for what you use, at {s.Company}.",
        }))]);
        return chosen < 0 ? null : Service.All[chosen];
    }

    async Task Logout(string wanted)
    {
        if (ChosenService(wanted, "Forget which login?") is not { } service) return;
        if (service == Service.ChatGpt)
        {
            if (ChatGptLogin.Known() == null) { Say("You were not signed in with ChatGPT.", Color.Dim); return; }
            var ended = await ChatGptLogin.SignOut(CancellationToken.None);
            Say(ended ? "Signed out of ChatGPT." : "The login is gone from this PC, but OpenAI could not be told. Disconnect aic in the settings of ChatGPT to be sure.", ended ? Color.Dim : Color.Warning);
            return;
        }
        var had = Online.Keys.Delete(service.Id);
        if (_options.KeysFromEnvironment.Contains(service.Variable))
        {
            (_options.KeysFromEnvironment, had) = ([.. _options.KeysFromEnvironment.Where(v => v != service.Variable)], true);
            _options.Save();
        }
        Say(had ? $"aic does not know a key for {service.Name} any more. The key itself still works until you remove it at {(service.KeyPage == "" ? "your server" : service.KeyPage)}." : $"There was no key for {service.Name}.", Color.Dim);
    }

    /// <summary>Gives an online model to everybody, to the coordinator or to the workers.</summary>
    /// <param name="name">The model, or "same" for the main one.</param>
    async Task UseOnline(string name, string who)
    {
        if (!Free()) return;
        var roles = _options.ModelPerRole.Keys.ToList();
        if (who == "everybody")
        {
            _options.Model = name;
            foreach (var role in roles) _options.ModelPerRole[role] = Seats.Same;
        }
        else foreach (var role in roles.Where(r => r == "coordinator" == (who == "coordinator"))) _options.ModelPerRole[role] = name;
        await LoadOrGoBack();
        _options.Save();
    }

    /// <summary>Who works with what, in a few words.</summary>
    string WhoUsesWhat()
    {
        string Name(string role) => Seats.ModelOf(_options, role) is var m && Catalog.IsOnline(m) ? _seats?.Online.FirstOrDefault(o => o.Key.Equals(m, StringComparison.OrdinalIgnoreCase))?.Name ?? Catalog.Find(m)!.Name : _engine?.File.Name ?? m;
        var (leads, workers) = (Name("coordinator"), _options.ModelPerRole.Keys.Where(r => r != "coordinator").Append("coder").Select(r => (Role: r, Name: Name(r))).DistinctBy(r => r.Role).ToList());
        return workers.All(w => w.Name == leads) ? leads : $"coordinator {leads}, {(workers.DistinctBy(w => w.Name).Count() == 1 ? $"workers {workers[0].Name}" : string.Join(", ", workers.Select(w => $"{w.Role} {w.Name}")))}";
    }

    /// <summary>The online part of the status line: where things go, and what it costs.</summary>
    string OnlineLine()
    {
        if (_seats is not { Online.Count: > 0 } seats) return "";
        // The arrow means that something leaves this PC, and a server on it is no such thing.
        var places = string.Join(", ", seats.Online.Select(m => _access.GoesTo(m.Service)).Where(p => p != "").Distinct());
        return $"{(places == "" ? "own server" : $"{Color.Warning}↑ {places}")}{Color.Dim}{(_ledger.Told is { Length: > 0 } told ? $" {told}" : "")}";
    }
}
