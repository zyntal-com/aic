using AiCoding;
using AiCoding.Ui;

// aic [folder]                       start in this or another project folder
// aic --resume, or -c                go on with the last conversation in the folder
// aic -p "request" [--auto|--plan]   do one thing and stop (exit code 1 when something failed)
// aic --model name                   start with another model
// aic --bench [name,name]            compare models with small programming tasks (--only "csv,cart": some of the tasks)
// aic --needle [tokens]              test whether the model still finds a detail in a very full context
// aic --models                       list the models
// aic --update, --version            install the newest version, show this one
// aic --demo                         show the screen with made-up work, without loading a model
string? Value(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[i + 1] : null;
bool Has(string name) => args.Contains(name);

if (Has("--version")) { Console.WriteLine(Updater.Version); return 0; }
if (Has("--update"))
    try
    {
        if (await Updater.Check() is not { } version) { Console.WriteLine($"aic {Updater.Version} is the newest version."); return 0; }
        await Updater.Install(version, Console.WriteLine);
        return 0;
    }
    catch (Exception e) when (e is HttpRequestException or IOException or InvalidOperationException or OperationCanceledException or UnauthorizedAccessException or InvalidDataException) { Console.Error.WriteLine(e.Message); return 2; }

if (Has("--help") || Has("-h"))
{
    Console.WriteLine("""
        aic [folder]                       start in this folder, or in another one
        aic --resume (or -c)               go on with the last conversation in the folder
        aic -p "request" [--auto|--plan]   do one thing and stop
        aic --model name                   start with another model
        aic --models                       list the models on this PC
        aic --bench [name,name]            compare models with small programming tasks
        aic --needle [tokens]              test the memory of the model in a full context
        aic --demo                         show the screen with made-up work, without a model
        aic --update                       install the newest version
        aic --version                      show the version
        """);
    return 0;
}

try
{
    var options = Options.Load();
    if (Value("--model") is { } model) options.UseForNow(model);
    if (options.Problem != "" && Value("-p") != null) Console.Error.WriteLine(options.Problem);
    string[] withValue = ["-p", "--model", "--bench", "--needle", "--only"];
    // After --resume comes the name of a conversation, or nothing: then a folder there is the folder to start in.
    var resume = Value("--resume") is { } named && !Directory.Exists(named) ? named : null;
    var folder = args.Where((a, i) => !a.StartsWith('-') && (i == 0 || !withValue.Contains(args[i - 1]) && !(args[i - 1] == "--resume" && a == resume))).FirstOrDefault() ?? Environment.CurrentDirectory;
    if (!Directory.Exists(folder)) { Console.Error.WriteLine($"There is no folder {folder}."); return 2; }

    var moved = DataFolders.MoveFromTemp(options);
    if (Has("--demo")) return Demo.Run(options);
    if (Has("--models")) { App.PrintModels(options); return 0; }
    if (Has("--bench")) return await Bench.Compare(options, Value("--bench"), Value("--only"));
    if (Has("--needle")) return await Bench.Needle(options, int.TryParse(Value("--needle"), out var tokens) ? tokens : 240000);

    using var app = new App(options, folder, interactive: Value("-p") == null) { News = moved };
    return Value("-p") is { } request ? await app.RunOnce(request, Has("--auto"), Has("--plan")) : await app.Run(Has("--resume") || Has("-c"), resume);
}
catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException or LLama.Exceptions.RuntimeError or LLama.Exceptions.LoadWeightsFailedException)
{
    Console.Error.WriteLine($"{Color.Off}{e.Message}");
    return 2;
}
