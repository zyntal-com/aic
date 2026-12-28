using System.Text;
using AiCoding.Engine;

namespace AiCoding.Agents;

/// <summary>A lane of the model on the graphics card.</summary>
sealed class LocalSeat(ModelEngine engine, Lane lane) : Seat
{
    public override string Name => engine.File.Name;
    public override bool IsOnline => false;
    public override int ContextSize => engine.ContextSize;
    public override int Length => lane.Length;
    public override double Speed => lane.Speed;
    public override int Unread => lane.Unread;
    public override int CompressAt(Options options) => (int)(engine.ContextSize / 100.0 * options.CompressAt);
    public override Conversation Open(Agent agent) => new LocalConversation(engine, lane, agent);
    public override Task Clear() => engine.Clear(lane);

    public override async Task<string> Write(string instruction, string input, float temperature, string? grammar, CancellationToken cancel)
    {
        await engine.Clear(lane);
        try
        {
            engine.Append(lane, [.. engine.Format.System(instruction, [], false), .. engine.Format.User(input, false)]);
            var text = (await engine.Generate(lane, 400, null, cancel, temperature, grammar, mayUseReserve: true)).Text;
            return grammar != null ? text : engine.Format.Parse(text, false).Visible;
        }
        finally { await engine.Clear(lane); }
    }
}

