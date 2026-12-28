using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using AiCoding.Engine;

namespace AiCoding.Online;

/// <summary>One piece of a conversation, in the order in which it was said. Nothing in it is ever changed afterwards.</summary>
abstract record Turn;
/// <summary>A message to the model.</summary>
sealed record Said(string Text) : Turn;
/// <summary>What the model wrote, exactly as the service sent it. With the thoughts, which a service wants back untouched.</summary>
sealed record Wrote(JsonArray Items) : Turn;
/// <summary>What the tools answered.</summary>
sealed record Answered(List<(string Id, string Tool, string Text)> Results) : Turn;

/// <summary>Everything for one request.</summary>
/// <param name="Effort">How much to think: one of the words of the model.</param>
/// <param name="Waits">Longer than a few minutes can pass before the next request, so the service should keep it longer.</param>
/// <param name="Conversation">The same for all requests of one conversation, so that the service finds again what it had kept.</param>
sealed record Request(OnlineModel Model, string Instructions, IReadOnlyList<ToolInfo> Tools, IReadOnlyList<Turn> Turns, string Effort, string Conversation, bool Waits = false);

/// <summary>A call of a tool, with the number that the service gave it.</summary>
sealed record OnlineCall(string Id, ToolCall Call);

/// <summary>A complete answer.</summary>
/// <param name="CutOff">It was longer than allowed, so its last call may be half.</param>
sealed record Received(Wrote Turn, string Text, string Thoughts, List<OnlineCall> Calls, Usage Usage, bool CutOff);

/// <summary>A problem that the service tells about, in words for the user.</summary>
/// <param name="again">Whether the same request may work in a moment.</param>
sealed class ServiceException(string message, bool again = false) : Exception(message)
{
    public bool Again => again;
}

/// <summary>
/// How one service wants its requests, and how it answers. Written after the documentation of the services of December 2026.
/// A request is always the whole conversation: nothing of it is kept by the service, except for a short time to make it cheaper.
/// </summary>
abstract class Wire
{
    public static Wire Of(Service service) => service.Id switch
    {
        "claude" => new ClaudeWire(), "openai" => new OpenAiWire(plan: false), "chatgpt" => new OpenAiWire(plan: true), "gemini" => new GeminiWire(), _ => new ChatWire(),
    };

    /// <summary>What comes behind the address of the service.</summary>
    public abstract string Path { get; }
    public abstract void Authorize(HttpRequestMessage request, string? key);
    public abstract JsonObject Body(Request request);
    public abstract Reading Read(Action<string> onText, Action<string> onThought);

    internal static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    protected static JsonObject Schema(ToolInfo tool)
    {
        var properties = new JsonObject();
        foreach (var p in tool.Parameters)
        {
            var about = new JsonObject { ["type"] = p.Type, ["description"] = p.Description };
            if (p.Choices is { Length: > 0 } choices) about["enum"] = new JsonArray([.. choices.Select(c => (JsonNode)c)]);
            // A list without a word about what is in it is refused by some.
            if (p.Type == "array") about["items"] = new JsonObject();
            properties[p.Name] = about;
        }
        return new() { ["type"] = "object", ["properties"] = properties, ["required"] = new JsonArray([.. tool.Parameters.Where(p => p.Required).Select(p => (JsonNode)p.Name)]) };
    }

    /// <summary>Copies what the model wrote, as one piece of JSON can only be in one place.</summary>
    protected static IEnumerable<JsonNode> Copy(Wrote turn) => turn.Items.Select(i => i!.DeepClone());

