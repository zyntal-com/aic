using System.Text.RegularExpressions;

namespace AiCoding.Engine;

record ModelFile(string Path)
{
    public string Name => global::System.IO.Path.GetFileNameWithoutExtension(Path);

    /// <summary>All files of the model. A very large one comes in parts, of which the engine opens the first and finds the rest itself.</summary>
    public string[] Files => [.. PartsOf(Path).Where(File.Exists)];

    /// <summary>False while a part is still being downloaded, or was lost. The engine cannot open it then.</summary>
    public bool IsComplete => PartsOf(Path).All(File.Exists);

    /// <summary>The names of all parts, for the name of the first one. Of a model in one file only that.</summary>
    public static string[] PartsOf(string first) => Regex.Match(first, @"-00001-of-(\d{5})\.gguf$", RegexOptions.IgnoreCase) is { Success: true } m && int.Parse(m.Groups[1].Value) is > 0 and < 1000 and var count
        ? [.. Enumerable.Range(1, count).Select(i => $"{first[..m.Index]}-{i:00000}-of-{m.Groups[1].Value}{first[^5..]}")] : [first];

    public long Size => Files.Sum(f => new FileInfo(f) is { Exists: true } file ? file.Length : 0);   // it may have been removed in the meantime
    public double SizeGb => Size / (double)(1 << 30);
}

/// <summary>Finds the models on this PC.</summary>
sealed class Models(Options options)
{
    /// <summary>Vision parts and draft models are not models by themselves, and of a split model only the first part is opened.</summary>
    public static bool IsModel(string file) => file.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)
        && !Regex.IsMatch(Path.GetFileName(file), @"^(mmproj|dflash|mtp|draft)|-(?!00001)\d{5}-of-\d{5}", RegexOptions.IgnoreCase);

    public List<ModelFile> All() =>
        [.. options.ModelFolders.Append(options.DownloadFolder).Select(f => Path.GetFullPath(Environment.ExpandEnvironmentVariables(f), Options.UserFolder)).Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists)
            .SelectMany(f => Directory.EnumerateFiles(f, "*.gguf", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            .Where(IsModel).Select(f => new ModelFile(f)).Where(m => m.IsComplete).DistinctBy(m => m.Name, StringComparer.OrdinalIgnoreCase).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)];

    /// <summary>Finds a model by its number in the list, or by a part of its name.</summary>
    public ModelFile? Find(string wanted)
    {
        var all = All();
        if (File.Exists(wanted) && wanted.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)) return new(Path.GetFullPath(wanted));
        if (int.TryParse(wanted, out var number)) return number >= 1 && number <= all.Count ? all[number - 1] : null;
        return all.FirstOrDefault(m => m.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)) ?? all.FirstOrDefault(m => m.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase));
    }
}
