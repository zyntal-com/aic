using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AiCoding.Engine;

namespace AiCoding.Agents;

/// <summary>A program that offers extra tools through the Model Context Protocol, over its input and output.</summary>
sealed class McpConnection : IDisposable
{
    readonly Process _process = null!;
    readonly Job _job = new();
    readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode?>> _waiting = new();
    readonly SemaphoreSlim _writing = new(1);
    // The name that the server itself gave to a tool, by the name that the model sees.
    readonly Dictionary<string, string> _real = [];
    readonly HashSet<string> _looking = [];
    // The last things it said beside the protocol. That is where it tells why it does not work.
    readonly Queue<string> _said = [];
    volatile bool _stopped;
    int _id;

    public string Name { get; }
    public List<ToolInfo> Tools { get; } = [];

    /// <summary>Whether the server says that this tool changes nothing. The user chose the server, so it is believed.</summary>
    public bool OnlyLooks(ToolInfo tool) => _looking.Contains(tool.Name);

    McpConnection(string name, Options.McpServer server, string folder)
    {
        Name = name;
        try
        {
            var start = StartOf(Shell.Find(server.Command) ?? server.Command, server.Arguments);
            (start.WorkingDirectory, start.UseShellExecute, start.CreateNoWindow) = (folder, false, true);
            (start.RedirectStandardInput, start.RedirectStandardOutput, start.RedirectStandardError) = (true, true, true);
            (start.StandardInputEncoding, start.StandardOutputEncoding, start.StandardErrorEncoding) = (new UTF8Encoding(false), Encoding.UTF8, Encoding.UTF8);
            foreach (var (key, value) in server.Environment) start.Environment[key] = value;
            _process = Process.Start(start) ?? throw new InvalidOperationException("It did not start.");
            _job.Add(_process);
            _process.ErrorDataReceived += (_, e) =>
            {
                if (string.IsNullOrWhiteSpace(e.Data)) return;
                lock (_said) { _said.Enqueue(e.Data.Length > 300 ? e.Data[..300] + "..." : e.Data); while (_said.Count > 12) _said.Dequeue(); }
            };
            _process.BeginErrorReadLine();
            _ = Task.Run(Listen);
        }
        catch { _job.Dispose(); throw; }
    }

    /// <summary>
    /// How to start a program. A .cmd file such as npx cannot be started directly, and cmd.exe takes the first and the last quote off
    /// its command: so the whole command gets a pair of its own, and every part that needs them its own inside.
    /// </summary>
    internal static ProcessStartInfo StartOf(string program, IReadOnlyList<string> arguments) =>
        Path.GetExtension(program).ToLowerInvariant() is not (".cmd" or ".bat") ? new(program, arguments)
            : new(Path.Combine(Environment.SystemDirectory, "cmd.exe")) { Arguments = $"/d /s /c \"{string.Join(' ', arguments.Prepend(program).Select(Quoted))}\"" };

