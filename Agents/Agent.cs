using System.Text;
using System.Text.RegularExpressions;
using AiCoding.Engine;

namespace AiCoding.Agents;

sealed record Tool(ToolInfo Info, Func<ToolArguments, CancellationToken, Task<string>> Run)
{
    public Tool(string name, string description, Parameter[] parameters, Func<ToolArguments, CancellationToken, Task<string>> run) : this(new ToolInfo(name, description, parameters), run) { }
}

sealed class ToolArguments(Dictionary<string, string> values)
{
    public IReadOnlyDictionary<string, string> All => values;
    public string this[string name] => values.TryGetValue(name, out var value) ? value : throw new ToolException($"The parameter \"{name}\" is missing.");
    /// <summary>One item per line. Some models send a list in JSON instead.</summary>
    public string Lines(string name)
    {
        var text = this[name].Trim();
        if (text.StartsWith("[\"") || text.StartsWith("[ \"") || text.StartsWith("[\n"))
            try { return string.Join('\n', System.Text.Json.JsonSerializer.Deserialize<string[]>(text) ?? []); } catch (System.Text.Json.JsonException) { /* then it is text after all */ }
        return text;
    }

    public string? Optional(string name) => values.TryGetValue(name, out var value) && value.Trim() != "" ? value : null;
    public int Number(string name, int fallback) => int.TryParse(Optional(name)?.Trim(), out var value) ? value : fallback;
    public bool Flag(string name) => Optional(name)?.Trim().ToLowerInvariant() is "true" or "yes" or "1";
}

/// <summary>What an agent is doing right now, for the screen.</summary>
sealed class Activity
{
    public volatile string Doing = "starting";
    public int Steps;
    public Lane? Lane;
}

/// <summary>
/// One mind at work: it replies, uses tools, reads the results, and goes on until it has an answer.
/// Its conversation only ever grows, so the graphics card never reads anything twice. When the context runs out,
/// it writes down what matters and goes on from there.
/// </summary>
sealed class Agent(ModelEngine engine, Lane lane, string instructions, IReadOnlyList<Tool> tools, Activity activity)
{
    const int MaxReply = 24000;
    const int KeepWhole = 6;        // the latest steps are never shortened
    const int ShortResult = 400;

    /// <summary>One step of the conversation: what came in and what the model answered. Kept so that older steps can be shortened later.</summary>
    sealed class Step
    {
        public List<Part> Asked = [];                               // a message, or empty when these are results
        public List<(string Tool, string Result)> Results = [];
        public LLama.Native.LLamaToken[] Reply = [];
        public string ReplyText = "";
        public bool Shortened;
    }

    readonly List<Step> _steps = [];
    List<(string Tool, string Result)> _nextResults = [];
    int _lengthAfterTrim;

    readonly StringBuilder _log = new();

    public required bool Thinking { get; init; }
    public int ThinkingBudget { get; init; } = 3000;
    public int MaxSteps { get; init; } = 80;
    public float? Temperature { get; init; }

    /// <summary>smart, summary or off. See the options.</summary>
    public string Compression { get; init; } = "smart";

    /// <summary>From how many tokens this conversation is compressed.</summary>
    public int CompressAt { get; init; } = int.MaxValue;

    /// <summary>The assignment, which survives when the rest of the conversation is summarised.</summary>
    public string? Assignment { get; init; }

    /// <summary>Text for the user, as it is being written. Without thoughts and tool calls.</summary>
    public Action<string>? OnText { get; init; }

    /// <summary>Gets the final answer, and says what still has to be done before the agent may finish, or null when all is well.</summary>
    public Func<string, string?>? BeforeFinish { get; init; }

    public Action<string>? OnNotice { get; init; }

    /// <summary>The whole conversation, readable.</summary>
    public string Log { get { lock (_log) return _log.ToString(); } }

    readonly StringBuilder _live = new();

    /// <summary>The end of the conversation, with what is being written at this moment.</summary>
    public string Recent(int most = 120000)
    {
        lock (_log)
        {
            var start = Math.Max(0, _log.Length - most);
            return _log.ToString(start, _log.Length - start) + (_live.Length > 0 ? $"\n── model ──\n{_live}" : "");
        }
    }

