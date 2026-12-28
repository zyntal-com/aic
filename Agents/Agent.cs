using System.Text;
using System.Text.RegularExpressions;
using AiCoding.Engine;

namespace AiCoding.Agents;

/// <summary>Counts how often an agent does the same thing again. Small models can go round for ever.</summary>
sealed class Circle
{
    readonly List<string> _recent = [];
    readonly HashSet<string> _changes = [];

    int _empty;

    /// <summary>How often in a row a search found nothing. Small models try one more variant of the same pattern, for ever.</summary>
    public int Empty(ToolCall call, string result) => _empty = call.Name == "search" && result.StartsWith("Nothing found") ? _empty + 1 : 0;

    /// <summary>How often this same call was among the last ones, this one included.</summary>
    public int Add(ToolCall call, string result)
    {
        var what = $"{call.Name} {string.Join('|', call.Arguments.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => a.Key + a.Value))}";
        var changes = call.Name is "write_file" or "edit_file" or "delete_file";
        // After a real change the same test with the same answer is no circle. The same change once more is none:
        // writing a file and testing it, again and again with the same content, went on for as long as it was allowed.
        if (changes && !result.StartsWith("Error") && _changes.Add(what)) _recent.Clear();
        // What a change answers can differ by a reminder, so for those only the call counts.
        var signature = changes ? what : $"{what} {result}";
        _recent.Add(signature);
        return _recent.TakeLast(12).Count(r => r == signature);
    }
}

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
    /// <summary>Where its conversation is held.</summary>
    public Seat? Seat;
}

/// <summary>
/// One mind at work: it replies, uses tools, reads the results, and goes on until it has an answer.
/// Its conversation only ever grows, so the graphics card never reads anything twice. When the context runs out,
/// it writes down what matters and goes on from there.
/// </summary>
sealed class Agent(Seat seat, string instructions, IReadOnlyList<Tool> tools, Activity activity)
{
    internal string Instructions => instructions;
    internal IReadOnlyList<Tool> Tools => tools;
    internal Activity Activity => activity;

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

    /// <summary>Adds to what is being written now, for whoever looks on.</summary>
    internal void Live(string text = "", bool clear = false) { lock (_log) { if (clear) _live.Clear(); _live.Append(text); } }

    internal void Write(string who, string text) { lock (_log) _log.Append($"\n── {who} ──\n{text.Trim()}\n"); }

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

    /// <summary>What was asked for last. It survives a summary word for word, as a summary loses the details.</summary>
    internal string Request { get; private set; } = "";

    Conversation? _talk;
    Conversation Talk => _talk ??= seat.Open(this);

    void Ask(string message)
    {
        Write("asked", message);
        Talk.Ask(message);
    }

    /// <summary>How often a call was written wrongly, and how often one was only announced. For the bench.</summary>
    public int Malformed { get; private set; }
    public int Announced { get; private set; }

