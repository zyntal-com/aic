using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace AiCoding.Agents;

/// <summary>
/// The git repository of the project. Agents can look at everything in it. Committing is only done for the user, with exactly the files of the work.
/// Runs git directly, without a shell, so names of files can never become commands.
/// </summary>
sealed partial class Git(Workspace workspace)
{
    static readonly string? Program = Shell.Find("git");

    // Asked for with every message and every task, while it hardly ever changes.
    static readonly TimeSpan Fresh = TimeSpan.FromSeconds(10);
    sealed record Knowledge(long At, bool IsRepository, string Prefix, string[] Neutral);
    Knowledge? _known;

    readonly Lock _knowing = new();

    Knowledge Know()
    {
        if (_known is { } known && Stopwatch.GetElapsedTime(known.At) < Fresh) return known;
        // Several tasks ask at the same moment. One of them looks, and the others take its answer.
        lock (_knowing) return _known is { } found && Stopwatch.GetElapsedTime(found.At) < Fresh ? found : Look();
    }

    Knowledge Look()
    {
        if (Program == null || !HasGit()) return new(0, false, "", []);
        var answer = Run([], "rev-parse", "--is-inside-work-tree", "--show-prefix").Result is (0, var text) ? text.Split('\n') : [];
        var isRepository = answer is ["true", ..];
        return _known = new(Stopwatch.GetTimestamp(), isRepository, isRepository && answer.Length > 1 ? answer[1].Trim() : "", isRepository ? Neutralise() : []);
    }

    /// <summary>Whether there is a .git here or above. That answers it for most folders without starting git.</summary>
    bool HasGit()
    {
        for (var folder = new DirectoryInfo(workspace.Root); folder != null; folder = folder.Parent)
            if (Path.Combine(folder.FullName, ".git") is var git && (Directory.Exists(git) || File.Exists(git))) return true;
        return false;
    }

    public bool IsRepository => Know().IsRepository;

    /// <summary>False when the settings of the repository itself start other programs. Then a git command is not harmless.</summary>
    public bool IsPlain => Know().Neutral.Length == 0;

    /// <summary>
    /// A repository from somebody else can have settings that start programs, even when we only look. Those are switched off.
    /// The settings of the user are trusted.
    /// </summary>
    string[] Neutralise() =>
        [.. Run([], "config", "--list", "--show-scope", "-z").Result.Output.Split('\0').Chunk(2).Where(p => p.Length == 2 && p[0] is "local" or "worktree").Select(p => p[1].Split('\n')[0])
            .Where(k => StartsPrograms().IsMatch(k)).Distinct().SelectMany(k => (string[])["-c", k + "="])];

    [GeneratedRegex(@"^(filter\..+\.(clean|smudge|process)|diff\.external|diff\..+\.(command|textconv)|merge\..+\.driver|core\.(fsmonitor|hookspath|sshcommand|editor|pager|askpass)|gpg\..*program|pager\..+|alias\..+)$", RegexOptions.IgnoreCase)]
    private static partial Regex StartsPrograms();

    Task<(int Code, string Output)> Run(params string[] arguments) => Run(Know().Neutral, arguments);

    Task<(int Code, string Output)> Run(string[] settings, params string[] arguments) => RunWith("", settings, arguments);

    async Task<(int Code, string Output)> RunWith(string input, string[] settings, string[] arguments)
    {
        // Settings of the repository itself must not be able to start other programs while we only look.
        var start = new ProcessStartInfo(Program!, ["-c", "core.fsmonitor=false", "-c", "core.quotepath=false", "-c", "color.ui=false", "-c", "diff.ignoreSubmodules=dirty", "--no-pager", .. settings, .. arguments])
        {
            WorkingDirectory = workspace.Root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        using var process = Process.Start(start)!;
        var (output, errors) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
        try { await process.StandardInput.BaseStream.WriteAsync(Encoding.UTF8.GetBytes(input)); process.StandardInput.Close(); } catch (IOException) { /* it ended before it had read everything */ }
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try { await process.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) { process.Kill(entireProcessTree: true); return (-1, "git took too long."); }
        return (process.ExitCode, await output + (process.ExitCode == 0 ? "" : await errors));
    }

    async Task<string> Ask(params string[] arguments) => await Run(arguments) is (0, var text) ? text : "";

    /// <summary>The branch, and the files that are not committed, relative to the project folder.</summary>
    async Task<(string Branch, HashSet<string> Files)> Status()
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // The names end with a zero character, so spaces and line breaks in them do no harm.
        var parts = (await Ask("status", "--porcelain", "--branch", "-z", "--untracked-files=all", "--no-renames", "--", ".")).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var head = parts.FirstOrDefault(p => p.StartsWith("## ")) is { } line ? Regex.Replace(line[3..], @"^(No commits yet on |Initial commit on )", "").Split("...")[0] : "";
        // These names begin at the top of the repository, which may be above the project folder.
        foreach (var part in parts) if (!part.StartsWith("## ") && part.Length > 3 && part[3..].StartsWith(Know().Prefix, StringComparison.OrdinalIgnoreCase)) files.Add(part[(3 + Know().Prefix.Length)..]);
        return (head.StartsWith("HEAD (no branch)") ? "" : head, files);
    }