    void Write(string who, string text) { lock (_log) _log.Append($"\n── {who} ──\n{text.Trim()}\n"); }

    readonly System.Collections.Concurrent.ConcurrentQueue<string> _heard = new();

    /// <summary>Tells the agent something while it works. It hears it after its current step.</summary>
    public void Tell(string message) => _heard.Enqueue(message);

    string? Heard()
    {
        var heard = new List<string>();
        while (_heard.TryDequeue(out var message)) heard.Add(message);
        return heard.Count == 0 ? null : $"The user says: {string.Join("\n", heard)}\nTake this into account and go on.";
    }

    List<Part> _nextAsked = [];
    List<Part> _next = [];       // what the model reads next; kept apart until then, so it survives a summary
    string _nextText = "";

    string _request = "";   // survives a summary word for word, as a summary loses the details

    /// <summary>Gives the agent a message and returns its final answer.</summary>
    public async Task<string> Run(string message, CancellationToken cancel)
    {
        activity.Lane = lane;
        _request = message;
        Ask(message);
        List<string> recent = [];
        var (reminders, empty, broken) = (0, 0, 0);
        var stuck = false;
        for (var step = 1; step <= MaxSteps && !stuck; step++)
        {
            activity.Steps = step;
            await Compress(cancel);
            var reply = await Reply(cancel);
            var parsed = engine.Format.Parse(reply, Thinking);
            lock (_log) _live.Clear();
            Write("model", (Thinking && engine.Format.StartsInThought ? "<think>\n" : "") + reply);

            if (parsed.Calls.Count == 0)
            {
                if (parsed.Problem != null && ++broken <= 4) { Ask(parsed.Problem); continue; }
                if (parsed.Visible == "" && ++empty <= 2) { Ask("You did not answer. Continue: use a tool, or give your final answer."); continue; }
                if (Heard() is { } late) { Ask(late); continue; }
                if (reminders < 4 && BeforeFinish?.Invoke(parsed.Visible) is { } reminder) { reminders++; Ask(reminder); continue; }
                return parsed.Visible;
            }

            var results = new List<(string, string)>();
            foreach (var call in parsed.Calls)
            {
                cancel.ThrowIfCancellationRequested();
                var result = await Use(call, cancel);
                // Small models sometimes get stuck in a circle. Tell them.
                var signature = $"{call.Name} {string.Join('|', call.Arguments.Select(a => a.Key + a.Value))} {result}";
                recent.Add(signature);
                var repeats = recent.TakeLast(12).Count(r => r == signature);
                stuck |= repeats >= 6;
                if (repeats >= 3) result += "\n\n(You already did exactly this, with the same result. Do something different.)";
                results.Add((call.Name, result));
                Write($"{call.Name} answered", result);
            }
            if (Heard() is { } heard) results[^1] = (results[^1].Item1, $"{results[^1].Item2}\n\n({heard})");
            _nextResults = results;
            _next = [.. engine.Format.Results(results, Thinking)];
            _nextText = string.Join("\n\n", results.Select(r => $"Result of {r.Item1}:\n{r.Item2}"));
        }
        // Do not lose what was done. Without tools it can only report.
        Ask($"{(stuck ? "You keep repeating the same step" : "You have used all your steps")}. Do not call functions any more. Report honestly in a few sentences: what is done, what is not, and what is not tested.");
        var report = engine.Format.Parse(await Reply(cancel), Thinking).Visible;
        throw new InvalidOperationException($"{(stuck ? "It got stuck, repeating the same step" : $"It did not finish within {MaxSteps} steps")}. Its own report:\n{report}");
    }

    void Ask(string message)
    {
        Write("asked", message);
        _nextAsked = [.. engine.Format.User(message, Thinking)];
        _next = [.. lane.Length == 0 ? [] : engine.Format.EndReply, .. _nextAsked];
        _nextText = message;
        _nextResults = [];
    }

    /// <summary>Keeps the conversation small while it grows. Shorter is also faster: reading slows down with everything that is already there.</summary>
    async Task Compress(CancellationToken cancel)
    {
        var full = engine.ShouldShrink(lane);
        if (!full && (Compression == "off" || lane.Length < CompressAt)) return;
        // First what costs nothing but some reading: old results of tools and old thoughts. When little was won by that last time, summarise.
        if (Compression == "smart" && await Trim(cancel)) return;
        // A conversation that is still long right after a summary would otherwise be summarised at every step.
        if (full || lane.Length > _lengthAfterTrim + CompressAt / 4) await Shrink(cancel);
    }

