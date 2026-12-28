using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AiCoding.Online;

/// <summary>Turns what a service says into something that helps the user.</summary>
static partial class Errors
{
    /// <param name="status">The number of HTTP, or 0 for a problem in the middle of an answer.</param>
    /// <param name="kind">The machine-readable words of the service.</param>
    public static ServiceException Of(int status, string kind, string message, Service? service = null)
    {
        var name = service?.Name ?? "The service";
        var all = $"{kind} {message}";
        message = Short(message);
        bool Has(string words) => Regex.IsMatch(all, words, RegexOptions.IgnoreCase);

        if (Has("subscription_sharing_usage_limit_exceeded")) return new("The part of your ChatGPT plan for this is used up for now. See https://chatgpt.com/settings/usage, or choose another model with /model.");
        if (Has("subscription_sharing_user_not_eligible")) return new("Your ChatGPT plan or workspace does not allow this use. Choose another model with /model.");
        if (Has("insufficient_quota|credit balance|billing|exceeded your current quota")) return new($"{name} says that there is no credit on this account: {message}");
        if (status == 401 || Has("authentication_error|invalid_api_key|invalid x-api-key|API key not valid")) return new($"{name} did not accept the key or login: {message} Enter it again with /login.");
        if (Has("context_length_exceeded|prompt is too long|maximum context|context window|exceeds the available context|input token count")) return new($"The conversation is too long for this model: {message}");
        if (status == 403) return new($"{name} does not allow this: {message}");
        if (status == 404 || Has("model_not_found|not_found_error")) return new($"{name} does not know this model or address: {message}");
        if (status is 408 or 409 or 425 or 429 or >= 500 || Has("overloaded|rate_limit|api_error|server_error|timeout|unavailable|resource_exhausted|deadline")) return new($"{name} is busy or limits how much you may ask: {message}", again: true);
        return new($"{name} could not do this{(status > 0 ? $" ({status})" : "")}: {message}");
    }

    /// <summary>Reads the body of an answer that says no. Every service puts its words in another place.</summary>
    public static ServiceException Read(int status, string body, Service service)
    {
        var (kind, message) = ("", body);
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement.ValueKind == JsonValueKind.Array && json.RootElement.GetArrayLength() > 0 ? json.RootElement[0] : json.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                var error = root.TryGetProperty("error", out var e) ? e : root;
                if (error.ValueKind == JsonValueKind.String) message = error.GetString()!;
                else if (error.ValueKind == JsonValueKind.Object)
                {
                    string Word(string name) => error.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString()! : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : "" : "";
                    kind = $"{Word("type")} {Word("code")} {Word("status")}".Trim();
                    message = Word("message") is { Length: > 0 } m ? m : Word("detail") is { Length: > 0 } d ? d : body;
                }
            }
        }
        catch (JsonException) { /* a page of a proxy, or plain text */ }
        return Of(status, kind, message, service);
    }

    static string Short(string text)
    {
        // A key that was typed wrongly can be repeated in the message. It should not come on the screen or in a log.
        text = KeyLike().Replace(Regex.Replace(text, @"\s+", " ").Trim(), "(key)");
        return text.Length > 400 ? text[..400] + "…" : text;
    }

    [GeneratedRegex(@"\b(sk-[\w\-*]{6,}|AIza[\w\-*]{10,}|eyJ[\w\-.]{20,})")]
    private static partial Regex KeyLike();
}

/// <summary>Sends requests to the online services, and tries again when that makes sense.</summary>
sealed class OnlineClient(Options options, Access access, Ledger ledger)
{
    const int MostTries = 6;
    /// <summary>Longer without a word means that the connection is broken. Thinking can take minutes.</summary>
    static readonly TimeSpan Silence = TimeSpan.FromMinutes(10);

