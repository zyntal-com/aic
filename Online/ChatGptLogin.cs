using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AiCoding.Online;

/// <summary>
/// "Sign in with ChatGPT" for open-source apps on the PC of the user: the browser of the user asks for permission, and aic gets a
/// token for the plan. It never sees the password. As described on developers.openai.com/siwc/token-sharing-open-source.
/// </summary>
sealed class ChatGptLogin
{
    const string Issuer = "https://auth.openai.com", Token_ = Issuer + "/api/accounts/oauth/token", Resource = "https://api.openai.com/v1", Name = "chatgpt";
    const string Scopes = "openid profile email offline_access resource.invoke chatgpt.tokens.use.direct", PlanScope = "chatgpt.tokens.use.direct";

    /// <summary>What is kept of a login, in the Credential Manager of Windows.</summary>
    public sealed record Saved(string Email, string Subject, string ClientId, string Host, string IdToken, string Access, string Refresh, DateTimeOffset Until);

    static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(40) };
    static readonly SemaphoreSlim Refreshing = new(1);

    public static Saved? Known()
    {
        try { return Keys.ReadLong(Name) is { } text ? JsonSerializer.Deserialize<Saved>(text) : null; } catch (JsonException) { return null; }
    }

    /// <summary>A token that still works, renewed when it is about to end.</summary>
    public static async Task<string> Token(CancellationToken cancel)
    {
        var saved = Known() ?? throw new InvalidOperationException("You are not signed in with ChatGPT. Use /login chatgpt.");
        if (saved.Until > DateTimeOffset.UtcNow.AddMinutes(5)) return saved.Access;
        await Refreshing.WaitAsync(cancel);
        try
        {
            // Another aic may do the same. A refresh token works only once, so the two must not cross each other.
            using var others = new Semaphore(1, 1, "aic-chatgpt-login");
            var mine = false;
            // Not for ever: one that crashed in the middle never gives it back.
            for (var i = 0; i < 100 && !(mine = others.WaitOne(0)); i++) await Task.Delay(100, cancel);
            try
            {
                saved = Known() ?? saved;
                if (saved.Until > DateTimeOffset.UtcNow.AddMinutes(5)) return saved.Access;
                using var answer = await Post(new() { ["grant_type"] = "refresh_token", ["client_id"] = saved.ClientId, ["refresh_token"] = saved.Refresh, ["resource"] = Resource }, cancel);
                saved = saved with { Access = Word(answer, "access_token"), Refresh = Word(answer, "refresh_token") is { Length: > 0 } next ? next : saved.Refresh, Until = Until(answer) };
                Keys.WriteLong(Name, JsonSerializer.Serialize(saved));
                return saved.Access;
            }
            finally { if (mine) others.Release(); }
        }
        finally { Refreshing.Release(); }
    }

    static DateTimeOffset Until(JsonDocument answer) => DateTimeOffset.UtcNow.AddSeconds(answer.RootElement.TryGetProperty("expires_in", out var s) && s.TryGetInt32(out var seconds) ? seconds : 3600);
    static string Word(JsonDocument json, string name) => Word(json.RootElement, name);
    static string Word(JsonElement json, string name) => json.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    static async Task<JsonDocument> Post(Dictionary<string, string> form, CancellationToken cancel)
    {
        using var response = await Http.PostAsync(Token_, new FormUrlEncodedContent(form), cancel);
        var body = await response.Content.ReadAsStringAsync(cancel);
        if (response.IsSuccessStatusCode) return JsonDocument.Parse(body);
        // Whatever is in the answer may hold a token, so only the known word is repeated.
        var known = new[] { "invalid_grant", "invalid_refresh_token", "token_expired", "refresh_token_expired", "refresh_token_invalidated", "refresh_token_reused", "invalid_client" }.FirstOrDefault(body.Contains);
        throw new InvalidOperationException(known is null or "invalid_client" ? $"The login of ChatGPT could not be renewed now ({(int)response.StatusCode}{(known == null ? "" : ", " + known)}). Try again later, or use /login chatgpt." : "The login of ChatGPT has ended. Sign in again with /login chatgpt.");
    }

    static string Url64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    static byte[] Url64(string text) => Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/').PadRight(text.Length + (4 - text.Length % 4) % 4, '='));
    static string Fresh() => Url64(RandomNumberGenerator.GetBytes(32));

    /// <summary>The address that the browser opens.</summary>
    internal static string Address(Saved? before, string host, string callback, string state, string nonce, string verifier)
    {
        var query = new Dictionary<string, string>
        {
            ["client_id"] = before?.ClientId ?? "dynamic_agent_client", ["ext_agent_host_id"] = host, ["response_type"] = "code", ["redirect_uri"] = callback, ["scope"] = Scopes, ["resource"] = Resource,
            ["state"] = state, ["nonce"] = nonce, ["code_challenge"] = Url64(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))), ["code_challenge_method"] = "S256",
        };
        if (before == null) query["agent_name_hint"] = "aic";
        else (query["id_token_hint"], query["login_hint"]) = (before.IdToken, before.Email);
        return $"{Issuer}/api/accounts/authorize?{string.Join('&', query.Select(q => $"{q.Key}={Uri.EscapeDataString(q.Value)}"))}";
    }

    /// <summary>Opens the browser and waits until the user agreed there.</summary>
    /// <param name="say">Shows the address, for when no browser opens.</param>
    public static async Task<Saved> SignIn(Action<string> say, CancellationToken cancel)
    {
        var before = Known();
        var (host, state, nonce, verifier) = (before?.Host ?? $"urn:uuid:{Guid.NewGuid()}", Fresh(), Fresh(), Fresh());
        // Only this PC can reach it, and it listens before the browser opens.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var callback = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/auth/callback";
        var address = Address(before, host, callback, state, nonce, verifier);
        say(address);
        try { using var browser = Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); } catch (System.ComponentModel.Win32Exception) { /* the address is on the screen */ }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromMinutes(5));
        Dictionary<string, string> answer;
        try { answer = await Callback(listener, state, limit.Token); }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new InvalidOperationException("Nobody signed in within five minutes. Try again with /login chatgpt."); }
        if (answer.GetValueOrDefault("error") is { Length: > 0 } error) throw new InvalidOperationException(error == "access_denied" ? "You did not give permission, so nothing changed." : $"ChatGPT did not allow the login ({error}).");
        var client = answer.GetValueOrDefault("client_id") is { Length: > 0 } issued ? issued : before?.ClientId;
        if (client is null or "dynamic_agent_client" || before != null && client != before.ClientId) throw new InvalidOperationException("ChatGPT did not register aic. Try again later.");

        using var tokens = await Post(new() { ["grant_type"] = "authorization_code", ["client_id"] = client, ["code"] = answer.GetValueOrDefault("code") ?? "", ["code_verifier"] = verifier, ["redirect_uri"] = callback, ["resource"] = Resource }, cancel);
        var id = Word(tokens, "id_token");
        using var keys = JsonDocument.Parse(await Http.GetStringAsync(await KeysAddress(cancel), cancel));
        var (subject, email) = Check(id, keys, client, nonce, DateTimeOffset.UtcNow);
        if (!Word(tokens, "scope").Split(' ').Contains(PlanScope)) throw new InvalidOperationException("You are signed in, but aic may not use your plan. Allow \"Use your ChatGPT plan\" when you try again, or use an OpenAI key.");
        var saved = new Saved(email, subject, client, host, id, Word(tokens, "access_token"), Word(tokens, "refresh_token"), Until(tokens));
        Keys.WriteLong(Name, JsonSerializer.Serialize(saved));
        return saved;
    }

    static async Task<Uri> KeysAddress(CancellationToken cancel)
    {
        using var about = JsonDocument.Parse(await Http.GetStringAsync($"{Issuer}/.well-known/openid-configuration", cancel));
        return new Uri(Word(about, "jwks_uri")) is { Scheme: "https" } uri && (uri.Host == "openai.com" || uri.Host.EndsWith(".openai.com")) ? uri : throw new InvalidOperationException("The login of ChatGPT gave a strange address.");
    }

    /// <summary>Makes sure that a token really comes from OpenAI, is meant for this login, and is not an old one.</summary>
    internal static (string Subject, string Email) Check(string token, JsonDocument keys, string client, string nonce, DateTimeOffset now)
    {
        static Exception Wrong(string why) => new InvalidOperationException($"The login of ChatGPT could not be checked: {why}.");
        var parts = token.Split('.');
        if (parts.Length != 3) throw Wrong("it has another form");
        using var head = JsonDocument.Parse(Url64(parts[0]));
        using var body = JsonDocument.Parse(Url64(parts[1]));
        if (Word(head, "alg") != "RS256") throw Wrong("it is signed in another way");
        var key = keys.RootElement.GetProperty("keys").EnumerateArray().FirstOrDefault(k => Word(k, "kid") == Word(head, "kid") && Word(k, "kty") == "RSA");
        if (key.ValueKind != JsonValueKind.Object) throw Wrong("its key is not known");
        using var rsa = RSA.Create(new RSAParameters { Modulus = Url64(Word(key, "n")), Exponent = Url64(Word(key, "e")) });
        if (!rsa.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), Url64(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) throw Wrong("the signature is not right");
        var claims = body.RootElement;
        var audience = claims.TryGetProperty("aud", out var aud) ? aud.ValueKind == JsonValueKind.Array ? [.. aud.EnumerateArray().Select(a => a.GetString())] : new[] { aud.GetString() } : [];
        if (Word(claims, "iss") != Issuer) throw Wrong("it comes from somebody else");
        if (!audience.Contains(client)) throw Wrong("it is meant for another app");
        if (Word(claims, "nonce") != nonce) throw Wrong("it belongs to another login");
        if (!claims.TryGetProperty("exp", out var until) || DateTimeOffset.FromUnixTimeSeconds(until.GetInt64()) < now.AddMinutes(-1)) throw Wrong("it has ended");
        return (Word(claims, "sub"), Word(claims, "email") is { Length: > 0 } email ? email : "your account");
    }

    /// <summary>Waits for the browser to come back. Everything else that knocks here is sent away.</summary>
    internal static async Task<Dictionary<string, string>> Callback(TcpListener listener, string state, CancellationToken cancel)
    {
        while (true)
        {
            using var connection = await listener.AcceptTcpClientAsync(cancel);
            try
            {
                await using var stream = connection.GetStream();
                using var slow = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                slow.CancelAfter(TimeSpan.FromSeconds(10));
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var first = (await reader.ReadLineAsync(slow.Token))?.Split(' ') ?? [];
                var parts = first.Length > 1 ? first[1].Split('?', 2) : [""];
                var query = parts.Length > 1 ? parts[1].Split('&').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).GroupBy(p => p[0]).ToDictionary(g => g.Key, g => Uri.UnescapeDataString(g.First()[1].Replace('+', ' '))) : [];
                // Without the word that only this login knows, it is somebody else.
                var isOurs = first.Length > 1 && first[0] == "GET" && parts[0] == "/auth/callback" && query.GetValueOrDefault("state") == state;
                var page = isOurs ? "<!doctype html><meta charset=utf-8><title>aic</title><p style=\"font:18px sans-serif;margin:3em\">You can close this page and go back to aic.</p>" : "";
                await stream.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 {(isOurs ? "200 OK" : "404 Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {Encoding.UTF8.GetByteCount(page)}\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n{page}"), slow.Token);
                if (isOurs) return query;
            }
            catch (Exception e) when (e is IOException || e is OperationCanceledException && !cancel.IsCancellationRequested) { /* a browser that only looked whether somebody is here */ }
        }
    }

    /// <summary>Ends the login, here and at OpenAI.</summary>
    /// <returns>False when OpenAI could not be told.</returns>
    public static async Task<bool> SignOut(CancellationToken cancel)
    {
        var saved = Known();
        Keys.DeleteLong(Name);
        if (saved == null) return true;
        try
        {
            using var about = JsonDocument.Parse(await Http.GetStringAsync($"{Issuer}/.well-known/openid-configuration", cancel));
            if (!Uri.TryCreate(Word(about, "revocation_endpoint"), UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.Host.EndsWith(".openai.com")) return false;
            using var response = await Http.PostAsync(uri, new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = saved.Refresh, ["token_type_hint"] = "refresh_token", ["client_id"] = saved.ClientId }), cancel);
            return response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or OperationCanceledException) { return false; }
    }
}
