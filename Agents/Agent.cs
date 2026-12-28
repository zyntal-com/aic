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
        public int? Saves;      // how many tokens shortening it would win; it does not change, so it is counted once
    }

    readonly List<Step> _steps = [];
    List<(string Tool, string Result)> _nextResults = [];
    int _lengthAfterTrim;
    string? _notes;     // a summary that the model has not read yet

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

    /// <summary>Asked after every step. A text ends the turn with that text, when going on would lead nowhere.</summary>
    public Func<string?>? EndNow { get; init; }

    /// <summary>Called after every step with its number, and says what the agent has to hear, or null.</summary>
    public Func<int, string?>? AfterStep { get; init; }

    public Action<string>? OnNotice { get; init; }

    /// <summary>The whole conversation, readable.</summary>
    public string Log { get { lock (_log) return _log.ToString(); } }

    readonly StringBuilder _live = new();

    /// <summary>The end of the conversation, and apart from it what is being written at this moment. The first part only has to be read again when the version changed.</summary>
    public (long Version, Func<string> Finished, string Live) Recent()
    {
        const int most = 120000;
        lock (_log) return (_log.Length + 1, () => { lock (_log) return _log.ToString(Math.Max(0, _log.Length - most), Math.Min(most, _log.Length)); }, _live.Length > 0 ? $"\n── model ──\n{_live}" : "");
    }

    void Write(string who, string text) { lock (_log) _log.Append($"\n── {who} ──\n{text.Trim()}\n"); }

    readonly System.Collections.Concurrent.ConcurrentQueue<string> _heard = new();

    /// <summary>Tells the agent something while it works. It hears it after its current step.</summary>
    public void Tell(string message) => _heard.Enqueue(message);

    /// <summary>What came too late to be heard.</summary>
    public string Unheard => string.Join("\n", _heard);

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

            broken = 0;
            var results = new List<(string, string)>();
            foreach (var call in parsed.Calls)
            {
                cancel.ThrowIfCancellationRequested();
                var result = await Use(call, cancel);
                // Small models sometimes get stuck in a circle. Tell them.
                var signature = $"{call.Name} {string.Join('|', call.Arguments.Select(a => a.Key + a.Value))} {result}";
                recent.Add(signature);
                var repeats = recent.TakeLast(12).Count(r => r == signature);
                // After a real change the same test with the same answer is no circle.
                if (repeats == 1 && call.Name is ("write_file" or "edit_file" or "delete_file") && !result.StartsWith("Error")) { recent.Clear(); recent.Add(signature); }
                stuck |= repeats >= 6;
                if (repeats >= 3) result += "\n\n(You already did exactly this, with the same result. Do something different.)";
                results.Add((call.Name, result));
                Write($"{call.Name} answered", result);
            }
            if (parsed.Problem != null) results[^1] = (results[^1].Item1, $"{results[^1].Item2}\n\n(A call after this one was cut off, so it was not carried out. {parsed.Problem})");
            if (Heard() is { } heard) results[^1] = (results[^1].Item1, $"{results[^1].Item2}\n\n({heard})");
            if (AfterStep?.Invoke(step) is { } hint) results[^1] = (results[^1].Item1, $"{results[^1].Item2}\n\n({hint})");
            results = Limited(results, engine.ContextSize / 2);
            _nextResults = results;
            _next = [.. engine.Format.Results(results, Thinking)];
            if (EndNow?.Invoke() is { } last) return last;
            _nextText = string.Join("\n\n", results.Select(r => $"Result of {r.Item1}:\n{r.Item2}"));
        }
        // Do not lose what was done. Without tools it can only report.
        var enough = $"{(stuck ? "You keep repeating the same step" : "You have used all your steps")}. Do not call functions any more. Report honestly in a few sentences: what is done, what is not, and what is not tested.";
        // Behind the results of its last step, which it has not read yet. A message of its own would take their place.
        if (_nextResults.Count > 0)
        {
            Write("asked", enough);
            _nextResults[^1] = (_nextResults[^1].Tool, $"{_nextResults[^1].Result}\n\n({enough})");
            _next = [.. engine.Format.Results(_nextResults, Thinking)];
        }
        else Ask(enough);
        var report = engine.Format.Parse(await Reply(cancel), Thinking).Visible;
        throw new InvalidOperationException($"{(stuck ? "It got stuck, repeating the same step" : $"It did not finish within {MaxSteps} steps")}. Its own report:\n{report}");
    }

    void Ask(string message)
    {
        Write("asked", message);
        // Right after a summary, that and the message belong together: they are the first thing that the model reads.
        var isFirst = lane.Length == 0 || _notes != null;
        if (_notes != null) message = $"{_notes}\n\nNow this came in:\n{message}";
        _nextAsked = [.. engine.Format.User(message, Thinking)];
        _next = [.. isFirst ? [] : engine.Format.EndReply, .. _nextAsked];
        _nextText = message;
        _nextResults = [];
    }

    /// <summary>Several large results at once could fill the whole context, so together they may only be so long.</summary>
    internal static List<(string, string)> Limited(List<(string Tool, string Result)> results, int most)
    {
        if (results.Sum(r => r.Result.Length) <= most) return results;
        var each = most / results.Count;
        return [.. results.Select(r => r.Result.Length <= each ? r : (r.Tool, $"{r.Result[..each]}\n\n(Cut off here: {r.Result.Length - each} characters did not fit. Ask for the rest in smaller parts, and for one thing at a time.)"))];
    }

    /// <summary>Keeps the conversation small while it grows. Shorter is also faster: reading slows down with everything that is already there.</summary>
    async Task Compress(CancellationToken cancel)
    {
        var coming = _nextText.Length / 3;   // a large file that is about to be read counts too
        var full = engine.ShouldShrink(lane, coming);
        if (!full && (Compression == "off" || lane.Length + coming < CompressAt)) return;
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
        var saves = old.Sum(s => s.Saves ??= s.Results.Where(r => r.Result.Length > ShortResult).Sum(r => engine.Count(r.Result) - ShortResult / 3)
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
        // Whatever goes wrong in a tool, the worker can go on. Only the user can stop it.
        catch (Exception e) when (!cancel.IsCancellationRequested) { return "Error: " + (e is OperationCanceledException ? "This took too long." : e.Message); }
    }

    async Task<string> Reply(CancellationToken cancel)
    {
        if (lane.Length == 0) engine.Append(lane, engine.Format.System(instructions, [.. tools.Select(t => t.Info)], Thinking));
        var beforeInput = lane.Length;
        engine.Append(lane, _next);
        (_next, _notes) = ([], null);
        var step = new Step { Asked = _nextResults.Count > 0 ? [] : _nextAsked, Results = _nextResults };
        var start = lane.Length;

        var reply = new StringBuilder();
        lock (_log) _live.Clear().Append(Thinking && engine.Format.StartsInThought ? "<think>\n" : "");
        var (thoughts, shown, endedThought, fulls) = (0, 0, false, 0);
        while (true)
        {
            // Even with thinking off some models open a short thought, or an empty one. That is no problem.
            var overthinking = false;
            var circling = false;
            var calling = false;
            var pieces = 0;
            activity.Doing = "reading";
            var part = await engine.Generate(lane, MaxReply, piece =>
            {
                reply.Append(piece);
                lock (_log) _live.Append(piece);
                // This runs where the model itself works, and all conversations wait for it. So it looks as little as it can.
                if (++pieces % 4 != 0 && !piece.Contains('\n')) return true;
                // Inside a call there are no thoughts and nothing for the user any more: often a whole file, which need not be read again and again.
                if (calling) return pieces % 64 != 0 || !(circling = IsCircling(reply.ToString()));
                var text = reply.ToString();
                var now = engine.Format.SoFar(text, Thinking);
                if (now.Thinking)
                {
                    activity.Doing = "thinking";
                    thoughts = pieces;
                    return !(overthinking = !endedThought && thoughts > Math.Max(ThinkingBudget, 400));
                }
                activity.Doing = "writing";
                calling = now.Calls;
                Show(now.Visible);
                return !(circling = pieces % 64 == 0 && IsCircling(text));
            }, cancel, Temperature);
            if (cancel.IsCancellationRequested)
            {
                // It stands in the conversation, so a later compression has to know about it.
                (step.Reply, step.ReplyText) = (engine.Since(lane, Math.Min(start, lane.Length)), reply.ToString());
                _steps.Add(step);
                cancel.ThrowIfCancellationRequested();
            }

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
                if (++fulls > 2) throw new InvalidOperationException("The context is too small for this work. Choose a larger one in /settings, or let fewer tasks work at the same time.");
                if (lane.Length < 4000) throw new InvalidOperationException("The context is full. Finish or stop another task first.");
                var unread = _nextText;
                if (unread.Length / 2 > engine.ContextSize) throw new InvalidOperationException("This is too much text to read at once.");
                engine.Truncate(lane, beforeInput);   // it comes back below, as far as it fits
                await Shrink(cancel, unread);
                beforeInput = lane.Length;
                engine.Append(lane, _next);
                (_next, _notes) = ([], null);
                step = new Step { Asked = _nextAsked };
                start = lane.Length;
                (thoughts, shown, endedThought) = (0, 0, false);
                reply.Clear();
                lock (_log) _live.Clear().Append(Thinking && engine.Format.StartsInThought ? "<think>\n" : "");
                continue;
            }
            (step.Reply, step.ReplyText) = (engine.Since(lane, start), reply.ToString());
            _steps.Add(step);
            _nextText = "";   // answered now
            if (circling) reply.Append("\n(stopped: repeating itself)");
            Show(engine.Format.VisibleSoFar(reply.ToString(), Thinking), all: true);
            // Everything is on the screen before the tools say what they do.
            await _showing;
            return reply.ToString();
        }

        void Show(string visible, bool all = false)
        {
            if (OnText is not { } show) return;
            // The last few characters may turn out to be the start of a tool call.
            var until = all ? visible.Length : Math.Max(visible.LastIndexOf('\n') + 1, 0);
            if (until <= shown) return;
            var part = visible[shown..until];
            shown = until;
            // One after the other, and not here: the screen may be busy, and the model must not wait for it.
            _showing = _showing.ContinueWith(_ => { try { show(part); } catch (Exception e) when (e is not OutOfMemoryException) { /* a text that could not be shown stops nobody */ } }, TaskScheduler.Default);
        }
    }

    Task _showing = Task.CompletedTask;

    static bool IsCircling(string text)
    {
        if (text.Length < 3000) return false;
        var tail = text[^80..];
        var window = text[^3000..];
        var count = 0;
        for (var i = window.IndexOf(tail, StringComparison.Ordinal); i >= 0; i = window.IndexOf(tail, i + 1, StringComparison.Ordinal)) count++;
        return count >= 12;
    }

    /// <summary>What happened last, taken from the conversation itself, for when no summary could be written.</summary>
    string LastSteps()
    {
        var text = new StringBuilder("(No summary could be written. These were the last steps.)\n");
        foreach (var step in _steps.TakeLast(12))
        {
            foreach (var (tool, result) in step.Results) text.Append($"{tool} answered: {Shell.Shorten(result, 300)}\n");
            text.Append($"You: {Shell.Shorten(engine.Format.WithoutThoughts(step.ReplyText, Thinking)[0].Text, 500)}\n");
        }
        return text.ToString();
    }

    int _shrinks;

    /// <summary>Replaces the conversation by a summary of it, which frees the context.</summary>
    public async Task Shrink(CancellationToken cancel, string? unread = null)
    {
        if (lane.Length == 0 || _notes != null) return;   // nothing new since the last summary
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
        // Never forget everything because the model had nothing to say.
        if (summary.Length < 40) summary = LastSteps();
        await engine.Clear(lane);
        Write("summary", summary);
        engine.Append(lane, engine.Format.System(instructions, [.. tools.Select(t => t.Info)], Thinking));
        var waiting = unread ?? _nextText;
        _steps.Clear();
        _nextResults = [];
        _notes = $"""
            {(Assignment != null ? $"Your assignment:\n{Assignment}\n\n" : waiting != "" && _request != "" && _request != waiting ? $"The message that you are working on:\n{Shell.Shorten(_request, 24000)}\n\n" : "")}Your own notes about what happened so far:
            {summary}

            {(Assignment != null && ++_shrinks >= 4 && engine.ContextSize < 100000 ? $"You had to write these notes {_shrinks} times already: this work does not fit in your memory. Do not read again what the notes cover. Read at most one or two more parts, and then finish with your report: what you know, and honestly what you did not look at.\n\n" : "")}{(waiting == "" ? "" : $"This came in last:\n{Shell.Shorten(waiting, 24000)}\n\nContinue. Do everything that was asked and is not done yet.")}
            """;
        _nextAsked = [.. engine.Format.User(_notes, Thinking)];
        _next = [.. _nextAsked];
        _lengthAfterTrim = lane.Length + summary.Length / 4;
        OnNotice?.Invoke($"summarised the conversation: {before / 1000.0:F0}k to {_lengthAfterTrim / 1000.0:F0}k tokens");
    }
}