    /// <summary>What a tool gets, from the JSON that the model wrote.</summary>
    internal static ToolCall Call(string name, string json)
    {
        if (json.Trim() == "") json = "{}";
        try
        {
            using var parsed = JsonDocument.Parse(json);
            if (parsed.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
            var arguments = new Dictionary<string, string>();
            foreach (var p in parsed.RootElement.EnumerateObject())
                // Something left out on purpose is the same as not there.
                if (p.Value.ValueKind != JsonValueKind.Null) arguments[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText();
            return new(name, arguments);
        }
        catch (JsonException) { return new(name, []) { Problem = "The values of this call were not complete, or not valid JSON, so it was not carried out. Call it again. If the content was very long, write the file in smaller parts." }; }
    }
}

/// <summary>Puts the pieces of an answer together while they come in.</summary>
abstract class Reading
{
    protected readonly StringBuilder Text = new(), Thoughts = new();
    protected Usage Used = new(0, 0, 0, 0);
    protected bool CutOff;

    /// <summary>The service said that this was all. Without it, the connection was lost on the way.</summary>
    public bool IsComplete { get; protected set; }

    public abstract void Take(JsonElement data);
    protected abstract (JsonArray Items, List<OnlineCall> Calls) Finish();

    public Received Result()
    {
        var (items, calls) = Finish();
        return new(new(items), Text.ToString(), Thoughts.ToString(), calls, Used, CutOff);
    }

    protected static string Word(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    protected static int Number(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;
    protected static JsonElement Part(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;
    protected static JsonObject Node(JsonElement e) => e.ValueKind == JsonValueKind.Object ? (JsonObject)JsonNode.Parse(e.GetRawText())! : [];

    /// <summary>A problem that is told in the middle of an answer.</summary>
    protected static ServiceException Problem(JsonElement error)
    {
        var (kind, message) = ($"{Word(error, "type")} {Word(error, "code")}".Trim(), Word(error, "message"));
        return Errors.Of(0, kind, message);
    }
}

// ---- Claude ----

/// <summary>The Messages API of Anthropic.</summary>
sealed class ClaudeWire : Wire
{
    public override string Path => "v1/messages";

    public override void Authorize(HttpRequestMessage request, string? key)
    {
        request.Headers.Add("x-api-key", key);
        request.Headers.Add("anthropic-version", "2026-10-21");
        request.Headers.Add("anthropic-beta", "server-side-fallback-2026-07-01");
    }

    public override JsonObject Body(Request r)
    {
        var messages = new JsonArray();
        JsonArray? open = null;     // the message to the model that is being filled
        foreach (var turn in r.Turns)
            if (turn is Wrote wrote) { messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = new JsonArray([.. Copy(wrote)]) }); open = null; }
            else
            {
                // Results and a message behind them belong in one, with the results first.
                if (open == null) messages.Add(new JsonObject { ["role"] = "user", ["content"] = open = [] });
                if (turn is Said said) open.Add(new JsonObject { ["type"] = "text", ["text"] = said.Text });
                else if (turn is Answered answered)
                    foreach (var (id, _, text) in answered.Results)
                    {
                        var result = new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = id, ["content"] = text };
                        if (text.StartsWith("Error:")) result["is_error"] = true;
                        open.Add(result);
                    }
            }
        var body = new JsonObject
        {
            ["model"] = r.Model.Id, ["max_tokens"] = Math.Min(64000, r.Model.MaxOutput), ["stream"] = true,
            ["system"] = r.Instructions, ["messages"] = messages,
            ["thinking"] = new JsonObject { ["type"] = "adaptive", ["display"] = "summarized" },
            ["output_config"] = new JsonObject { ["effort"] = r.Effort },
            // The service finds the longest beginning that it still has, and moves the mark along by itself.
            ["cache_control"] = new JsonObject { ["type"] = "ephemeral" },
        };
        // Otherwise it is gone after five minutes. An hour costs more to write once, and that is less than writing everything again after every wait.
        if (r.Waits) body["cache_control"]!["ttl"] = "1h";
        if (r.Tools.Count > 0)
            // Sent as it is written, so that a long file does not look like silence. What comes is checked here.
            body["tools"] = new JsonArray([.. r.Tools.Select(t => new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["input_schema"] = Schema(t), ["eager_input_streaming"] = true })]);
        // Programming is sometimes taken for something dangerous. Then another model of the same maker answers.
        if (r.Model.Fallback) body["fallbacks"] = "default";
        return body;
    }

    public override Reading Read(Action<string> onText, Action<string> onThought) => new Blocks(onText, onThought);

    sealed class Blocks(Action<string> onText, Action<string> onThought) : Reading
    {
        readonly SortedDictionary<int, (JsonObject Block, StringBuilder Text, StringBuilder Signature)> _blocks = [];
        string _stop = "";

        public override void Take(JsonElement data)
        {
            switch (Word(data, "type"))
            {
                case "message_start": Count(Part(Part(data, "message"), "usage")); break;
                case "content_block_start":
                    var block = Node(Part(data, "content_block"));
                    _blocks[Number(data, "index")] = (block, new(), new());
                    if ($"{block["type"]}" == "text" && $"{block["text"]}" is { Length: > 0 } begin) Add(_blocks[Number(data, "index")].Text, begin, Text, onText);
                    break;
                case "content_block_delta" when _blocks.TryGetValue(Number(data, "index"), out var open):
                    var delta = Part(data, "delta");
                    switch (Word(delta, "type"))
                    {
                        case "text_delta": Add(open.Text, Word(delta, "text"), Text, onText); break;
                        case "thinking_delta": Add(open.Text, Word(delta, "thinking"), Thoughts, onThought); break;
                        case "input_json_delta": open.Text.Append(Word(delta, "partial_json")); break;
                        case "signature_delta": open.Signature.Append(Word(delta, "signature")); break;
                    }
                    break;
                case "message_delta":
                    var end = Part(data, "delta");
                    if (Word(end, "stop_reason") is { Length: > 0 } stop) _stop = stop;
                    if (_stop == "refusal")
                        throw new ServiceException($"Claude refused to answer this{(Word(Part(end, "stop_details"), "category") is { Length: > 0 } category ? $" (it was taken for: {category})" : "")}. Say it in another way, or choose another model.");
                    Count(Part(data, "usage"));
                    break;
                case "message_stop": IsComplete = true; break;
                case "error": throw Problem(Part(data, "error"));
            }
        }

        static void Add(StringBuilder block, string piece, StringBuilder all, Action<string> tell)
        {
            if (piece == "") return;
            block.Append(piece);
            all.Append(piece);
            tell(piece);
        }

        void Count(JsonElement usage)
        {
            if (usage.ValueKind != JsonValueKind.Object) return;
            // The later counts replace the earlier ones. What is not said again did not change.
            int Latest(string name, int before) => usage.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : before;
            var hour = Part(usage, "cache_creation") is { ValueKind: JsonValueKind.Object } kept ? Number(kept, "ephemeral_1h_input_tokens") : Used.WrittenLong;
            Used = new(Latest("input_tokens", Used.Input), Latest("cache_read_input_tokens", Used.Cached), Math.Max(0, Latest("cache_creation_input_tokens", Used.Written + Used.WrittenLong) - hour), Latest("output_tokens", Used.Output), hour);
        }

        protected override (JsonArray, List<OnlineCall>) Finish()
        {
            CutOff = _stop is "max_tokens" or "model_context_window_exceeded";
            var (items, calls) = (new JsonArray(), new List<OnlineCall>());
            // When another model took over, the thoughts and calls of the first one do not count any more.
            var tookOver = _blocks.Where(b => $"{b.Value.Block["type"]}" == "fallback").Select(b => b.Key).DefaultIfEmpty(-1).Max();
            foreach (var (index, (block, text, signature)) in _blocks)
            {
                var type = $"{block["type"]}";
                if (index < tookOver && type is ("thinking" or "redacted_thinking" or "tool_use")) continue;
                if (type == "text")
                {
                    if (text.Length == 0) continue;   // an empty one is not taken back
                    block["text"] = text.ToString();
                }
                else if (type == "thinking") (block["thinking"], block["signature"]) = (text.ToString(), signature.Length > 0 ? signature.ToString() : $"{block["signature"]}");
                else if (type == "tool_use")
                {
                    var call = Call($"{block["name"]}", text.Length > 0 ? text.ToString() : block["input"]?.ToJsonString() ?? "{}");
                    block["input"] = call.Problem != null ? new JsonObject { ["INVALID_JSON"] = text.ToString() } : text.Length > 0 ? JsonNode.Parse(text.ToString()) : block["input"]?.DeepClone() ?? new JsonObject();
                    calls.Add(new($"{block["id"]}", call));
                }
                items.Add(block);
            }
            return (items, calls);
        }
    }
}

// ---- OpenAI ----

/// <summary>The Responses API of OpenAI.</summary>
/// <param name="plan">Paid from the ChatGPT plan of the user, which wants the tools in a group.</param>
sealed class OpenAiWire(bool plan) : Wire
{
    const string Group = "aic";