    /// <summary>
    /// True for an answer that ends by promising the next step: "Let me read the file.", "I will now run the tests:".
    /// Only the end counts, and only what is about to happen: a report says what was done, and may promise things to the user.
    /// </summary>
    internal static bool Announces(string answer)
    {
        var end = answer.TrimEnd().Split('\n')[^1].Trim();
        if (end.Length is 0 or > 300 || end.EndsWith('?')) return false;
        var last = System.Text.RegularExpressions.Regex.Split(end, @"(?<=[.!])\s+")[^1];
        return System.Text.RegularExpressions.Regex.IsMatch(last, @"^\W*((now|next|first|then|ok(ay)?|alright|so),?\s+)?((let me|let's|i('ll| will| am going to|'m going to| need to| should)( now| first| then| next)?|now i('ll| will| need to))\s+(start|run|read|check|look|create|write|call|use|begin|proceed|edit|update|add|fix|test|build|search|find|open|list|examine|inspect|verify|make|implement|do|try|continue|go)|i( am|'m) (now )?(starting|running|creating|checking|reading|calling|going to|proceeding|beginning))\b[^.!?]*[.:…]*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    /// <summary>Gives the agent a message and returns its final answer.</summary>
    public async Task<string> Run(string message, CancellationToken cancel)
    {
        activity.Seat = seat;
        Request = message;
        Ask(message);
        var circle = new Circle();
        var (reminders, empty, broken, announced) = (0, 0, 0, 0);
        var stuck = false;
        for (var step = 1; step <= MaxSteps && !stuck; step++)
        {
            activity.Steps = step;
            await Talk.Compress(cancel);
            var (reply, parsed) = await Talk.Reply(cancel);
            Live(clear: true);
            Write("model", reply);

            if (parsed.Calls.Count == 0)
            {
                if (parsed.Problem != null) Malformed++;
                if (parsed.Problem != null && ++broken <= 4) { Ask(parsed.Problem); continue; }
                if (parsed.Visible == "" && ++empty <= 2) { Ask("You did not answer. Continue: use a tool, or give your final answer."); continue; }
                if (Heard() is { } late) { Ask(late); continue; }
                // Small models often say what they are going to do and then stop, as if saying it did it.
                if (tools.Count > 0 && Announces(parsed.Visible) && announced++ < 2)
                {
                    Announced++;
                    Ask("You said what you are going to do, but you called no function, so nothing happened. Do it now: call the function. If everything is done already, give your final answer instead, without saying what you will do.");
                    continue;
                }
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
                var repeats = circle.Add(call, result);
                stuck |= repeats >= 6;
                if (repeats >= 3) result += "\n\n(You already did exactly this, with the same result. Do something different.)";
                if (circle.Empty(call, result) is >= 4 and var empties)
                {
                    result += $"\n\n({empties} searches in a row found nothing. Do not try another variant of this pattern: what you look for is not here. Read the file itself, or go on with something else.)";
                    stuck |= empties >= 12;
                }
                results.Add((call.Name, result));
                Write($"{call.Name} answered", result);
            }
            if (parsed.Problem != null) results[^1] = (results[^1].Item1, $"{results[^1].Item2}\n\n(A call after this one was cut off, so it was not carried out. {parsed.Problem})");
            if (Heard() is { } heard) results[^1] = (results[^1].Item1, $"{results[^1].Item2}\n\n({heard})");
            if (AfterStep?.Invoke(step) is { } hint) results[^1] = (results[^1].Item1, $"{results[^1].Item2}\n\n({hint})");
            Talk.Answer(Limited(results, seat.ContextSize / 2));
            if (EndNow?.Invoke() is { } last) return last;
        }
        // Do not lose what was done. Without tools it can only report.
        var enough = $"{(stuck ? "You keep repeating the same step" : "You have used all your steps")}. Do not call functions any more. Report honestly in a few sentences: what is done, what is not, and what is not tested.";
        // Behind the results of its last step, which it has not read yet. A message of its own would take their place.
        if (Talk.Waiting is { Count: > 0 } waiting)
        {
            Write("asked", enough);
            Talk.Answer([.. waiting.SkipLast(1), (waiting[^1].Tool, $"{waiting[^1].Result}\n\n({enough})")]);
        }
        else Ask(enough);
        var report = (await Talk.Reply(cancel)).Said.Visible;
        throw new InvalidOperationException($"{(stuck ? "It got stuck, repeating the same step" : $"It did not finish within {MaxSteps} steps")}. Its own report:\n{report}");
    }

    /// <summary>Several large results at once could fill the whole context, so together they may only be so long.</summary>
    internal static List<(string, string)> Limited(List<(string Tool, string Result)> results, int most)
    {
        if (results.Sum(r => r.Result.Length) <= most) return results;
        var each = most / results.Count;
        return [.. results.Select(r => r.Result.Length <= each ? r : (r.Tool, $"{r.Result[..each]}\n\n(Cut off here: {r.Result.Length - each} characters did not fit. Ask for the rest in smaller parts, and for one thing at a time.)"))];
    }

    async Task<string> Use(ToolCall call, CancellationToken cancel)
    {
        // What a service sent cannot always be read as a call. The model hears why, and nothing is carried out.
        if (call.Problem != null) return $"Error: {call.Problem}";
        var tool = tools.FirstOrDefault(t => t.Info.Name == call.Name);
        if (tool == null) return $"Error: there is no function \"{call.Name}\". The functions are: {string.Join(", ", tools.Select(t => t.Info.Name))}.";
        // A value that has to be one of a few: what was clearly meant is taken, and anything else goes back with the list.
        foreach (var parameter in tool.Info.Parameters.Where(p => p.Choices is { Length: > 0 } && call.Arguments.ContainsKey(p.Name)))
        {
            if (parameter.Meant(call.Arguments[parameter.Name]) is { } meant) call.Arguments[parameter.Name] = meant;
            else if (call.Arguments[parameter.Name].Trim() == "" && !parameter.Required) call.Arguments.Remove(parameter.Name);
            else return $"Error: {parameter.Name} is \"{Shell.Shorten(call.Arguments[parameter.Name], 60)}\", but it has to be one of: {string.Join(", ", parameter.Choices!)}. Call {call.Name} again with one of those.";
        }
        try
        {
            activity.Doing = call.Name.Replace('_', ' ');
            var result = await tool.Run(new(call.Arguments), cancel);
            return result.Trim() == "" ? "(nothing)" : result;
        }
        // Whatever goes wrong in a tool, the worker can go on. Only the user can stop it.
        catch (Exception e) when (!cancel.IsCancellationRequested) { return "Error: " + (e is OperationCanceledException ? "This took too long." : e.Message); }
    }

    /// <summary>Replaces the conversation by a summary of it, which frees the context.</summary>
    public Task Shrink(CancellationToken cancel) => Talk.Shrink(cancel);
}
