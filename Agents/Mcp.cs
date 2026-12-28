using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AiCoding.Engine;

namespace AiCoding.Agents;

/// <summary>A program that offers extra tools through the Model Context Protocol, over its input and output.</summary>
sealed class McpConnection : IDisposable
{
    readonly Process _process;
    readonly Job _job = new();
    readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode?>> _waiting = new();
    readonly SemaphoreSlim _writing = new(1);
    int _id;

    public string Name { get; }
    public List<ToolInfo> Tools { get; } = [];

    McpConnection(string name, Options.McpServer server, string folder)
    {
        Name = name;
        // .cmd files such as npx cannot be started directly.
        var program = Shell.Find(server.Command) ?? server.Command;
        var isScript = Path.GetExtension(program).ToLowerInvariant() is ".cmd" or ".bat";
        var start = new ProcessStartInfo(isScript ? "cmd.exe" : program, isScript ? ["/d", "/c", program, .. server.Arguments] : server.Arguments)
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var (key, value) in server.Environment) start.Environment[key] = value;
        _process = Process.Start(start) ?? throw new InvalidOperationException("It did not start.");
        _job.Add(_process);
        _process.ErrorDataReceived += (_, _) => { };
        _process.BeginErrorReadLine();
        _ = Task.Run(Listen);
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
            string? cursor = null;
            do
            {
                var page = await connection.Ask("tools/list", cursor == null ? [] : new JsonObject { ["cursor"] = cursor }, 60, cancel);
                foreach (var tool in page?["tools"]?.AsArray() ?? [])
                {
                    var schema = tool!["inputSchema"] as JsonObject ?? [];
                    var required = (schema["required"] as JsonArray)?.Select(r => r!.GetValue<string>()).ToHashSet() ?? [];
                    var parameters = (schema["properties"] as JsonObject ?? []).Select(p => new Parameter(p.Key, Text(p.Value, "description"), Text(p.Value, "type") is { Length: > 0 } type ? type : "string", required.Contains(p.Key)));
                    connection.Tools.Add(new($"{name}_{Text(tool, "name")}", Text(tool, "description"), [.. parameters]));
                }
                cursor = page?["nextCursor"]?.GetValue<string>();
            } while (cursor != null);
            return connection;
        }
        catch { connection.Dispose(); throw; }

        static string Text(JsonNode? node, string key) => node is JsonObject o && o[key] is JsonValue v && v.TryGetValue<string>(out var text) ? text : "";
    }

    public async Task<string> Call(ToolInfo tool, IReadOnlyDictionary<string, string> arguments, CancellationToken cancel)
    {
        var values = new JsonObject();
        foreach (var (key, value) in arguments)
        {
            // The model writes everything as text; the server wants numbers, lists and so on.
            var type = tool.Parameters.FirstOrDefault(p => p.Name == key)?.Type ?? "string";
            JsonNode? node = value;
            if (type != "string") try { node = JsonNode.Parse(value.Trim()); } catch (JsonException) { /* keep the text, and let the server judge */ }
            values[key] = node;
        }
        var result = await Ask("tools/call", new JsonObject { ["name"] = tool.Name[(Name.Length + 1)..], ["arguments"] = values }, 300, cancel);
        var text = string.Join('\n', (result?["content"] as JsonArray ?? []).Select(c => c?["text"]?.GetValue<string>() ?? $"({c?["type"]} left out)"));
        return (result?["isError"]?.GetValue<bool>() == true ? "Error: " : "") + Shell.Shorten(text, 30000);
    }

    async Task<JsonNode?> Ask(string method, JsonObject parameters, int seconds, CancellationToken cancel)
    {
        var id = Interlocked.Increment(ref _id);
        var answer = _waiting[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            if (_process.HasExited) throw new ToolException($"The MCP server \"{Name}\" has stopped.");
            await Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }, cancel);
            return await answer.Task.WaitAsync(TimeSpan.FromSeconds(seconds), cancel);
        }
        catch (TimeoutException) { throw new ToolException($"The MCP server \"{Name}\" does not answer."); }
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
                if (message is not JsonObject || message["id"] is not JsonValue idNode) continue;
                if (message["method"] is { } method)
                {
                    // The server asks us something. A ping gets its answer; the rest we do not offer.
                    var reply = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = idNode.DeepClone() };
                    if (method is JsonValue named && named.TryGetValue<string>(out var asked) && asked == "ping") reply["result"] = new JsonObject();
                    else reply["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Not supported" };
                    await Send(reply, CancellationToken.None);
                    continue;
                }
                if (!idNode.TryGetValue<int>(out var id) || !_waiting.TryRemove(id, out var waiting)) continue;
                if (message["error"] is { } error) waiting.TrySetException(new ToolException($"{error["message"]}"));
                else waiting.TrySetResult(message["result"]?.DeepClone());
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { /* it stopped */ }
        foreach (var waiting in _waiting.Values) waiting.TrySetException(new ToolException($"The MCP server \"{Name}\" has stopped."));
    }

    public void Dispose()
    {
        _job.Dispose();
        try { _process.WaitForExit(2000); } catch (InvalidOperationException) { }   // Windows ends it a moment later, and until then it holds on to its folder
        _process.Dispose();
    }
}
