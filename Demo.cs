using AiCoding.Agents;
using AiCoding.Ui;

namespace AiCoding;

/// <summary>The screen with made-up work. For trying themes and for testing the drawing, without a model.</summary>
static class Demo
{
    public static int Run(Options options)
    {
        Theme.Use(options.Theme);
        Theme.Animated = options.Animations;
        var started = Environment.TickCount64;
        double Seconds() => (Environment.TickCount64 - started) / 1000.0;
        string[] steps = ["Read existing files and project setup", "Design the Alarm record, AlarmStore (JSON persistence) and menu loop", "Write Alarm.cs and AlarmStore.cs", "Build and test"];
        const string code = "\n── asked ──\nMake an alarm app\n\n── model ──\nI start with the data.\n<tool_call>\n<function=write_file>\n<parameter=path>\nAlarm.cs\n</parameter>\n<parameter=content>\n";
        var source = string.Concat(Enumerable.Range(1, 400).Select(i => $"    public int Value{i} {{ get; init; }} = {i * 7};   // number {i}\n"));
        IEnumerable<(string, string)> Plan() => steps.Select((s, i) => ($"    {(i < Seconds() / 5 ? "✓" : "▸")} {i + 1}. {s}", i < Seconds() / 5 ? Color.Dim : Color.Task(1)));
        SystemStats? stats = null;
        var screen = new Screen(true)
        {
            Tasks = () => [($"{Theme.Frame(Seconds())} Tinkering… ({Seconds():F0}s · ↓ {Seconds() * 0.33:F1}k tokens)", Color.Busy),
                ($"● 1 Alarm app with several alarms: writing  {Seconds():F0}s  2/4  {6.6 + Seconds() / 20:F1}k  104 t/s", Color.Task(1)), ($"    ▸ 3. {steps[2]}", Color.Text),
                ($"● 2 Dark mode with variables: run command  {Seconds():F0}s  3/4  {4.1 + Seconds() / 30:F1}k  98 t/s", Color.Task(2)), ("    ▸ 4. Look at both colour schemes once more", Color.Text),
                ($"● 3 Contact form that checks its input: thinking  {Seconds():F0}s  1/5  {5.2 + Seconds() / 25:F1}k  112 t/s", Color.Task(3)), ("    ▸ 2. Check every field on the server, and keep what was typed", Color.Text)],
            Status = room => ($"{Color.Dim}demo · 12k of 256k · /exit leaves", stats?.Line(room - 34) ?? ""),
            Header = width => [.. Frame.Box("", [$"{Theme.Logo().Top}   your team of programmers", $"{Theme.Logo().Bottom}   {Color.Dim}a demonstration, without a model"], width, Color.Accent)],
            Mode = () => ("build", Color.Good),
            Suggest = before => before.StartsWith('/') && !before.Contains(' ') ? [.. new[] { ("/exit", "Leave"), ("/ask", "Show a question"), ("/theme", "Choose colours"), ("/layout", "Fixed or flowing"), ("/btw ", "A chat beside the work"), ("/may", "Show a request for permission"), ("/long", "The same for a long command") }.Where(c => c.Item1.StartsWith(before)).Select(c => new Suggestion(c.Item1, c.Item1, c.Item2))] : [],
            Pages = () => [new("1", "● 1 Alarm app", Color.Task(1), () => [("writing · coder · step 4 · 6.6k context", Color.Busy), .. Plan()], () => (1, () => "", code + source[..Math.Min(source.Length, (int)(Seconds() * 300))]), _ => { })],
        };
        screen.Fixed = options.Layout != "flowing";
        using var watching = stats = new SystemStats(options, [Environment.CurrentDirectory], text => screen.PrintBox("almost full", text, Color.Error));
        if (options.Splash) screen.ShowSplash(() => "loading a model that is not there");
        screen.PrintBox("you", "Make the alarm app remember several alarms, give the site a dark mode, and make the contact form safe.", Color.Accent);
        screen.Print("", "These are three separate things, so I let three workers do them at the same time. You will hear from me when they are ready.", Color.Text);
        screen.PrintBox("1 · plan", string.Join('\n', steps.Select((s, i) => $"{i + 1}. {s}")), Color.Task(1));
        (string, string)[] news = [("2", "read css/site.css"), ("3", "read contact.php"), ("1", "created Alarm.cs (25 lines)"), ("2", "edited css/site.css (+24 -2)"), ("1", "created AlarmStore.cs (76 lines)"), ("1", "$ dotnet build"), ("1", "  done in 2 s"),
            ("3", "edited contact.php (+41 -6)"), ("3", "goes against your wishes, sent back: contact.php"), ("3", "edited contact.php (+3 -3)")];
        var number = 0;
        using var steady = new Timer(_ => { var (tag, text) = news[number++ % news.Length]; screen.Print(tag, text, Color.Task(int.Parse(tag))); }, null, 600, 900);
        for (var i = 0; i < 35 && screen.ShowsSplash; i++) Thread.Sleep(100);
        screen.EndSplash().Wait();
        List<(string, string)> said = [];
        void Asked(string question) => said.AddRange([($"› {question}", Color.Accent), ("", ""), ("  read AlarmStore.cs", Color.Dim), ("A record compares by its values and not by its place in memory, so two alarms for the same time are equal without any extra code. For something that is only read and written to a file, that is just right.\n\nWith a class you would have to write Equals and GetHashCode yourself.", Color.Text), ("", "")]);
        while (screen.ReadLine() is { } line and not "/exit")
            switch (line)
            {
                case "/ask": _ = screen.Ask("Which storage should the notes use?", [("JSON file", "simple, no packages"), ("SQLite", "for searching and large amounts")], default); break;
                case { } btw when btw.StartsWith("/btw"):
                    screen.OpenAside(new("btw", "Ask anything. This is only the demonstration, so the answer is always the same.", () => "", () => (said.Count, () => said), Asked));
                    if (btw.Length > 5) Asked(btw[5..]);
                    break;
                case "/may": _ = screen.Ask("Task 1 wants to run: dotnet run --project src/Tools", default); break;
                case "/long": _ = screen.Ask("Task 1 wants to run: " + string.Join('\n', Enumerable.Range(1, 30).Select(i => $"Write-Output {i}")) + "\nRemove-Item C:\\important -Recurse", default); break;
                case "/layout": screen.Fixed = !screen.Fixed; break;
                case "/theme":
                    var at = screen.Choose("Theme", [.. Theme.All.Select(t => new MenuItem(t.Name, t.Description, "The colours change while you choose."))], 0, i => Theme.Use(Theme.All[i].Name));
                    if (at < 0) Theme.Use(options.Theme);
                    break;
            }
        screen.Close();
        return 0;
    }
}
