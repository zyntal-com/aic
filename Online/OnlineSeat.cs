using System.Text;
using AiCoding.Agents;
using AiCoding.Engine;

namespace AiCoding.Online;

/// <summary>A conversation with an online model.</summary>
sealed class OnlineSeat(OnlineClient client, OnlineModel model, Options options) : Seat
{
    OnlineConversation? _talk;

    public OnlineModel Model => model;
    public override string Name => model.Name;
    public override bool IsOnline => true;
    public override int ContextSize => model.Context;
    public override int Length => _talk?.Length ?? 0;

    /// <summary>
    /// Much earlier than needed: a million tokens would fit, but every step pays for reading all of it again, and some models
    /// cost more from a certain length.
    /// </summary>
    public override int CompressAt(Options now) => (int)Math.Min(Math.Min(now.OnlineCompressAt, model.Context * 0.7), model.LongFrom > 0 ? model.LongFrom * 0.85 : double.MaxValue);

    public override Conversation Open(Agent agent) => _talk = new OnlineConversation(client, model, Effort(options.OnlineEffort, agent.ThinkingBudget, agent.Thinking, model.Efforts), agent);

    // Nothing is kept anywhere: the next conversation simply begins without the old one.
    public override Task Clear() { _talk = null; return Task.CompletedTask; }

    static readonly string[] Order = ["none", "minimal", "low", "medium", "high", "xhigh", "max"];

    /// <summary>How much to think, in a word that this model knows.</summary>
    internal static string Effort(string setting, int budget, bool thinking, string[] known)
    {
        // The thinking of the local models is switched off by most people as it is slow there. These cannot do well without.
        var wanted = Array.IndexOf(Order, Order.Contains(setting) ? setting : thinking && budget >= 10000 ? "high" : "medium");
        var able = known.Select(k => Array.IndexOf(Order, k)).Where(i => i >= 0).Order().ToList();
        return able.Count == 0 ? "medium" : Order[able.LastOrDefault(i => i <= wanted, able[0])];
    }

    public override async Task<string> Write(string instruction, string input, float temperature, string? grammar, CancellationToken cancel) =>
        (await client.Send(new(model, instruction, [], [new Said(input)], Effort("low", 0, false, model.Efforts), $"aic-{Guid.NewGuid():N}"), _ => { }, _ => { }, _ => { }, cancel)).Text.Trim();
}

/// <summary>
/// The whole conversation is kept here and sent along every time. What was said is never changed afterwards: the services keep the
/// beginning for a while, which makes it far cheaper, and the newest models refuse a conversation that was edited.
/// </summary>
sealed class OnlineConversation(OnlineClient client, OnlineModel model, string effort, Agent agent) : Conversation(agent)
{
    readonly List<Turn> _turns = [];
    List<Turn> _next = [];              // what the model reads next
    List<OnlineCall> _open = [];        // calls that have no answer in the conversation yet
    readonly Queue<string> _last = [];  // the latest steps in a few words, for when no summary could be written
    string _id = NewId();
    string? _notes;                     // a summary that the model has not read yet
    int _counted;

    static string NewId() => $"aic-{Guid.NewGuid():N}";

    protected override int ContextSize => model.Context;

    /// <summary>Whether it waits for people and for others between its steps, as the coordinator does. A worker with an assignment goes on at once.</summary>
    bool Waits => Agent.Assignment == null;

    static int Guess(IEnumerable<Turn> turns) => turns.Sum(t => t switch { Said s => s.Text.Length, Answered a => a.Results.Sum(r => r.Text.Length), _ => 0 }) / 3;

    public int Length => _counted + Guess(_next);

    /// <summary>Every call needs an answer, also when the user stopped the work in the middle. Otherwise the service refuses the conversation.</summary>
    Answered Results(List<(string Tool, string Result)> results) =>
        new([.. _open.Select((c, i) => (c.Id, c.Call.Name, i < results.Count ? results[i].Result : "Error: this was stopped before it was carried out."))]);

    public override void Ask(string message)
    {
        if (_notes != null) message = $"{_notes}\n\nNow this came in:\n{message}";
        _next = [.. _open.Count > 0 ? (Turn[])[Results(Waiting)] : [], new Said(message)];
        Waiting = [];
    }

    public override void Answer(List<(string Tool, string Result)> results)
    {
        Waiting = results;
        _next = [Results(results)];
    }

