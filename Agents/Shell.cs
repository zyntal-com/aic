using System.Text.RegularExpressions;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AiCoding.Agents;

/// <summary>
/// Runs commands in PowerShell. Every command lives in a Windows job object, so when it ends or takes too long,
/// everything it started ends with it.
/// </summary>
static class Shell
{
    // Asked for many times with every message and every task, while it hardly ever changes. A folder in the PATH may be on another PC, and slow.
    // Stands first, as other fields here look for a program when they are made.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long At, string? Path)> Found = new(StringComparer.OrdinalIgnoreCase);

    // What models write from habit, and what does the same here.
    static readonly (Regex Form, string Instead)[] Bash =
    [
        (new(@"&&|\|\|"), "Instead of && put ; between commands, or run them one by one."),
        (new(@"/dev/null"), "Instead of >/dev/null use | Out-Null, and 2>$null for errors."),
        (new(@"\|\s*head\b"), "Instead of head use | Select-Object -First 20."),
        (new(@"\|\s*tail\b"), "Instead of tail use | Select-Object -Last 20."),
        (new(@"(^|[|;])\s*(grep|sed|awk|xargs)\b"), "Instead of grep use Select-String, or the tool search. Change files with the tools for that."),
        (new(@"(^|[|;])\s*(cat|ls|rm|mkdir|cp)\s+-[a-zA-Z]{1,3}(\s|$)"), "Read files with read_file and look at folders with list_files. Options such as -n, -la, -rf and -p do not exist here."),
        (new(@"(^|[|;])\s*(export\s+\w+=|touch\s|which\s|chmod\s)"), "export, touch, which and chmod do not exist here."),
        (new(@"<<-?\s*\w+"), "There is no << here. Write a file with write_file."),
    ];

    /// <summary>Whether a command installs something on the PC, and not only in the folder of the project.</summary>
    public static bool Installs(string command) => Regex.IsMatch(command, @"\b(pip3?|uv\s+pip)(\.exe)?['""]?\s+install\b|\bpipx\s+install\b|\b(npm|pnpm)\b[^;|]*\s(-g|--global)\b|\byarn\s+global\b|\b(winget|choco|scoop|gem|cargo|conda)(\.exe)?\s+install\b|\bdotnet\s+tool\s+install\b[^;|]*(\s-g\b|--global)|\bInstall-(Module|Package|Script)\b|\bcomposer\s+global\b|\bmsiexec\b", RegexOptions.IgnoreCase);

    /// <summary>Whether a command fetches a file from the internet by itself.</summary>
    public static bool Downloads(string command) => Regex.IsMatch(command, @"\burlretrieve\b|\bDownloadFile\b|\bStart-BitsTransfer\b|\b(Invoke-WebRequest|iwr|curl|wget)(\.exe)?\b(?=[^;|]*(\s-o\b|\s-O\b|--output\b|-OutFile\b))", RegexOptions.IgnoreCase);

    static readonly string[] Languages = ["php", "composer", "node", "npm", "npx", "python", "ruby", "perl", "java", "javac", "go", "cargo", "rustc"];

    /// <summary>A program that a command starts or looks for, and that is not installed. Null when all is well.</summary>
    public static string? Missing(string command) => Missing(command, p => Find(p) != null);

    internal static string? Missing(string command, Func<string, bool> isInstalled)
    {
        // What Docker runs is in the container, and that is exactly where the language is.
        if (Regex.IsMatch(command, @"^\s*docker(\.exe)?\s", RegexOptions.IgnoreCase)) return null;
        // What stands in quotes may be for another program, but these are asked for with quotes too.
        foreach (Match m in Regex.Matches(command, @"(?:^|[;|&(]|\bwhere(?:\.exe)?|\bGet-Command|-Filter)\s*['""]?(?<name>[a-z]+)(?:\*|\.exe)?['""]?(?=\s|$|[;|)])", RegexOptions.IgnoreCase))
            if (m.Groups["name"].Value.ToLowerInvariant() is var name && Languages.Contains(name) && !isInstalled(name)) return name;
        return null;
    }