    public override string Path => "v1/responses";
    public override void Authorize(HttpRequestMessage request, string? key) => request.Headers.Authorization = new("Bearer", key);

    public override JsonObject Body(Request r)
    {
        var input = new JsonArray();
        foreach (var turn in r.Turns)
            if (turn is Said said) input.Add(new JsonObject { ["type"] = "message", ["role"] = "user", ["content"] = said.Text });
            else if (turn is Wrote wrote) foreach (var item in Copy(wrote)) input.Add(item);
            else if (turn is Answered answered) foreach (var (id, _, text) in answered.Results) input.Add(new JsonObject { ["type"] = "function_call_output", ["call_id"] = id, ["output"] = text });
        var body = new JsonObject
        {
            ["model"] = r.Model.Id, ["instructions"] = r.Instructions, ["input"] = input, ["stream"] = true,
            // Nothing stays with them. The thoughts come back encrypted, and are sent along again.
            ["store"] = false, ["include"] = new JsonArray("reasoning.encrypted_content"),
            ["reasoning"] = new JsonObject { ["effort"] = r.Effort, ["summary"] = "auto" },
            ["prompt_cache_key"] = r.Conversation,
        };
        if (!plan) body["max_output_tokens"] = Math.Min(64000, r.Model.MaxOutput);
        if (r.Tools.Count == 0) return body;
        var tools = new JsonArray([.. r.Tools.Select(t => new JsonObject { ["type"] = "function", ["name"] = t.Name, ["description"] = t.Description, ["parameters"] = Schema(t), ["strict"] = false })]);
        body["tools"] = plan ? new JsonArray(new JsonObject { ["type"] = "namespace", ["name"] = Group, ["description"] = "The tools for this project.", ["tools"] = tools }) : tools;
        return body;
    }

