using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AiCoding.Agents;
using AiCoding.Engine;
using AiCoding.Memory;
using AiCoding.Ui;

namespace AiCoding;

/// <summary>Compares models on this PC: small programming tasks, all four at the same time, judged by running the result.</summary>
static class Bench
{
    public record Result(int Passed, int Of, double Seconds, double Speed, double VramGb, int Context, bool Thinking)
    {
        public string Describe() => $"{Passed}/{Of} tasks in {Seconds:F0} s, {VramGb:F1} GB with {Context / 1024}k";
    }

    static string ResultsFile => Path.Combine(Options.UserFolder, "bench-results.json");
    public static Dictionary<string, Result> Results()
    {
        try { return File.Exists(ResultsFile) ? JsonSerializer.Deserialize<Dictionary<string, Result>>(File.ReadAllText(ResultsFile)) ?? [] : []; }
        catch (JsonException) { return []; }
    }

    /// <param name="Files">What the worker finds.</param>
    /// <param name="Judge">Files that are added afterwards, and the command that must succeed.</param>
    record Challenge(string Name, string Request, Dictionary<string, string> Files, Dictionary<string, string> Judge, string Command);

    const string Project = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <OutputType>Exe</OutputType>
            <TargetFramework>net11.0</TargetFramework>
            <Nullable>enable</Nullable>
            <ImplicitUsings>enable</ImplicitUsings>
          </PropertyGroup>
        </Project>
        """;

    static readonly Challenge[] Challenges =
    [
        new("C#: new class", "Add a file IntervalSet.cs with a public sealed class IntervalSet (no namespace). It holds half-open integer ranges [from, to). Methods: void Add(int from, int to), which merges ranges that overlap or touch; void Remove(int from, int to), which may split a range; bool Contains(int value); and the property IReadOnlyList<(int From, int To)> Ranges, sorted. Add and Remove throw an ArgumentException when from >= to. Make sure the project builds.",
            new() { ["App.csproj"] = Project, ["Program.cs"] = "Console.WriteLine(\"Hello\");\n" },
            new() { ["Program.cs"] = """
                var s = new IntervalSet();
                s.Add(1, 3); s.Add(5, 8); s.Add(3, 5); Check("touching ranges merge", s.Ranges is [(1, 8)]);
                s.Remove(4, 6); Check("a range is split", s.Ranges is [(1, 4), (6, 8)]);
                Check("half open", s.Contains(1) && !s.Contains(4) && s.Contains(6) && !s.Contains(8));
                s.Add(-5, -2); s.Add(-10, 20); Check("swallows", s.Ranges is [(-10, 20)]);
                s.Remove(-100, 100); Check("empty", s.Ranges.Count == 0);
                try { s.Add(2, 2); Check("throws", false); } catch (ArgumentException) { }
                static void Check(string what, bool ok) { if (!ok) { Console.WriteLine("Wrong: " + what); Environment.Exit(1); } }
                """ }, "dotnet run"),
        new("JavaScript: find bugs", "Customers complain about cart.js: sometimes the total is wrong, and removing an item sometimes removes a different one. Find the mistakes and fix them. The functions must keep their names and parameters. Adding an item that is already in the cart adds to its quantity. Prices are in whole cents, and a discount is rounded to whole cents.",
            new() { ["cart.js"] = """
                export function createCart() { return { items: [], discount: 0 }; }

                export function addItem(cart, id, price, quantity = 1) {
                  const existing = cart.items.find(i => i.id = id);
                  if (existing) existing.quantity = quantity;
                  else cart.items.push({ id, price, quantity });
                }

                export function removeItem(cart, id) {
                  const index = cart.items.findIndex(i => i.id === id);
                  cart.items.splice(index, 1);
                }

                // discount is a percentage from 0 to 100
                export function total(cart) {
                  const sum = cart.items.reduce((acc, i) => acc + i.price * i.quantity);
                  return sum - sum * cart.discount;
                }