    /// <summary>Whether a command goes through a whole disk or the folders of Windows and the user. That takes minutes, and what is there is nobody's business.</summary>
    /// <param name="above">The folder in which the project stands, with everything else of the user.</param>
    public static bool SearchesTheDisk(string command, string above = "") =>
        Regex.IsMatch(command, @"(-Recurse\b|\s-r\b|\bdir\b[^|;]*\s/s\b|\bwhere(\.exe)?\s+/r\b)", RegexOptions.IgnoreCase)
        && Regex.IsMatch(command, @"(?<![\w])([a-z]:[\\/]?(?=[\s'""*,;|]|$)|[a-z]:[\\/]+(Program Files|ProgramData|Windows|Users)([\\/]+[\w.\-]+)?[\\/]?(?=[\s'""*,;|]|$)|\$env:(SystemDrive|ProgramFiles|USERPROFILE|HOME)\b|\$HOME\b|~[\\/]?(?=\s|$))" + (above.Length > 3 ? $@"|{Regex.Escape(above)}[\\/]?(?=[\s'""*,;|]|$)" : ""), RegexOptions.IgnoreCase);

    /// <summary>What to use instead when a command was written for bash, or null when it is fine.</summary>
    public static string? NotPowerShell(string command)
    {
        // What stands in quotes is for another program.
        var bare = Regex.Replace(command, "\"(?:[^\"`]|`.)*\"|'[^']*'", "''");
        // The programs of Git are the real ones.
        // PowerShell 7 knows && and ||.
        var isNew = Program.EndsWith("pwsh.exe", StringComparison.OrdinalIgnoreCase);
        var hints = Bash.Where(b => b.Form.IsMatch(bare) && !(isNew && b.Instead.Contains("&&")) && !(b.Instead.Contains("grep") && Find("grep") != null)).Select(b => b.Instead).ToList();
        return hints.Count == 0 ? null : $"This is {(isNew ? "PowerShell 7" : "Windows PowerShell 5.1")} and not bash, so this was not run. {string.Join(' ', hints)}";
    }

    static readonly SemaphoreSlim Builds = new(1);

    public static string Program { get; } = Find("pwsh") ?? Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");

    public static string? Find(string program)
    {
        if (Found.TryGetValue(program, out var known) && Stopwatch.GetElapsedTime(known.At).TotalSeconds < 30) return known.Path;
        var path = Look(program);
        Found[program] = (Stopwatch.GetTimestamp(), path);
        return path;
    }

    static string? Look(string program)
    {
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            foreach (var extension in Path.HasExtension(program) ? (string[])[""] : [".exe", ".cmd", ".bat"])
                try { if (Path.Combine(folder.Trim('"'), program + extension) is var path && File.Exists(path)) return path; }
                catch (ArgumentException) { /* a broken entry in PATH */ }
        return null;
    }

    public static async Task<(int ExitCode, string Output)> Run(string command, string folder, int timeoutSeconds, CancellationToken cancel)
    {
        // Two builds at once in one project fight over the same files, so they take turns. Waiting does not count as running time.
        var takesTurns = System.Text.RegularExpressions.Regex.IsMatch(command, @"\b(dotnet|msbuild|npm|npx|pnpm|yarn|composer)\b");
        if (takesTurns) await Builds.WaitAsync(cancel);
        try { return await RunNow(command, folder, timeoutSeconds, cancel); }
        finally { if (takesTurns) Builds.Release(); }
    }

    /// <summary>The command as a file for PowerShell, that ends with the result of the command.</summary>
    static string Script(string command)
    {
        var script = Path.Combine(Path.GetTempPath(), $"aic-{Guid.NewGuid():N}.ps1");
        File.WriteAllText(script, $$"""
            $ProgressPreference = 'SilentlyContinue'
            [Console]::OutputEncoding = $OutputEncoding = New-Object System.Text.UTF8Encoding $false
            $global:LASTEXITCODE = 0
            {{command}}
            if (-not $?) { if ($LASTEXITCODE) { exit $LASTEXITCODE } else { exit 1 } }
            exit $LASTEXITCODE
            """, new UTF8Encoding(true));
        return script;
    }