    public override Reading Read(Action<string> onText, Action<string> onThought) => new Items(onText, onThought);

    sealed class Items(Action<string> onText, Action<string> onThought) : Reading
    {
        readonly SortedDictionary<int, JsonObject> _items = [];

        public override void Take(JsonElement data)
        {
            switch (Word(data, "type"))
            {
                case "response.output_text.delta": Text.Append(Word(data, "delta")); onText(Word(data, "delta")); break;
                case "response.reasoning_summary_text.delta": Thoughts.Append(Word(data, "delta")); onThought(Word(data, "delta")); break;
                case "response.output_item.done":
                    _items[Number(data, "output_index")] = Node(Part(data, "item"));
                    // Two messages in one answer are two paragraphs.
                    if (Word(Part(data, "item"), "type") == "message" && Text.Length > 0) { Text.Append("\n\n"); onText("\n\n"); }
                    break;
                case "response.completed": Count(Part(data, "response")); IsComplete = true; break;
                case "response.incomplete":
                    var response = Part(data, "response");
                    Count(response);
                    if (Word(Part(response, "incomplete_details"), "reason") is "content_filter") throw new ServiceException("OpenAI refused to answer this. Say it in another way, or choose another model.");
                    (CutOff, IsComplete) = (true, true);
                    break;
                case "response.failed": throw Problem(Part(Part(data, "response"), "error"));
                case "error": throw Problem(Part(data, "error") is { ValueKind: JsonValueKind.Object } error ? error : data);
            }
        }

        void Count(JsonElement response)
        {
            var usage = Part(response, "usage");
            var (all, cached, written) = (Number(usage, "input_tokens"), Number(Part(usage, "input_tokens_details"), "cached_tokens"), Number(Part(usage, "input_tokens_details"), "cache_write_tokens"));
            Used = new(Math.Max(0, all - cached - written), cached, written, Number(usage, "output_tokens"));
        }

        protected override (JsonArray, List<OnlineCall>) Finish()
        {
            var calls = new List<OnlineCall>();
            foreach (var item in _items.Values.Where(i => $"{i["type"]}" == "function_call"))
                calls.Add(new($"{item["call_id"]}", Call($"{item["name"]}", $"{item["arguments"]}")));
            return (new([.. _items.Values.Select(i => i.DeepClone())]), calls);
        }
    }
}

// ---- Gemini ----

/// <summary>The Interactions API of Google.</summary>
sealed class GeminiWire : Wire
{
    public override string Path => "v1beta/interactions";
    public override void Authorize(HttpRequestMessage request, string? key) => request.Headers.Add("x-goog-api-key", key);

    static JsonArray Words(string text) => new(new JsonObject { ["type"] = "text", ["text"] = text });