                """, ["package.json"] = "{ \"name\": \"cart\", \"type\": \"module\", \"private\": true }\n" },
            new() { ["judge.mjs"] = """
                import assert from 'node:assert';
                import { createCart, addItem, removeItem, total } from './cart.js';
                const c = createCart();
                assert.equal(total(c), 0);
                addItem(c, 'a', 250); addItem(c, 'b', 100, 3); addItem(c, 'a', 250, 2);
                assert.equal(total(c), 1050);
                removeItem(c, 'zzz'); assert.equal(c.items.length, 2);
                removeItem(c, 'a'); assert.equal(total(c), 300);
                c.discount = 10; assert.equal(total(c), 270);
                addItem(c, 'x', 33); c.discount = 50; assert.ok(Number.isInteger(total(c)));
                """ }, "node judge.mjs"),
        new("PowerShell: script", "Write Get-Duplicates.ps1 with a mandatory parameter -Path. It finds files with identical content below that folder and outputs one object per group, with the properties Hash, Count and Files (an array of full paths). Files without a duplicate are left out. Empty files are ignored. It must work in Windows PowerShell 5.1.",
            [],
            new() { ["judge.ps1"] = """
                $d = New-Item -ItemType Directory -Force (Join-Path $PSScriptRoot 'data [1]\sub')
                $p = Join-Path $PSScriptRoot 'data [1]'
                [IO.File]::WriteAllText("$p\a.txt", 'same'); [IO.File]::WriteAllText("$p\sub\b.txt", 'same'); [IO.File]::WriteAllText("$p\c.txt", 'other')
                [IO.File]::WriteAllText("$p\e1.txt", ''); [IO.File]::WriteAllText("$p\e2.txt", '')
                $r = @(& "$PSScriptRoot\Get-Duplicates.ps1" -Path $p)
                if ($r.Count -ne 1 -or $r[0].Count -ne 2 -or @($r[0].Files).Count -ne 2) { 'Wrong result'; $r | Format-List; exit 1 }
                """ }, "powershell -NoProfile -ExecutionPolicy Bypass -File judge.ps1"),
        new("C#: change existing code", "The report must also be available as CSV. Add a class CsvReport that implements IReport like TextReport does, with the header line Name,Amount and one line per entry. Quote fields according to RFC 4180 when needed, write amounts with a point as the decimal sign and two decimals in every culture, and separate lines with \\r\\n, without one after the last line. Do not change the existing behaviour.",
            new()
            {
                ["App.csproj"] = Project, ["Program.cs"] = "Console.WriteLine(new TextReport().Write([new(\"Rent\", 1200m)]));\n",
                ["Reports/IReport.cs"] = "public record Entry(string Name, decimal Amount);\n\npublic interface IReport\n{\n    string Write(IReadOnlyList<Entry> entries);\n}\n",
                ["Reports/TextReport.cs"] = "public sealed class TextReport : IReport\n{\n    public string Write(IReadOnlyList<Entry> entries) =>\n        string.Join(Environment.NewLine, entries.Select(e => $\"{e.Name}: {e.Amount}\"));\n}\n",
            },
            new() { ["Program.cs"] = """
                System.Globalization.CultureInfo.CurrentCulture = new("da-DK");
                IReport r = new CsvReport();
                var text = r.Write([new("Rent", 1200m), new("Food, \"good\"", 3.456m), new("a\nb", -1.5m)]);
                var ok = text == "Name,Amount\r\nRent,1200.00\r\n\"Food, \"\"good\"\"\",3.46\r\n\"a\nb\",-1.50" && r.Write([]) == "Name,Amount";
                if (!ok) { Console.WriteLine(text); Environment.Exit(1); }
                """ }, "dotnet run"),
    ];

    public static async Task<int> Compare(Options options, string? names)
    {
        var models = new Models(options);
        var chosen = names == null ? models.All() : [.. names.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(n => models.Find(n) ?? throw new ArgumentException($"No model matches \"{n}\"."))];
        var results = Results();
        // Not the result of the model itself, which the list of models shows.
        string Key(ModelFile file) => options.InNormalMemory == 0 ? file.Name : $"{file.Name}, {options.InNormalMemory}% in normal memory";
        foreach (var file in chosen)
        {
            Console.WriteLine($"\n{file.Name}");
            try { results[Key(file)] = await Test(file, options); }
            catch (Exception e) when (e is not OutOfMemoryException) { Console.WriteLine($"  does not work: {e.Message}"); continue; }
            Files.WriteSafely(ResultsFile, JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"  {results[Key(file)].Describe()}, {results[Key(file)].Speed:F0} tokens per second in total");
        }
        return 0;
    }

    static async Task<Result> Test(ModelFile file, Options options)
    {
        using var engine = new ModelEngine(file, options, Team.LanesFor(options));
        Console.WriteLine($"  {engine.VramGb:F1} GB of graphics memory with {engine.ContextSize / 1024}k of context, on {engine.Device}");
        foreach (var warning in App.Warnings(engine, options)) Console.WriteLine($"  Note: {warning}");
        var root = Path.Combine(Path.GetTempPath(), $"aic-bench-{Guid.NewGuid():N}");
        var clock = Stopwatch.StartNew();
        var free = new SemaphoreSlim(options.ParallelTasks);
        var lanes = new System.Collections.Concurrent.ConcurrentBag<Lane>(Enumerable.Range(1, options.ParallelTasks).Select(i => engine[i]));
        var before = engine.Written;
        try
        {
            var passed = await Task.WhenAll(Challenges.Select(async (challenge, i) =>
            {
                await free.WaitAsync();
                lanes.TryTake(out var lane);
                try { return await Solve(challenge, Path.Combine(root, $"{i}"), engine, lane!, options); }
                finally { await engine.Clear(lane!); lanes.Add(lane!); free.Release(); }
            }));
            return new(passed.Count(p => p), passed.Length, clock.Elapsed.TotalSeconds, (engine.Written - before) / clock.Elapsed.TotalSeconds, engine.VramGb, engine.ContextSize, options.ThinkingBudget("coder", null) > 0);
        }
        finally { try { Directory.Delete(root, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* still in use; temporary anyway */ } }
    }

    static async Task<bool> Solve(Challenge challenge, string folder, ModelEngine engine, Lane lane, Options options)
    {
        Put(challenge.Files);
        var workspace = new Workspace(folder);
        var library = new Library(workspace);
        // Nobody is watching, so only harmless commands and running the program itself are possible.
        var careful = new Options { AllowedCommands = ["dotnet run", "node"], Checks = options.Checks };
        var box = new Toolbox(new FileSession(workspace), new Permissions(careful, (_, _) => Task.FromResult(Answer.No), canAsk: false), careful, library, new LongTermMemory(workspace, withUser: false), new StyleGuide(workspace, withUser: false), new Git(workspace), new Changelog(workspace, careful), new CodeMap(workspace, careful), null, challenge.Name, _ => { });
        var role = library.Find("roles", "coder")?.Text ?? "You are a programmer.";
        var activity = new Agents.Activity();
        var checkedItself = false;
        var agent = new Agent(engine, lane, $"{role}\n\nYou work on Windows, in the folder {folder}.\n\n{string.Join("\n\n", library.PracticesIn(challenge.Request).Select(p => p.Text))}\n\n# The project\n{workspace.Overview()}", [.. box.Reading(), .. box.Working()], activity)
        {
            Thinking = options.ThinkingBudget("coder", null) > 0, ThinkingBudget = options.ThinkingBudget("coder", null), MaxSteps = options.MaxSteps, Assignment = challenge.Request,
            BeforeFinish = _ => { box.CleanUp(); return !options.SelfCheck || checkedItself || (checkedItself = true) == false ? null
                : $"Before you finish, check your own work like a strict colleague. The assignment was:\n\n{challenge.Request}\n\nThese are the files as they are now:\n{box.Results()}\nCompare them with the assignment point by point, and follow the code with ordinary and unusual inputs. Repair what is wrong and test again. When all is well, give your final report."; },
        };
        var clock = Stopwatch.StartNew();
        var problem = "";
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(6));
            // What counts is the result, also when it did not find the end by itself.
            try { await agent.Run(challenge.Request, limit.Token); } catch (InvalidOperationException e) { Console.WriteLine($"          {challenge.Name}: {e.Message.Split('\n')[0]}"); }
            box.CleanUp();
            Put(challenge.Judge);
            var (code, output) = await Shell.Run(challenge.Command, folder, 120, CancellationToken.None);
            if (code != 0) problem = Shell.Shorten(output, 400);
        }
        catch (Exception e) { problem = e is OperationCanceledException ? "took more than 6 minutes" : e.Message; }
        var logs = Directory.CreateDirectory(Path.Combine(Options.UserFolder, "logs", "bench")).FullName;
        File.WriteAllText(Path.Combine(logs, $"{engine.File.Name} - {string.Concat(challenge.Name.Where(c => char.IsLetterOrDigit(c) || c == ' '))}.txt"), agent.Log + "\n" + problem);
        Console.WriteLine($"  {(problem == "" ? "passed" : "FAILED")}  {challenge.Name}, {clock.Elapsed.TotalSeconds:F0} s, {activity.Steps} steps{(problem == "" ? "" : "\n          " + problem.ReplaceLineEndings("\n          "))}");
        return problem == "";

        void Put(Dictionary<string, string> files)
        {
            Directory.CreateDirectory(folder);
            foreach (var (name, text) in files)
            {
                var path = Path.Combine(folder, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, text);
            }
        }
    }

    /// <summary>Fills the context with code, hides three facts in it and asks for them. Shows whether a large context is real or only a number.</summary>
    public static async Task<int> Needle(Options options, int tokens)
    {
        var file = new Models(options).Find(options.Model) ?? throw new ArgumentException($"No model matches \"{options.Model}\".");
        using var engine = new ModelEngine(file, options, Team.LanesFor(options));
        foreach (var warning in App.Warnings(engine, options)) Console.WriteLine($"Note: {warning}");
        tokens = Math.Min(tokens, engine.ContextSize - 10000);
        var needles = new[] { ("the retry limit of the invoice importer", "InvoiceImporter", "RetryLimit", 7341), ("the port of the legacy printer bridge", "PrinterBridge", "Port", 48217), ("the batch size of the night export", "NightExport", "BatchSize", 1963) };
        var text = new StringBuilder();
        var random = new Random(1);
        var (used, step, next) = (0, 0, 0);
        while (used < tokens || next < needles.Length)
        {
            var part = new StringBuilder();
            for (var i = 0; i < 5; i++)
                part.Append($"// Module{++step}.cs\npublic sealed class Module{step}\n{{\n    public const int Limit{random.Next(1000)} = {random.Next(100000)};\n    public int Compute(int x) => x * {random.Next(2, 99)} + {random.Next(999)};\n}}\n\n");
            // At 5, 50 and 90 percent.
            if (next < needles.Length && used >= tokens * (next switch { 0 => 0.05, 1 => 0.5, _ => 0.9 }))
                part.Append($"// {needles[next].Item2}.cs\npublic static class {needles[next].Item2}\n{{\n    public const int {needles[next].Item3} = {needles[next++].Item4};\n}}\n\n");
            used += engine.Count(part.ToString());
            text.Append(part);
        }
        var lane = engine[0];
        engine.Append(lane, [.. engine.Format.System("You answer questions about source code.", [], false),
            .. engine.Format.User($"{text}\n\nQuestions about the code above: {string.Join("; ", needles.Select((n, i) => $"{i + 1}. what is {n.Item1}"))}? Answer with the three numbers first. After that, describe in about 200 words what kind of code this is.", false)]);
        Console.WriteLine($"{file.Name}: reading {lane.Length} tokens, {engine.VramGb:F1} GB of graphics memory...");
        var clock = Stopwatch.StartNew();
        var first = 0.0;
        var work = engine.Generate(lane, 300, _ => { if (first == 0) first = clock.Elapsed.TotalSeconds; return true; }, CancellationToken.None, 0.1f);
        for (var (before, at) = (0, 0.0); await Task.WhenAny(work, Task.Delay(10000)) != work && first == 0;)
        {
            var read = lane.Length - lane.Unread;
            Console.WriteLine($"  {clock.Elapsed.TotalSeconds,4:F0} s: {read} read, {(read - before) / (clock.Elapsed.TotalSeconds - at):F0} per second");
            (before, at) = (read, clock.Elapsed.TotalSeconds);
        }
        var answer = await work;
        var found = needles.Count(n => answer.Text.Contains($"{n.Item4}"));
        Console.WriteLine($"Read in {first:F0} s ({lane.Length / Math.Max(first, 0.1):F0} tokens per second), then wrote {answer.Tokens / Math.Max(answer.Seconds, 0.01):F0} per second.\nAnswer: {answer.Text.Trim()}\nFound {found} of {needles.Length}.");
        return found == needles.Length ? 0 : 1;
    }
}
