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
/// <param name="gitIsPlain">Whether the repository was not set up to start other programs.</param>
sealed partial class Permissions(Options options, Func<string, CancellationToken, Task<Answer>> ask, bool canAsk = true, Func<bool>? gitIsPlain = null)
{
    readonly HashSet<string> _always = new(StringComparer.Ordinal);

    public Mode Mode { get; set; } = Mode.Build;

    /// <param name="who">The task that asks.</param>
    /// <param name="kind">edit, command, web or mcp.</param>
    /// <param name="subject">The command, address or file, as the user should judge it.</param>
    public async Task Demand(string who, string kind, string subject, CancellationToken cancel)
    {
        if (kind == "command" && options.DeniedCommands.FirstOrDefault(d => d.Trim() != "" && Squeeze(subject).Contains(Squeeze(d), StringComparison.OrdinalIgnoreCase)) is { } denied)
            throw new ToolException($"The user never allows commands with \"{denied}\". Leave this to the user.");
        var rule = options.Permissions.GetValueOrDefault(kind, "ask").ToLowerInvariant();
        if (rule == "deny") throw new ToolException($"The user does not allow this ({kind}). Find another way or explain what is needed.");
        var mode = Mode;
        if (kind == "command" && SafeCommands.Allows(subject, onlyLooking: mode == Mode.Plan, gitIsPlain ?? (() => true))) return;
        if (mode == Mode.Plan) throw new ToolException("Plan mode: only looking is allowed, nothing may be changed or run.");
        // A small model guesses names of packages, and somebody may have put something bad under such a name. So a person looks at it.
        var installs = kind == "command" && Shell.Installs(subject);
        if (!installs && (rule == "allow" || mode == Mode.Auto || kind == "command" && IsAllowedByUser(subject))) return;
        var (key, covers) = Coverage(kind, subject);
        lock (_always) if (!installs && _always.Contains(key)) return;

        if (!canAsk) throw new ToolException("Nobody is here to approve this. Other commands will not be approved either: only building, testing and checking files is possible. Do not try variants. Use what is possible, and say in your report what was not tried.");
        var question = kind switch { "command" => $"{who} wants to run: {subject}", "web" when subject.StartsWith("search on ") => $"{who} wants to {subject}", "web" when subject.Contains(" and save it as ") => $"{who} wants to download: {subject}", "web" => $"{who} wants to read: {subject}", "mcp" => $"{who} wants to use: {subject}", _ => $"{who} wants to change: {subject}" };
        switch (await ask(installs ? $"{question}\nThis installs something on your PC. Is it really the right name, from somebody you trust?\n(always asked, also in auto mode)" : $"{question}\n(always = {covers})", cancel))
        {
            case Answer.No: throw new ToolException("The user said no to this. Do not try it again; find another way or explain why it is needed.");
            case Answer.Always: lock (_always) _always.Add(key); break;
        }
    }

    /// <summary>
    /// What "always" covers. Programs with real subcommands are covered per subcommand. For everything else it is this one
    /// command: whoever approves "Remove-Item build" did not approve "Remove-Item C:\Users".
    /// </summary>
    static (string Key, string Covers) Coverage(string kind, string subject)
    {
        switch (kind)
        {
            case "command":
                var words = subject.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                return !Chained().IsMatch(subject) && words.Length >= 2 && words[0].ToLowerInvariant() is "dotnet" or "npm" or "git" or "composer" or "cargo" or "go" && Subcommand().IsMatch(words[1])
                    ? ($"command {words[0]} {words[1]}".ToLowerInvariant(), $"every \"{words[0]} {words[1]} ...\"") : ("command " + subject, "exactly this command");
            case "web" when subject.StartsWith("search on "): return ("web search", "every search");
            case "web" when subject.Split(' ')[0] is var from && Uri.TryCreate(from, UriKind.Absolute, out var file) && subject.Contains(" and save it as "): return ("download " + file.Host.ToLowerInvariant(), $"every download from {file.Host}");
            case "web": return Uri.TryCreate(subject, UriKind.Absolute, out var uri) ? ("web " + uri.Host.ToLowerInvariant(), $"every page of {uri.Host}") : ("web " + subject, "exactly this address");
            case "mcp": return ("mcp " + subject.Split(' ')[0], $"every use of {subject.Split(' ')[0]}");
            default: return (kind, "every change in this project");
        }
    }

    bool IsAllowedByUser(string command) => !Chained().IsMatch(command)
        && options.AllowedCommands.Any(a => a.Trim() != "" && (Squeeze(command) + " ").StartsWith(Squeeze(a) + " ", StringComparison.OrdinalIgnoreCase));

    static string Squeeze(string text) => Regex.Replace(text.Trim(), @"\s+", " ");

    [GeneratedRegex(@"[;&|<>`$(){}@\r\n]")]
    private static partial Regex Chained();
    [GeneratedRegex(@"^[a-zA-Z][\w-]*$")]
    private static partial Regex Subcommand();
}