    // A redirect is never followed: the key would go along to wherever it leads.
    static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5), ConnectTimeout = TimeSpan.FromSeconds(20), AutomaticDecompression = DecompressionMethods.All }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Another address for the tests, instead of the real services.</summary>
    internal static Uri? Pretend { get; set; }
    /// <summary>How long it waits before it tries again. The tests do not wait.</summary>
    internal static Func<TimeSpan, CancellationToken, Task> Wait { get; set; } = Task.Delay;

    public Ledger Ledger => ledger;

    Uri Address(Service service, string path) => new(
        service == Service.Server ? access.Server : Pretend ?? new Uri($"https://{service.Host}/"), path);

    /// <param name="onAgain">Called before the same request is sent again, as the answer then begins from the start.</param>
    public async Task<Received> Send(Request request, Action<string> onText, Action<string> onThought, Action<string> onAgain, CancellationToken cancel)
    {
        var service = request.Model.Service;
        var wire = Wire.Of(service);
        for (var attempt = 1; ; attempt++)
        {
            access.Demand(service);
            await ledger.Demand(cancel);
            TimeSpan? asked = null;
            ServiceException problem;
            try
            {
                using var message = new HttpRequestMessage(HttpMethod.Post, Address(service, wire.Path)) { Content = new StringContent(wire.Body(request).ToJsonString(Wire.Json), Encoding.UTF8, "application/json") };
                wire.Authorize(message, await access.Key(service, cancel));
                message.Headers.Accept.ParseAdd("text/event-stream");
                using var response = await Http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancel);
                if (response.IsSuccessStatusCode)
                {
                    var received = await Listen(response, wire.Read(onText, onThought), cancel);
                    ledger.Add(request.Model, received.Usage);
                    return received;
                }
                if ((int)response.StatusCode is >= 300 and < 400) throw new ServiceException($"{service.Name} wants to send this somewhere else, which aic does not follow.");
                asked = response.Headers.RetryAfter is { } after ? after.Delta ?? after.Date - DateTimeOffset.UtcNow : null;
                problem = Errors.Read((int)response.StatusCode, await Body(response, cancel), service);
            }
            catch (ServiceException e) { problem = e; }
            catch (Exception e) when (e is HttpRequestException or IOException or JsonException && !cancel.IsCancellationRequested)
            {
                problem = service == Service.Server && attempt >= 2 && e is HttpRequestException
                    ? new($"There is no server at {access.Server}. Start it (in LM Studio: Developer, Status: Running), or change the address in /settings, tab Online.")
                    : new($"The connection with {service.Name} was lost: {e.Message}", again: true);
            }
            cancel.ThrowIfCancellationRequested();
            if (!problem.Again || attempt >= MostTries) throw new InvalidOperationException(problem.Message);
            // What it asks for goes first. Otherwise twice as long every time, and not everybody at the same moment.
            var wait = asked is { } wanted && wanted > TimeSpan.Zero ? wanted : TimeSpan.FromSeconds(Math.Min(60, Math.Pow(2, attempt)) * (0.75 + Random.Shared.NextDouble() / 2));
            if (wait > TimeSpan.FromMinutes(5)) throw new InvalidOperationException($"{problem.Message} It asks to wait {wait.TotalMinutes:F0} minutes.");
            onAgain($"{problem.Message} Trying again in {Math.Max(1, wait.TotalSeconds):F0} s.");
            await Wait(wait, cancel);
        }
    }

    static async Task<string> Body(HttpResponseMessage response, CancellationToken cancel)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var text = await response.Content.ReadAsStringAsync(limit.Token);
            return text.Length > 20000 ? text[..20000] : text;
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return ""; }
    }

    static async Task<Received> Listen(HttpResponseMessage response, Reading reading, CancellationToken cancel)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var data = new StringBuilder();
        while (true)
        {
            limit.CancelAfter(Silence);
            string? line;
            try { line = await reader.ReadLineAsync(limit.Token); }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new IOException("nothing came for ten minutes"); }
            if (line == null || line == "")
            {
                if (data.Length > 0) Take(data.ToString());
                data.Clear();
                if (line == null) break;
            }
            else if (line.StartsWith("data:")) data.Append(data.Length > 0 ? "\n" : "").Append(line.AsSpan(5).TrimStart(' '));
        }
        // An answer that stops in the middle looks complete otherwise, and half a file would be written.
        return reading.IsComplete ? reading.Result() : throw new IOException("the answer stopped in the middle");

        void Take(string text)
        {
            if (text.Trim() is "[DONE]" or "") return;
            using var json = JsonDocument.Parse(text);
            reading.Take(json.RootElement);
        }
    }

    /// <summary>Asks for the list of models, which is free, to see whether a key works.</summary>
    public async Task Try(Service service, string key, CancellationToken cancel)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        using var message = new HttpRequestMessage(HttpMethod.Get, Address(service, service == Service.Gemini ? "v1beta/models" : service == Service.Server ? "models" : "v1/models"));
        Wire.Of(service).Authorize(message, key);
        try
        {
            using var response = await Http.SendAsync(message, limit.Token);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException(Errors.Read((int)response.StatusCode, await Body(response, limit.Token), service).Message);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !cancel.IsCancellationRequested) { throw new InvalidOperationException($"{service.Name} could not be reached, so the key was not tried and not kept: {e.Message}"); }
    }

    // ---- The own server ----

    /// <param name="Context">How much it can read, as it is loaded now. 0 when it does not say.</param>
    public sealed record ServerModel(string Id, string Name, bool IsLoaded, int Context, int MostContext, bool KnowsTools);

    /// <summary>The models of the server of the user. LM Studio tells more than the others.</summary>
    public async Task<List<ServerModel>> ServerModels(CancellationToken cancel)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(6));
        access.Demand(Service.Server);
        async Task<JsonDocument?> Get(Uri address)
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, address);
            new ChatWire().Authorize(message, await access.Key(Service.Server, limit.Token));
            using var response = await Http.SendAsync(message, limit.Token);
            if (response.StatusCode == HttpStatusCode.Unauthorized) throw new InvalidOperationException("Your server wants a key. Enter it with /login server.");
            if (!response.IsSuccessStatusCode) return null;
            try { return JsonDocument.Parse(await response.Content.ReadAsStringAsync(limit.Token)); } catch (JsonException) { return null; }
        }
        try
        {
            using (var more = await Get(new Uri(access.Server, "../api/v1/models")))
                if (more?.RootElement is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty("models", out var models) && models.ValueKind == JsonValueKind.Array)
                    return [.. models.EnumerateArray().Where(m => !m.TryGetProperty("type", out var type) || type.GetString() == "llm").Select(m =>
                    {
                        var loaded = m.TryGetProperty("loaded_instances", out var l) && l.ValueKind == JsonValueKind.Array && l.GetArrayLength() > 0 ? l[0] : default;
                        var context = loaded.ValueKind == JsonValueKind.Object && loaded.TryGetProperty("config", out var c) && c.TryGetProperty("context_length", out var n) && n.TryGetInt32(out var size) ? size : 0;
                        var id = m.GetProperty("key").GetString() ?? "";
                        return new ServerModel(id, m.TryGetProperty("display_name", out var name) ? name.GetString() ?? id : id, loaded.ValueKind == JsonValueKind.Object, context,
                            m.TryGetProperty("max_context_length", out var most) && most.ValueKind == JsonValueKind.Number ? most.GetInt32() : 0,
                            m.TryGetProperty("capabilities", out var can) && can.ValueKind == JsonValueKind.Object && can.TryGetProperty("trained_for_tool_use", out var tools) && tools.ValueKind == JsonValueKind.True);
                    })];
            using var plain = await Get(new Uri(access.Server, "models"));
            return plain?.RootElement is { ValueKind: JsonValueKind.Object } list && list.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array
                ? [.. data.EnumerateArray().Select(m => m.GetProperty("id").GetString() ?? "").Where(id => id != "").Select(id => new ServerModel(id, id, true, 0, 0, true))]
                : throw new InvalidOperationException($"What answers at {access.Server} is no server for models.");
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !cancel.IsCancellationRequested)
        {
            throw new InvalidOperationException($"There is no server at {access.Server}. Start it (in LM Studio: Developer, Status: Running), or change the address in /settings, tab Online.");
        }
    }

    /// <summary>Finds out how much a model can read, and lets LM Studio load it with enough room when it is not loaded yet.</summary>
    public async Task<OnlineModel> Prepare(OnlineModel model, CancellationToken cancel)
    {
        if (model.Service != Service.Server) return model;
        var all = await ServerModels(cancel);
        if (all.FirstOrDefault(m => m.Id.Equals(model.Id, StringComparison.OrdinalIgnoreCase)) is not { } found)
            throw new InvalidOperationException($"The server at {access.Server} has no model \"{model.Id}\". It has: {string.Join(", ", all.Select(m => m.Id))}.");
        var context = found.Context;
        if (!found.IsLoaded && found.MostContext > 0)
        {
            // Loaded by itself it would get a small standard size, which does not even hold our instructions.
            context = Math.Min(found.MostContext, options.ContextSize);
            using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(access.Server, "../api/v1/models/load")) { Content = new StringContent(JsonSerializer.Serialize(new { model = found.Id, context_length = context }), Encoding.UTF8, "application/json") };
            new ChatWire().Authorize(message, await access.Key(Service.Server, cancel));
            using var response = await Http.SendAsync(message, cancel);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException(Errors.Read((int)response.StatusCode, await Body(response, cancel), Service.Server).Message);
        }
        if (context == 0) context = model.Context;
        if (context < 16000) throw new InvalidOperationException($"{found.Name} is loaded with only {context / 1024}k of context, and aic needs at least 16k. Load it with more in the program of the server.");
        return model with { Name = found.Name, Context = context, MaxOutput = Math.Min(24000, context / 3), About = "" };
    }
}