    public override JsonObject Body(Request r)
    {
        var input = new JsonArray();
        foreach (var turn in r.Turns)
            if (turn is Said said) input.Add(new JsonObject { ["type"] = "user_input", ["content"] = Words(said.Text) });
            else if (turn is Wrote wrote) foreach (var item in Copy(wrote)) input.Add(item);
            else if (turn is Answered answered) foreach (var (id, tool, text) in answered.Results) input.Add(new JsonObject { ["type"] = "function_result", ["name"] = tool, ["call_id"] = id, ["result"] = Words(text) });
        var body = new JsonObject
        {
            ["model"] = r.Model.Id, ["system_instruction"] = r.Instructions, ["input"] = input, ["store"] = false, ["stream"] = true,
            ["generation_config"] = new JsonObject { ["thinking_level"] = r.Effort, ["thinking_summaries"] = "auto", ["max_output_tokens"] = r.Model.MaxOutput },
        };
        if (r.Tools.Count > 0) body["tools"] = new JsonArray([.. r.Tools.Select(t => new JsonObject { ["type"] = "function", ["name"] = t.Name, ["description"] = t.Description, ["parameters"] = Schema(t) })]);
        return body;
    }

    public override Reading Read(Action<string> onText, Action<string> onThought) => new Steps(onText, onThought);

    sealed class Steps(Action<string> onText, Action<string> onThought) : Reading
    {
        readonly SortedDictionary<int, (JsonObject Step, StringBuilder Text)> _steps = [];

        public override void Take(JsonElement data)
        {
            switch (Word(data, "event_type"))
            {
                case "step.start":
                    var step = Node(Part(data, "step"));
                    _steps[Number(data, "index")] = (step, new());
                    // The first words can already be here.
                    if (step["content"] is JsonArray content) foreach (var c in content) if ($"{c?["type"]}" == "text") Tell($"{c!["text"]}", Text, onText);
                    break;
                case "step.delta" when _steps.TryGetValue(Number(data, "index"), out var open):
                    var delta = Part(data, "delta");
                    switch (Word(delta, "type"))
                    {
                        case "text": Grow(open.Step, "content", Word(delta, "text")); Tell(Word(delta, "text"), Text, onText); break;
                        case "thought_signature": open.Step["signature"] = Word(delta, "signature"); break;
                        case "thought_summary": Grow(open.Step, "summary", Word(Part(delta, "content"), "text")); Tell(Word(Part(delta, "content"), "text"), Thoughts, onThought); break;
                        case "arguments_delta": open.Text.Append(Word(delta, "arguments")); break;
                    }
                    break;
                case "interaction.completed":
                    var interaction = Part(data, "interaction");
                    var usage = Part(interaction, "usage");
                    var (all, cached) = (Number(usage, "total_input_tokens"), Number(usage, "total_cached_tokens"));
                    // Thoughts are paid as output, and counted beside it.
                    Used = new(Math.Max(0, all - cached), cached, 0, Number(usage, "total_output_tokens") + Number(usage, "total_thought_tokens"));
                    var status = Word(interaction, "status");
                    if (status is "failed" or "cancelled") throw new ServiceException("Gemini could not finish this answer.", again: true);
                    (CutOff, IsComplete) = (status == "incomplete", true);
                    break;
                case "error": throw Problem(Part(data, "error"));
            }
        }

        static void Tell(string piece, StringBuilder all, Action<string> tell) { if (piece == "") return; all.Append(piece); tell(piece); }

        /// <summary>Adds words to the last piece of text of a step.</summary>
        static void Grow(JsonObject step, string name, string piece)
        {
            if (piece == "") return;
            if (step[name] is not JsonArray list) step[name] = list = [];
            if (list.LastOrDefault() is JsonObject last && $"{last["type"]}" == "text") last["text"] = $"{last["text"]}{piece}";
            else list.Add(new JsonObject { ["type"] = "text", ["text"] = piece });
        }

        protected override (JsonArray, List<OnlineCall>) Finish()
        {
            var calls = new List<OnlineCall>();
            foreach (var (step, text) in _steps.Values.Where(s => $"{s.Step["type"]}" == "function_call"))
            {
                var call = Call($"{step["name"]}", text.Length > 0 ? text.ToString() : step["arguments"]?.ToJsonString() ?? "{}");
                if (text.Length > 0) step["arguments"] = call.Problem == null ? JsonNode.Parse(text.ToString()) : new JsonObject();
                calls.Add(new($"{step["id"]}", call));
            }
            return (new([.. _steps.Values.Select(s => s.Step.DeepClone())]), calls);
        }
    }
}

// ---- Own servers ----

/// <summary>The older chat API of OpenAI, which LM Studio, Ollama, llama-server and vLLM all speak.</summary>
sealed class ChatWire : Wire
{
    public override string Path => "chat/completions";
    public override void Authorize(HttpRequestMessage request, string? key) { if (!string.IsNullOrEmpty(key)) request.Headers.Authorization = new("Bearer", key); }