    public override async Task<(string Raw, Parsed Said)> Reply(CancellationToken cancel)
    {
        _turns.AddRange(_next);
        foreach (var turn in _next) Remember(turn switch { Said s => $"You heard: {Shell.Shorten(s.Text, 300)}", Answered a => string.Join('\n', a.Results.Select(r => $"{r.Tool} answered: {Shell.Shorten(r.Text, 300)}")), _ => "" });
        _counted += Guess(_next);
        (_next, _notes, _open) = ([], null, []);
        Waiting = [];

        var (text, isThinking) = (new StringBuilder(), false);
        void Begin()
        {
            StartShowing();
            text.Clear();
            isThinking = false;
            Agent.Live(clear: true);
            Agent.Activity.Doing = $"waiting for {model.Name}";
        }
        Begin();
        var received = await client.Send(new(model, Agent.Instructions, [.. Agent.Tools.Select(t => t.Info)], _turns, effort, _id, Waits),
            piece =>
            {
                if (isThinking) Agent.Live("\n</think>\n\n");
                isThinking = false;
                Agent.Activity.Doing = "writing";
                text.Append(piece);
                Agent.Live(piece);
                if (piece.Contains('\n')) Show(text.ToString());
            },
            piece =>
            {
                if (!isThinking) Agent.Live("<think>\n");
                isThinking = true;
                Agent.Activity.Doing = "thinking";
                Agent.Live(piece);
            },
            problem => { Agent.OnNotice?.Invoke(problem); Begin(); }, cancel);

        if (received.Usage.Length > 0) _counted = received.Usage.Length;
        // Nothing at all is no turn of its own: an empty one is refused the next time.
        if (received.Turn.Items.Count > 0 && (received.Text.Trim() != "" || received.Calls.Count > 0)) _turns.Add(received.Turn);
        _open = received.Calls;
        // The last call of an answer that was too long can look complete, and miss half of its text.
        if (received.CutOff && _open.Count > 0 && _open[^1].Call.Problem == null)
            _open[^1] = _open[^1] with { Call = _open[^1].Call with { Problem = "Your answer was longer than allowed, so this call may be incomplete and was not carried out. Write the file in smaller parts." } };
        Show(received.Text, all: true);
        await Shown();
        var calls = string.Concat(_open.Select(c => $"\n→ {c.Call.Name} {string.Join(", ", c.Call.Arguments.Select(a => $"{a.Key}: {a.Value}"))}"));
        Remember($"You: {Shell.Shorten(received.Text + calls, 500)}");
        return ($"{(received.Thoughts != "" ? $"<think>\n{received.Thoughts.Trim()}\n</think>\n\n" : "")}{received.Text}{calls}",
            new(received.Text.Trim(), [.. _open.Select(c => c.Call)], received.CutOff && _open.Count == 0 ? "Your answer was longer than allowed and was cut off. Say it again, much shorter." : null));
    }

    void Remember(string what)
    {
        if (what == "") return;
        _last.Enqueue(what);
        while (_last.Count > 16) _last.Dequeue();
    }

    public override async Task Compress(CancellationToken cancel)
    {
        var most = Agent.Compression == "off" ? (int)(model.Context * 0.85) : Math.Min(Agent.CompressAt, (int)(model.Context * 0.85));
        // A conversation of a few steps cannot become shorter by writing it down.
        if (Length >= most && _turns.Count >= 6) await Shrink(cancel);
    }

    public override async Task Shrink(CancellationToken cancel, string? unread = null)
    {
        if (_turns.Count == 0 || _notes != null) return;
        Agent.Activity.Doing = "summarising";
        var before = Length;
        var waiting = unread ?? string.Join("\n\n", _next.Select(t => t switch { Said s => s.Text, Answered a => string.Join("\n\n", a.Results.Select(r => $"Result of {r.Tool}:\n{r.Text}")), _ => "" }));
        // The question goes behind everything else, so that the service still has the rest and it stays cheap.
        List<Turn> asked = [.. _turns, .. _open.Count > 0 ? (Turn[])[Results(Waiting)] : [], new Said(AskForNotes)];
        var summary = (await client.Send(new(model, Agent.Instructions, [.. Agent.Tools.Select(t => t.Info)], asked, effort, _id, Waits), _ => { }, _ => { }, p => Agent.OnNotice?.Invoke(p), cancel)).Text.Trim();
        cancel.ThrowIfCancellationRequested();
        if (summary.Length < 40) summary = $"(No summary could be written. These were the last steps.)\n{string.Join('\n', _last)}";
        Agent.Write("summary", summary);
        _turns.Clear();
        (_open, Waiting, _id, _counted) = ([], [], NewId(), 0);
        _notes = NotesFrom(summary, waiting);
        _next = [new Said(_notes)];
        Agent.OnNotice?.Invoke($"summarised the conversation: {before / 1000.0:F0}k to {Length / 1000.0:F0}k tokens");
    }
}
