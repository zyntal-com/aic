using System.Diagnostics;
using System.Text;

namespace AiCoding.Agents;

/// <summary>
/// The git repository of the project. Agents can look at everything in it. Committing is only done for the user, with exactly the files of the work.
/// Runs git directly, without a shell, so names of files can never become commands.
/// </summary>
sealed class Git(Workspace workspace)
{
    static readonly string? Program = Shell.Find("git");

    public bool IsRepository => Program != null && Run("rev-parse", "--is-inside-work-tree").Result is (0, var text) && text.Trim() == "true";

    async Task<(int Code, string Output)> Run(params string[] arguments)
    {
        // Settings of the repository itself must not be able to start other programs while we only look.
        var start = new ProcessStartInfo(Program!, ["-c", "core.fsmonitor=false", "-c", "core.quotepath=false", "-c", "color.ui=false", "--no-pager", .. arguments])
        {
            WorkingDirectory = workspace.Root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var (output, errors) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try { await process.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) { process.Kill(entireProcessTree: true); return (-1, "git took too long."); }
        return (process.ExitCode, await output + (process.ExitCode == 0 ? "" : await errors));
    }

    async Task<string> Ask(params string[] arguments) => await Run(arguments) is (0, var text) ? text : "";

    /// <summary>The files that are not committed, relative to the project folder.</summary>
    public async Task<HashSet<string>> Uncommitted()
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // The names end with a zero character, so spaces and line breaks in them do no harm.
        foreach (var list in new[] { await Ask("diff", "--name-only", "--relative", "-z", "--no-ext-diff", "HEAD"), await Ask("ls-files", "--others", "--exclude-standard", "-z") })
            files.UnionWith(list.Split('\0', StringSplitOptions.RemoveEmptyEntries));
        return files;
    }

    /// <summary>One line about where the repository stands, for with every message.</summary>
    public async Task<string> Summary()
    {
        if (!IsRepository) return "";
        var branch = (await Ask("branch", "--show-current")).Trim();
        var files = await Uncommitted();
        return $"[Git: branch {(branch == "" ? "(none)" : branch)}, {(files.Count == 0 ? "everything committed" : $"{files.Count} files not committed: {string.Join(", ", files.Take(8))}{(files.Count > 8 ? ", ..." : "")}")}]";
    }

    /// <summary>What an agent may look at.</summary>
    public async Task<string> Look(string what, string? target)
    {
        if (!IsRepository) throw new ToolException("This project is not a git repository.");
        // Something that starts with a dash would be read as an option.
        if (target?.StartsWith('-') == true) throw new ToolException("That is not a valid file or commit.");
        string[] diff = ["--no-ext-diff", "--no-textconv", "--stat", "--patch"];
        string[] files = target == null ? ["--", "."] : ["--", workspace.Relative(workspace.Resolve(target))];
        var (code, output) = what.Trim().ToLowerInvariant() switch
        {
            "status" => await Run("status", "--short", "--branch"),
            "diff" => await Run(["diff", "HEAD", .. diff, .. files]),
            "log" => await Run(["log", "-25", "--date=short", "--format=%h %ad %an: %s", .. files]),
            "commit" => await Run(["show", .. diff, "--format=%H%n%an, %ad%n%n%B", target ?? "HEAD", "--"]),
            "blame" when target != null => await Run(["blame", "--date=short", .. files]),
            _ => throw new ToolException("Choose status, diff, log, commit or blame (with a file)."),
        };
        if (code != 0) throw new ToolException(output.Trim());
        if (what.Trim().Equals("diff", StringComparison.OrdinalIgnoreCase) && (await Ask("ls-files", "--others", "--exclude-standard")).Trim() is { Length: > 0 } added) output += $"\nNew files, not in this diff (use read_file):\n{Shell.Shorten(added, 2000)}";
        return output.Trim() == "" ? "Nothing." : Shell.Shorten(output, 40000);
    }

    /// <summary>Commits these files and nothing else. What the user has staged stays staged.</summary>
    public async Task<string> Commit(IReadOnlyCollection<string> files, string message)
    {
        var known = (await Ask(["ls-files", "-z", "--", .. files])).Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = files.Where(f => !known.Contains(f)).ToArray();
        // Git must have heard of a new file before it can be committed by name.
        if (added.Length > 0 && await Run(["add", "--intent-to-add", "--", .. added]) is (not 0, var problem)) throw new InvalidOperationException(problem.Trim());
        var (code, output) = await Run(["commit", "--only", "-m", message, "--", .. files]);
        if (code == 0) return (await Ask("log", "-1", "--format=%h %s")).Trim();
        if (added.Length > 0) await Run(["reset", "-q", "--", .. added]);
        throw new InvalidOperationException($"Git did not commit: {output.Trim()}");
    }

    /// <summary>How earlier commit messages look, so that new ones fit in.</summary>
    public async Task<string> RecentMessages() => (await Ask("log", "-12", "--format=%s")).Trim();

    public async Task<string> Diff(IEnumerable<string> files) => await Ask(["diff", "--no-ext-diff", "--no-textconv", "HEAD", "--", .. files]);
}
