using System.Text.RegularExpressions;

namespace AiCoding.Agents;

enum Mode
{
    /// <summary>Changes files, asks before commands.</summary>
    Build,
    /// <summary>Only looks and thinks. Nothing is changed.</summary>
    Plan,
    /// <summary>Does everything without asking.</summary>
    Auto,
}

enum Answer { Yes, No, Always }

/// <summary>Decides what is allowed, and asks the user when that is needed.</summary>
sealed partial class Permissions(Options options, Func<string, CancellationToken, Task<Answer>> ask, bool canAsk = true)
{
    readonly HashSet<string> _always = new(StringComparer.OrdinalIgnoreCase);

    public Mode Mode { get; set; } = Mode.Build;

    /// <param name="who">The task that asks.</param>
    /// <param name="kind">edit, command, web or mcp.</param>
    /// <param name="subject">The command, address or file, as the user should judge it.</param>
    public async Task Demand(string who, string kind, string subject, CancellationToken cancel)
    {
        if (kind == "command" && options.DeniedCommands.FirstOrDefault(d => Squeeze(subject).Contains(Squeeze(d), StringComparison.OrdinalIgnoreCase)) is { } denied)
            throw new ToolException($"The user never allows commands with \"{denied}\". Leave this to the user.");
        var rule = options.Permissions.GetValueOrDefault(kind, "ask").ToLowerInvariant();
        if (rule == "deny") throw new ToolException($"The user does not allow this ({kind}). Find another way or explain what is needed.");
        // In plan mode only the harmless commands remain.
        if (kind == "command" && IsSafe(subject)) return;
        if (Mode == Mode.Plan) throw new ToolException("Plan mode: only looking is allowed, nothing may be changed or run.");
        var key = KeyOf(kind, subject);
        if (rule == "allow" || Mode == Mode.Auto) return;
        lock (_always) if (key != null && _always.Contains(key)) return;

        if (!canAsk) throw new ToolException("Nobody is here to approve this. Other commands will not be approved either: only building, testing and checking files is possible. Do not try variants. Use what is possible, and say in your report what was not tried.");
        var question = kind switch { "command" => $"{who} wants to run: {subject}", "web" => $"{who} wants to read: {subject}", "mcp" => $"{who} wants to use: {subject}", _ => $"{who} wants to change: {subject}" };
        switch (await ask(question, cancel))
        {
            case Answer.No: throw new ToolException("The user said no to this. Do not try it again; find another way or explain why it is needed.");
            case Answer.Always when key != null: lock (_always) _always.Add(key); break;
        }
    }

    /// <summary>What "always" covers: the program with its subcommand, the website, or the tool. Chained commands are never covered.</summary>
    static string? KeyOf(string kind, string subject) => kind switch
    {
        "command" => Chained().IsMatch(subject) ? null : "command " + string.Join(' ', subject.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2)),
        "web" => Uri.TryCreate(subject, UriKind.Absolute, out var uri) ? "web " + uri.Host : null,
        "mcp" => "mcp " + subject.Split(' ')[0],
        _ => kind,
    };

    bool IsSafe(string command) => IsSafeAlone(Filters().Replace(command, ""));

    bool IsSafeAlone(string command) => !Chained().IsMatch(command)
        && (Harmless().IsMatch(command) || options.AllowedCommands.Any(a => a.Trim() != "" && (Squeeze(command) + " ").StartsWith(Squeeze(a) + " ", StringComparison.OrdinalIgnoreCase)));

    static string Squeeze(string text) => Regex.Replace(text.Trim(), @"\s+", " ");

    // Choosing lines from the output changes nothing.
    [GeneratedRegex(@"\s*(2>&1)?\s*(\|\s*(findstr|select-string|select-object|sort-object|measure-object|out-string)\b[^;&|<>`$(){}@\r\n]*)*$", RegexOptions.IgnoreCase)]
    private static partial Regex Filters();

    [GeneratedRegex(@"[;&|<>`$(){}@\r\n]")]
    private static partial Regex Chained();

    [GeneratedRegex(@"^\s*(dotnet (build|test|--version|--info|--list-sdks)|git (status|diff|log|show|branch --show-current)(?!.*--(output|ext-diff|textconv))|php -[lv]|node (--check|-v|--version)|npm (test|run (build|lint|test|typecheck)|--version)|npx tsc --noEmit|python -m (py_compile|pytest)|python --version|composer (validate|--version))(\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Harmless();
}
