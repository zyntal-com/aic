using System.Text;
using AiCoding.Engine;

namespace AiCoding.Agents;

/// <summary>A place where one conversation with a model is held: a lane on the graphics card, or an online service.</summary>
abstract class Seat
{
    /// <summary>The model, as the user knows it.</summary>
    public abstract string Name { get; }
    public abstract bool IsOnline { get; }
    public abstract int ContextSize { get; }
    /// <summary>How many tokens the conversation has. Online that is what the service counted the last time, and a guess for what came after.</summary>
    public abstract int Length { get; }
    public virtual double Speed => 0;
    public virtual int Unread => 0;
    /// <summary>From how many tokens a conversation here is compressed.</summary>
    public abstract int CompressAt(Options options);
    public abstract Conversation Open(Agent agent);
    public abstract Task Clear();
    /// <summary>Lets the model write something short, outside of every conversation.</summary>
    /// <param name="grammar">The form that the answer must have. Only the model on the graphics card can be held to it.</param>
    public abstract Task<string> Write(string instruction, string input, float temperature, string? grammar, CancellationToken cancel);
}

/// <summary>
/// What an agent and its model say to each other. It only ever grows, until it is replaced by a summary of itself.
/// The agent does not know whether the model runs on this PC or somewhere else.
/// </summary>
abstract class Conversation(Agent agent)
{
    protected Agent Agent => agent;

    /// <summary>Results of tools that the model has not read yet.</summary>
    public List<(string Tool, string Result)> Waiting { get; protected set; } = [];

    public abstract void Ask(string message);
    /// <summary>What the tools answered, in the order of the calls.</summary>
    public abstract void Answer(List<(string Tool, string Result)> results);
    /// <returns>What the model wrote, for the log, and what it means.</returns>
    public abstract Task<(string Raw, Parsed Said)> Reply(CancellationToken cancel);
    /// <summary>Keeps the conversation small while it grows.</summary>
    public abstract Task Compress(CancellationToken cancel);
    /// <summary>Replaces the conversation by a summary of it.</summary>
    public abstract Task Shrink(CancellationToken cancel, string? unread = null);

    // ---- The text for the user, while it is being written ----

    int _shown;
    Task _showing = Task.CompletedTask;

    protected void StartShowing() => _shown = 0;

    protected void Show(string visible, bool all = false)
    {
        if (agent.OnText is not { } show) return;
        // The last few characters may turn out to be the start of a tool call.
        var until = all ? visible.Length : Math.Max(visible.LastIndexOf('\n') + 1, 0);
        if (until <= _shown) return;
        var part = visible[_shown..until];
        _shown = until;
        // One after the other, and not here: the screen may be busy, and the model must not wait for it.
        _showing = _showing.ContinueWith(_ => { try { show(part); } catch (Exception e) when (e is not OutOfMemoryException) { /* a text that could not be shown stops nobody */ } }, TaskScheduler.Default);
    }

    /// <summary>Everything is on the screen before the tools say what they do.</summary>
    protected Task Shown() => _showing;

    protected static bool IsCircling(string text)
    {
        if (text.Length < 3000) return false;
        var tail = text[^80..];
        var window = text[^3000..];
        var count = 0;
        for (var i = window.IndexOf(tail, StringComparison.Ordinal); i >= 0; i = window.IndexOf(tail, i + 1, StringComparison.Ordinal)) count++;
        return count >= 12;
    }


    // ---- Making room ----

    protected const string AskForNotes = """
            Stop here for a moment. Your memory of this conversation is about to be cleared. Write down everything you need to continue without it:
            1. What the user wants, including every wish and rule they gave.
            2. What is done, with the names of files, classes and functions.
            3. What you learned about the project that matters.
            4. What is left to do, and what you were about to do next.
            Be precise and complete. Do not call functions.
            """;

    int _shrinks;

    /// <summary>What the model reads in the place of the conversation that was cleared.</summary>
    /// <param name="waiting">What it has not read yet, and would otherwise be lost.</param>
    protected string NotesFrom(string summary, string waiting) => $"""
            {(agent.Assignment != null ? $"Your assignment:\n{agent.Assignment}\n\n" : waiting != "" && agent.Request != "" && agent.Request != waiting ? $"The message that you are working on:\n{Shell.Shorten(agent.Request, 24000)}\n\n" : "")}Your own notes about what happened so far:
            {summary}

            {(agent.Assignment != null && ++_shrinks >= 4 && ContextSize < 100000 ? $"You had to write these notes {_shrinks} times already: this work does not fit in your memory. Do not read again what the notes cover. Read at most one or two more parts, and then finish with your report: what you know, and honestly what you did not look at.\n\n" : "")}{(waiting == "" ? "" : $"This came in last:\n{Shell.Shorten(waiting, 24000)}\n\nContinue. Do everything that was asked and is not done yet.")}
            """;

    protected abstract int ContextSize { get; }
}