    /// <summary>Shortens old tool results and leaves out old thoughts.</summary>
    /// <returns>False when that would not save enough.</returns>
    async Task<bool> Trim(CancellationToken cancel)
    {
        var old = _steps.SkipLast(KeepWhole).Where(s => !s.Shortened).ToList();
        var saves = old.Sum(s => s.Results.Where(r => r.Result.Length > ShortResult).Sum(r => engine.Count(r.Result) - ShortResult / 3)
            + s.Reply.Length - engine.Format.WithoutThoughts(s.ReplyText, Thinking).Sum(p => engine.Count(p.Text)));
        if (saves < lane.Length * 0.3) return false;
        cancel.ThrowIfCancellationRequested();
        activity.Doing = "compressing";
        var before = lane.Length;
        foreach (var step in old)
        {
            step.Shortened = true;
            step.Results = [.. step.Results.Select(r => (r.Tool, r.Result.Length <= ShortResult ? r.Result : r.Result[..(ShortResult / 2)] + "\n(The rest of this old result was removed to save memory. Use the tool again if you need it.)"))];
        }
        await engine.Clear(lane);
        engine.Append(lane, engine.Format.System(instructions, [.. tools.Select(t => t.Info)], Thinking));
        var first = true;
        foreach (var step in _steps)
        {
            if (step.Results.Count > 0) engine.Append(lane, engine.Format.Results(step.Results, Thinking));
            // The first message of a conversation has no reply before it to close.
            else engine.Append(lane, first ? step.Asked : [.. engine.Format.EndReply, .. step.Asked]);
            if (step.Shortened) engine.Append(lane, engine.Format.WithoutThoughts(step.ReplyText, Thinking)); else engine.Append(lane, step.Reply);
            first = false;
        }
        _lengthAfterTrim = lane.Length;
        OnNotice?.Invoke($"compressed old steps: {before / 1000.0:F0}k to {lane.Length / 1000.0:F0}k tokens");
        return true;
    }

    async Task<string> Use(ToolCall call, CancellationToken cancel)
    {
        var tool = tools.FirstOrDefault(t => t.Info.Name == call.Name);
        if (tool == null) return $"Error: there is no function \"{call.Name}\". The functions are: {string.Join(", ", tools.Select(t => t.Info.Name))}.";
        try
        {
            activity.Doing = call.Name.Replace('_', ' ');
            var result = await tool.Run(new(call.Arguments), cancel);
            return result.Trim() == "" ? "(nothing)" : result;
        }
        catch (ToolException e) { return "Error: " + e.Message; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or HttpRequestException or System.ComponentModel.Win32Exception) { return "Error: " + e.Message; }
    }