    public override JsonObject Body(Request r)
    {
        var messages = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = r.Instructions });
        foreach (var turn in r.Turns)
            if (turn is Said said)
            {
                // Some templates want the user and the model to take turns.
                if (messages[^1] is JsonObject last && $"{last["role"]}" == "user") last["content"] = $"{last["content"]}\n\n{said.Text}";
                else messages.Add(new JsonObject { ["role"] = "user", ["content"] = said.Text });
            }
            else if (turn is Wrote wrote) foreach (var item in Copy(wrote)) messages.Add(item);
            else if (turn is Answered answered) foreach (var (id, _, text) in answered.Results) messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = id, ["content"] = text });
        var body = new JsonObject { ["model"] = r.Model.Id, ["messages"] = messages, ["stream"] = true, ["stream_options"] = new JsonObject { ["include_usage"] = true }, ["max_tokens"] = r.Model.MaxOutput };
        if (r.Tools.Count > 0) body["tools"] = new JsonArray([.. r.Tools.Select(t => new JsonObject { ["type"] = "function", ["function"] = new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["parameters"] = Schema(t) } })]);
        return body;
    }

    public override Reading Read(Action<string> onText, Action<string> onThought) => new Chunks(onText, onThought);

    sealed class Chunks(Action<string> onText, Action<string> onThought) : Reading
    {
        readonly SortedDictionary<int, (string Id, string Name, StringBuilder Arguments)> _calls = [];

        public override void Take(JsonElement data)
        {
            if (Part(data, "error") is { ValueKind: JsonValueKind.Object or JsonValueKind.String } error)
                throw error.ValueKind == JsonValueKind.String ? Errors.Of(0, "", error.GetString()!) : Problem(error);
            if (Part(data, "usage") is { ValueKind: JsonValueKind.Object } usage)
            {
                var (all, cached) = (Number(usage, "prompt_tokens"), Number(Part(usage, "prompt_tokens_details"), "cached_tokens"));
                Used = new(Math.Max(0, all - cached), cached, 0, Number(usage, "completion_tokens"));
            }
            if (Part(data, "choices") is not { ValueKind: JsonValueKind.Array } choices || choices.GetArrayLength() == 0) return;
            var choice = choices[0];
            var delta = Part(choice, "delta");
            if ((Word(delta, "reasoning_content") is { Length: > 0 } a ? a : Word(delta, "reasoning")) is { Length: > 0 } thought) { Thoughts.Append(thought); onThought(thought); }
            if (Word(delta, "content") is { Length: > 0 } text) { Text.Append(text); onText(text); }
            if (Part(delta, "tool_calls") is { ValueKind: JsonValueKind.Array } calls)
                foreach (var call in calls.EnumerateArray())
                {
                    var index = Number(call, "index");
                    var function = Part(call, "function");
                    var known = _calls.TryGetValue(index, out var before) ? before : (Id: "", Name: "", Arguments: new());
                    known.Arguments.Append(Word(function, "arguments"));
                    _calls[index] = (known.Id != "" ? known.Id : Word(call, "id"), known.Name != "" ? known.Name : Word(function, "name"), known.Arguments);
                }
            if (Word(choice, "finish_reason") is { Length: > 0 } reason) (CutOff, IsComplete) = (reason == "length", true);
        }

        protected override (JsonArray, List<OnlineCall>) Finish()
        {
            var calls = _calls.Select(c => new OnlineCall(c.Value.Id != "" ? c.Value.Id : $"call_{c.Key}", Call(c.Value.Name, c.Value.Arguments.ToString()))).ToList();
            var message = new JsonObject { ["role"] = "assistant", ["content"] = Text.ToString() };
            if (calls.Count > 0)
                message["tool_calls"] = new JsonArray([.. calls.Zip(_calls.Values, (c, raw) => new JsonObject
                {
                    // Broken JSON would make the server refuse the whole conversation.
                    ["id"] = c.Id, ["type"] = "function", ["function"] = new JsonObject { ["name"] = c.Call.Name, ["arguments"] = c.Call.Problem != null || raw.Arguments.Length == 0 ? "{}" : raw.Arguments.ToString() },
                })]);
            return (new(message), calls);
        }
    }
}