    /// <summary>How a command is started: without a window, without anybody to answer questions, and with its output for us.</summary>
    static ProcessStartInfo StartOf(string script, string folder)
    {
        var start = new ProcessStartInfo(Program, ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script])
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        // Build servers would stay behind and be killed with the job, in the middle of somebody else's build.
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        start.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        start.Environment["UseSharedCompilation"] = "false";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["NO_COLOR"] = "1";
        start.Environment["CI"] = "1";   // tools ask no questions
        start.Environment["BROWSER"] = "none";   // a website under test opens no browser on the screen of the user
        return start;
    }

    /// <summary>The address in what a program printed when it began to wait for visitors, "" when it only says that it waits, and null when it does not.</summary>
    internal static string? Listens(string output)
    {
        var said = Regex.Match(output, @"Now listening on:?\s|\b(Listening|Running|Serving|Server (is )?(running|started|listening)|Development Server)\b[^\n]{0,60}?(https?://|\bport\b)|\bLocal:\s+https?://|Application started\. Press Ctrl\+C|Press (Ctrl\+C|CTRL-C) to (quit|stop|shut)", RegexOptions.IgnoreCase);
        if (!said.Success) return null;
        var address = Regex.Match(output[said.Index..], @"https?://[\w.\-\[\]:]+(?::\d+)?", RegexOptions.IgnoreCase);
        return address.Success ? address.Value.Replace("0.0.0.0", "localhost").Replace("[::]", "localhost").Replace("//+:", "//localhost:").Replace("//*:", "//localhost:").TrimEnd('.', ':') : "";
    }

    /// <summary>A program that keeps running in the background, such as a website under test. Ends with whoever started it.</summary>
    public sealed class Server : IDisposable
    {
        readonly Job _job = new();
        readonly Process _process;
        readonly StringBuilder _output = new();
        readonly string _script;

        public string Command { get; }
        public bool HasStopped => _process.HasExited;
        public string Output { get { lock (_output) return _output.ToString(); } }

        public Server(string command, string folder)
        {
            Command = command;
            _script = Script(command);
            _process = new Process { StartInfo = StartOf(_script, folder) };
            void Collect(object _, DataReceivedEventArgs e) { if (e.Data != null) lock (_output) if (_output.Length < 200_000) _output.Append(e.Data).Append('\n'); }
            _process.OutputDataReceived += Collect;
            _process.ErrorDataReceived += Collect;
            try
            {
                _process.Start();
                _job.Add(_process);
                _process.StandardInput.Close();
                _process.BeginOutputReadLine();
                _process.BeginErrorReadLine();
            }
            catch { Dispose(); throw; }
        }

        public void Dispose()
        {
            _job.Dispose();
            try { _process.WaitForExit(2000); } catch (Exception e) when (e is InvalidOperationException or SystemException) { }
            _process.Dispose();
            try { File.Delete(_script); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    static async Task<(int, string)> RunNow(string command, string folder, int timeoutSeconds, CancellationToken cancel)
    {
        var script = Script(command);
        try
        {
            var start = StartOf(script, folder);

            using var job = new Job();
            using var process = new Process { StartInfo = start };
            var output = new StringBuilder();
            using var flooded = new CancellationTokenSource();
            void Collect(object _, DataReceivedEventArgs e)
            {
                if (e.Data == null) return;
                // A last line may come when everything is over already.
                lock (output) if (output.Length < 1_000_000) output.Append(e.Data).Append('\n'); else try { flooded.CancelAsync(); } catch (ObjectDisposedException) { }
            }
            process.OutputDataReceived += Collect;
            process.ErrorDataReceived += Collect;
            process.Start();
            job.Add(process);
            process.StandardInput.Close();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel, flooded.Token);
            limit.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            var exited = new TaskCompletionSource();
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) => exited.TrySetResult();
            if (process.HasExited) exited.TrySetResult();
            try
            {
                // A website that was started here would be waited for until the time is up, and nothing could look at it meanwhile.
                // So when it says that it waits for visitors and is still there a moment later, it is stopped at once.
                // Tests start a site of their own and end by themselves, so those are left alone.
                var mayBeServer = !Regex.IsMatch(command, @"\b(test|tests|pytest|vitest|jest|phpunit|build|publish)\b", RegexOptions.IgnoreCase);
                for (var (quietSince, length) = (0L, -1); !exited.Task.IsCompleted;)
                {
                    await Task.WhenAny(exited.Task, Task.Delay(1000, limit.Token));
                    limit.Token.ThrowIfCancellationRequested();
                    if (exited.Task.IsCompleted || !mayBeServer) continue;
                    string so;
                    lock (output) so = output.ToString();
                    if (Listens(so) == null) continue;
                    // It said that it waits, and then said nothing more for a while: that is a server waiting.
                    if (so.Length != length) (quietSince, length) = (Environment.TickCount64, so.Length);
                    else if (Environment.TickCount64 - quietSince > 6000)
                    {
                        job.Dispose();
                        return (-1, so + "\n(Stopped: this is a server, and it keeps running, so this command would never end. Start it with start_server instead: that runs it in the background without a window, and then you can look at its pages with read_web_page.)");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                job.Dispose();
                cancel.ThrowIfCancellationRequested();
                if (flooded.IsCancellationRequested) lock (output) return (-1, output + "\n(Stopped, because it kept printing without end. Perhaps it waits for input: nobody can type here, so the input is empty.)");
                lock (output) return (-1, output + $"\n(Stopped after {timeoutSeconds} seconds. A program that keeps running, like a website or another server, is started with start_server instead.)");
            }
            // Something left in the background may keep the output open. Give the rest of the text a moment, then end it all.
            try { await process.WaitForExitAsync(cancel).WaitAsync(TimeSpan.FromSeconds(2), cancel); } catch (TimeoutException) { }
            var code = process.ExitCode;
            job.Dispose();
            lock (output) return (code, output.ToString());
        }
        finally { try { File.Delete(script); } catch (IOException) { /* still in use; it is only a temporary file */ } }
    }

    /// <summary>Keeps the start and the end of a long text. Errors are usually at the end.</summary>
    public static string Shorten(string text, int most = 16000)
    {
        text = text.Trim();
        return text.Length <= most ? text : $"{text[..(most / 4)]}\n\n... ({text.Length - most} characters left out) ...\n\n{text[^(most * 3 / 4)..]}";
    }
}

/// <summary>A Windows job object that ends all its processes when it is closed.</summary>
sealed partial class Job : IDisposable
{
    nint _handle;

    public unsafe Job()
    {
        _handle = CreateJobObjectW(0, 0);
        if (_handle == 0) throw new Win32Exception();
        var limits = new ExtendedLimits { Flags = 0x2000 };   // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        if (!SetInformationJobObject(_handle, 9, &limits, sizeof(ExtendedLimits))) throw new Win32Exception();
    }

    public void Add(Process process)
    {
        if (!AssignProcessToJobObject(_handle, process.Handle) && !process.HasExited) throw new Win32Exception();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _handle, 0) is var handle and not 0) CloseHandle(handle);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ExtendedLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinimumSet, MaximumSet;
        public uint ActiveProcesses;
        public nuint Affinity;
        public uint Priority, Scheduling;
        public ulong ReadCount, WriteCount, OtherCount, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcess, PeakJob;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint CreateJobObjectW(nint security, nint name);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool SetInformationJobObject(nint job, int kind, void* information, int length);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(nint job, nint process);
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
