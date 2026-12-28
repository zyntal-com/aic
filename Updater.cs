using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AiCoding;

/// <summary>
/// Keeps an installed aic up to date with the releases on GitHub. The installation looks like this:
///   versions\0.2.0\   the program
///   current           a link to the version in use, which stands on the PATH
/// A new version is unpacked beside the old one, checked and tried, and only then the link is moved. So a running aic is never
/// disturbed, and a download that breaks off does no harm.
/// </summary>
static partial class Updater
{
    public const string Repository = "zyntal-com/aic";
    const string Asset = "aic-win-x64.zip";

    public static string Version { get; } = (typeof(Updater).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];

    /// <summary>Built from the source with build\install-dev.ps1, to try out. Shown with a short mark, so that nobody takes it for a release.</summary>
    public static bool IsDeveloperVersion { get; } = Version.Contains("-dev.");

    /// <summary>The folder with "versions" in it, or null when this copy was not installed with install.ps1.</summary>
    public static string? Installation { get; } = FindInstallation(AppContext.BaseDirectory);

    public static string? FindInstallation(string program)
    {
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(program));
        // Started through the link or directly from its version.
        var root = Path.GetFileName(folder) == "current" ? Path.GetDirectoryName(folder)
            : Path.GetFileName(Path.GetDirectoryName(folder)) == "versions" ? Path.GetDirectoryName(Path.GetDirectoryName(folder)) : null;
        return root != null && Directory.Exists(Path.Combine(root, "versions")) ? root : null;
    }

    static readonly HttpClient Web = CreateWeb();

    static HttpClient CreateWeb()
    {
        var web = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromMinutes(20) };
        web.DefaultRequestHeaders.UserAgent.ParseAdd("aic-updater");
        return web;
    }

    /// <summary>Whether the first version is newer. An early version such as 0.2.0-beta comes before 0.2.0.</summary>
    public static bool IsNewer(string candidate, string current)
    {
        static (Version Number, string Extra)? Parse(string text) => Regex.Match(text.Trim(), @"^v?(\d+\.\d+\.\d+)(?:-([\w.]+))?$") is { Success: true } m ? (System.Version.Parse(m.Groups[1].Value), m.Groups[2].Value) : null;
        if (Parse(candidate) is not { } a || Parse(current) is not { } b) return false;
        if (a.Number != b.Number) return a.Number > b.Number;
        return a.Extra != b.Extra && (a.Extra == "" || b.Extra != "" && string.CompareOrdinal(a.Extra, b.Extra) > 0);
    }

    /// <summary>The latest version on GitHub when it is newer than this one, otherwise null.</summary>
    public static async Task<string?> Check(CancellationToken cancel = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await Web.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest", limit.Token);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;   // nothing was released yet
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(limit.Token));
        var tag = json.RootElement.GetProperty("tag_name").GetString()?.TrimStart('v') ?? "";
        return IsNewer(tag, Version) ? tag : null;
    }

    /// <summary>Looks once a day whether there is a new version. Never disturbs: without internet nothing is said.</summary>
    public static async Task<string?> CheckDaily()
    {
        var note = Path.Combine(Options.UserFolder, "last-update-check");
        try
        {
            if (Installation == null || File.Exists(note) && DateTime.UtcNow - File.GetLastWriteTimeUtc(note) < TimeSpan.FromHours(20)) return null;
            Files.WriteSafely(note, "");
            return await Check();
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or IOException or UnauthorizedAccessException or KeyNotFoundException) { return null; }
    }

    /// <summary>Downloads a version and makes it the one in use, from the next start.</summary>
    public static async Task Install(string version, Action<string> say, CancellationToken cancel = default)
    {
        if (Installation is not { } root) throw new InvalidOperationException("This copy was not installed with install.ps1, so it cannot update itself. Use git pull and setup.ps1.");
        if (!Regex.IsMatch(version, @"^\d+\.\d+\.\d+(-[\w.]+)?$")) throw new ArgumentException($"\"{version}\" is not a version.");
        var target = Path.Combine(root, "versions", version);
        if (!File.Exists(Path.Combine(target, "aic.exe")))
        {
            var work = Path.Combine(root, $"update-{Guid.NewGuid():N}");
            Directory.CreateDirectory(work);
            try
            {
                var address = $"https://github.com/{Repository}/releases/download/v{version}";
                say($"Downloading version {version}...");
                var zip = Path.Combine(work, Asset);
                await using (var input = await Web.GetStreamAsync($"{address}/{Asset}", cancel))
                await using (var output = File.Create(zip)) await input.CopyToAsync(output, cancel);
                var sums = await Web.GetStringAsync($"{address}/SHA256SUMS", cancel);
                if (!IsIntact(zip, sums)) throw new IOException("The download is damaged. Nothing was changed; try again.");

                var fresh = Path.Combine(work, "new");
                ZipFile.ExtractToDirectory(zip, fresh);
                // It has to start on this PC before it may take over.
                if (Run(Path.Combine(fresh, "aic.exe"), "--version") is not { } answer || answer.Trim() != version) throw new IOException("The new version does not start on this PC. Nothing was changed.");
                if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
                Directory.Move(fresh, target);
            }
            finally { TryDelete(work); }
        }
        PointTo(root, target);
        using (var entry = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\aic", writable: true)) entry?.SetValue("DisplayVersion", version);
        // The one that is running stays, to go back to. What is still in use is left for the next time.
        foreach (var old in Directory.GetDirectories(Path.Combine(root, "versions")))
            if (Path.GetFileName(old) is var name && name != version && name != Version) TryDelete(old);
        say($"Version {version} is installed. It is used from the next start.");
    }

    public static bool IsIntact(string file, string sums)
    {
        var line = sums.Split('\n').Select(l => l.Split((char[])[' ', '*', '\r'], StringSplitOptions.RemoveEmptyEntries)).FirstOrDefault(p => p.Length == 2 && p[1] == Path.GetFileName(file));
        if (line == null) return false;
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream)).Equals(line[0], StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Moves the link. Windows has no way to do that in one go, so when it fails halfway the old one comes back.</summary>
    static void PointTo(string root, string target)
    {
        var link = Path.Combine(root, "current");
        var before = Directory.Exists(link) ? new DirectoryInfo(link).LinkTarget : null;
        if (before == null && Directory.Exists(link)) throw new IOException($"{link} is not a link, so it is left alone.");
        if (before != null) Directory.Delete(link);
        if (MakeLink(link, target)) return;
        if (before != null) MakeLink(link, before);
        throw new IOException("The new version could not be made the current one. The old one is still in use.");

        // A junction, as an ordinary link asks for administrator rights.
        static bool MakeLink(string link, string target)
        {
            Run(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d", "/c", "mklink", "/J", link, target);
            return File.Exists(Path.Combine(link, "aic.exe"));
        }
    }

    static string? Run(string program, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
        if (process == null) return null;
        var output = process.StandardOutput.ReadToEndAsync();
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        if (!process.WaitForExit(60_000)) { process.Kill(entireProcessTree: true); return null; }
        return process.ExitCode == 0 ? output.Result : null;
    }

    static void TryDelete(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* still in use */ }
    }
}
