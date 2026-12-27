using System.Diagnostics;

namespace AiCoding;

/// <summary>
/// Where the large things are: %LOCALAPPDATA%\AIC, with models and conversations. The settings and the memory are small and
/// stand in %APPDATA%\AIC. Version 0.1.0 kept the large things in %TEMP%\AIC, where Windows may clean them up.
/// </summary>
static class DataFolders
{
    public const string Models = @"%LOCALAPPDATA%\AIC\models", Conversations = @"%LOCALAPPDATA%\AIC\conversations";
    const string OldModels = @"%TEMP%\AIC\models", OldConversations = @"%TEMP%\AIC";

    /// <summary>Moves what 0.1.0 left in %TEMP%. Folders that the user chose are left alone.</summary>
    /// <returns>What to tell the user, or empty.</returns>
    public static string MoveFromTemp(Options options)
    {
        bool Is(string folder, string old) => folder.Trim().TrimEnd('\\').Equals(old, StringComparison.OrdinalIgnoreCase);
        var (models, conversations) = (Is(options.DownloadFolder, OldModels), Is(options.SessionFolder, OldConversations));
        if (!models && !conversations) return "";
        // Whoever runs from the source may have an installed aic as well, and those files belong to that one.
        var isInstalled = Options.UserFolder != Options.Home;
        // Another aic may be writing there now. Then it is done the next time.
        if (isInstalled && Process.GetProcessesByName("aic").Length > 1) return "";
        var temp = Environment.ExpandEnvironmentVariables(OldConversations);
        var moved = true;
        if (models && (moved &= !isInstalled || Move(Path.Combine(temp, "models"), Environment.ExpandEnvironmentVariables(Models), _ => true))) options.DownloadFolder = Models;
        if (conversations && (moved &= !isInstalled || Move(temp, Environment.ExpandEnvironmentVariables(Conversations), f => File.Exists(Path.Combine(f, "project.json"))))) options.SessionFolder = Conversations;
        options.Save();
        return !isInstalled ? "" : moved ? @"Your models and conversations are now in %LOCALAPPDATA%\AIC, where Windows does not clean them up." : @"Your models and conversations are still in %TEMP%\AIC, as they could not be moved. aic tries it again the next time.";
    }

    /// <summary>Moves everything inside a folder, or nothing at all.</summary>
    /// <param name="wanted">Whether a file or folder has to come along.</param>
    internal static bool Move(string from, string to, Func<string, bool> wanted)
    {
        if (!Directory.Exists(from)) return true;
        // Between two disks this would be copying, which can take minutes for a model.
        if (!Path.GetPathRoot(from)!.Equals(Path.GetPathRoot(to), StringComparison.OrdinalIgnoreCase)) return false;
        var done = new List<(string From, string To)>();
        try
        {
            Directory.CreateDirectory(to);
            foreach (var item in Directory.GetFileSystemEntries(from).Where(wanted))
            {
                var target = Path.Combine(to, Path.GetFileName(item));
                Directory.Move(item, target);   // files too
                done.Add((item, target));
            }
            if (!Directory.EnumerateFileSystemEntries(from).Any()) Directory.Delete(from);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            foreach (var (item, target) in done)
                try { Directory.Move(target, item); } catch (Exception again) when (again is IOException or UnauthorizedAccessException) { /* stays at the new place, where nothing is lost */ }
            return false;
        }
    }
}