    static string Quoted(string argument)
    {
        if (argument.Length > 0 && argument.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/' or '\\' or ':' or '@' or '+')) return argument;
        // The way that programs on Windows read their arguments: a quote gets a backslash, and the backslashes before it are doubled.
        var text = new StringBuilder("\"");
        var slashes = 0;
        foreach (var c in argument)
        {
            if (c == '\\') { slashes++; continue; }
            text.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
            slashes = 0;
        }
        return text.Append('\\', slashes * 2).Append('"').ToString();
    }

    public static async Task<McpConnection> Open(string name, Options.McpServer server, string folder, CancellationToken cancel)
    {
        var connection = new McpConnection(name, server, folder);
        try
        {
            await connection.Ask("initialize", new JsonObject
            {
                ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(), ["clientInfo"] = new JsonObject { ["name"] = "aic", ["version"] = "1.0" },
            }, 60, cancel);
            await connection.Send(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }, cancel);
            var cursor = "";
            // A server that keeps saying there is more would otherwise never be ready.
            for (var pages = 0; pages < 50; pages++)
            {
                var page = await connection.Ask("tools/list", cursor == "" ? [] : new JsonObject { ["cursor"] = cursor }, 60, cancel);
                foreach (var tool in At(page, "tools") as JsonArray ?? []) connection.Add(tool);
                if ((cursor = Text(At(page, "nextCursor"))) == "") break;
            }
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    static JsonNode? At(JsonNode? node, string key) => node is JsonObject o ? o[key] : null;
    static string Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var text) ? text : "";

    /// <summary>A name that every model can write in a call: letters, digits, dashes, points and underscores.</summary>
    static string Safe(string name) => Regex.Replace(name.Trim(), @"[^\w\-.]+", "-").Trim('-');

    void Add(JsonNode? tool)
    {
        if (Text(At(tool, "name")) is not { Length: > 0 } real) return;
        var schema = At(tool, "inputSchema");
        var required = (At(schema, "required") as JsonArray)?.Select(Text).ToHashSet() ?? [];
        var parameters = (At(schema, "properties") as JsonObject ?? []).Select(p => new Parameter(p.Key, Describe(p.Value), TypeOf(p.Value), required.Contains(p.Key), Allowed(p.Value)));
        var shown = $"{Safe(Name)}_{Safe(real)}";
        for (var n = 2; _real.ContainsKey(shown); n++) shown = $"{Safe(Name)}_{Safe(real)}{n}";
        _real[shown] = real;
        if (At(At(tool, "annotations"), "readOnlyHint") is JsonValue hint && hint.TryGetValue<bool>(out var looks) && looks) _looking.Add(shown);
        Tools.Add(new(shown, Text(At(tool, "description")), [.. parameters]));
    }

    /// <summary>The type of a parameter. Many servers write "a number or nothing" as a list of two types, or as two possibilities.</summary>
    internal static string TypeOf(JsonNode? schema)
    {
        var type = At(schema, "type");
        if (Text(type) is { Length: > 0 } one) return one;
        if (type is JsonArray several && several.Select(Text).FirstOrDefault(t => t is not ("" or "null")) is { } first) return first;
        foreach (var key in (string[])["anyOf", "oneOf"])
            if (At(schema, key) is JsonArray ways && ways.Select(TypeOf).FirstOrDefault(t => t != "null") is { } way) return way;
        return "string";
    }

    /// <summary>The values that a parameter can have, when the server names them. Only a short list of plain words: the rest the server judges.</summary>
    internal static string[]? Allowed(JsonNode? schema) =>
        At(schema, "enum") is JsonArray { Count: > 0 and <= 20 } choices && choices.All(c => c is JsonValue v && v.TryGetValue<string>(out _)) ? [.. choices.Select(Text)] : null;

    /// <summary>What the model has to know about a parameter: also what it may be, as the type alone does not say that.</summary>
    internal static string Describe(JsonNode? schema)
    {
        var text = Text(At(schema, "description"));
        if (TypeOf(schema) is "object" or "array" && schema is JsonObject o && (o.ContainsKey("items") || o.ContainsKey("properties")))
        {
            var shape = new JsonObject();
            foreach (var key in (string[])["items", "properties", "required"]) if (o[key] is { } part) shape[key] = part.DeepClone();
            text = $"{text.TrimEnd('.', ' ')}. Written as JSON, in this form: {Shell.Shorten(shape.ToJsonString(), 500)}".TrimStart('.', ' ');
        }
        return text;
    }

    public async Task<string> Call(ToolInfo tool, IReadOnlyDictionary<string, string> arguments, CancellationToken cancel)
    {
        if (!_real.TryGetValue(tool.Name, out var real)) throw new ToolException($"The MCP server \"{Name}\" has no such tool.");
        var values = new JsonObject();
        foreach (var (key, value) in arguments)
        {
            // The model writes everything as text; the server wants numbers, lists and so on.
            var type = tool.Parameters.FirstOrDefault(p => p.Name == key)?.Type ?? "string";
            JsonNode? node = value;
            if (type != "string")
                try { node = JsonNode.Parse(type == "boolean" ? value.Trim().ToLowerInvariant() : value.Trim()); }
                catch (JsonException)
                {
                    // Some models write a list as one item per line. The rest stays text, and the server judges it.
                    if (type == "array") node = new JsonArray([.. value.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(Item)]);
                }
            values[key] = node;
        }
        var result = await Ask("tools/call", new JsonObject { ["name"] = real, ["arguments"] = values }, 300, cancel);
        var parts = (At(result, "content") as JsonArray ?? []).Select(c => At(c, "text") is JsonValue ? Text(At(c, "text")) : At(At(c, "resource"), "text") is JsonValue ? Text(At(At(c, "resource"), "text")) : $"({Text(At(c, "type"))} left out)").ToList();
        // A newer server may give its answer only as data.
        if (parts.Count == 0 && At(result, "structuredContent") is { } data) parts.Add(data.ToJsonString());
        var failed = At(result, "isError") is JsonValue flag && flag.TryGetValue<bool>(out var isError) && isError;
        return (failed ? "Error: " : "") + Shell.Shorten(string.Join('\n', parts), 30000);
    }

    // A number stays a number, and everything else is text.
    static JsonNode? Item(string line)
    {
        try { return JsonNode.Parse(line) is JsonValue value ? value : JsonValue.Create(line); } catch (JsonException) { return JsonValue.Create(line); }
    }

    /// <summary>Why it does not answer, with what it said itself.</summary>
    ToolException Problem(string what)
    {
        string said;
        lock (_said) said = string.Join('\n', _said);
        return new($"The MCP server \"{Name}\" {what}.{(said == "" ? "" : $" It said:\n{said}")}");
    }

    async Task<JsonNode?> Ask(string method, JsonObject parameters, int seconds, CancellationToken cancel)
    {
        var id = Interlocked.Increment(ref _id);
        var answer = _waiting[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            // Looked at after the question is in the list: whoever stops after this, answers everything in the list.
            if (_stopped || _process.HasExited)
            {
                // What it said last may still be on its way.
                await Task.Delay(200, cancel);
                throw Problem("has stopped");
            }
            await Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }, cancel);
            return await answer.Task.WaitAsync(TimeSpan.FromSeconds(seconds), cancel);
        }
        catch (TimeoutException) { throw Problem("does not answer"); }
        catch (IOException) { await Task.Delay(200, cancel); throw Problem("has stopped"); }
        finally { _waiting.TryRemove(id, out _); }
    }

    async Task Send(JsonObject message, CancellationToken cancel)
    {
        await _writing.WaitAsync(cancel);
        try
        {
            await _process.StandardInput.WriteLineAsync(message.ToJsonString().AsMemory(), cancel);
            await _process.StandardInput.FlushAsync(cancel);
        }
        finally { _writing.Release(); }
    }

    async Task Listen()
    {
        try
        {
            while (await _process.StandardOutput.ReadLineAsync() is { } line)
            {
                JsonNode? message;
                try { message = JsonNode.Parse(line); } catch (JsonException) { continue; }   // some servers also print other things
                if (At(message, "id") is not JsonValue idNode) continue;
                if (At(message, "method") is { } method)
                {
                    // The server asks us something. A ping gets its answer; the rest we do not offer.
                    var reply = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = idNode.DeepClone() };
                    if (Text(method) == "ping") reply["result"] = new JsonObject();
                    else reply["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Not supported" };
                    await Send(reply, CancellationToken.None);
                    continue;
                }
                // Our numbers, which some servers send back as text.
                if (!(idNode.TryGetValue<int>(out var id) || idNode.TryGetValue<string>(out var word) && int.TryParse(word, out id)) || !_waiting.TryRemove(id, out var waiting)) continue;
                if (At(message, "error") is { } error) waiting.TrySetException(new ToolException(Text(At(error, "message")) is { Length: > 0 } why ? why : error.ToJsonString()));
                else waiting.TrySetResult(At(message, "result")?.DeepClone());
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { /* it stopped */ }
        finally
        {
            _stopped = true;
            // Its last words come by another way, and may be a moment later.
            await Task.Delay(200);
            foreach (var waiting in _waiting.Values) waiting.TrySetException(Problem("has stopped"));
        }
    }

    public void Dispose()
    {
        // Without input a good server ends by itself, and can still put its things away.
        try { _process?.StandardInput.Close(); if (_process?.HasExited == false) _process.WaitForExit(500); } catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException) { }
        _job.Dispose();
        try { _process?.WaitForExit(2000); } catch (InvalidOperationException) { }   // Windows ends it a moment later, and until then it holds on to its folder
        _process?.Dispose();
    }
}