/// <summary>
/// A conversation on the graphics card. It is kept as the tokens that the card has read, so that nothing is ever read twice.
/// When the context runs out, the model writes down what matters and goes on from there.
/// </summary>
sealed class LocalConversation(ModelEngine engine, Lane lane, Agent agent) : Conversation(agent)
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
    int _lengthAfterTrim;
    string? _notes;     // a summary that the model has not read yet

    List<Part> _nextAsked = [];
    List<Part> _next = [];       // what the model reads next; kept apart until then, so it survives a summary
    string _nextText = "";

    bool Thinking => Agent.Thinking;
    Activity Activity => Agent.Activity;
    protected override int ContextSize => engine.ContextSize;
    string ThoughtMark => Thinking && engine.Format.StartsInThought ? "<think>\n" : "";
    Part[] Beginning => engine.Format.System(Agent.Instructions, [.. Agent.Tools.Select(t => t.Info)], Thinking);

    public override void Ask(string message)
    {
        // Right after a summary, that and the message belong together: they are the first thing that the model reads.
        var isFirst = lane.Length == 0 || _notes != null;
        if (_notes != null) message = $"{_notes}\n\nNow this came in:\n{message}";
        _nextAsked = [.. engine.Format.User(message, Thinking)];
        _next = [.. isFirst ? [] : engine.Format.EndReply, .. _nextAsked];
        _nextText = message;
        Waiting = [];
    }

    public override void Answer(List<(string Tool, string Result)> results)
    {
        Waiting = results;
        _next = [.. engine.Format.Results(results, Thinking)];
        _nextText = string.Join("\n\n", results.Select(r => $"Result of {r.Tool}:\n{r.Result}"));
    }

    public override async Task<(string Raw, Parsed Said)> Reply(CancellationToken cancel)
    {
        var reply = await Read(cancel);
        return (ThoughtMark + reply, engine.Format.Parse(reply, Thinking));
    }

    /// <summary>Keeps the conversation small while it grows. Shorter is also faster: reading slows down with everything that is already there.</summary>
    public override async Task Compress(CancellationToken cancel)
    {
        var coming = _nextText.Length / 3;   // a large file that is about to be read counts too
        var full = engine.ShouldShrink(lane, coming);
        if (!full && (Agent.Compression == "off" || lane.Length + coming < Agent.CompressAt)) return;
        // First what costs nothing but some reading: old results of tools and old thoughts. When little was won by that last time, summarise.
        if (Agent.Compression == "smart" && await Trim(cancel)) return;
        // A conversation that is still long right after a summary would otherwise be summarised at every step.
        if (full || lane.Length > _lengthAfterTrim + Agent.CompressAt / 4) await Shrink(cancel);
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
        Activity.Doing = "compressing";
        var before = lane.Length;
        foreach (var step in old)
        {
            step.Shortened = true;
            step.Results = [.. step.Results.Select(r => (r.Tool, r.Result.Length <= ShortResult ? r.Result : r.Result[..(ShortResult / 2)] + "\n(The rest of this old result was removed to save memory. Use the tool again if you need it.)"))];
        }
        await engine.Clear(lane);
        engine.Append(lane, Beginning);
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
        Agent.OnNotice?.Invoke($"compressed old steps: {before / 1000.0:F0}k to {lane.Length / 1000.0:F0}k tokens");
        return true;
    }

    async Task<string> Read(CancellationToken cancel)
    {
        if (lane.Length == 0) engine.Append(lane, Beginning);
        var beforeInput = lane.Length;
        engine.Append(lane, _next);
        (_next, _notes) = ([], null);
        var step = new Step { Asked = Waiting.Count > 0 ? [] : _nextAsked, Results = Waiting };
        var start = lane.Length;

        var reply = new StringBuilder();
        Agent.Live(ThoughtMark, clear: true);
        var (thoughts, endedThought, fulls) = (0, false, 0);
        StartShowing();
        while (true)
        {
            // Even with thinking off some models open a short thought, or an empty one. That is no problem.
            var overthinking = false;
            var circling = false;
            var calling = false;
            var pieces = 0;
            Activity.Doing = "reading";
            var part = await engine.Generate(lane, MaxReply, piece =>
            {
                reply.Append(piece);
                Agent.Live(piece);
                // This runs where the model itself works, and all conversations wait for it. So it looks as little as it can.
                if (++pieces % 4 != 0 && !piece.Contains('\n')) return true;
                // Inside a call there are no thoughts and nothing for the user any more: often a whole file, which need not be read again and again.
                if (calling) return pieces % 64 != 0 || !(circling = IsCircling(reply.ToString()));
                var text = reply.ToString();
                var now = engine.Format.SoFar(text, Thinking);
                if (now.Thinking)
                {
                    Activity.Doing = "thinking";
                    thoughts = pieces;
                    return !(overthinking = !endedThought && thoughts > Math.Max(Agent.ThinkingBudget, 400));
                }
                Activity.Doing = "writing";
                calling = now.Calls;
                Show(now.Visible);
                return !(circling = pieces % 64 == 0 && IsCircling(text));
            }, cancel, Agent.Temperature);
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
                Agent.Live(end);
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
                (thoughts, endedThought) = (0, false);
                StartShowing();
                reply.Clear();
                Agent.Live(ThoughtMark, clear: true);
                continue;
            }
            (step.Reply, step.ReplyText) = (engine.Since(lane, start), reply.ToString());
            _steps.Add(step);
            _nextText = "";   // answered now
            if (circling) reply.Append("\n(stopped: repeating itself)");
            Show(engine.Format.VisibleSoFar(reply.ToString(), Thinking), all: true);
            // Everything is on the screen before the tools say what they do.
            await Shown();
            return reply.ToString();
        }
    }

    /// <summary>What happened last, taken from the conversation itself, for when no summary could be written.</summary>
    string LastSteps()
    {
        var text = new StringBuilder("(No summary could be written. These were the last steps.)\n");
        foreach (var step in _steps.TakeLast(12))
        {
            foreach (var (tool, result) in step.Results) text.Append($"{tool} answered: {Shell.Shorten(result, 300)}\n");
            text.Append($"You: {Shell.Shorten(string.Concat(engine.Format.WithoutThoughts(step.ReplyText, Thinking).Select(p => p.Text)), 500)}\n");
        }
        return text.ToString();
    }

    /// <summary>Replaces the conversation by a summary of it, which frees the context.</summary>
    public override async Task Shrink(CancellationToken cancel, string? unread = null)
    {
        if (lane.Length == 0 || _notes != null) return;   // nothing new since the last summary
        Activity.Doing = "summarising";
        var before = lane.Length;
        engine.Append(lane, [.. engine.Format.EndReply, .. engine.Format.User(AskForNotes, false)]);
        var summary = engine.Format.Parse((await engine.Generate(lane, 3500, null, cancel, 0.3f, mayUseReserve: true)).Text, false).Visible;
        cancel.ThrowIfCancellationRequested();
        // Never forget everything because the model had nothing to say.
        if (summary.Length < 40) summary = LastSteps();
        await engine.Clear(lane);
        Agent.Write("summary", summary);
        engine.Append(lane, Beginning);
        var waiting = unread ?? _nextText;
        _steps.Clear();
        Waiting = [];
        _notes = NotesFrom(summary, waiting);
        _nextAsked = [.. engine.Format.User(_notes, Thinking)];
        _next = [.. _nextAsked];
        _lengthAfterTrim = lane.Length + summary.Length / 4;
        Agent.OnNotice?.Invoke($"summarised the conversation: {before / 1000.0:F0}k to {_lengthAfterTrim / 1000.0:F0}k tokens");
    }
}