    public async Task<HashSet<string>> Uncommitted() => (await Status()).Files;

    /// <summary>One line about where the repository stands, for with every message.</summary>
    public async Task<string> Summary()
    {
        if (!IsRepository) return "";
        var (branch, files) = await Status();
        return $"[Git: branch {(branch == "" ? "(none)" : branch)}, {(files.Count == 0 ? "everything committed" : $"{files.Count} files not committed: {string.Join(", ", files.Take(8))}{(files.Count > 8 ? ", ..." : "")}")}]";
    }

    /// <summary>What an agent may look at.</summary>
    public async Task<string> Look(string what, string? target)
    {
        if (!IsRepository) throw new ToolException("This project is not a git repository.");
        // Something that starts with a dash would be read as an option.
        if (target?.StartsWith('-') == true) throw new ToolException("That is not a valid file or commit.");
        string[] diff = ["--no-ext-diff", "--no-textconv", "--stat", "--patch"];
        // Only where the target is a file: for a commit it is a name that git knows, such as HEAD~2 or a hash.
        string[] Files() => target == null ? ["--", "."] : ["--", workspace.Relative(workspace.Resolve(target))];
        var (code, output) = what.Trim().ToLowerInvariant() switch
        {
            "status" => await Run("status", "--short", "--branch"),
            "diff" => await Run(["diff", "HEAD", .. diff, .. Files()]),
            "log" => await Run(["log", "-25", "--date=short", "--format=%h %ad %an: %s", .. Files()]),
            "commit" => await Run(["show", .. diff, "--format=%H%n%an, %ad%n%n%B", target ?? "HEAD", "--"]),
            "blame" when target != null => await Run(["blame", "--no-textconv", "--date=short", .. Files()]),
            _ => throw new ToolException("Choose status, diff, log, commit or blame (with a file)."),
        };
        if (code != 0) throw new ToolException(output.Trim());
        if (what.Trim().Equals("diff", StringComparison.OrdinalIgnoreCase) && (await Ask("ls-files", "--others", "--exclude-standard")).Trim() is { Length: > 0 } added) output += $"\nNew files, not in this diff (use read_file):\n{Shell.Shorten(added, 2000)}";
        return output.Trim() == "" ? "Nothing." : Shell.Shorten(output, 40000);
    }

    /// <summary>Commits these files and nothing else. What the user has staged stays staged.</summary>
    public async Task<string> Commit(IReadOnlyCollection<string> files, string message)
    {
        // The names go through the input: a command line has room for a few hundred at most.
        var names = string.Join('\0', files);
        var known = (await Ask("ls-files", "-z")).Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = string.Join('\0', files.Where(f => !known.Contains(f)));
        string[] fromInput = ["--pathspec-from-file=-", "--pathspec-file-nul"];
        // Git must have heard of a new file before it can be committed by name. Here the settings of the repository do count: its hooks and Git LFS have to work.
        if (added != "" && await RunWith(added, [], ["--literal-pathspecs", "add", "--intent-to-add", .. fromInput]) is (not 0, var problem)) throw new InvalidOperationException(problem.Trim());
        var (code, output) = await RunWith(names, [], ["--literal-pathspecs", "commit", "--only", "-m", message, .. fromInput]);
        if (code == 0) return (await Ask("log", "-1", "--format=%h %s")).Trim();
        if (added != "") await RunWith(added, [], ["--literal-pathspecs", "reset", "-q", .. fromInput]);
        throw new InvalidOperationException($"Git did not commit: {output.Trim()}");
    }

    /// <summary>How earlier commit messages look, so that new ones fit in.</summary>
    public async Task<string> RecentMessages() => (await Ask("log", "-12", "--format=%s")).Trim();

    public async Task<string> Diff(IReadOnlyCollection<string> files) =>
        // For very many files, everything: it is shortened anyway, and so many names do not fit on a command line.
        await Ask(["diff", "--no-ext-diff", "--no-textconv", "HEAD", "--", .. files.Sum(f => f.Length + 3) < 20000 ? files : ["."]]);
}
