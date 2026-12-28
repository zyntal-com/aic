using System.Text.RegularExpressions;

namespace AiCoding.Agents;

/// <summary>
/// The commands that may run without asking. Everything that is not exactly one of these forms asks, so a new trick with
/// quotes, paths or options ends up in front of the user and not on the PC.
/// </summary>
static partial class SafeCommands
{
    /// <param name="Looks">It only looks, and runs no code of the project. So it is also possible in plan mode.</param>
    /// <param name="Options">Options that stand alone.</param>
    /// <param name="WithValue">Options followed by a simple value.</param>
    /// <param name="Paths">How many files or folders of the project may be named.</param>
    sealed record Form(string Command, bool Looks, string[] Options, string[] WithValue, int Paths = 0, bool IsGit = false);

    static readonly Form[] Forms =
    [
        // These run code of the project itself: build scripts and tests. See docs/safety.md.
        new("dotnet build", false, ["--nologo", "--no-restore", "--no-incremental"], ["-c", "--configuration", "-f", "--framework", "-v", "--verbosity"], 1),
        new("dotnet test", false, ["--nologo", "--no-restore", "--no-build", "-t", "--list-tests"], ["-c", "--configuration", "-f", "--framework", "-v", "--verbosity", "--filter"], 1),
        new("npm test", false, [], []), new("npm run build", false, [], []), new("npm run lint", false, [], []), new("npm run test", false, [], []), new("npm run typecheck", false, [], []),
        new("npx --no-install tsc", false, ["--noEmit"], []),
        new("python -m pytest", false, ["-q", "-v", "-x", "-s"], ["-k"], 3),
        // These only look.
        new("dotnet --version", true, [], []), new("dotnet --info", true, [], []), new("dotnet --list-sdks", true, [], []),
        new("node --check", true, [], [], 1), new("node --version", true, [], []), new("node -v", true, [], []), new("npm --version", true, [], []),
        new("php -l", true, [], [], 1), new("php -v", true, [], []), new("python --version", true, [], []), new("composer --version", true, [], []),
        new("git status", true, ["-s", "--short", "-b", "--branch", "--porcelain"], [], IsGit: true),
        new("git diff", true, ["--stat", "--cached", "--staged", "--name-only", "--name-status", "--no-ext-diff", "--no-textconv", "HEAD", "--"], [], 5, true),
        new("git log", true, ["--oneline", "--stat", "--graph", "--all", "--decorate", "--no-textconv", "--"], ["-n"], 5, true),
        new("git show", true, ["--stat", "--name-only", "--no-textconv", "HEAD", "--"], [], 1, true),
        new("git branch --show-current", true, [], [], IsGit: true),
    ];

    /// <param name="gitIsPlain">Whether the repository was not set up to start other programs. Only asked for git.</param>
    public static bool Allows(string command, bool onlyLooking, Func<bool> gitIsPlain)
    {
        // Line breaks would begin a second command.
        if (command.AsSpan().ContainsAny('\r', '\n')) return false;
        var parts = command.Split('|');
        if (Words(Redirect().Replace(parts[0], "")) is not { } words || Forms.FirstOrDefault(f => Begins(words, f.Command)) is not { } form) return false;
        if (onlyLooking && !form.Looks) return false;
        if (!IsForm(words[form.Command.Split(' ').Length..], form)) return false;
        if (!parts.Skip(1).All(p => Words(p) is { } filter && IsFilter(filter))) return false;
        return !form.IsGit || gitIsPlain();
    }

    /// <summary>The words of a command, or null when it holds something that PowerShell could read in another way.</summary>
    static string[]? Words(string text)
    {
        if (!Simple().IsMatch(text)) return null;
        return [.. Word().Matches(text).Select(m => m.Value.Trim('"'))];
    }

    static bool Begins(string[] words, string command) => command.Split(' ') is var start && words.Length >= start.Length && start.Zip(words).All(p => p.First.Equals(p.Second, StringComparison.OrdinalIgnoreCase));

    static bool IsForm(string[] rest, Form form)
    {
        var paths = 0;
        for (var i = 0; i < rest.Length; i++)
        {
            var word = rest[i];
            if (form.Options.Contains(word)) continue;
            if (form.WithValue.Contains(word)) { if (++i >= rest.Length || rest[i].StartsWith('-') || rest[i].Contains('\\')) return false; continue; }
            // git log -5
            if (form.Command == "git log" && Number().IsMatch(word)) continue;
            if (word.StartsWith('-') || word.StartsWith('/') || !StaysInProject(word) || ++paths > form.Paths) return false;
        }
        return true;
    }

    /// <summary>A path below the folder where the command runs. Not somewhere else on this PC, and not on another one.</summary>
    static bool StaysInProject(string path) => !Path.IsPathRooted(path) && !path.Contains(':') && !path.Split('/', '\\').Contains("..");

    /// <summary>Choosing lines from the output changes nothing, as long as the filter reads that output and not a file.</summary>
    static bool IsFilter(string[] words)
    {
        if (words.Length == 0) return false;
        var rest = words[1..];
        bool Only(string[] options, string[] numbers, int texts)
        {
            for (var i = 0; i < rest.Length; i++)
            {
                if (options.Contains(rest[i], StringComparer.OrdinalIgnoreCase)) continue;
                if (numbers.Contains(rest[i], StringComparer.OrdinalIgnoreCase)) { if (++i >= rest.Length || !int.TryParse(rest[i], out _)) return false; continue; }
                if (rest[i].StartsWith('-') || --texts < 0) return false;
            }
            return true;
        }
        return words[0].ToLowerInvariant() switch
        {
            // It takes its options with a dash as well, and some of those read a file.
            "findstr" => !rest.Any(w => w.StartsWith('-')) && rest.Count(w => !w.StartsWith('/')) + rest.Count(w => w.StartsWith("/c:", StringComparison.OrdinalIgnoreCase)) == 1
                && rest.All(w => !w.StartsWith('/') || w.ToLowerInvariant() is "/i" or "/n" or "/r" or "/v" or "/l" || w.StartsWith("/c:", StringComparison.OrdinalIgnoreCase)),
            "select-string" => Only(["-pattern", "-simplematch", "-casesensitive"], ["-context"], 1),
            "select-object" => Only([], ["-first", "-last", "-skip"], 0),
            "measure-object" => Only(["-line", "-word"], [], 0),
            "sort-object" or "out-string" => Only(["-unique"], [], 0),
            _ => false,
        };
    }

    // Words without anything that PowerShell gives a meaning, or a whole word between double quotes.
    // The long dashes too: PowerShell reads them as the dash that begins an option, and nothing here would know it for one.
    [GeneratedRegex("""^\s*(?:(?:[^\s"'`;&|<>$(){}@%,\[\]*?#\u2013\u2014\u2015]+|/[cC]:"[^"`$\r\n]*"|"[^"`$\r\n]*")(?:\s+|$))*$""")]
    private static partial Regex Simple();
    [GeneratedRegex("""/[cC]:"[^"]*"|"[^"]*"|[^\s"]+""")]
    private static partial Regex Word();
    [GeneratedRegex(@"\s2>&1\s*$")]
    private static partial Regex Redirect();
    [GeneratedRegex(@"^-\d{1,4}$")]
    private static partial Regex Number();
}
