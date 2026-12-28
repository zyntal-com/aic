using System.Text.Json;

namespace AiCoding.Online;

/// <summary>Which services may be used, and with which key. Nothing is sent before the user agreed to it for this project.</summary>
/// <param name="store">Where aic keeps what belongs to this project, outside the project itself.</param>
sealed class Access(Options options, string store)
{
    readonly Lock _lock = new();
    HashSet<string>? _agreed;

    string AgreedFile => Path.Combine(store, "online.json");

    /// <summary>The address of the server of the user, with a slash at the end.</summary>
    public Uri Server => Uri.TryCreate(options.OnlineServer.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri
        : throw new InvalidOperationException($"\"{options.OnlineServer}\" is no address of a server. Change it in /settings, tab Online, for example to http://localhost:1234/v1.");

    /// <summary>Where the project would go to, in words for the user. Empty when it stays on this PC.</summary>
    public string GoesTo(Service service) => service != Service.Server ? service.Company : Server.IsLoopback ? "" : Server.Host;

    HashSet<string> Agreed
    {
        get
        {
            if (_agreed != null) return _agreed;
            try { _agreed = File.Exists(AgreedFile) ? JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(AgreedFile)) : null; }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { /* then it is asked again */ }
            return _agreed ??= [];
        }
    }

    /// <summary>Whether the user agreed that this project goes there.</summary>
    public bool MayUse(Service service) { lock (_lock) return GoesTo(service) is var place && (place == "" || Agreed.Contains(place)); }

    public void Agree(Service service)
    {
        lock (_lock)
        {
            if (GoesTo(service) is not { Length: > 0 } place || !Agreed.Add(place)) return;
            Files.WriteSafely(AgreedFile, JsonSerializer.Serialize(Agreed));
        }
    }

    /// <summary>The last guard before something is sent, whatever the screens did or forgot.</summary>
    public void Demand(Service service)
    {
        if (!MayUse(service)) throw new InvalidOperationException($"You did not agree yet that this project goes to {GoesTo(service)}. Start aic here and choose the model with /model.");
    }

    // ---- Keys ----

    /// <summary>A key of another program that aic was not allowed to use yet.</summary>
    public string? Offered(Service service) => service.Variable != "" && Keys.Read(service.Id) == null && !options.KeysFromEnvironment.Contains(service.Variable) && Environment.GetEnvironmentVariable(service.Variable) is { Length: > 0 } ? service.Variable : null;

    public bool HasKey(Service service) => service == Service.Server || (service == Service.ChatGpt ? ChatGptLogin.Known() != null : Stored(service) != null);

    string? Stored(Service service) => Keys.Read(service.Id) ?? (options.KeysFromEnvironment.Contains(service.Variable) && Environment.GetEnvironmentVariable(service.Variable) is { Length: > 0 } other ? other : null);

    /// <summary>Where the key comes from, for the screen. Never the key itself.</summary>
    public string KeyFrom(Service service) => service == Service.ChatGpt ? ChatGptLogin.Known() is { } login ? $"signed in as {login.Email}" : "not signed in"
        : Keys.Read(service.Id) != null ? "key stored in Windows" : Stored(service) != null ? $"key from {service.Variable}" : service == Service.Server ? "no key needed" : "no key yet";

    public async Task<string?> Key(Service service, CancellationToken cancel) =>
        service == Service.ChatGpt ? await ChatGptLogin.Token(cancel)
        : Stored(service) is { } key ? key.Trim()
        : service == Service.Server ? null
        : throw new InvalidOperationException($"There is no key for {service.Name}. Enter it with /login {service.Id}.");
}
