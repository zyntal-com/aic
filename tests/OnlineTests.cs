using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AiCoding;
using AiCoding.Agents;
using AiCoding.Engine;
using AiCoding.Online;
using Xunit;

/// <summary>The online models, against a small server that answers like the real services. No key and no money is needed.</summary>
public sealed class OnlineTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("aic-online").FullName;
    readonly HttpListener _listener = new();
    readonly string _address;
    readonly List<(string Path, JsonObject Body, System.Collections.Specialized.NameValueCollection Headers)> _asked = [];
    readonly Queue<(int Status, string Text, string? RetryAfter)> _answers = [];
    readonly List<TimeSpan> _waited = [];

    public OnlineTests()
    {
        Keys.Prefix = $"aic-test-{Guid.NewGuid():N}:";
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        _address = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}/";
        probe.Stop();
        _listener.Prefixes.Add(_address);
        _listener.Start();
        _ = Task.Run(Serve);
        OnlineClient.Pretend = new(_address);
        OnlineClient.Wait = (time, _) => { lock (_waited) _waited.Add(time); return Task.CompletedTask; };
        foreach (var s in new[] { Service.Claude, Service.OpenAi, Service.Gemini }) Keys.Write(s.Id, "sk-test-" + s.Id);
    }

    public void Dispose()
    {
        foreach (var s in Service.All) Keys.Delete(s.Id);
        Keys.DeleteLong("chatgpt");
        (OnlineClient.Pretend, OnlineClient.Wait) = (null, Task.Delay);
        _listener.Close();
        Directory.Delete(_root, true);
    }

    async Task Serve()
    {
        while (true)
        {
            HttpListenerContext c;
            try { c = await _listener.GetContextAsync(); } catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
            using var reader = new StreamReader(c.Request.InputStream, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();
            (int Status, string Text, string? RetryAfter) answer;
            lock (_asked)
            {
                _asked.Add((c.Request.Url!.AbsolutePath, body == "" ? [] : (JsonObject)JsonNode.Parse(body)!, c.Request.Headers));
                answer = _answers.Count > 0 ? _answers.Dequeue() : (500, "{\"error\":{\"message\":\"nothing prepared\"}}", null);
            }
            c.Response.StatusCode = answer.Status;
            if (answer.RetryAfter != null) c.Response.Headers["Retry-After"] = answer.RetryAfter;
            c.Response.OutputStream.Write(Encoding.UTF8.GetBytes(answer.Text));
            c.Response.Close();
        }
    }

    void Answer(params string[] events) => _answers.Enqueue((200, string.Concat(events.Select(e => $"data: {e}\n\n")), null));
    void Refuse(int status, string body, string? retryAfter = null) => _answers.Enqueue((status, body, retryAfter));

    static OnlineModel Model(string name) => Catalog.Find(name)!;

    (Agent Agent, List<Dictionary<string, string>> Written, Ledger Ledger) Worker(string name, Options? options = null, Func<string, CancellationToken, Task<bool>>? more = null, OnlineModel? model = null, bool agree = true, int compressAt = 100000)
    {
        options ??= new Options { OnlineServer = _address + "v1" };
        var (access, ledger, written) = (new Access(options, _root), new Ledger(options, more), new List<Dictionary<string, string>>());
        model ??= Model(name);
        if (agree) access.Agree(model.Service);
        var tool = new Tool("write_file", "Writes a file", [new("path", "Where"), new("content", "What"), new("mode", "How", Required: false, Choices: ["new", "add"]), new("list", "Some", "array", Required: false)],
            (a, _) => { written.Add(new(a.All)); return Task.FromResult("Written."); });
        return (new Agent(new OnlineSeat(new OnlineClient(options, access, ledger), model, options), "You are careful.", [tool], new Activity()) { Thinking = false, CompressAt = compressAt }, written, ledger);
    }

    const string Code = """if (a < b && c == "}") { x("<tag>"); }""";
    static string Quoted(string text) => JsonSerializer.Serialize(text);

    /// <summary>For every service: an answer with a thought, a few words and a call in pieces, and then the last answer.</summary>
    static (string[] Call, string[] Last) Talk(string service)
    {
        var json = JsonSerializer.Serialize(new { path = "a.js", content = Code });
        var (one, two) = (Quoted(json[..20]), Quoted(json[20..]));
        return service switch
        {
            "claude" => ([
                """{"type":"message_start","message":{"usage":{"input_tokens":10,"cache_read_input_tokens":0,"cache_creation_input_tokens":1000,"output_tokens":1}}}""",
                """{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":"","signature":""}}""", """{"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"Hm."}}""",
                """{"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"SIG=="}}""", """{"type":"content_block_stop","index":0}""", """{"type":"ping"}""",
                """{"type":"content_block_start","index":1,"content_block":{"type":"text","text":""}}""", """{"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"On it."}}""",
                """{"type":"content_block_start","index":2,"content_block":{"type":"tool_use","id":"toolu_1","name":"write_file","input":{}}}""",
                $$$$$"""{"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":{{{{{one}}}}}}}""", $$$$$"""{"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":{{{{{two}}}}}}}""",
                """{"type":"message_delta","delta":{"stop_reason":"tool_use"},"usage":{"output_tokens":50}}""", """{"type":"message_stop"}"""],
                ["""{"type":"message_start","message":{"usage":{"input_tokens":20,"cache_read_input_tokens":1000,"output_tokens":1}}}""", """{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}""",
                """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"All done."}}""", """{"type":"message_delta","delta":{"stop_reason":"end_turn"},"usage":{"output_tokens":5}}""", """{"type":"message_stop"}"""]),
            "openai" or "chatgpt" => ([
                """{"type":"response.created","response":{}}""", """{"type":"response.reasoning_summary_text.delta","delta":"Hm."}""",
                """{"type":"response.output_item.done","output_index":0,"item":{"type":"reasoning","id":"rs_1","summary":[],"encrypted_content":"SIG=="}}""",
                """{"type":"response.output_text.delta","delta":"On it."}""", """{"type":"response.output_item.done","output_index":1,"item":{"type":"message","id":"m1","role":"assistant","phase":"commentary","content":[{"type":"output_text","text":"On it."}]}}""",
                """{"type":"response.function_call_arguments.delta","delta":"{"}""",
                $$$$$"""{"type":"response.output_item.done","output_index":2,"item":{"type":"function_call","id":"fc_1","call_id":"toolu_1","name":"write_file","arguments":{{{{{Quoted(json)}}}}}}}""",
                """{"type":"response.completed","response":{"usage":{"input_tokens":1010,"input_tokens_details":{"cached_tokens":0,"cache_write_tokens":1000},"output_tokens":50}}}"""],
                ["""{"type":"response.output_text.delta","delta":"All done."}""", """{"type":"response.output_item.done","output_index":0,"item":{"type":"message","id":"m2","role":"assistant","content":[{"type":"output_text","text":"All done."}]}}""",
                """{"type":"response.completed","response":{"usage":{"input_tokens":1020,"input_tokens_details":{"cached_tokens":1000},"output_tokens":5}}}"""]),
            "gemini" => ([
                """{"interaction":{"status":"in_progress"},"event_type":"interaction.created"}""", """{"index":0,"step":{"type":"thought"},"event_type":"step.start"}""",
                """{"index":0,"delta":{"type":"thought_summary","content":{"type":"text","text":"Hm."}},"event_type":"step.delta"}""", """{"index":0,"delta":{"signature":"SIG==","type":"thought_signature"},"event_type":"step.delta"}""",
                """{"index":1,"step":{"type":"model_output"},"event_type":"step.start"}""", """{"index":1,"delta":{"type":"text","text":"On "},"event_type":"step.delta"}""", """{"index":1,"delta":{"type":"text","text":"it."},"event_type":"step.delta"}""",
                """{"index":2,"step":{"type":"function_call","id":"toolu_1","name":"write_file","arguments":{}},"event_type":"step.start"}""",
                $$$$$"""{"index":2,"delta":{"type":"arguments_delta","arguments":{{{{{one}}}}}},"event_type":"step.delta"}""", $$$$$"""{"index":2,"delta":{"type":"arguments_delta","arguments":{{{{{two}}}}}},"event_type":"step.delta"}""",
                """{"interaction":{"status":"requires_action","usage":{"total_input_tokens":1010,"total_cached_tokens":0,"total_output_tokens":30,"total_thought_tokens":20}},"event_type":"interaction.completed"}"""],
                ["""{"index":0,"step":{"type":"model_output","content":[{"type":"text","text":"All "}]},"event_type":"step.start"}""", """{"index":0,"delta":{"type":"text","text":"done."},"event_type":"step.delta"}""",
                """{"interaction":{"status":"completed","usage":{"total_input_tokens":1020,"total_cached_tokens":1000,"total_output_tokens":5}},"event_type":"interaction.completed"}"""]),
            _ => ([
                """{"choices":[{"index":0,"delta":{"role":"assistant","reasoning_content":"Hm."}}]}""", """{"choices":[{"index":0,"delta":{"content":"On it.","tool_calls":[]}}]}""",
                $$$$$"""{"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"id":"toolu_1","type":"function","function":{"name":"write_file","arguments":""}}]}}]}""",
                $$$$$"""{"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"arguments":{{{{{one}}}}}}}]}}]}""", $$$$$"""{"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"arguments":{{{{{two}}}}}}}]}}]}""",
                """{"choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}]}""", """{"choices":[],"usage":{"prompt_tokens":1010,"completion_tokens":50}}""", "[DONE]"],
                ["""{"choices":[{"index":0,"delta":{"content":"All done."},"finish_reason":"stop"}]}""", """{"choices":[],"usage":{"prompt_tokens":1020,"completion_tokens":5}}""", "[DONE]"]),
        };
    }

    [Theory]
    [InlineData("claude:claude-opus-5-6", "/v1/messages", "x-api-key")]
    [InlineData("openai:gpt-6.2-sol", "/v1/responses", "Authorization")]
    [InlineData("gemini:gemini-4-neon", "/v1beta/interactions", "x-goog-api-key")]
    [InlineData("server:some-model", "/v1/chat/completions", "")]
    public async Task Every_service_uses_tools(string name, string path, string header)
    {
        var (call, last) = Talk(name.Split(':')[0]);
        Answer(call); Answer(last);
        var (agent, written, ledger) = Worker(name);
        Assert.Equal("All done.", await agent.Run("Write a.js", default));
        Assert.Equal(("a.js", Code), (written.Single()["path"], written[0]["content"]));
        Assert.Equal(2, _asked.Count);
        Assert.All(_asked, a => Assert.Equal(path, a.Path));
        if (header != "") Assert.Contains("sk-test-", _asked[0].Headers[header]);
        // Nothing stays with the service, and the first request says all there is to say.
        var (first, second) = (_asked[0].Body.ToJsonString(), _asked[1].Body.ToJsonString());
        Assert.Contains("You are careful.", first);
        Assert.Contains("Write a.js", first);
        Assert.Contains("\"new\",\"add\"", first);
        if (name.StartsWith("openai") || name.StartsWith("gemini")) Assert.False((bool)_asked[0].Body["store"]!);
        // The thought goes back exactly as it came, and the result finds its call by the number.
        if (!name.StartsWith("server")) Assert.Contains("SIG==", second);
        Assert.Contains("toolu_1", second);
        Assert.Contains("Written.", second);
        Assert.DoesNotContain("INVALID_JSON", second);
        Assert.Equal(1010 + 50 + 1020 + 5, ledger.Tokens);
        Assert.Contains("<think>\nHm.\n</think>", agent.Log);
    }

    [Theory]
    [InlineData("claude:claude-opus-5-6")]
    [InlineData("openai:gpt-6.2-sol")]
    [InlineData("gemini:gemini-4-neon")]
    [InlineData("server:some-model")]
    public async Task What_was_said_is_never_changed(string name)
    {
        var (call, last) = Talk(name.Split(':')[0]);
        Answer(call); Answer(last); Answer(call); Answer(last);
        var (agent, _, _) = Worker(name);
        await agent.Run("One", default);
        await agent.Run("Two", default);
        // Every request begins with all of the one before. The newest models of Claude refuse anything else, and it keeps the others cheap.
        for (var i = 1; i < _asked.Count; i++)
        {
            static JsonArray Turns(JsonObject body) => (JsonArray)(body["messages"] ?? body["input"])!;
            var (before, now) = (Turns(_asked[i - 1].Body), Turns(_asked[i].Body));
            Assert.True(now.Count > before.Count);
            for (var t = 0; t < before.Count; t++) Assert.Equal(before[t]!.ToJsonString(), now[t]!.ToJsonString());
            Assert.Equal((_asked[i - 1].Body["system"] ?? _asked[i - 1].Body["instructions"] ?? "").ToJsonString(), (_asked[i].Body["system"] ?? _asked[i].Body["instructions"] ?? "").ToJsonString());
            Assert.Equal(_asked[i - 1].Body["tools"]!.ToJsonString(), _asked[i].Body["tools"]!.ToJsonString());
        }
    }

    [Fact]
    public async Task A_ChatGPT_plan_has_rules_of_its_own()
    {
        Keys.WriteLong("chatgpt", JsonSerializer.Serialize(new ChatGptLogin.Saved("a@b.c", "s", "oaiapp_1", "urn:uuid:1", "id", "token-1", "refresh", DateTimeOffset.UtcNow.AddHours(1))));
        var (call, last) = Talk("chatgpt");
        Answer(call); Answer(last);
        var (agent, written, ledger) = Worker("chatgpt:gpt-6.2-sol");
        await agent.Run("Go", default);
        Assert.Single(written);
        var body = _asked[0].Body;
        Assert.Equal("Bearer token-1", _asked[0].Headers["Authorization"]);
        Assert.Equal("namespace", (string)body["tools"]![0]!["type"]!);
        foreach (var refused in new[] { "max_output_tokens", "temperature", "top_p", "metadata", "previous_response_id", "truncation" }) Assert.False(body.ContainsKey(refused));
        Assert.Equal(0, ledger.Spent);   // it is paid with the plan
    }

    [Fact]
    public async Task Costs_are_counted_and_stop_at_the_limit()
    {
        var model = Model("claude:claude-opus-5-6");
        var ledger = new Ledger(new Options { SpendingLimit = 1 });
        ledger.Add(model, new(100_000, 0, 0, 10_000));
        Assert.Equal(0.4 + 0.2, ledger.Spent, 6);
        await ledger.Demand(default);
        ledger.Add(model, new(0, 1_000_000, 100_000, 0));
        Assert.Equal(0.6 + 0.2 + 0.5, ledger.Spent, 6);
        Assert.Contains("limit", (await Assert.ThrowsAsync<InvalidOperationException>(() => ledger.Demand(default))).Message);
        // With somebody there it asks, and goes on for as much again.
        var asked = 0;
        var watched = new Ledger(new Options { SpendingLimit = 1 }, (_, _) => { asked++; return Task.FromResult(true); });
        watched.Add(model, new(300_000, 0, 0, 0));
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => watched.Demand(default)));
        Assert.Equal(1, asked);
        // Long requests and later dates have prices of their own.
        Assert.Equal(0.5, Model("claude:claude-haiku-5-5").PriceNow(100_001, new(2026, 12, 28))!.Input);
        Assert.Equal((0.75, 1.5), (Model("gemini:gemini-3.8-flash").PriceNow(10, new(2026, 12, 31))!.Input, Model("gemini:gemini-3.8-flash").PriceNow(10, new(2027, 1, 1))!.Input));
    }

    [Fact]
    public async Task Nothing_is_sent_before_the_user_agreed()
    {
        var (agent, _, _) = Worker("claude:claude-opus-5-6", agree: false);
        Assert.Contains("did not agree", (await Assert.ThrowsAsync<InvalidOperationException>(() => agent.Run("secret", default))).Message);
        Assert.Empty(_asked);
        // Agreeing counts for one company, stays for this project, and a server on this PC needs none.
        var options = new Options();
        new Access(options, _root).Agree(Service.OpenAi);
        var later = new Access(options, _root);
        Assert.True(later.MayUse(Service.OpenAi) && later.MayUse(Service.ChatGpt) && later.MayUse(Service.Server));
        Assert.False(later.MayUse(Service.Claude) || new Access(options, Path.Combine(_root, "other")).MayUse(Service.OpenAi));
        options.OnlineServer = "http://192.168.1.50:1234/v1";
        Assert.False(later.MayUse(Service.Server));
    }

    [Fact]
    public async Task A_busy_service_is_asked_again_and_a_refused_key_is_not()
    {
        var (_, last) = Talk("claude");
        Refuse(429, """{"type":"error","error":{"type":"rate_limit_error","message":"slow down"}}""", "7");
        Refuse(529, """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""");
        Answer("""{"type":"message_start","message":{"usage":{"input_tokens":1}}}""", """{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}""", """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"half"}}""");   // and then the line goes dead
        Answer(last);
        var (agent, _, _) = Worker("claude:claude-opus-5-6");
        Assert.Equal("All done.", await agent.Run("Go", default));
        Assert.Equal((4, 3, TimeSpan.FromSeconds(7)), (_asked.Count, _waited.Count, _waited[0]));

        _asked.Clear();
        Refuse(401, """{"error":{"type":"authentication_error","message":"invalid x-api-key sk-ant-api03-abcdefghijkl"}}""");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Worker("claude:claude-opus-5-6").Agent.Run("Go", default));
        Assert.Contains("/login", error.Message);
        Assert.DoesNotContain("abcdefgh", error.Message);
        Assert.Single(_asked);
        Assert.False(Errors.Read(429, """{"error":{"code":"insufficient_quota","message":"You exceeded your current quota"}}""", Service.OpenAi).Again);
        Assert.False(Errors.Read(400, """{"error":{"type":"invalid_request_error","message":"prompt is too long"}}""", Service.Claude).Again);
    }

    [Fact]
    public async Task Half_a_call_is_never_carried_out()
    {
        var (_, last) = Talk("claude");
        Answer("""{"type":"content_block_start","index":0,"content_block":{"type":"tool_use","id":"toolu_1","name":"write_file","input":{}}}""", """{"type":"content_block_delta","index":0,"delta":{"type":"input_json_delta","partial_json":"{\"path\": \"a.js\", \"content\": \"abc"}}""",
            """{"type":"message_delta","delta":{"stop_reason":"max_tokens"},"usage":{"output_tokens":5}}""", """{"type":"message_stop"}""");
        Answer(last);
        var (agent, written, _) = Worker("claude:claude-opus-5-6");
        await agent.Run("Go", default);
        Assert.Empty(written);
        var second = _asked[1].Body.ToJsonString();
        Assert.Contains("INVALID_JSON", second);
        Assert.Contains("smaller parts", second);
        Assert.Contains("\"is_error\":true", second);
    }

    [Fact]
    public async Task Another_model_can_take_over_and_a_refusal_is_told()
    {
        Answer("""{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":"","signature":"OLD"}}""", """{"type":"content_block_start","index":1,"content_block":{"type":"tool_use","id":"toolu_0","name":"write_file","input":{}}}""",
            """{"type":"content_block_start","index":2,"content_block":{"type":"fallback","from":{"model":"a"},"to":{"model":"b"}}}""", """{"type":"content_block_start","index":3,"content_block":{"type":"text","text":""}}""",
            """{"type":"content_block_delta","index":3,"delta":{"type":"text_delta","text":"Fine."}}""", """{"type":"message_delta","delta":{"stop_reason":"end_turn"}}""", """{"type":"message_stop"}""");
        Answer("""{"type":"message_delta","delta":{"stop_reason":"refusal","stop_details":{"category":"cyber"}}}""", """{"type":"message_stop"}""");
        var (agent, written, _) = Worker("claude:claude-opus-5-6");
        Assert.Equal("Fine.", await agent.Run("Go", default));
        Assert.Empty(written);
        Assert.Contains("cyber", (await Assert.ThrowsAsync<InvalidOperationException>(() => agent.Run("Again", default))).Message);
        Assert.Equal("default", (string)_asked[0].Body["fallbacks"]!);
        var second = _asked[1].Body.ToJsonString();
        Assert.DoesNotContain("OLD", second);
        Assert.DoesNotContain("toolu_0", second);
        Assert.Contains("fallback", second);
    }

    [Fact]
    public async Task A_call_that_was_stopped_still_gets_an_answer()
    {
        var (call, last) = Talk("openai");
        Answer(call); Answer(last);
        var options = new Options();
        var access = new Access(options, _root);
        access.Agree(Service.OpenAi);
        using var stop = new CancellationTokenSource();
        var tool = new Tool("write_file", "Writes", [new("path", "Where"), new("content", "What")], (_, _) => { stop.Cancel(); return Task.FromResult("too late"); });
        var agent = new Agent(new OnlineSeat(new OnlineClient(options, access, new Ledger(options)), Model("openai:gpt-6.2-sol"), options), "x", [tool], new Activity()) { Thinking = false, EndNow = () => { stop.Token.ThrowIfCancellationRequested(); return null; } };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => agent.Run("Go", stop.Token));
        Assert.Equal("All done.", await agent.Run("Something else", default));
        var input = (JsonArray)_asked[1].Body["input"]!;
        Assert.Contains(input, i => (string?)i!["type"] == "function_call_output" && (string?)i["call_id"] == "toolu_1");
        Assert.Equal("Something else", (string)input[^1]!["content"]!);
    }

    [Fact]
    public async Task A_long_conversation_begins_again_with_a_summary()
    {
        var (call, last) = Talk("claude");
        for (var i = 0; i < 3; i++) Answer(call);
        Answer("""{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}""", """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"SUMMARY: the user wants a.js, and it was written three times already."}}""", """{"type":"message_delta","delta":{"stop_reason":"end_turn"},"usage":{"input_tokens":9000,"output_tokens":20}}""", """{"type":"message_stop"}""");
        Answer(last);
        var (agent, _, _) = Worker("claude:claude-opus-5-6", compressAt: 500);
        Assert.Equal("All done.", await agent.Run("Write a.js", default));
        // The question for the summary comes behind the rest, and after it nothing of the old conversation is left.
        Assert.Equal(7, ((JsonArray)_asked[3].Body["messages"]!).Count);
        Assert.Contains("Write down everything you need", _asked[3].Body.ToJsonString());
        var fresh = Assert.Single((JsonArray)_asked[4].Body["messages"]!)!.ToJsonString();
        Assert.Contains("SUMMARY:", fresh);
        Assert.Contains("Write a.js", fresh);
        Assert.DoesNotContain("tool_use", fresh);
    }

    [Theory]
    [InlineData("auto", 0, false, "medium")]
    [InlineData("auto", 10000, true, "high")]
    [InlineData("max", 0, false, "high")]      // the most that this one knows
    [InlineData("low", 0, false, "low")]
    public void Effort_is_a_word_that_the_model_knows(string setting, int budget, bool thinking, string effort) => Assert.Equal(effort, OnlineSeat.Effort(setting, budget, thinking, ["low", "medium", "high"]));

    [Fact]
    public void Everybody_can_have_a_model_of_their_own()
    {
        var options = new Options { Model = "MiniCPM5" };
        Assert.Empty(Seats.OnlineIn(options));
        options.ModelPerRole["coordinator"] = "claude:claude-opus-5-6";
        Assert.Equal(["claude:claude-opus-5-6"], Seats.OnlineIn(options));
        Assert.Equal(("claude:claude-opus-5-6", "MiniCPM5"), (Seats.ModelOf(options, "coordinator"), Seats.ModelOf(options, "coder")));
        options.Model = "openai:gpt-9-new";
        Assert.Equal(2, Seats.OnlineIn(options).Count);
        Assert.Null(Catalog.Find("openai:gpt-9-new")!.Price);
        Assert.False(Catalog.IsOnline("C:model") || Catalog.IsOnline("gemma-4") || Catalog.IsOnline("claude:"));
        Assert.All(Service.All.Where(s => s != Service.Server), s => Assert.NotEmpty(Catalog.Of(s)));
        Assert.All(Catalog.Of(Service.Claude).Concat(Catalog.Of(Service.OpenAi)).Concat(Catalog.Of(Service.Gemini)), m => Assert.True(m.Price is { Input: > 0, Output: > 0 } && m.Efforts.Contains("medium")));
    }

    [Fact]
    public async Task Rules_for_code_go_to_the_coordinator_and_the_workers()
    {
        var project = Directory.CreateDirectory(Path.Combine(_root, "project")).FullName;
        File.WriteAllText(Path.Combine(project, "A.cs"), "class A;");
        File.WriteAllText(Path.Combine(project, "AGENTS.md"), "Always say moo.");
        var options = new Options { Model = "claude:claude-opus-5-6", SessionFolder = Path.Combine(_root, "store"), LearnPreferences = false, SelfCheck = false };
        var (workspace, access) = (new Workspace(project), new Access(options, _root));
        access.Agree(Service.Claude);
        var style = new AiCoding.Memory.StyleGuide(workspace, withUser: false);
        var csharp = style.All().Single(l => l.Name == "csharp");
        var option = csharp.Options.First(o => o.Choices.Count(c => c.Rule != "") >= 2);
        var rules = option.Choices.Where(c => c.Rule != "").Take(2).ToList();
        style.Set(csharp, option, rules[0].Name, here: true);
        var screen = new AiCoding.Ui.Screen(false);
        var git = new Git(workspace);
        var seats = new Seats(options, null, new OnlineClient(options, access, new Ledger(options)), new Dictionary<string, OnlineModel> { [options.Model] = Model(options.Model) });
        string Call(string name, object input) => JsonSerializer.Serialize(new { type = "content_block_start", index = 0, content_block = new { type = "tool_use", id = "t1", name, input } });
        string[] End(string why) => [JsonSerializer.Serialize(new { type = "message_delta", delta = new { stop_reason = why }, usage = new { output_tokens = 5 } }), """{"type":"message_stop"}"""];
        // The words of this task say nothing about C#. The project does.
        lock (_asked) { Answer([Call("start_task", new { title = "hello", instructions = "Add a method that says hello.", files = "hello" }), .. End("tool_use")]); for (var i = 0; i < 6; i++) Answer(Talk("claude").Last); }
        using var team = new Team(seats, options, workspace, new AiCoding.Memory.Library(workspace), new AiCoding.Memory.LongTermMemory(workspace, false), style, git, new Permissions(options, (_, _) => Task.FromResult(AiCoding.Agents.Answer.Yes)),
            new AiCoding.Memory.SessionStore(workspace, options).Start(), screen, [], new CodeMap(workspace, options));
        async Task Say(string text)
        {
            team.Say(text);
            await Task.Delay(100);
            for (var i = 0; i < 200 && !team.IsIdle; i++) await Task.Delay(50);
            Assert.True(team.IsIdle);
        }
        await Say("Add a method that says hello");
        List<JsonObject> asked;
        lock (_asked) asked = [.. _asked.Select(a => a.Body)];
        var systems = asked.Select(b => (string)b["system"]!).Distinct().ToList();
        Assert.Equal(2, systems.Count);     // each stays the same for the whole conversation
        var leads = systems.Single(s => s.StartsWith("You are the coordinator"));
        foreach (var system in systems)
        {
            Assert.Contains(rules[0].Rule, system);
            Assert.Contains("## C# and .NET", system);
            Assert.Contains("Always say moo.", system);
        }
        // The coordinator waits for the others, so what it read is kept for an hour. A worker goes on at once.
        Assert.All(asked, b => Assert.Equal((string)b["system"]! == leads ? "1h" : null, (string?)b["cache_control"]!["ttl"]));
        // Another style is told behind the rest, and the beginning stays as it was.
        style.Set(csharp, option, rules[1].Name, here: true);
        await Say("And now?");
        JsonObject last;
        lock (_asked) last = _asked[^1].Body;
        Assert.Equal(leads, (string)last["system"]!);
        Assert.Contains(JsonEncodedText.Encode(rules[1].Rule, System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString(), ((JsonArray)last["messages"]!)[^1]!.ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }

    [Theory]
    [InlineData(1_000_000, 8, 46875)]
    [InlineData(1_000_000, 1, 60000)]
    [InlineData(262_144, 8, 12288)]     // the reports of an audit are 6000 to 9000 long
    [InlineData(32_768, 4, 6000)]
    public void Reports_reach_the_coordinator_whole_when_there_is_room(int context, int reports, int room) => Assert.Equal(room, Team.ReportRoom(context, reports));

    [Fact]
    public void The_user_decides_when_a_conversation_is_summarised()
    {
        var options = new Options();
        int At(string name, OnlineModel? other = null) => new OnlineSeat(null!, other ?? Model(name), options).CompressAt(options);
        Assert.Equal((150000, 85000), (At("claude:claude-opus-5-6"), At("claude:claude-haiku-5-5")));
        options.OnlineCompressAt = 600000;
        Assert.Equal((600000, 85000, 231200), (At("claude:claude-opus-5-6"), At("claude:claude-haiku-5-5"), At("openai:gpt-6.2-sol")));
        Assert.Equal(45875, At("", Model("server:x") with { Context = 65536 }));
        var ledger = new Ledger(options);
        ledger.Add(Model("claude:claude-opus-5-6"), new(0, 0, 100_000, 0, WrittenLong: 100_000));
        Assert.Equal(0.5 + 0.8, ledger.Spent, 6);
    }

    [Fact]
    public async Task The_tab_Online_gives_a_model_to_who_you_choose()
    {
        var options = new Options { OnlineServer = _address + "v1", SessionFolder = _root, ModelFolders = [_root], DownloadFolder = _root };
        Refuse(200, """{"models":[{"type":"llm","key":"gemma","display_name":"Gemma","loaded_instances":[{"id":"gemma","config":{"context_length":65536}}],"max_context_length":262144}]}""");
        var access = new Access(options, _root);
        var tabs = new ModelTabs(options, new Models(options), new Downloads(options), new AiCoding.Ui.Screen(false), "", null, access, new OnlineClient(options, access, new Ledger(options)));
        List<AiCoding.Ui.Setting> Rows() => [.. tabs.Build().Single(t => t.Name == "Online").Groups.SelectMany(g => g.Settings)];
        Rows();
        for (var i = 0; i < 100 && Rows().All(r => r.Label != "Gemma"); i++) await Task.Delay(20);
        Assert.Equal("64k, loaded", Rows().Single(r => r.Label == "Gemma").Value());
        var opus = Rows().First(r => r.Label == "Claude Opus 5.6");
        Assert.Equal("$4 in, $20 out", opus.Value());
        Assert.Equal(["everybody", "coordinator", "workers"], opus.Choices!.Select(c => c.Name));
        opus.Set("coordinator");
        Assert.Equal(("claude:claude-opus-5-6", "coordinator"), tabs.ChosenOnline);
        options.ModelPerRole["coordinator"] = "claude:claude-opus-5-6";
        Assert.StartsWith("● coordinator", opus.Value());
        // Every group says where the code would go.
        Assert.Contains(tabs.Build().Single(t => t.Name == "Online").Groups, g => g.Title.Contains("Claude") && g.Title.Contains("key stored in Windows") && g.Title.Contains("goes to Anthropic"));
    }

    [Fact]
    public void Keys_are_kept_by_Windows()
    {
        Keys.Write("one", "key-æøå");
        Assert.Equal("key-æøå", Keys.Read("one"));
        Assert.True(Keys.Delete("one"));
        Assert.Null(Keys.Read("one"));
        var text = string.Concat(Enumerable.Range(0, 3000).Select(i => $"{i}é"));
        Keys.WriteLong("long", text);
        Assert.Equal(text, Keys.ReadLong("long"));
        Keys.WriteLong("long", "short");
        Assert.Equal("short", Keys.ReadLong("long"));
        Assert.Null(Keys.Read("long.1"));
        Keys.DeleteLong("long");
        Assert.Null(Keys.ReadLong("long"));
    }

    [Fact]
    public async Task The_server_of_the_user_tells_its_context()
    {
        const string models = """{"models":[{"type":"llm","key":"gemma","display_name":"Gemma","loaded_instances":[{"id":"gemma","config":{"context_length":65536}}],"max_context_length":262144,"capabilities":{"trained_for_tool_use":true}},{"type":"llm","key":"qwen","loaded_instances":[],"max_context_length":131072},{"type":"embedding","key":"nomic"}]}""";
        var options = new Options { OnlineServer = _address + "v1", ContextSize = 100000 };
        var client = new OnlineClient(options, new Access(options, _root), new Ledger(options));
        Refuse(200, models);
        Assert.Equal((65536, "Gemma"), await client.Prepare(Model("server:gemma"), default) is var m ? (m.Context, m.Name) : default);
        // One that is not loaded yet is loaded with enough room.
        Refuse(200, models); Refuse(200, "{}");
        Assert.Equal(100000, (await client.Prepare(Model("server:qwen"), default)).Context);
        Assert.Equal(("/api/v1/models/load", 100000), (_asked[^1].Path, (int)_asked[^1].Body["context_length"]!));
        Refuse(200, models);
        Assert.Contains("gemma, qwen", (await Assert.ThrowsAsync<InvalidOperationException>(() => client.Prepare(Model("server:other"), default))).Message);
        // Ollama and the others only tell the names.
        Refuse(404, ""); Refuse(200, """{"data":[{"id":"llama"}]}""");
        Assert.Equal("llama", Assert.Single(await client.ServerModels(default)).Id);
    }

    [Fact]
    public async Task A_ChatGPT_login_is_checked()
    {
        using var rsa = RSA.Create(2048);
        var p = rsa.ExportParameters(false);
        static string Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        using var keys = JsonDocument.Parse(JsonSerializer.Serialize(new { keys = new[] { new { kid = "k1", kty = "RSA", n = Url(p.Modulus!), e = Url(p.Exponent!) } } }));
        var now = DateTimeOffset.UtcNow;
        string Token(object claims, RSA? by = null)
        {
            var text = $"{Url("""{"alg":"RS256","kid":"k1"}"""u8.ToArray())}.{Url(JsonSerializer.SerializeToUtf8Bytes(claims))}";
            return $"{text}.{Url((by ?? rsa).SignData(Encoding.ASCII.GetBytes(text), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))}";
        }
        object Claims(string iss = "https://auth.openai.com", string aud = "oaiapp_1", string nonce = "n", int minutes = 10) => new { iss, aud, nonce, sub = "user", email = "a@b.c", exp = now.AddMinutes(minutes).ToUnixTimeSeconds() };
        Assert.Equal(("user", "a@b.c"), ChatGptLogin.Check(Token(Claims()), keys, "oaiapp_1", "n", now));
        using var other = RSA.Create(2048);
        foreach (var bad in new[] { Token(Claims(), other), Token(Claims(iss: "https://evil.example")), Token(Claims(aud: "somebody")), Token(Claims(nonce: "old")), Token(Claims(minutes: -5)), "a.b" })
            Assert.ThrowsAny<Exception>(() => ChatGptLogin.Check(bad, keys, "oaiapp_1", "n", now));

        var address = ChatGptLogin.Address(null, "urn:uuid:1", "http://127.0.0.1:5/auth/callback", "st", "no", "verifier");
        Assert.StartsWith("https://auth.openai.com/api/accounts/authorize?client_id=dynamic_agent_client&", address);
        Assert.Contains("code_challenge_method=S256", address);
        Assert.DoesNotContain("verifier", address);
        // Only the browser that knows the word of this login is heard.
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var place = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/auth/callback";
        var heard = ChatGptLogin.Callback(listener, "right", default);
        using var http = new HttpClient();
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"{place}?state=wrong&code=1")).StatusCode);
        Assert.Contains("go back to aic", await http.GetStringAsync($"{place}?state=right&code=a%2Fb&client_id=oaiapp_2"));
        Assert.Equal(("a/b", "oaiapp_2"), await heard is var q ? (q["code"], q["client_id"]) : default);
    }
}
