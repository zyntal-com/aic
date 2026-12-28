using AiCoding.Engine;

namespace AiCoding.Agents;

/// <summary>
/// A conversation beside the work, opened with /btw. It knows what is going on and can look into the project, but it has no tool
/// to change or run anything. The coordinator and the workers never hear of it, and go on in the meantime.
/// </summary>
sealed class SideChat : IDisposable
{
    public enum Kind { User, Answer, Step, Problem }

    /// <summary>The only tools it gets. Everything that is not in this list does not exist for it, also when somebody adds a new one.</summary>
    static readonly HashSet<string> Allowed = ["list_files", "find_code", "code_map", "search", "read_file", "look_in_git"];

    public static List<Tool> OnlyLooking(IEnumerable<Tool> tools) => [.. tools.Where(t => Allowed.Contains(t.Info.Name))];

    readonly Agent _agent;
    readonly Activity _activity = new() { Doing = "" };
    readonly Func<string> _situation;
    readonly CancellationTokenSource _closing = new();
    readonly SemaphoreSlim _turn = new(1);
    readonly List<(Kind Kind, string Text)> _said = [];
    string _lastSituation = "";
    int _waiting;

    /// <param name="situation">What the team is doing now, for a question about that.</param>
    public SideChat(Seat seat, Options options, string instructions, Func<Action<string>, IEnumerable<Tool>> tools, Func<string> situation)
    {
        _situation = situation;
        _agent = new(seat, instructions, OnlyLooking(tools(step => Add(Kind.Step, step))), _activity)
        {
            Thinking = false, MaxSteps = 25, Compression = options.Compression,
            // It only borrows room from the work.
            CompressAt = Math.Min(seat.ContextSize / 5, seat.IsOnline ? seat.CompressAt(options) : int.MaxValue),
            OnText = text => { if (text.Trim() != "") Add(Kind.Answer, text.Trim('\n')); },
        };
    }

    public long Version { get; private set; }
    public (Kind Kind, string Text)[] Said { get { lock (_said) return [.. _said]; } }

    /// <summary>What it is doing now, or empty.</summary>
    public string Doing => Volatile.Read(ref _waiting) == 0 ? "" : _activity.Doing == "" ? "thinking" : _activity.Doing;

    void Add(Kind kind, string text) { lock (_said) { _said.Add((kind, text)); Version++; } }

    public void Ask(string question)
    {
        Add(Kind.User, question);
        Interlocked.Increment(ref _waiting);
        _ = Task.Run(async () =>
        {
            try
            {
                await _turn.WaitAsync(_closing.Token);
                try
                {
                    // Only when something changed, as it has read the rest already.
                    var now = _situation();
                    var news = now == _lastSituation ? "" : $"[What the team is doing at this moment, for your information:\n{_lastSituation = now}]\n\n";
                    await _agent.Run($"{news}The user asks:\n{question}", _closing.Token);
                }
                finally { _turn.Release(); }
            }
            catch (OperationCanceledException) { /* closing */ }
            catch (Exception e) when (e is not OutOfMemoryException) { Add(Kind.Problem, $"This could not be answered: {e.Message}"); }
            finally { Interlocked.Decrement(ref _waiting); }
        });
    }

    public void Dispose()
    {
        _closing.Cancel();
        SpinWait.SpinUntil(() => Volatile.Read(ref _waiting) == 0, 2000);
    }
}