    async Task<string> Reply(CancellationToken cancel)
    {
        if (lane.Length == 0) engine.Append(lane, engine.Format.System(instructions, [.. tools.Select(t => t.Info)], Thinking));
        engine.Append(lane, _next);
        _next = [];
        var step = new Step { Asked = _nextResults.Count > 0 ? [] : _nextAsked, Results = _nextResults };
        var start = lane.Length;

        var reply = new StringBuilder();
        lock (_log) _live.Clear().Append(Thinking && engine.Format.StartsInThought ? "<think>\n" : "");
        var (thoughts, shown, endedThought) = (0, 0, false);
        while (true)
        {
            // Even with thinking off some models open a short thought, or an empty one. That is no problem.
            var overthinking = false;
            var circling = false;
            var pieces = 0;
            activity.Doing = "reading";
            var part = await engine.Generate(lane, MaxReply, piece =>
            {
                reply.Append(piece);
                lock (_log) _live.Append(piece);
                if (++pieces % 4 != 0 && !piece.Contains('\n')) return true;
                var text = reply.ToString();
                if (engine.Format.IsThinking(text, Thinking))
                {
                    activity.Doing = "thinking";
                    thoughts = pieces;
                    return !(overthinking = !endedThought && thoughts > Math.Max(ThinkingBudget, 400));
                }
                activity.Doing = "writing";
                Show(text);
                return !(circling = pieces % 64 == 0 && IsCircling(text));
            }, cancel, Temperature);
            cancel.ThrowIfCancellationRequested();

            if (overthinking)
            {
                // Finish the thought for it, and let it act on what it has so far.
                var end = "\nI have thought about this long enough. Now I act." + engine.Format.ThoughtEnd;
                engine.Append(lane, [end]);
                reply.Append(end);
                lock (_log) _live.Append(end);
                endedThought = true;
                continue;
            }
            if (part.Reason == StopReason.ContextFull)
            {
                if (lane.Length < 4000) throw new InvalidOperationException("The context is full. Finish or stop another task first.");
                var unread = _nextText;
                if (unread.Length / 2 > engine.ContextSize) throw new InvalidOperationException("This is too much text to read at once.");
                await Shrink(cancel, unread);
                engine.Append(lane, _next);
                _next = [];
                step = new Step { Asked = _nextAsked };
                start = lane.Length;
                (thoughts, shown, endedThought) = (0, 0, false);
                reply.Clear();
                continue;
            }
            (step.Reply, step.ReplyText) = (engine.Since(lane, start), reply.ToString());
            _steps.Add(step);
            if (circling) reply.Append("\n(stopped: repeating itself)");
            Show(reply.ToString(), all: true);
            return reply.ToString();
        }

        void Show(string text, bool all = false)
        {
            if (OnText == null) return;
            var visible = engine.Format.Parse(text, Thinking).Visible;
            // The last few characters may turn out to be the start of a tool call.
            var until = all ? visible.Length : Math.Max(visible.LastIndexOf('\n') + 1, 0);
            if (until > shown) { OnText(visible[shown..until]); shown = until; }
        }
    }

    static bool IsCircling(string text)
    {
        if (text.Length < 3000) return false;
        var tail = text[^80..];
        var window = text[^3000..];
        var count = 0;
        for (var i = window.IndexOf(tail, StringComparison.Ordinal); i >= 0; i = window.IndexOf(tail, i + 1, StringComparison.Ordinal)) count++;
        return count >= 12;
    }

    /// <summary>Replaces the conversation by a summary of it, which frees the context.</summary>
    public async Task Shrink(CancellationToken cancel, string? unread = null)
    {
        if (lane.Length == 0) return;
        activity.Doing = "summarising";
        var before = lane.Length;
        engine.Append(lane, [.. engine.Format.EndReply, .. engine.Format.User("""
            Stop here for a moment. Your memory of this conversation is about to be cleared. Write down everything you need to continue without it:
            1. What the user wants, including every wish and rule they gave.
            2. What is done, with the names of files, classes and functions.
            3. What you learned about the project that matters.
            4. What is left to do, and what you were about to do next.
            Be precise and complete. Do not call functions.
            """, false)]);
        var summary = engine.Format.Parse((await engine.Generate(lane, 3500, null, cancel, 0.3f, mayUseReserve: true)).Text, false).Visible;
        cancel.ThrowIfCancellationRequested();
        await engine.Clear(lane);
        Write("summary", summary);
        engine.Append(lane, engine.Format.System(instructions, [.. tools.Select(t => t.Info)], Thinking));
        var waiting = unread ?? _nextText;
        _steps.Clear();
        _nextResults = [];
        _nextAsked = [.. engine.Format.User($"""
            {(Assignment != null ? $"Your assignment:\n{Assignment}\n\n" : _request != "" && _request != waiting ? $"The message that you are working on:\n{Shell.Shorten(_request, 24000)}\n\n" : "")}Your own notes about what happened so far:
            {summary}

            {(waiting == "" ? "Continue." : $"This came in last:\n{Shell.Shorten(waiting, 24000)}\n\nContinue. Do everything that was asked and is not done yet.")}
            """, Thinking)];
        _next = [.. _nextAsked];
        _lengthAfterTrim = lane.Length + summary.Length / 4;
        OnNotice?.Invoke($"summarised the conversation: {before / 1000.0:F0}k to {_lengthAfterTrim / 1000.0:F0}k tokens");
    }
}
