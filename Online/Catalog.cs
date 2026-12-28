using System.Text.Json;

namespace AiCoding.Online;

/// <summary>Somebody who runs models that aic can use.</summary>
/// <param name="Id">The first part of the name of a model, as in claude:claude-opus-5-6.</param>
/// <param name="Host">Where everything is sent to. Empty for the server that the user chose.</param>
/// <param name="Variable">Where other programs look for the key.</param>
/// <param name="KeyPage">Where the user gets a key.</param>
sealed record Service(string Id, string Name, string Company, string Host, string Variable, string KeyPage)
{
    public static readonly Service Claude = new("claude", "Claude", "Anthropic", "api.anthropic.com", "ANTHROPIC_API_KEY", "https://platform.claude.com/settings/keys");
    public static readonly Service OpenAi = new("openai", "OpenAI", "OpenAI", "api.openai.com", "OPENAI_API_KEY", "https://platform.openai.com/api-keys");
    /// <summary>The same models as OpenAI, paid from a ChatGPT plan.</summary>
    public static readonly Service ChatGpt = new("chatgpt", "ChatGPT plan", "OpenAI", "api.openai.com", "", "");
    public static readonly Service Gemini = new("gemini", "Gemini", "Google", "generativelanguage.googleapis.com", "GEMINI_API_KEY", "https://aistudio.google.com/apikey");
    /// <summary>LM Studio, Ollama, llama-server or vLLM, on this PC or on another one of the user.</summary>
    public static readonly Service Server = new("server", "Own server", "", "", "LM_API_TOKEN", "");

    public static readonly Service[] All = [Claude, OpenAi, ChatGpt, Gemini, Server];

    public static Service? Find(string id) => All.FirstOrDefault(s => s.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>What a million tokens cost, in US dollars.</summary>
/// <param name="Cached">Of what the service still had from the step before.</param>
/// <param name="CacheWrite">Of what it keeps for the next step.</param>
sealed record Price(double Input, double Cached, double CacheWrite, double Output);

/// <summary>A model of a service.</summary>
/// <param name="Efforts">How much it can be asked to think, from little to much.</param>
/// <param name="Price">Null when it is not known, or when it costs nothing.</param>
/// <param name="LongFrom">From how many tokens the long price counts. 0: never.</param>
sealed record OnlineModel(Service Service, string Id, string Name, string About, int Context, int MaxOutput, string[] Efforts, Price? Price, int LongFrom = 0, Price? LongPrice = null, DateOnly? LaterFrom = null, Price? LaterPrice = null, bool Fallback = false)
{
    /// <summary>How it stands in the settings.</summary>
    public string Key => $"{Service.Id}:{Id}";

    /// <summary>What it costs today, for a request of this size.</summary>
    public Price? PriceNow(int tokens, DateOnly today) =>
        LongFrom > 0 && tokens > LongFrom && LongPrice != null ? LongPrice : LaterFrom is { } from && today >= from && LaterPrice != null ? LaterPrice : Price;
}

/// <summary>The online models that aic knows. Prices and names change, so they are in a file and not in the program.</summary>
static class Catalog
{
    public const string FileName = "online-models.json";

    sealed record Entry(string Service, string Id, string Name, string? About, int Context, int MaxOutput, string[]? Efforts, Price? Price, int LongFrom, Price? LongPrice, DateOnly? LaterFrom, Price? LaterPrice, bool Fallback);
    sealed record Content(string? Checked, List<Entry>? Models);

    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    static readonly Lazy<(string Checked, List<OnlineModel> Models)> Known = new(() =>
    {
        var ours = Read(Path.Combine(Options.Home, FileName));
        var own = Options.UserFolder == Options.Home ? null : Read(Path.Combine(Options.UserFolder, FileName));
        // What the user wrote goes before ours.
        return (ours?.Checked ?? "", [.. (own?.Models ?? []).Concat(ours?.Models ?? []).Select(Make).OfType<OnlineModel>().DistinctBy(m => m.Key, StringComparer.OrdinalIgnoreCase)]);
    });

    static Content? Read(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<Content>(File.ReadAllText(file), Json) : null; }
        // A mistake in the file of the user must not take the others away.
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    static OnlineModel? Make(Entry e) => Service.Find(e.Service) is { } service && !string.IsNullOrWhiteSpace(e.Id)
        ? new(service, e.Id, e.Name ?? e.Id, e.About ?? "", e.Context > 0 ? e.Context : 200000, e.MaxOutput > 0 ? e.MaxOutput : 32000, e.Efforts ?? ["low", "medium", "high"], e.Price, e.LongFrom, e.LongPrice, e.LaterFrom, e.LaterPrice, e.Fallback) : null;

    /// <summary>When the prices were last compared with the pages of the makers.</summary>
    public static string Checked => Known.Value.Checked;

    /// <summary>The models of one service. A ChatGPT plan has the models of OpenAI, without a price of their own.</summary>
    public static IEnumerable<OnlineModel> Of(Service service) => service == Service.ChatGpt
        ? Known.Value.Models.Where(m => m.Service == Service.OpenAi).Select(m => m with { Service = Service.ChatGpt, Price = null, LongPrice = null, LongFrom = 0, LaterPrice = null, LaterFrom = null })
        : Known.Value.Models.Where(m => m.Service == service);

    /// <summary>Whether this is the name of an online model. A file on this PC never has a colon in its name.</summary>
    public static bool IsOnline(string name) => name.IndexOf(':') is > 0 and var at && Service.Find(name[..at]) != null && name.Length > at + 1;

    /// <summary>The model with this name, also when it is newer than this list. Null for a model on this PC.</summary>
    public static OnlineModel? Find(string name)
    {
        if (!IsOnline(name)) return null;
        var at = name.IndexOf(':');
        var (service, id) = (Service.Find(name[..at])!, name[(at + 1)..].Trim());
        return Of(service).FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
            ?? new(service, id, id, "Not in our list, so its price is not known.", service == Service.Server ? 32768 : 200000, service == Service.Server ? 8192 : 32000, ["low", "medium", "high"], null);
    }
}
