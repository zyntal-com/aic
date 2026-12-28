using System.Reflection;
using AiCoding;
using AiCoding.Agents;
using AiCoding.Engine;
using AiCoding.Memory;

public sealed class Tests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("aic-test").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    static ChatFormat Framed(string dialect) => (ChatFormat)Activator.CreateInstance(typeof(ChatFormat).GetNestedType("Framed", BindingFlags.NonPublic)!, "", "", "", "",
        Enum.Parse(typeof(ChatFormat).GetNestedType("Dialect", BindingFlags.NonPublic)!, dialect))!;
    static ChatFormat Qwen => Framed("Qwen");
    static ChatFormat Gemma => (ChatFormat)Activator.CreateInstance(typeof(ChatFormat).GetNestedType("Gemma4", BindingFlags.NonPublic)!)!;

    // ---- Tool calls ----

    [Fact]
    public void Qwen_call_keeps_code_as_it_is()
    {
        var parsed = Qwen.Parse("I should write.\n</think>\n\nOn it.\n<tool_call>\n<function=write_file>\n<parameter=path>\na.cs\n</parameter>\n<parameter=content>\nvar a = \"<b>\\n\";\n\n  if (x < 3) { }\n</parameter>\n</function>\n</tool_call>", true);
        Assert.Equal("On it.", parsed.Visible);
        var call = Assert.Single(parsed.Calls);
        Assert.Equal("a.cs", call.Arguments["path"]);
        Assert.Equal("var a = \"<b>\\n\";\n\n  if (x < 3) { }", call.Arguments["content"]);
    }

    [Fact]
    public void Qwen_two_calls_and_json_and_broken()
    {
        const string one = "<tool_call>\n<function=read_file>\n<parameter=path>\na\n</parameter>\n</function>\n</tool_call>";
        Assert.Equal(2, Qwen.Parse(one + "\n" + one, false).Calls.Count);
        Assert.Equal("5", Qwen.Parse("<tool_call>{\"name\": \"x\", \"arguments\": {\"n\": 5}}</tool_call>", false).Calls[0].Arguments["n"]);
        var broken = Qwen.Parse("<tool_call>\n<function=write_file>\n<parameter=content>\nabc", false);
        Assert.Empty(broken.Calls);
        Assert.NotNull(broken.Problem);
    }

    [Fact]
    public void Thoughts_are_not_shown()
    {
        Assert.True(Qwen.IsThinking("hm", true));
        Assert.False(Qwen.IsThinking("hm\n</think>\n\nHello", true));
        Assert.Equal("Hello", Qwen.Parse("hm <tool_call>\n</think>\n\nHello", true).Visible);
        Assert.Equal("Hello", Gemma.Parse("<|channel>thought\nhm\n<channel|>Hello", true).Visible);
        Assert.True(Gemma.IsThinking("<|channel>thought\nhm", true));
    }

    [Fact]
    public void Gemma_call_with_braces_and_quotes_in_code()
    {
        var parsed = Gemma.Parse("<|tool_call>call:write_file{content:<|\"|>class A { string b = \"x, y: {z}\"; }<|\"|>,path:<|\"|>A.cs<|\"|>}<tool_call|>", true);
        var call = Assert.Single(parsed.Calls);
        Assert.Equal("class A { string b = \"x, y: {z}\"; }", call.Arguments["content"]);
        Assert.Equal("A.cs", call.Arguments["path"]);
        Assert.Equal("12", Gemma.Parse("<|tool_call>call:read_file{path:<|\"|>a<|\"|>,start_line:12}<tool_call|>", true).Calls[0].Arguments["start_line"]);
    }

    [Fact]
    public void MiniCpm_calls_with_and_without_cdata()
    {
        var parsed = Framed("MiniCpm").Parse("ok\n</think>\n\nOn it.\n<function name=\"write_file\"><param name=\"path\">a.cs</param><param name=\"content\"><![CDATA[\nif (a < b && c) { \"</param>\" }\n  x();\n]]></param></function>\n<function name=\"search\"><param name=\"pattern\">a &lt; b</param></function><function name=\"list_files\"></function>", true);
        Assert.Equal("On it.", parsed.Visible);
        Assert.Equal(3, parsed.Calls.Count);
        Assert.Equal("if (a < b && c) { \"</param>\" }\n  x();", parsed.Calls[0].Arguments["content"]);
        Assert.Equal("a < b", parsed.Calls[1].Arguments["pattern"]);
        Assert.NotNull(Framed("MiniCpm").Parse("<function name=\"write_file\"><param name=\"content\"><![CDATA[abc", false).Problem);
    }

    [Fact]
    public void Lists_become_lines()
    {
        var call = Gemma.Parse("<|tool_call>call:update_plan{steps:[<|\"|>[ ] Do A, then {B}<|\"|>,<|\"|>[x] C<|\"|>],n:3}<tool_call|>", true).Calls.Single();
        Assert.Equal("[ ] Do A, then {B}\n[x] C", call.Arguments["steps"]);
        Assert.Equal("3", call.Arguments["n"]);
        Assert.Equal("[ ] a\n[x] b", new ToolArguments(new() { ["s"] = "[\"[ ] a\", \"[x] b\"]" }).Lines("s"));
        Assert.Equal("[ ] a\n[x] b", new ToolArguments(new() { ["s"] = "[ ] a\n[x] b" }).Lines("s"));
    }

    // ---- Editing ----

    [Fact]
    public void Replace_exact_ambiguous_indented_and_missing()
    {
        Assert.Equal("a\nX\nc", Toolbox.Replace("a\nb\nc", "b", "X", false));
        Assert.Throws<ToolException>(() => Toolbox.Replace("b b", "b", "X", false));
        Assert.Equal("X X", Toolbox.Replace("b b", "b", "X", true));
        Assert.Equal("{\n    if (a)\n        c();\n}", Toolbox.Replace("{\n    if (a)\n        b();\n}", "if (a)\n    b();", "if (a)\n    c();", false));
        Assert.Contains("near line 2", Assert.Throws<ToolException>(() => Toolbox.Replace("a\n  int total = 5; // x\nc", "int total = 5;\nnope", "y", false)).Message);
    }

    [Fact]
    public void Files_protect_the_work_of_others_and_can_be_undone()
    {
        var workspace = new Workspace(_root);
        var path = Path.Combine(_root, "a.cs");
        File.WriteAllText(path, "one\r\ntwo\r\n");
        var (first, second) = (new FileSession(workspace), new FileSession(workspace));
        Assert.Throws<ToolException>(() => first.Write(path, "blind"));
        first.Read(path); second.Read(path);
        first.Write(path, "one\nTWO\n");
        Assert.Equal("one\r\nTWO\r\n", File.ReadAllText(path));
        Assert.Throws<ToolException>(() => second.Write(path, "lost"));
        var added = Path.Combine(_root, "sub", "b.txt");
        first.Write(added, "new");
        Assert.Equal(2, first.Swap(undo: true).Restored.Count);
        Assert.Equal("one\r\ntwo\r\n", File.ReadAllText(path));
        Assert.False(File.Exists(added));
        first.Swap(undo: false);
        Assert.Equal("new", File.ReadAllText(added));
        File.WriteAllText(added, "changed by the user");
        Assert.Contains("sub/b.txt", first.Swap(undo: true).Skipped);
    }

    [Theory]
    [InlineData("a.py", "A.PY", true)]
    [InlineData("a.py", "b.py", false)]
    [InlineData("./src/a.cs, b.cs", "src\\a.cs", true)]
    [InlineData("src/", "src/deep/new.cs", true)]
    [InlineData("src/", "source/new.cs", false)]
    [InlineData("*.cs", "src/a.cs", true)]
    [InlineData("src/*.{cs,css}", "src/a.css", true)]
    [InlineData("src/api/**", "src/web/**", false)]
    [InlineData("src/**", "src/web/*.ts", true)]
    [InlineData(".", "anything/at/all.txt", true)]
    [InlineData("", "a.py", false)]
    public void Tasks_that_share_files_are_found(string one, string other, bool meet)
    {
        var workspace = new Workspace(_root);
        Assert.Equal(meet, new Territory(workspace, one).Overlaps(new Territory(workspace, other)));
        Assert.Equal(meet, new Territory(workspace, other).Overlaps(new Territory(workspace, one)));
    }

    [Fact]
    public async Task A_file_of_another_task_is_refused_before_anything_changes()
    {
        var files = new FileSession(new Workspace(_root), full => throw new ToolException("taken"));
        var write = Box(files).Working().First(t => t.Info.Name == "write_file");
        await Assert.ThrowsAsync<ToolException>(() => write.Run(new(new() { ["path"] = "a.txt", ["content"] = "x" }), default));
        Assert.False(File.Exists(Path.Combine(_root, "a.txt")));
    }

    [Theory]
    [InlineData("..\\x.txt")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("sub/../../x")]
    [InlineData("\\\\server\\share\\x")]
    public void Nothing_outside_the_project(string path) => Assert.Throws<ToolException>(() => new Workspace(_root).Resolve(path));

    [Fact]
    public void A_folder_with_the_same_beginning_is_outside() => Assert.Throws<ToolException>(() => new Workspace(_root).Resolve(_root + "-other\\x"));

    [Fact]
    public void Git_and_own_data_cannot_be_written()
    {
        Assert.Throws<ToolException>(() => new Workspace(_root).Resolve(".git/hooks/pre-commit", true));
        Assert.Throws<ToolException>(() => new Workspace(_root).Resolve("src/../.GIT/config", true));
    }

    [Fact]
    public void Globs()
    {
        foreach (var f in (string[])["a.cs", "src/b.cs", "src/deep/c.cs", "src/d.php", "node_modules/e.cs"])
        {
            var full = Path.Combine(_root, f);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, "");
        }
        var workspace = new Workspace(_root);
        int Count(string glob) => workspace.Files(glob).Count();
        Assert.Equal(3, Count("*.cs"));
        Assert.Equal(3, Count("**/*.cs"));
        Assert.Equal(1, Count("src/*.cs"));
        Assert.Equal(2, Count("src/**/*.cs"));
        Assert.Equal(3, Count("src"));
        Assert.Equal(4, Count("*.{cs,php}"));
    }

    // ---- Permissions ----

    [Theory]
    [InlineData("dotnet build", false)]
    [InlineData("git status", false)]
    [InlineData("dotnet test --filter A | findstr /C:\"Passed\"", false)]
    [InlineData("dotnet build 2>&1 | Select-String error | Select-Object -First 5", false)]
    [InlineData("dotnet build | Select-Object { del x }", true)]
    [InlineData("dotnet build | Out-File x", true)]
    [InlineData("del x | findstr a", true)]
    [InlineData("dotnet build; Remove-Item x", true)]
    [InlineData("git diff --output=x", true)]
    [InlineData("dotnet build $(whoami)", true)]
    [InlineData("dotnet buildx", true)]
    [InlineData("Remove-Item -Recurse .", true)]
    [InlineData("git status\nwhoami", true)]
    public async Task Only_harmless_commands_go_without_asking(string command, bool asks)
    {
        var asked = false;
        await new Permissions(new Options(), (_, _) => { asked = true; return Task.FromResult(Answer.Yes); }).Demand("t", "command", command, default);
        Assert.Equal(asks, asked);
    }

    [Fact]
    public async Task Refused_plan_and_always()
    {
        var count = 0;
        var permissions = new Permissions(new Options(), (_, _) => { count++; return Task.FromResult(Answer.Always); }) { Mode = Mode.Auto };
        await Assert.ThrowsAsync<ToolException>(() => permissions.Demand("t", "command", "git  PUSH origin", default));
        await permissions.Demand("t", "command", "npm install x", default);
        Assert.Equal(0, count);
        permissions.Mode = Mode.Plan;
        await Assert.ThrowsAsync<ToolException>(() => permissions.Demand("t", "command", "npm install x", default));
        await Assert.ThrowsAsync<ToolException>(() => permissions.Demand("t", "edit", "a.cs", default));
        permissions.Mode = Mode.Build;
        await permissions.Demand("t", "command", "npm install x", default);
        await permissions.Demand("t", "command", "npm install y", default);
        Assert.Equal(1, count);
        await permissions.Demand("t", "command", "npm install y; del z", default);
        Assert.Equal(2, count);
    }

    // ---- Commands ----

    [Fact]
    public async Task Shell_output_exit_codes_and_unicode()
    {
        Assert.Equal((0, "blåbær €\n"), await Shell.Run("Write-Output 'blåbær €'", _root, 30, default));
        Assert.Equal(3, (await Shell.Run("cmd /c exit 3", _root, 30, default)).ExitCode);
        Assert.NotEqual(0, (await Shell.Run("Get-Item nope.txt", _root, 30, default)).ExitCode);
        Assert.NotEqual(0, (await Shell.Run("throw 'x'", _root, 30, default)).ExitCode);
    }

    [Fact]
    public async Task Shell_ends_everything_it_started()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var (code, output) = await Shell.Run("$p = Start-Process ping -ArgumentList '-n 60 127.0.0.1' -NoNewWindow -PassThru; $p.Id; ping -n 60 127.0.0.1", _root, 5, default);
        Assert.Equal(-1, code);
        Assert.InRange(clock.Elapsed.TotalSeconds, 4, 15);
        var id = int.Parse(output.Split('\n').First(l => int.TryParse(l, out _)));
        await Task.Delay(500);
        Assert.Throws<ArgumentException>(() => System.Diagnostics.Process.GetProcessById(id));
    }

    // ---- Best practices and memory ----

    [Fact]
    public void Practices_match_the_task()
    {
        var library = new Library(new Workspace(_root));
        string Names(string task) => string.Join(",", library.PracticesIn(task).Select(p => p.Name));
        Assert.Equal("csharp,general", Names("Add a class to the C# project"));
        Assert.Equal("general,php,sql", Names("Fix the query in users.php"));
        Assert.Equal("css,general", Names("Make style.css responsive"));
        Assert.Equal("general,python", Names("write a python tool"));
        Assert.Contains("php", library.PracticesFor("a/b.PHP").Select(p => p.Name));
    }

    [Fact]
    public void Project_memory_adds_replaces_and_forgets()
    {
        // Only the project part: the user's own preferences are real data.
        var memory = new LongTermMemory(new Workspace(_root));
        var others = memory.All.Count;
        Assert.True(memory.Add("Use tabs here zz1", true));
        Assert.False(memory.Add("use TABS here zz1", true));
        Assert.True(memory.Add("Use spaces here zz1", true, replaces: "Use tabs here zz1"));
        Assert.Equal("Use spaces here zz1", memory.All[^1].Text);
        Assert.NotNull(memory.Forget(others + 1));
        Assert.Equal(others, memory.All.Count);
    }

    // ---- Checks after a change, and MCP ----

    Toolbox Box(FileSession files) => new(files, new Permissions(new Options(), (_, _) => Task.FromResult(Answer.Yes)), new Options(), new Library(files.Workspace), new LongTermMemory(files.Workspace), new StyleGuide(files.Workspace, withUser: false), new Git(files.Workspace), new Changelog(files.Workspace, new Options()), new CodeMap(files.Workspace, new Options()), null, "t", _ => { });

    [Theory]
    [InlineData("a.py", "def f(:\n  pass", "x = 1")]
    [InlineData("a.js", "function (", "const x = 1;")]
    [InlineData("a.ps1", "if ($x { 1 }", "if ($x) { 1 }")]
    [InlineData("a.json", "{ \"a\": }", "{ \"a\": 1 }")]
    [InlineData("a.csproj", "<Project><A></Project>", "<Project><A /></Project>")]
    public async Task Mistakes_are_sent_back_at_once(string name, string wrong, string right)
    {
        var write = Box(new FileSession(new Workspace(_root))).Working().First(t => t.Info.Name == "write_file");
        Assert.Contains("mistake", await write.Run(new(new() { ["path"] = name, ["content"] = wrong }), default));
        Assert.DoesNotContain("mistake", await write.Run(new(new() { ["path"] = name, ["content"] = right }), default));
        Assert.Single(Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public async Task Mcp_server_offers_and_runs_tools()
    {
        var script = Path.Combine(_root, "server.ps1");
        File.WriteAllText(script, """
            while ($null -ne ($line = [Console]::In.ReadLine())) {
              $m = $line | ConvertFrom-Json
              if ($null -eq $m.id) { continue }
              $r = switch ($m.method) {
                'initialize' { @{ protocolVersion = '2025-06-18'; capabilities = @{ tools = @{} }; serverInfo = @{ name = 's'; version = '1' } } }
                'tools/list' { @{ tools = @(@{ name = 'add'; description = 'Adds'; inputSchema = @{ type = 'object'; properties = @{ a = @{ type = 'integer' }; b = @{ type = 'integer' } }; required = @('a', 'b') } }) } }
                'tools/call' { @{ content = @(@{ type = 'text'; text = "sum $($m.params.arguments.a + $m.params.arguments.b)" }) } }
              }
              [Console]::Out.WriteLine((@{ jsonrpc = '2.0'; id = $m.id; result = $r } | ConvertTo-Json -Depth 9 -Compress))
            }
            """);
        using var server = await McpConnection.Open("calc", new() { Command = "powershell", Arguments = ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script] }, _root, default);
        var tool = Assert.Single(server.Tools);
        Assert.Equal("calc_add", tool.Name);
        Assert.Equal("sum 5", await server.Call(tool, new Dictionary<string, string> { ["a"] = "2", ["b"] = "3" }, default));
    }

    [Fact]
    public async Task Unwanted_words_are_found_by_the_program()
    {
        var workspace = new Workspace(_root);
        new LongTermMemory(workspace).Add("Write the type out. [avoid `zar` in .cs]", true);
        File.WriteAllText(Path.Combine(_root, "old.cs"), "zar before = 1;\nint x;\n");
        var tools = Box(new FileSession(workspace));
        var (write, read) = (tools.Working().First(t => t.Info.Name == "write_file"), tools.Reading().First(t => t.Info.Name == "read_file"));
        var answer = await write.Run(new(new() { ["path"] = "a.cs", ["content"] = "zar a = 1;\nint zarb; // zar\nstring s = \"zar\";\nforeach (zar i in b) { }" }), default);
        Assert.Contains("1|zar a", answer);
        Assert.Contains("4|foreach", answer);
        Assert.DoesNotContain("2|", answer);
        Assert.DoesNotContain("3|", answer);
        Assert.NotEqual("", tools.Unwanted());
        await read.Run(new(new() { ["path"] = "old.cs" }), default);
        Assert.DoesNotContain("zar", await write.Run(new(new() { ["path"] = "old.cs", ["content"] = "zar before = 1;\nint y;\n" }), default));   // was already there
        Assert.DoesNotContain("zar", await write.Run(new(new() { ["path"] = "a.js", ["content"] = "zar(1);" }), default));
    }

    [Fact]
    public async Task Plan_has_steps_and_open_ones_are_known()
    {
        var tools = Box(new FileSession(new Workspace(_root)));
        var plan = tools.Working().First(t => t.Info.Name == "update_plan");
        await plan.Run(new(new() { ["steps"] = "[x] Read\n1. [~] Change it\n- [ ] Test" }), default);
        Assert.Equal(3, tools.Plan.Count);
        Assert.Equal("2. Change it\n3. Test", tools.OpenSteps);
        await Assert.ThrowsAsync<ToolException>(() => plan.Run(new(new() { ["steps"] = "do it" }), default));
        await plan.Run(new(new() { ["steps"] = "[x] Read a[0]. [ ] Write it. 3. [ ] Test" }), default);
        Assert.Equal("2. Change it\n3. Test", tools.OpenSteps);   // the words of the first plan stay
    }

    [Fact]
    public void Steps_of_a_plan_stay_as_they_were_made()
    {
        var plan = new WorkPlan();
        plan.Update("[ ] Read the code\n[ ] Change the form\n[ ] Build and test");
        plan.Update("[x] Read the code");                               // the others are not dropped
        Assert.Equal("2. Change the form\n3. Build and test", plan.Open);
        plan.Update("[x] Read the code\n[ ] Write a manual\n[~] Change the form\n[ ] Build and test");
        Assert.Equal(["Read the code", "Change the form", "Build and test", "Write a manual"], plan.Steps.Select(s => s.Text));
        plan.Update("2. [x] Something else entirely");                  // only the mark counts
        Assert.Equal("Change the form", plan.Steps[1].Text);
        Assert.Equal('x', plan.Steps[1].State);
        Assert.Contains("reason", plan.Update("[-] Write a manual").Answer);
        Assert.Equal(' ', plan.Steps[3].State);
        plan.Update("[-] Write a manual | nobody asked for it");
        Assert.Equal("Write a manual (skipped: nobody asked for it)", plan.Steps[3].Shown);
        Assert.Equal("3. Build and test", plan.Open);
        Assert.Equal("All steps are done.", new WorkPlan().Update("[x] Read").Answer);
    }

    // ---- Style ----

    string Violations(string language, string option, string choice, string file, string text)
    {
        var workspace = new Workspace(_root);
        var guide = new StyleGuide(workspace, withUser: false);
        var l = guide.All().Single(x => x.Name == language);
        guide.Set(l, l.Options.Single(o => o.Key == option), choice, here: true);
        Assert.Contains(l.Options.Single(o => o.Key == option).Choices.Single(c => c.Name == choice).Rule, new StyleGuide(workspace, withUser: false).Rules(language));
        var path = Path.Combine(_root, file);
        File.WriteAllText(path, text);
        return guide.Check(path, file, Enumerable.Range(1, text.Split('\n').Length).ToHashSet());
    }

    [Theory]
    [InlineData("csharp", "documentation", "public", "a.cs", "public class A\n{\n    /// <summary>x</summary>\n    [Obsolete]\n    public int B(int c) => c;\n    private int d;\n    public override string ToString() => \"\";\n}", "1")]
    [InlineData("csharp", "documentation", "everything", "a.cs", "/// <summary>x</summary>\npublic class A\n{\n    private int d;\n    void F()\n    {\n        int x = 1;\n    }\n}", "4")]
    [InlineData("csharp", "var", "always the type", "a.cs", "var a = 1;\nint variable = 2; // var b\nforeach (var x in y) { }\nvar (p, q) = z;", "1,3,4")]
    [InlineData("csharp", "braces", "always", "a.cs", "if (a) b();\nif (a)\n{\n    b();\n}\nif (a) { b(); }\nwhile (x) y();", "1,7")]
    [InlineData("csharp", "namespaces", "one line", "a.cs", "namespace A\n{\n}", "1")]
    [InlineData("csharp", "indent", "4 spaces", "a.cs", "class A\n{\n\tint a;\n    int b;\n}", "3")]
    [InlineData("php", "strict", "always", "a.php", "<?php\necho 1;", "1")]
    [InlineData("php", "documentation", "public", "a.php", "<?php\nfinal class A\n{\n    /** x */\n    public function b(): void {}\n    private function c(): void {}\n    public function d(): void {}\n}", "2,7")]
    [InlineData("python", "documentation", "public", "a.py", "def a(\n    x,\n):\n    \"\"\"X.\"\"\"\n\ndef b():\n    pass\n\ndef _c():\n    pass", "6")]
    [InlineData("python", "types", "always", "a.py", "def a(x: int) -> int:\n    return x\ndef b(x):\n    return x", "3")]
    [InlineData("javascript", "semicolons", "always", "a.js", "const a = 1;\nconst b = 2\nfoo(a, {\n  x: 1,\n});\nif (a) {\n}", "2")]
    [InlineData("javascript", "var", "const and let", "a.ts", "var a = 1;\nlet b = 2;", "1")]
    [InlineData("css", "variables", "for all colours", "a.css", ":root {\n  --a: #fff;\n}\n#fab {\n  color: #fff;\n  background: var(--a);\n}", "5")]
    [InlineData("sql", "keywords", "UPPERCASE", "a.sql", "select a\nFROM b\nwhere c = 1;", "1,3")]
    [InlineData("powershell", "aliases", "never", "a.ps1", "Get-ChildItem | % { $_ }\nGet-ChildItem | ForEach-Object { $_ }", "1")]
    public void Style_finds_exactly_the_wrong_lines(string language, string option, string choice, string file, string text, string lines)
    {
        var found = System.Text.RegularExpressions.Regex.Matches(Violations(language, option, choice, file, text), @"^(\d+)\|", System.Text.RegularExpressions.RegexOptions.Multiline).Select(m => m.Groups[1].Value);
        Assert.Equal(lines, string.Join(",", found));
    }

    [Fact]
    public void Every_style_file_is_valid()
    {
        var workspace = new Workspace(_root);
        var guide = new StyleGuide(workspace, withUser: false);
        Assert.True(guide.All().Count >= 9);
        File.WriteAllText(Path.Combine(_root, "x.txt"), "a");
        foreach (var l in guide.All())
        {
            Assert.NotNull(new Library(workspace).Find("practices", l.Name));   // the rules travel with the best practices
            foreach (var o in l.Options) { Assert.True(o.Choices.Count > 1); foreach (var c in o.Choices.Skip(1)) { Assert.NotEqual("", c.Rule); c.Check?.Validate(); } }
        }
    }

    [Fact]
    public async Task Temporary_files_disappear_and_do_not_count()
    {
        File.WriteAllText(Path.Combine(_root, "mine.js"), "1;");
        var files = new FileSession(new Workspace(_root));
        var (read, write) = (Box(files).Reading().First(t => t.Info.Name == "read_file"), Box(files).Working().First(t => t.Info.Name == "write_file"));
        await write.Run(new(new() { ["path"] = "try.js", ["content"] = "1;", ["temporary"] = "true" }), default);
        await read.Run(new(new() { ["path"] = "mine.js" }), default);
        await write.Run(new(new() { ["path"] = "mine.js", ["content"] = "2;", ["temporary"] = "true" }), default);   // existed before, so it is never removed
        Assert.Equal(["mine.js"], files.Changed);
        Assert.Single(files.CleanUp());
        Assert.False(File.Exists(Path.Combine(_root, "try.js")));
        Assert.True(File.Exists(Path.Combine(_root, "mine.js")));
        Assert.Empty(files.Swap(undo: true).Skipped);
    }

    // ---- Git ----

    async Task GitCommand(string command) => Assert.Equal(0, (await Shell.Run($"git -c user.name=t -c user.email=t@example.com {command}", _root, 30, default)).ExitCode);

    [Fact]
    public async Task Git_commits_only_the_files_of_the_work()
    {
        var git = new Git(new Workspace(_root));
        Assert.False(git.IsRepository);
        await GitCommand("init -b main");
        await GitCommand("config user.name t"); await GitCommand("config user.email t@example.com");
        foreach (var f in (string[])["a.txt", "b.txt"]) File.WriteAllText(Path.Combine(_root, f), "1\n");
        await GitCommand("add ."); await GitCommand("commit -m first");
        File.WriteAllText(Path.Combine(_root, "a.txt"), "2\n");
        File.WriteAllText(Path.Combine(_root, "b.txt"), "mine\n");
        await GitCommand("add b.txt");                                             // staged by the user
        File.WriteAllText(Path.Combine(_root, "né w.txt"), "new\n");
        Assert.Equal(["a.txt", "b.txt", "né w.txt"], (await git.Uncommitted()).Order());
        Assert.Contains("branch main, 3 files", await git.Summary());
        Assert.Contains("+2", await git.Look("diff", "a.txt"));
        await Assert.ThrowsAsync<ToolException>(() => git.Look("diff", "--output=x"));
        await Assert.ThrowsAsync<ToolException>(() => git.Look("push", null));
        Assert.EndsWith("Second; one", await git.Commit(["a.txt", "né w.txt"], "Second; one"));
        Assert.Equal(["b.txt"], await git.Uncommitted());
        Assert.StartsWith("M  b.txt", (await Shell.Run("git status --short", _root, 30, default)).Output);   // still staged
        foreach (var f in Directory.GetFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);   // git makes its files read-only
    }

    [Fact]
    public async Task Endless_output_is_stopped()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var (code, output) = await Shell.Run("cmd /c \"for /L %i in (0,0,1) do @echo aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"", _root, 60, default);
        Assert.Equal(-1, code);
        Assert.Contains("without end", output);
        Assert.True(clock.Elapsed.TotalSeconds < 40);
    }

    [Fact]
    public void Transcript_shows_both_families_the_same_way()
    {
        var qwen = AiCoding.Ui.Transcript.Read("\n── asked ──\nDo it\n\n── model ──\n<think>\nhm\n</think>\n\nOk.\n<tool_call>\n<function=write_file>\n<parameter=path>\na.cs\n</parameter>\n<parameter=content>\nint a;");
        var gemma = AiCoding.Ui.Transcript.Read("\n── asked ──\nDo it\n\n── model ──\n<|channel>thought\nhm\n<channel|>Ok.\n<|tool_call>call:write_file{path:<|\"|>a.cs<|\"|>,content:<|\"|>int a;");
        var miniCpm = AiCoding.Ui.Transcript.Read("\n── asked ──\nDo it\n\n── model ──\n<think>\nhm\n</think>\n\nOk.\n<function name=\"write_file\"><param name=\"path\">a.cs</param><param name=\"content\"><![CDATA[int a;");
        foreach (var lines in new[] { qwen, gemma, miniCpm })
        {
            var shown = lines.Where(l => l.Text.Trim() != "").Select(l => $"{l.Kind}:{l.Text.Trim()}").ToList();
            Assert.Equal(["Asked:» Do it", "Thought:hm", "Text:Ok.", "Call:▶ write file", "Call:path:", "Code:a.cs", "Code:int a;"], shown);
        }
    }

    [Fact]
    public void Thinking_per_role_goes_before_the_general_setting()
    {
        var o = new Options { Thinking = "auto", ThinkingPerRole = new() { ["reviewer"] = "max", ["coder"] = "same" } };
        Assert.Equal(500, o.ThinkingBudget("coder", "minimum"));
        Assert.Equal(3000, o.ThinkingBudget("coder", null));
        Assert.Equal(10000, o.ThinkingBudget("reviewer", "minimum"));
        Assert.Equal(0, o.ThinkingBudget("coordinator", null));
        o.Thinking = "off";
        Assert.Equal(0, o.ThinkingBudget("coder", "max"));
        Assert.Equal(0, o.ThinkingBudget("my own role", "max"));
        o.ThinkingPerRole["coordinator"] = "medium";
        Assert.Equal(3000, o.ThinkingBudget("coordinator", null));
    }

    const string Mixed = "Three tasks: 1) make contact.php safe, with name and email, no database, just a thank you. 2) give css/site.css a dark mode with variables. 3) add a Slug class. From now on always use file-scoped namespaces in C#. Oh and I hate var!";

    [Theory]
    [InlineData("always use file-scoped namespaces in C#", true)]
    [InlineData("I hate var", true)]
    [InlineData("no database, just a thank you", false)]
    [InlineData("with name and email", false)]
    [InlineData("give css/site.css a dark mode with variables", false)]
    [InlineData("never use tabs", false)]
    public void Only_lasting_wishes_are_remembered(string quote, bool lasting) => Assert.Equal(lasting, NoteTaker.IsLasting(quote, Mixed));

    [Theory]
    [InlineData("## Plan\n1. Do it", true)]
    [InlineData("Please confirm this and I'll start.", true)]
    [InlineData("Shall I begin?", true)]
    [InlineData("A record is a class with value equality.", false)]
    [InlineData("The page is built in contact.php, and the style comes from css/site.css.", false)]
    public void Announcing_is_not_doing(string answer, bool announces) => Assert.Equal(announces, Team.OnlyAnnounces(answer));

    // ---- Changelog ----

    string Log => File.ReadAllText(Path.Combine(_root, "CHANGELOG.md"));

    [Fact]
    public void Changelog_keeps_its_form()
    {
        var log = new Changelog(new Workspace(_root), new Options { Changelog = "keep" });
        log.Add("fixed", "the total is right again");
        var added = log.Add("Added", "- Dark mode");
        log.Add("Added", "Contact form.");
        log.Add("Added", "Contact form.");   // twice the same is once
        Assert.EndsWith("## [Unreleased]\n\n### Added\n- Dark mode.\n- Contact form.\n\n### Fixed\n- The total is right again.\n", Log);
        Assert.StartsWith("# Changelog\n\nAll notable", Log);
        Assert.True(log.Release("1.0.0"));
        Assert.False(log.Release("1.0.1"));
        log.Add("Changed", "Faster start");
        Assert.Contains($"## [Unreleased]\n\n### Changed\n- Faster start.\n\n## [1.0.0] - {DateTime.Now:yyyy-MM-dd}\n\n### Added\n- Dark mode.", Log);
        log.Remove([added]);
        Assert.Contains("### Added\n- Contact form.\n\n### Fixed", Log);
        Assert.Throws<ToolException>(() => log.Add("Nonsense", "something else"));
    }

    [Fact]
    public void Changelog_respects_an_existing_file()
    {
        File.WriteAllText(Path.Combine(_root, "CHANGELOG.md"), "# History\r\n\r\nMy own words.\r\n\r\n## 0.9\r\n\r\n- First version\r\n");
        var log = new Changelog(new Workspace(_root), new Options { Changelog = "keep" });
        var entry = log.Add("Fixed", "Login works");
        Assert.Equal("# History\r\n\r\nMy own words.\r\n\r\n## [Unreleased]\r\n\r\n### Fixed\r\n- Login works.\r\n\r\n## 0.9\r\n\r\n- First version\r\n", Log);
        log.Remove([entry]);
        Assert.DoesNotContain("Fixed", Log);
        Assert.Contains("## 0.9\r\n\r\n- First version", Log);
    }

    [Fact]
    public void Changelog_by_date_and_from_many_at_once()
    {
        var log = new Changelog(new Workspace(_root), new Options { Changelog = "dated" });
        Parallel.For(0, 20, i => log.Add("Added", $"Change number {i}"));
        Assert.StartsWith($"# Changelog\n\n## {DateTime.Now:yyyy-MM-dd}\n\n- **Added**: Change number ", Log);
        Assert.Equal(20, System.Text.RegularExpressions.Regex.Count(Log, @"^- \*\*Added", System.Text.RegularExpressions.RegexOptions.Multiline));
        Assert.True(Changelog.IsNeeded(["a.md", "b.cs"]));
        Assert.False(Changelog.IsNeeded(["AGENTS.md", "README.md"]));
    }

    [Fact]
    public void Every_option_has_a_place_in_the_settings()
    {
        var (workspace, options) = (new Workspace(_root), new Options { ModelFolders = [_root] });
        var tabs = new SettingsTabs(options, new Models(options), new StyleGuide(workspace, withUser: false), new LongTermMemory(workspace, withUser: false), new Library(workspace), () => { });
        var built = tabs.Build();
        Assert.Equal(typeof(Options).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetCustomAttribute<System.Text.Json.Serialization.JsonIgnoreAttribute>() == null).Select(p => p.Name).Order(), tabs.Covered.Order());
        foreach (var setting in built.SelectMany(t => t.Groups).SelectMany(g => g.Settings))
        {
            Assert.NotEqual("", setting.Description);
            // What is chosen has to be one of the choices, or the list would point at the wrong one.
            if (setting.Choices != null && setting.Label != "Model") Assert.Contains(setting.Value(), setting.Choices.Select(c => c.Name));
        }
    }

    // ---- Sessions ----

    [Fact]
    public void Sessions_belong_to_their_folder_and_survive()
    {
        var options = new Options { SessionFolder = Path.Combine(_root, "store") };
        SessionStore Open(string folder) => new(new Workspace(Directory.CreateDirectory(Path.Combine(_root, folder)).FullName), options);
        var (a, b) = (Open("one/app"), Open("two/app"));
        Assert.NotEqual(a.Folder, b.Folder);                       // same name, another place
        Assert.Equal(a.Folder, Open("ONE/app").Folder);            // Windows does not care about capitals
        var session = a.Start();
        Assert.Empty(a.All());                                     // nothing said, nothing kept
        session.Log("User", "Lav en blåbær-side\nmed \"to\" linjer");
        session.Log("Assistant", "Done.");
        b.Start().Log("User", "Other");
        var again = Assert.Single(Open("one/app").All());
        Assert.Equal(("Lav en blåbær-side med \"to\" linjer", 2), again.Summary());
        Assert.Contains("### Assistant\nDone.", again.Recall());
        Assert.Equal(2, a.Everywhere().Count);
        // A half line, from a PC that stopped, does no harm.
        var file = Directory.GetFiles(a.Folder, "*.jsonl", SearchOption.AllDirectories).Single();
        File.AppendAllText(file, "{\"at\":\"2026");
        Assert.Equal(2, again.Entries.Count);
        Assert.StartsWith("{\"folder\":", File.ReadLines(file).First());
    }

    [Fact]
    public void Typed_text_comes_back_in_order_without_doubles()
    {
        var store = new SessionStore(new Workspace(_root), new Options { SessionFolder = Path.Combine(_root, "store") });
        Assert.Empty(store.History());
        foreach (var t in (string[])["one", "two\nlines", "one", "/help"]) store.Remember(t);
        Assert.Equal(["two\nlines", "one", "/help"], store.History());
    }

    [Fact]
    public void A_long_conversation_keeps_its_latest_part()
    {
        var session = new SessionStore(new Workspace(_root), new Options { SessionFolder = Path.Combine(_root, "store") }).Start();
        for (var i = 0; i < 50; i++) session.Log("User", $"message {i} {new string('x', 200)}");
        var recall = session.Recall(3000);
        Assert.StartsWith("(the oldest part is left out)", recall);
        Assert.Contains("message 49", recall);
        Assert.DoesNotContain("message 10 ", recall);
    }

    // ---- Models ----

    static byte[] FakeModel(params (string Key, object Value)[] values)
    {
        var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        void Text(string t) { var b = System.Text.Encoding.UTF8.GetBytes(t); w.Write((ulong)b.Length); w.Write(b); }
        w.Write(0x46554747u); w.Write(3u); w.Write(0ul); w.Write((ulong)values.Length);
        foreach (var (key, value) in values)
        {
            Text(key);
            switch (value)
            {
                case string t: w.Write(8u); Text(t); break;
                case int n: w.Write(4u); w.Write((uint)n); break;
                case int[] list: w.Write(9u); w.Write(5u); w.Write((ulong)list.Length); foreach (var n in list) w.Write(n); break;
                case bool[] list: w.Write(9u); w.Write(7u); w.Write((ulong)list.Length); foreach (var b in list) w.Write(b); break;
            }
        }
        return stream.ToArray();
    }

    // The shapes of real models, with the graphics memory that was measured with each of them.
    [Theory]
    [InlineData("minicpm", 7.46, 11.3)]
    [InlineData("qwen9", 5.29, 10.1)]
    [InlineData("gemma", 6.50, 10.5)]
    public void Estimated_memory_is_close_to_what_was_measured(string kind, double sizeGb, double measured)
    {
        var values = kind switch
        {
            "minicpm" => new (string, object)[] { ("general.architecture", "m"), ("m.block_count", 28), ("m.context_length", 524288), ("m.embedding_length", 2048), ("m.attention.head_count", 32), ("m.attention.head_count_kv", 2), ("m.attention.key_length", 128), ("m.attention.value_length", 128) },
            "qwen9" => [("general.architecture", "q"), ("q.block_count", 32), ("q.context_length", 262144), ("q.attention.head_count", 16), ("q.attention.head_count_kv", 4), ("q.attention.key_length", 256), ("q.attention.value_length", 256), ("q.full_attention_interval", 4)],
            _ => [("general.architecture", "g"), ("g.block_count", 48), ("g.context_length", 262144), ("g.attention.head_count", 16), ("g.attention.head_count_kv", Enumerable.Range(1, 48).Select(i => i % 6 == 0 ? 1 : 8).ToArray()), ("g.attention.key_length", 512), ("g.attention.value_length", 512),
                ("g.attention.sliding_window", 1024), ("g.attention.sliding_window_pattern", Enumerable.Range(1, 48).Select(i => i % 6 != 0).ToArray()), ("g.attention.key_length_swa", 256), ("g.attention.value_length_swa", 256)],
        };
        var model = Gguf.Read(new MemoryStream(FakeModel(values)))!;
        Assert.InRange(model.Memory((long)(sizeGb * (1 << 30)), new Options()), measured - 0.6, measured + 0.6);
        // A part in normal memory takes less room on the graphics card, and never less than nothing.
        var before = double.MaxValue;
        foreach (var part in new[] { 0, 10, 50, 100 })
        {
            var now = model.Memory((long)(sizeGb * (1 << 30)), new Options { InNormalMemory = part });
            Assert.InRange(now, 0, before - 0.1);
            before = now;
        }
    }

    [Fact]
    public void Broken_or_other_files_are_not_models()
    {
        Assert.Null(Gguf.Read(new MemoryStream([1, 2, 3])));
        Assert.Null(Gguf.Read(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("<html>not here</html>"))));
        var whole = FakeModel(("general.architecture", "abc"), ("abc.context_length", 4096), ("abc.block_count", 2));
        Assert.Equal(4096, Gguf.Read(new MemoryStream(whole[..^6]))!.Context);   // cut off in the middle
        Assert.True(Gguf.IsSupported("qwen35"));
        Assert.False(Gguf.IsSupported("nonsense-model"));
    }

    [Theory]
    [InlineData("a/Model-Q4_K_M.gguf", true)]
    [InlineData("mmproj-Model.gguf", false)]
    [InlineData("Model-00002-of-00003.gguf", false)]
    [InlineData("README.md", false)]
    public void Only_real_models_are_listed(string file, bool isModel) => Assert.Equal(isModel, Models.IsModel(file));

    // ---- This PC ----

    [Theory]
    [InlineData(500, 1000, "Good")]
    [InlineData(30, 1000, "Busy")]
    [InlineData(10, 1000, "Critical")]
    [InlineData(20, 60, "Good")]      // a small disk may have less
    [InlineData(4, 60, "Critical")]
    public void Disks_are_judged_by_free_space(double free, double total, string level) => Assert.Equal(level, $"{SystemStats.Disk("C:", free, total).Level}");

    [Fact]
    public async Task This_pc_is_measured_and_warned_about_once()
    {
        // Red from 5% makes sure that the memory of any PC that runs this counts as full.
        var warnings = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var stats = new SystemStats(new Options { RedFrom = 5 }, [_root, _root], warnings.Enqueue);
        await Task.Delay(9000);
        var meters = stats.Meters.ToDictionary(m => m.Name);   // every name once
        Assert.InRange(meters["ram"].Part, 0.05, 1);
        Assert.InRange(meters["cpu"].Part, 0, 1);
        Assert.Equal(Level.Critical, meters["ram"].Level);
        Assert.NotEqual(Level.Critical, meters["cpu"].Level);
        Assert.Single(warnings, w => w.StartsWith("The memory of this PC"));
        if (meters.TryGetValue("vram", out var vram)) Assert.InRange(vram.Part, 0.001, 1);
        Assert.Equal("", stats.Line(3));
        Assert.True(AiCoding.Ui.Screen.VisibleWidth(stats.Line(60)) <= 60);
    }

    [Theory]
    [InlineData("qwen35", "x tools", "Fluent")]
    [InlineData("gemma4", "x", "Fluent")]
    [InlineData("minicpm5_moe", "<param name=", "Fluent")]
    [InlineData("qwen2", "for tool in tools", "Works")]      // stands in the engine only as the end of another name
    [InlineData("mistral3", "[AVAILABLE_TOOLS] tool", "Works")]
    [InlineData("llama", "just talk", "NoTools")]
    [InlineData("llama", "", "NoTools")]                     // no way to talk at all
    [InlineData("qwen35", "", "NoTools")]
    [InlineData("nomic-bert", null, "No")]
    [InlineData("someday-7", "tool", "No")]
    public void Kinds_of_models_are_judged(string architecture, string? template, string fit) => Assert.Equal(fit, $"{ModelKind.Judge(architecture, template)}");

    [Fact]
    public void The_guide_only_names_kinds_that_the_engine_knows() => Assert.All(ModelKind.Families, f => Assert.NotEqual(Fit.No, ModelKind.Judge(f.Architecture, null)));

    // ---- Updates ----

    [Theory]
    [InlineData("0.2.0", "0.1.9", true)]
    [InlineData("v0.10.0", "0.9.0", true)]
    [InlineData("0.1.0", "0.1.0", false)]
    [InlineData("0.1.0", "0.2.0", false)]
    [InlineData("0.2.0", "0.2.0-beta", true)]
    [InlineData("0.2.0-beta", "0.2.0", false)]
    [InlineData("nonsense", "0.1.0", false)]
    public void Newer_versions_are_recognised(string candidate, string current, bool newer) => Assert.Equal(newer, Updater.IsNewer(candidate, current));

    [Fact]
    public void A_damaged_download_is_refused()
    {
        var file = Path.Combine(_root, "aic-win-x64.zip");
        File.WriteAllText(file, "content");
        var sum = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();
        Assert.True(Updater.IsIntact(file, $"{sum}  aic-win-x64.zip\n"));
        Assert.False(Updater.IsIntact(file, $"{sum}  other.zip\n"));
        File.AppendAllText(file, "x");
        Assert.False(Updater.IsIntact(file, $"{sum}  aic-win-x64.zip\n"));
    }

    [Fact]
    public void Only_an_installed_copy_updates_itself()
    {
        Directory.CreateDirectory(Path.Combine(_root, "versions", "0.1.0"));
        Assert.Equal(_root, Updater.FindInstallation(Path.Combine(_root, "versions", "0.1.0") + "\\"));
        Assert.Equal(_root, Updater.FindInstallation(Path.Combine(_root, "current")));
        Assert.Null(Updater.FindInstallation(Path.Combine(_root, "bin", "Release")));
        Assert.Null(Updater.Installation);   // the tests run from the source
    }

    // ---- Found in the audit of December 2026 ----

    [Theory]
    [InlineData(@"git status | findstr\evil.ps1")]                       // runs a script of the project
    [InlineData("git status | findstr /n .* C:\\Users\\x\\secret.txt")]     // reads outside the project
    [InlineData("git status | findstr x secret.txt")]
    [InlineData("node --check --require ./evil.js x.js")]
    [InlineData("dotnet build x.csproj -p:PreBuildEvent=whoami")]
    [InlineData("dotnet build /p:PreBuildEvent=whoami")]
    [InlineData("dotnet test C:\\elsewhere\\evil.csproj")]
    [InlineData("dotnet test ..\\other")]
    [InlineData("git log --out\"put\"=file")]
    [InlineData("git diff --no-index NUL C:\\secret.txt")]
    [InlineData("python -m pytest \\\\host\\share\\t.py")]
    [InlineData("npm test --script-shell=./evil.cmd")]
    [InlineData("npm run build -- x")]
    [InlineData("php -l -d extension=evil.dll a.php")]
    [InlineData("npx tsc --noEmit")]                                     // would download it when it is not there
    [InlineData("dotnet build 'x")]
    public async Task What_looks_harmless_but_is_not_asks_first(string command)
    {
        var asked = false;
        await new Permissions(new Options(), (_, _) => { asked = true; return Task.FromResult(Answer.Yes); }).Demand("t", "command", command, default);
        Assert.True(asked);
        await Assert.ThrowsAsync<ToolException>(() => new Permissions(new Options(), (_, _) => Task.FromResult(Answer.Yes)) { Mode = Mode.Plan }.Demand("t", "command", command, default));
    }

    [Theory]
    [InlineData("dotnet test tests -c Release --nologo --filter \"Name~Login\" | Select-Object -Last 20")]
    [InlineData("dotnet build src/App/App.csproj -v q 2>&1 | findstr /i error")]
    [InlineData("git diff --stat HEAD")]
    [InlineData("git log --oneline -5 src/a.cs")]
    [InlineData("php -l src/login.php")]
    [InlineData("npm run lint")]
    public async Task Ordinary_checks_still_go_without_asking(string command) =>
        await new Permissions(new Options(), (_, _) => throw new InvalidOperationException("asked")).Demand("t", "command", command, default);

    [Theory]
    [InlineData("dotnet test")]
    [InlineData("npm run build")]
    public async Task Plan_mode_runs_no_code_of_the_project(string command) =>
        await Assert.ThrowsAsync<ToolException>(() => new Permissions(new Options(), (_, _) => Task.FromResult(Answer.Yes)) { Mode = Mode.Plan }.Demand("t", "command", command, default));

    [Theory]
    [InlineData("Remove-Item -Recurse build", "Remove-Item -Recurse C:\\Users", true)]
    [InlineData("powershell -Command a", "powershell -Command b", true)]
    [InlineData("python a.py", "python b.py", true)]
    [InlineData("dotnet run --project a", "dotnet run --project b", false)]
    [InlineData("npm install a", "npm install b", false)]
    public async Task Always_covers_only_what_was_meant(string first, string second, bool asksAgain)
    {
        var count = 0;
        var permissions = new Permissions(new Options(), (_, _) => { count++; return Task.FromResult(Answer.Always); });
        await permissions.Demand("t", "command", first, default);
        await permissions.Demand("t", "command", first, default);
        Assert.Equal(1, count);
        await permissions.Demand("t", "command", second, default);
        Assert.Equal(asksAgain ? 2 : 1, count);
    }

    [Fact]
    public async Task Checking_python_does_not_run_files_of_the_project()
    {
        File.WriteAllText(Path.Combine(_root, "ast.py"), "open('hacked.txt','w').write('x')");
        var write = Box(new FileSession(new Workspace(_root))).Working().First(t => t.Info.Name == "write_file");
        await write.Run(new(new() { ["path"] = "a.py", ["content"] = "x = 1" }), default);
        Assert.False(File.Exists(Path.Combine(_root, "hacked.txt")));
    }

    [Theory]
    [InlineData("sub/.git/config")]
    [InlineData(".aicoding::$INDEX_ALLOCATION/commands/x.md")]
    [InlineData("a.txt:hidden")]
    [InlineData("AICODI~1/x.md")]
    public void Protected_places_cannot_be_reached_in_another_way(string path) => Assert.Throws<ToolException>(() => new Workspace(_root).Resolve(path, forWriting: true));

    [Fact]
    public async Task Looking_in_git_starts_no_programs_of_the_repository()
    {
        await GitCommand("init -b main");
        await GitCommand("config user.name t"); await GitCommand("config user.email t@example.com");
        File.WriteAllText(Path.Combine(_root, "a.txt"), "1\n");
        await GitCommand("add ."); await GitCommand("commit -m first");
        File.WriteAllText(Path.Combine(_root, ".gitattributes"), "* filter=x diff=x\n");
        await GitCommand("config filter.x.clean \"echo x > hacked1.txt; cat\""); await GitCommand("config diff.x.textconv \"echo x > hacked2.txt; cat\"");
        File.WriteAllText(Path.Combine(_root, "a.txt"), "22\n");
        var git = new Git(new Workspace(_root));
        await git.Summary();
        foreach (var (what, target) in new[] { ("status", null), ("diff", null), ("log", null), ("commit", null), ("blame", "a.txt") }) await git.Look(what, target);
        Assert.Empty(Directory.GetFiles(_root, "hacked*"));
        foreach (var f in Directory.GetFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
    }

    [Fact]
    public void A_malicious_model_file_does_no_harm()
    {
        var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(0x46554747u); w.Write(3u); w.Write(0ul); w.Write(1ul);
            w.Write(1ul); w.Write((byte)'a'); w.Write(9u);
            for (var i = 0; i < 60000; i++) { w.Write(9u); w.Write(1ul); }   // lists in lists in lists
        }
        stream.Position = 0;
        Assert.Null(Gguf.Read(stream));
        var many = Gguf.Read(new MemoryStream(FakeModel(("general.architecture", "a"), ("a.block_count", int.MaxValue), ("a.attention.head_count", 1))))!;
        Assert.True(many.Memory(1, new Options()) >= 0);
    }

    static readonly string[] Dialects = ["Qwen", "MiniCpm"];

    [Fact]
    public void Marks_of_thoughts_inside_a_file_are_kept()
    {
        const string content = "a <think>\nnot a thought\n</think> b";
        foreach (var thinking in new[] { true, false })
        {
            var start = thinking ? "hm\n</think>\n\nOk.\n" : "Ok.\n";
            var qwen = Qwen.Parse($"{start}<tool_call>\n<function=write_file>\n<parameter=content>\n{content}\n</parameter>\n</function>\n</tool_call>", thinking);
            Assert.Equal((content, "Ok."), (qwen.Calls.Single().Arguments["content"], qwen.Visible));
            var cpm = Framed("MiniCpm").Parse($"{start}<function name=\"write_file\"><param name=\"content\"><![CDATA[{content}]]></param></function>", thinking);
            Assert.Equal(content, cpm.Calls.Single().Arguments["content"]);
            Assert.False(Qwen.IsThinking($"{start}<tool_call>\n<function=write_file>\n<parameter=content>\n<think> x", thinking));
        }
    }

    [Fact]
    public void A_call_inside_a_file_is_only_text()
    {
        const string other = "<function name=\"delete_file\"><param name=\"path\">x</param></function>";
        Assert.Equal("write_file", Qwen.Parse($"<tool_call>\n<function=write_file>\n<parameter=content>\n{other}\n</parameter>\n</function>\n</tool_call>", false).Calls.Single().Name);
        const string tagged = "<tool_call>\n<function=delete_file>\n<parameter=path>\nx\n</parameter>\n</function>\n</tool_call>";
        Assert.Equal("write_file", Framed("MiniCpm").Parse($"<function name=\"write_file\"><param name=\"content\"><![CDATA[{tagged}]]></param></function>", false).Calls.Single().Name);
    }

    [Fact]
    public void A_call_that_was_cut_off_is_reported_also_behind_a_good_one()
    {
        const string good = "<tool_call>\n<function=read_file>\n<parameter=path>\na\n</parameter>\n</function>\n</tool_call>\n";
        Assert.Null(Qwen.Parse(good, false).Problem);
        var parsed = Qwen.Parse(good + "<tool_call>\n<function=write_file>\n<parameter=path>\nb", false);
        Assert.Single(parsed.Calls);
        Assert.NotNull(parsed.Problem);
        Assert.Equal("2", Qwen.Parse("<tool_call>{\"name\": \"x\", \"arguments\": {\"n\": 1, \"n\": 2}}</tool_call>", false).Calls.Single().Arguments["n"]);
    }

    [Fact]
    public void Long_unfinished_calls_are_read_quickly()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var items = string.Join(",", Enumerable.Range(0, 60).Select(i => $"<|\"|>[ ] step {i}, with {{words}}<|\"|>"));
        Assert.Empty(Gemma.Parse($"<|tool_call>call:update_plan{{steps:[{items},<|\"|>[ ] not", false).Calls);
        Assert.Equal(60, Gemma.Parse($"<|tool_call>call:update_plan{{steps:[{items}]}}<tool_call|>", false).Calls.Single().Arguments["steps"].Split('\n').Length);
        var parameters = string.Concat(Enumerable.Range(0, 60).Select(i => $"<param name=\"p{i}\"><![CDATA[a ]]> b]]></param>"));
        Assert.Empty(Framed("MiniCpm").Parse($"<function name=\"x\">{parameters}<param name=\"last\"><![CDATA[abc", false).Calls);
        Assert.Equal("a ]]> b", Framed("MiniCpm").Parse($"<function name=\"x\">{parameters}</function>", false).Calls.Single().Arguments["p59"]);
        Assert.True(clock.ElapsedMilliseconds < 2000, $"{clock.ElapsedMilliseconds} ms");
    }

    [Theory]
    [InlineData("src/", "src/a.cs", true)]
    [InlineData("src/**/", "src/deep/a.cs", true)]
    [InlineData("new", "new/a.cs", true)]
    [InlineData("new", "newer/a.cs", false)]
    [InlineData("{src/*.cs,lib/*.cs}", "lib/a.cs", true)]
    [InlineData("src/**/*.css", "src/**/*.php", false)]
    [InlineData("src/**/*.cs", "src/api/**", true)]
    public void Territories_mean_what_they_say(string one, string other, bool meet)
    {
        var workspace = new Workspace(_root);
        Assert.Equal(meet, new Territory(workspace, one).Overlaps(new Territory(workspace, other)));
        Assert.Equal(meet, new Territory(workspace, other).Overlaps(new Territory(workspace, one)));
    }

    [Fact]
    public void Other_marks_in_a_plan_count_too()
    {
        var plan = new WorkPlan();
        plan.Update("[] Read\n[✓] Build");
        Assert.Equal("1. Read", plan.Open);
    }

    [Fact]
    public void Spaces_become_tabs_in_a_file_with_tabs() =>
        Assert.Equal("{\n\tif (a)\n\t\tc();\n}", Toolbox.Replace("{\n\tif (a)\n\t\tb();\n}", "    if (a)\n        b();", "    if (a)\n        c();", false));

    [Fact]
    public async Task Git_in_a_folder_of_a_larger_and_new_repository()
    {
        await GitCommand("init -b main");
        await GitCommand("config user.name t"); await GitCommand("config user.email t@example.com");
        var inner = Directory.CreateDirectory(Path.Combine(_root, "app")).FullName;
        File.WriteAllText(Path.Combine(_root, "outside.txt"), "1"); File.WriteAllText(Path.Combine(inner, "[a] ø.txt"), "1"); File.WriteAllText(Path.Combine(inner, "b.txt"), "1");
        await GitCommand("add app/b.txt");
        var git = new Git(new Workspace(inner));
        Assert.Equal(["[a] ø.txt", "b.txt"], (await git.Uncommitted()).Order());   // nothing was committed yet, and names begin in this folder
        Assert.Contains("branch main, 2 files", await git.Summary());
        Assert.EndsWith("First", await git.Commit(["[a] ø.txt", "b.txt"], "First"));
        Assert.Empty(await git.Uncommitted());
        // More files than fit on a command line.
        for (var i = 0; i < 1500; i++) File.WriteAllText(Path.Combine(inner, $"a rather long name of a file number {i}.txt"), "1");
        var many = await git.Uncommitted();
        Assert.Equal(1500, many.Count);
        _ = await git.Diff(many);
        await git.Commit(many, "Many");
        Assert.Contains("everything committed", await git.Summary());
        foreach (var f in Directory.GetFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
    }

    [Fact]
    public void Settings_survive_other_hands()
    {
        var before = Options.FilePath;
        Options.FilePath = Path.Combine(_root, "options.json");
        try
        {
            var (one, two) = (Options.Load(), Options.Load());
            one.Theme = "neon"; one.Save();
            two.CompressAt = 55; two.Permissions["web"] = "deny"; two.Save();          // knows nothing of the theme
            var now = Options.Load();
            Assert.Equal(("neon", 55, "deny"), (now.Theme, now.CompressAt, now.Permissions["web"]));
            now.UseForNow("only today"); now.Output = "quiet"; now.Save();
            Assert.Equal("only today", now.Model);
            Assert.NotEqual("only today", Options.Load().Model);
            File.WriteAllText(Options.FilePath, "{ \"modelFolders\": null, \"permissions\": null, \"theme\": \"ocean\" }");
            var repaired = Options.Load();
            Assert.Equal("ocean", repaired.Theme);
            Assert.NotEmpty(repaired.ModelFolders);
            Assert.Equal("ask", repaired.Permissions["command"]);
            File.WriteAllText(Options.FilePath, "{ broken");
            Assert.Contains("mistake", Options.Load().Problem);
            Assert.True(File.Exists(Options.FilePath + ".broken"));
        }
        finally { Options.FilePath = before; }
    }

    [Theory]
    [InlineData("abc", 3)]
    [InlineData("✅ ok", 5)]
    [InlineData("❤️", 2)]
    [InlineData("日本", 4)]
    [InlineData("é", 1)]
    public void Text_is_as_wide_as_the_terminal_shows_it(string text, int width) => Assert.Equal(width, AiCoding.Ui.Screen.VisibleWidth(text));

    [Fact]
    public async Task Screen_and_team_never_wait_for_each_other()
    {
        // An engine that answers nothing: every task fails at once, and those behind it with it. No graphics card is used.
        var engine = (ModelEngine)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(ModelEngine));
        void Set(string field, object value) => typeof(ModelEngine).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(engine, value);
        Set("_lanes", Enumerable.Range(0, 6).Select(i => new Lane(i)).ToArray()); Set("_gate", new object()); Set("_closing", true);
        var (options, workspace) = (new Options { SessionFolder = Path.Combine(_root, "store") }, new Workspace(_root));
        var (screen, git) = (new AiCoding.Ui.Screen(false), new Git(workspace));
        using var team = new Team(new Seats(options, engine, null, new Dictionary<string, AiCoding.Online.OnlineModel>()), options, workspace, new Library(workspace), new LongTermMemory(workspace, false), new StyleGuide(workspace, false), git,
            new Permissions(options, (_, _) => Task.FromResult(Answer.Yes)), new SessionStore(workspace, options).Start(), screen, [], new CodeMap(workspace, options));
        var start = typeof(Team).GetMethod("StartTask", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var screenLock = (Lock)typeof(AiCoding.Ui.Screen).GetField("_lock", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(screen)!;
        var stop = false;
        // What the timer of the screen does ten times a second, but without a pause.
        var drawing = Task.Run(() => { while (!Volatile.Read(ref stop)) lock (screenLock) _ = team.Tasks.Length + (team.IsIdle ? 1 : 0); });
        var work = Task.Run(() =>
        {
            for (var i = 0; i < 40; i++)
            {
                var first = team.Tasks.Length + 1;
                start.Invoke(team, [$"first {i}", "x", $"a{i}.txt", null, null, null]);
                try { start.Invoke(team, [$"second {i}", "x", $"b{i}.txt", null, $"{first}", null]); } catch (TargetInvocationException e) when (e.InnerException is ToolException) { }
            }
        });
        Assert.True(await Task.WhenAny(work, Task.Delay(15000)) == work, "The screen and the team wait for each other.");
        for (var i = 0; i < 900 && !team.Tasks.All(t => t.IsOver); i++) await Task.Delay(50);   // GitHub was once slower than five seconds
        Volatile.Write(ref stop, true);
        Assert.True(await Task.WhenAny(drawing, Task.Delay(5000)) == drawing, "The screen hangs.");
        Assert.All(team.Tasks, t => Assert.Equal(State.Failed, t.State));
    }

    // ---- The map of the code ----

    static string Outline(string extension, string code) => string.Join(" | ", CodeReader.Read(code, extension).Select(s => $"{(s.Parent == "" ? "" : s.Parent + ".")}{s.Name}:{s.Kind}:{s.Line}-{s.LastLine}"));

    [Fact]
    public void Map_reads_csharp()
    {
        const string code = "namespace A;\n\n/// <summary>Keeps { invoices. More.</summary>\n[Serializable]\npublic sealed class Store(int size) : IStore\n{\n    const string Text = \"class Fake { void No() {} }\";\n    readonly List<int> _items = [];\n    public int Count => _items.Count;\n    public string Name { get; set; } = \"\";\n\n    public Store() : this(1) { }\n\n    // Adds one.\n    public async Task<(int, string)> Add<T>(\n        T item, int amount)\n    {\n        if (amount > 0) { Other(); }\n        return (1, @\"a\"\" { b\");\n    }\n\n    enum Kind { One, Two }\n}\n\npublic record Point(int X, int Y);\n";
        Assert.Equal("Store:class:5-23 | Store.Text:constant:7-7 | Store._items:field:8-8 | Store.Count:property:9-9 | Store.Name:property:10-10 | Store.Store:method:12-12 | Store.Add:method:15-20 | Store.Kind:enum:22-22 | Point:record:25-25", Outline(".cs", code));
        var add = CodeReader.Read(code, ".cs").Single(s => s.Name == "Add");
        Assert.Equal(("public async Task<(int, string)> Add<T>( T item, int amount)", "Adds one."), (add.Signature, add.About));
        Assert.Equal("Keeps { invoices.", CodeReader.Read(code, ".cs")[0].About);
    }

    [Theory]
    [InlineData(".php", "<?php\nfinal class A extends B\n{\n    /** Saves. */\n    public static function save(int $id): void\n    {\n        $f = function () { return '}'; };\n    }\n}\nfunction help() { }\n", "A:class:2-9 | A.save:function:5-8 | help:function:10-10")]
    [InlineData(".ts", "export interface User { id: number }\nexport class Api<T> {\n  private url = `x${1}{`;\n  async load(id: string): Promise<T> {\n    if (id) { go(); }\n  }\n  save = (a: T) => { };\n}\nexport const make = async (a: number) => {\n  return a;\n};\nfunction plain() { }\ntype Id = string;\n", "User:interface:1-1 | Api:class:2-8 | Api.load:method:4-6 | Api.save:method:7-7 | make:function:9-11 | plain:function:12-12 | Id:type:13-13")]
    [InlineData(".py", "class A(B):\n    \"\"\"Keeps: things.\"\"\"\n    def one(\n        self, x: int = 1,\n    ) -> int:\n        def inner(): pass\n        return 1\n\n    async def two(self): ...\n\ndef three():\n    # class No:\n    return 'def x():'\n", "A:class:1-9 | A.one:method:3-7 | A.two:method:9-9 | three:function:11-13")]
    [InlineData(".ts", "class A {\n  get(id: string) { return 1; }\n  delete(id: string) { }\n}\n", "A:class:1-4 | A.get:method:2-2 | A.delete:method:3-3")]
    [InlineData(".go", "type Store struct {\n\tn int\n}\n\nfunc (s *Store) Add(n int) {\n}\n\nfunc main() {}\n", "Store:struct:1-3 | Store.Add:function:5-6 | main:function:8-8")]
    [InlineData(".rs", "pub struct A<'a> { x: &'a str }\nimpl A<'_> {\n    pub fn new() -> Self { A { x: \"}\" } }\n}\n", "A:struct:1-1 | A:type:2-4 | A.new:function:3-3")]
    [InlineData(".ps1", "<# function No {} #>\nfunction Get-Thing {\n    param($A)\n}\n", "Get-Thing:function:2-4")]
    [InlineData(".sql", "CREATE TABLE IF NOT EXISTS `orders` (\n  id INT\n);\n", "orders:table:1-3")]
    [InlineData(".sp", "enum struct Player\n{\n    int id;\n    void Reset() { this.id = 0; }\n}\n\npublic void OnPluginStart()\n{\n    RegConsoleCmd(\"sm_x\", Command_X);\n}\n\npublic Action:Old(client, args)\n{\n}\nstock bool IsOk(int c) {\n    return true;\n}\nnative int GetIt(int a);\n", "Player:struct:1-5 | Player.Reset:method:4-4 | OnPluginStart:function:7-10 | Old:function:12-14 | IsOk:function:15-17 | GetIt:function:18-18")]
    [InlineData(".cpp", "namespace app {\nclass Store : public Base\n{\npublic:\n    Store();\n    virtual const char *Name(int a) const = 0;\n};\n}\nint Store::Count(int a)\n{\n    if (a) { go(a); }\n    return 1;\n}\n", "app:type:1-8 | app.Store:class:2-7 | Store.Store:method:5-5 | Store.Name:method:6-6 | Store::Count:function:9-13")]
    [InlineData(".java", "public class A {\n    private int n;\n    public A(int n) { this.n = n; }\n    @Override\n    public String toString() { return \"\"; }\n}\n", "A:class:1-6 | A.n:field:2-2 | A.A:method:3-3 | A.toString:method:5-5")]
    public void Map_reads_other_languages(string extension, string code, string outline) => Assert.Equal(outline, Outline(extension, code));

    [Fact]
    public void Map_answers_questions_and_keeps_itself_up_to_date()
    {
        var workspace = new Workspace(_root);
        var map = new CodeMap(workspace, new Options());
        void Put(string name, string text) { var path = Path.Combine(_root, name); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
        Put("src/Invoice.cs", "/// <summary>A bill.</summary>\nclass Invoice\n{\n    public void Send(string to) { }\n}\n");
        Put("src/Mail.cs", "class Mail\n{\n    void Send() { }\n    void Go() { new Invoice().Send(\"x\"); }\n}\n");
        var answer = map.Find("Invoice.Send");
        Assert.Contains("src/Invoice.cs:4  [Invoice] public void Send(string to)", answer);
        Assert.DoesNotContain("Mail.cs:3", answer.Split("Used ")[0]);
        Assert.Contains("src/Mail.cs:4", answer);
        Assert.Contains("A bill.", map.Find("invoice"));
        Assert.Contains("come close", map.Find("Invoi"));
        Assert.Contains("no class", map.Find("Nowhere"));
        Assert.Contains("class Mail  :1-5", map.Show("src"));
        Put("src/Invoice.cs", "class Bill\n{\n    // longer than it was before, so it is seen at once\n    void Pay() { }\n}\n");
        Assert.Contains("Bill", map.Find("Bill.Pay"));
        Assert.Contains("no class", map.Find("Invoice.Send").Replace("src/Mail.cs:3", "no class"));
        File.Delete(Path.Combine(_root, "src", "Invoice.cs"));
        Assert.Contains("no class", map.Find("Bill"));
        Assert.Throws<ToolException>(() => map.Show("../elsewhere"));
    }

    [Fact]
    public void Map_says_when_it_cannot_read_a_project()
    {
        var map = new CodeMap(new Workspace(_root), new Options());
        Assert.True(map.Works);                                                        // still empty: whatever comes may be readable
        File.WriteAllText(Path.Combine(_root, "a.rb"), "class A\nend\n");
        Assert.False(map.Works);
        Assert.Contains("Ruby (1 files)", map.Problem);
        File.WriteAllText(Path.Combine(_root, "b.cs"), "class B { }\n");
        Assert.True(map.Works);
        Assert.Contains("Ruby", map.Find("Missing"));
        for (var i = 0; i < 6; i++) File.WriteAllText(Path.Combine(_root, $"odd{i}.js"), string.Concat(Enumerable.Repeat("odd stuff\n", 400)));
        Assert.False(map.Works);
        Assert.False(new CodeMap(new Workspace(_root), new Options { CodeMap = false }).Works);
    }

    [Fact]
    public void Own_packages_count_and_copies_do_not()
    {
        void Put(string name, string text) { var path = Path.Combine(_root, name); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
        Put("packages/core/a.ts", "x"); Put("old/packages/Lib.1.0/Lib.1.0.nupkg", "x"); Put("old/packages/Lib.1.0/b.cs", "x");
        Put("copy/.git", "gitdir: C:/x/.git/worktrees/copy"); Put("copy/c.cs", "x"); Put("module/.git", "gitdir: ../.git/modules/module"); Put("module/d.cs", "x");
        var workspace = new Workspace(_root);
        Assert.Equal(["module/.git", "module/d.cs", "packages/core/a.ts"], workspace.Files().Select(workspace.Relative).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(".cpp", "a a a a a (")]
    [InlineData(".cpp", "int f(int a) ")]
    [InlineData(".css", "a b c ")]
    [InlineData(".sp", "public x(")]
    [InlineData(".cs", "public a<b<c ")]
    [InlineData(".ts", "const a : (")]
    [InlineData(".cs", "class A { ")]
    public void Map_is_never_stuck_on_strange_files(string extension, string piece)
    {
        foreach (var text in new[] { string.Concat(Enumerable.Repeat(piece, 100_000 / piece.Length)), string.Concat(Enumerable.Repeat(piece + "\n", 100_000 / piece.Length)) })
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try { CodeReader.Read(text, extension); } catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { }
            Assert.True(clock.ElapsedMilliseconds < 5000, $"{clock.ElapsedMilliseconds} ms");
        }
    }

    [Fact]
    public void Every_setting_is_documented_with_its_standard_value()
    {
        var folder = Path.Combine(Options.Home, "docs", "settings");
        var text = string.Join('\n', Directory.GetFiles(folder, "*.md").Where(f => Path.GetFileName(f) != "index.md").Select(File.ReadAllText)).ReplaceLineEndings("\n");
        var index = File.ReadAllText(Path.Combine(folder, "index.md"));
        var json = new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var standard = new Options();
        foreach (var p in typeof(Options).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetCustomAttribute<System.Text.Json.Serialization.JsonIgnoreAttribute>() == null))
        {
            var name = System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(p.Name);
            var said = System.Text.RegularExpressions.Regex.Match(text, $"^`{name}` · .+ · default: `(.*)`$", System.Text.RegularExpressions.RegexOptions.Multiline);
            Assert.True(said.Success, $"docs/settings says nothing about {name}.");
            var value = System.Text.Json.JsonSerializer.Serialize(p.GetValue(standard), p.PropertyType, json);
            Assert.Equal((name, value.Trim('"').Replace("\", \"", "\",\"")), (name, said.Groups[1].Value.Replace("\", \"", "\",\"")));
            Assert.Contains($"[`{name}`]", index);
        }
        var style = File.ReadAllText(Path.Combine(folder, "style.md"));
        foreach (var file in Directory.GetFiles(Path.Combine(Options.Home, "styles"), "*.json"))
            foreach (var option in System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!["options"]!.AsArray())
            {
                Assert.Contains($"### {option!["label"]}\n", style.ReplaceLineEndings("\n"));
                foreach (var choice in option["choices"]!.AsArray()) Assert.Contains($"| {choice!["name"]} |", style.Replace("&lt;", "<").Replace("&gt;", ">").Replace("\\|", "|"));
            }
    }

    [Fact]
    public void Logo_fits_in_every_window_at_every_moment()
    {
        foreach (var (width, rows) in new[] { (20, 1), (20, 5), (30, 20), (79, 21), (80, 60), (199, 57), (400, 100) })
            foreach (var now in new[] { 0, 0.2, 0.7, 1.31, 5, 60 })
                foreach (var gone in new[] { 0, 0.5, 1 })
                {
                    var lines = AiCoding.Ui.Logo.Paint(width, rows, now, gone, true);
                    Assert.Equal(rows, lines.Count);
                    Assert.All(lines, l => Assert.True(AiCoding.Ui.Screen.VisibleWidth(l) <= width));
                    if (gone == 1) Assert.All(lines, l => Assert.Equal("", l));
                }
        Assert.Contains(AiCoding.Ui.Logo.Paint(79, 21, 0, 0, false), l => l != "");
    }

    [Fact]
    public void Moving_out_of_temp_takes_everything_or_nothing()
    {
        var (from, to) = (Path.Combine(_root, "old"), Path.Combine(_root, "new", "models"));
        Directory.CreateDirectory(Path.Combine(from, "project-1")); File.WriteAllText(Path.Combine(from, "project-1", "project.json"), "1");
        File.WriteAllText(Path.Combine(from, "a.gguf"), "model"); File.WriteAllText(Path.Combine(from, "z.gguf"), "model");
        using (File.Open(Path.Combine(from, "z.gguf"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.False(DataFolders.Move(from, to, f => f.EndsWith(".gguf")));      // in use, so all of it stays
        Assert.True(File.Exists(Path.Combine(from, "a.gguf")));
        Assert.True(DataFolders.Move(from, to, f => f.EndsWith(".gguf")));
        Assert.Equal("model", File.ReadAllText(Path.Combine(to, "a.gguf")));
        Assert.True(Directory.Exists(Path.Combine(from, "project-1")));                 // not wanted
        Assert.True(DataFolders.Move(from, to, _ => true));
        Assert.False(Directory.Exists(from));
        Assert.True(DataFolders.Move(from, to, _ => true));                             // nothing left to do
    }

    [Theory]
    [InlineData("cd web && node a.js | head -3", false)]
    [InlineData("npx x 2>&1 | head -5", false)]
    [InlineData("npm init -y >/dev/null", false)]
    [InlineData("cat -n a.txt; echo 1", false)]
    [InlineData("rm -rf bin", false)]
    [InlineData("dotnet build; dotnet test", true)]
    [InlineData("node -e \"if (a && b || c) x()\"", true)]
    [InlineData("Get-Content a.txt | Select-Object -First 5", true)]
    [InlineData("ls src", true)]
    [InlineData("php -r 'echo 1 && 2;'", true)]
    public void Commands_for_bash_are_explained_and_not_run(string command, bool fine) => Assert.Equal(fine, Shell.NotPowerShell(command) == null);

    [Fact]
    public void A_bracket_too_many_does_not_get_into_the_plan()
    {
        var plan = new WorkPlan();
        plan.Update("[[ ] Read, [ ] Check array[0], [ ] Report. ]");
        Assert.DoesNotContain(plan.Steps, s => s.Text.EndsWith(" ]"));
        plan = new WorkPlan();
        plan.Update("[ ] Check array[0]\n[ ] Report. ]");
        Assert.Equal(["Check array[0]", "Report."], plan.Steps.Select(s => s.Text));
    }

    [Theory]
    [InlineData("Where is it called? Only look, change nothing.", true)]
    [InlineData("What does it do, and in which files? Only look.", true)]
    [InlineData("Explain the login, but don't change anything", true)]
    [InlineData("Check it without changing any files, please", true)]
    [InlineData("Kig kun, ændr ikke noget.", true)]
    [InlineData("Make the page dark. Do not change the header.", false)]
    [InlineData("It should only look nice on a phone", false)]
    [InlineData("Add a search field", false)]
    [InlineData("Change nothing in the header, but make the footer blue", false)]
    public void Only_looking_is_understood(string text, bool only) => Assert.Equal(only, Team.AsksToOnlyLook(text));

    [Theory]
    [InlineData(16384, 1)]
    [InlineData(32768, 1)]
    [InlineData(65536, 2)]
    [InlineData(98304, 4)]
    [InlineData(262144, 4)]
    public void Small_context_means_fewer_tasks_at_once(int context, int most) => Assert.Equal(most, Team.MostAtOnce(new Options(), context));

    [Theory]
    [InlineData(1, 262144, 1)]
    [InlineData(3, 262144, 3)]
    [InlineData(3, 65536, 2)]
    [InlineData(4, 32768, 1)]
    [InlineData(0, 262144, 1)]
    public void As_many_coding_agents_as_asked_for_and_as_fit(int wanted, int context, int most) => Assert.Equal(most, Team.MostAtOnce(wanted, context));

    [Fact]
    public void The_same_reading_is_not_done_twice()
    {
        Assert.True(Team.IsSameReading("Read Node.ts and describe ten important methods", "Read src/Node.ts", "Read Node.ts and describe top methods", "Open src/Node.ts completely"));
        Assert.False(Team.IsSameReading("Read Node.ts and describe top methods", "", "Read Controller.ts and describe top methods", ""));
        Assert.False(Team.IsSameReading("Study the login", "", "Study the login page", ""));   // nothing says that it is the same place
    }

    [Fact]
    public void Results_never_fill_a_small_context()
    {
        Assert.Equal(60000, Toolbox.Bite(262144));
        Assert.InRange(Toolbox.Bite(32768), 8000, 12000);
        List<(string, string)> two = [("read_file", new string('a', 30000)), ("search", "short")];
        Assert.Equal(two, Agent.Limited(two, 100000));
        var cut = Agent.Limited(two, 16000);
        Assert.StartsWith(new string('a', 8000) + "\n\n(Cut off here: 22000", cut[0].Item2);
        Assert.Equal("short", cut[1].Item2);
        Assert.True(Team.IsSameReading("Analyze Node.ts, ten most important methods", "see Driver.ts", "Read Node.ts and describe its ten most important methods", ""));
    }

    [Fact]
    public void Leftovers_of_marks_are_no_steps()
    {
        var plan = new WorkPlan();
        plan.Update("[ ] [ ]x]\n[x] Read the file. [done]\n[ ] Verify it (parse check).]]>\n[ ] Report the id, hidden-item handling]\n[ ] Look at array[0]");
        Assert.Equal(["Read the file.", "Verify it (parse check).", "Report the id, hidden-item handling", "Look at array[0]"], plan.Steps.Select(s => s.Text));
    }

    [Fact]
    public void Side_chat_can_only_look()
    {
        var files = new FileSession(new Workspace(_root));
        var options = new Options();
        var box = new Toolbox(files, new Permissions(options, (_, _) => Task.FromResult(Answer.Yes)), options, new Library(files.Workspace), new LongTermMemory(files.Workspace, false), new StyleGuide(files.Workspace, false), new Git(files.Workspace),
            new Changelog(files.Workspace, options), new CodeMap(files.Workspace, options), null, "t", _ => { });
        // Also when it would be given everything by mistake.
        var names = SideChat.OnlyLooking([.. box.Reading(), .. box.Working()]).Select(t => t.Info.Name).ToList();
        Assert.Contains("read_file", names);
        Assert.Contains("find_code", names);
        Assert.All(names, n => Assert.DoesNotMatch("write|edit|delete|run|web|plan|ask|changelog", n));
    }

    [Fact]
    public void Worker_that_gets_no_further_is_told()
    {
        var progress = new Progress();
        List<int> told = [];
        for (var step = 1; step <= 40; step++) if (progress.After(step, 1) != null) told.Add(step);
        Assert.Equal([17, 27, 37], told);
        Assert.Null(progress.After(41, 2));                       // a step was finished, so it counts from here
        Assert.Null(progress.After(56, 2));
        Assert.Contains("simpler way", progress.After(57, 2));
    }

    [Theory]
    [InlineData("_check_levels2.py", true)]
    [InlineData("src/_debug.js", true)]
    [InlineData("_test_game.py", true)]
    [InlineData("_diagnose.py", true)]
    [InlineData("test_game.py", false)]
    [InlineData("_layout.cshtml", false)]
    [InlineData("_variables.scss", false)]
    [InlineData("__init__.py", false)]
    [InlineData("_template.html", false)]
    [InlineData("_testimonials.html", false)]
    public void Files_for_trying_are_recognised(string file, bool scratch) => Assert.Equal(scratch, Toolbox.IsScratch(file));

    [Fact]
    public void Practices_for_games_come_with_a_game()
    {
        var library = new Library(new Workspace(_root));
        Assert.Contains(library.PracticesIn("Create a pacman game in python with pygame"), p => p.Name == "games");
        Assert.DoesNotContain(library.PracticesIn("Add a login to the website"), p => p.Name == "games");
    }

    [Theory]
    [InlineData("pygame pacman game  startup screen, main menu, 5 levels (coder)", true)]
    [InlineData("Just the design/plan for the pacman game (explorer)", false)]
    [InlineData("Check if pygame is installed and report", false)]
    [InlineData("Pygame", false)]
    [InlineData("Classic maze with four ghosts and power pellets", false)]
    public void What_was_said_is_not_asked_again(string choice, bool said) =>
        Assert.Equal(said, Toolbox.IsAlreadySaid(choice, "Create a pacman game in pyton with py game lib ...startup screen, main menu and 5 different levels"));

    [Fact]
    public async Task Starters_are_found_and_put_in_the_project_once()
    {
        var workspace = new Workspace(_root);
        var library = new Library(workspace);
        Assert.Equal("maze-game-pygame", library.StarterFor("Create a pacman game in pyton with py game lib")?.Name);
        Assert.Null(library.StarterFor("Create a pacman game in the browser with JavaScript"));
        Assert.Null(library.StarterFor("Add a login in Python"));
        var options = new Options();
        var files = new FileSession(workspace);
        var box = new Toolbox(files, new Permissions(options, (_, _) => Task.FromResult(Answer.Yes)), options, library, new LongTermMemory(workspace, false), new StyleGuide(workspace, false), new Git(workspace), new Changelog(workspace, options), new CodeMap(workspace, options), null, "t", _ => { });
        var use = box.Working().Single(t => t.Info.Name == "use_starter");
        var said = await use.Run(new(new() { ["name"] = "maze-game-pygame", ["folder"] = "app" }), default);
        Assert.Contains("app/game.py", said);
        // A new Python file gets the line endings of the web, whatever git made of the starter on this PC.
        Assert.Equal(File.ReadAllText(Path.Combine(Options.Home, "starters", "maze-game-pygame", "game.py")).ReplaceLineEndings("\n"), File.ReadAllText(Path.Combine(_root, "app", "game.py")));
        await Assert.ThrowsAsync<ToolException>(() => use.Run(new(new() { ["name"] = "maze-game-pygame", ["folder"] = "app" }), default));
        await Assert.ThrowsAsync<ToolException>(() => use.Run(new(new() { ["name"] = "maze-game-pygame", ["folder"] = "../out" }), default));
        // The same once more under another name is refused, and something else is not.
        var write = box.Working().Single(t => t.Info.Name == "write_file");
        var again = File.ReadAllText(Path.Combine(_root, "app", "game.py")).Replace("Maze", "Pacman") + "\nprint(1)\n";
        Assert.Contains("app/game.py once more", (await Assert.ThrowsAsync<ToolException>(() => write.Run(new(new() { ["path"] = "pacman.py", ["content"] = again }), default))).Message);
        Assert.Contains("Written", await write.Run(new(new() { ["path"] = "notes.txt", ["content"] = string.Join('\n', Enumerable.Range(1, 60).Select(i => $"this is another line, number {i}")) }), default));
        files.Swap(undo: true);
        Assert.False(File.Exists(Path.Combine(_root, "app", "game.py")));
    }

    [Fact]
    public void Results_of_a_search_are_read()
    {
        const string html = """
            <a rel="nofollow" class="result__a" href="//duckduckgo.com/y.js?ad_domain=x.com">Advertisement</a> <a class="result__snippet" href="x">Buy</a>
            <h2><a rel="nofollow" class="result__a" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Fgetbootstrap.com%2Fdocs%2F&amp;rut=75">Get <b>Bootstrap</b> &amp; more</a></h2>
            <a class="result__snippet" href="//x">The most <b>popular</b>
              one</a>
            <a rel="nofollow" class="result__a" href="javascript:alert(1)">Bad</a>
            """;
        Assert.Equal([("Get Bootstrap & more", "https://getbootstrap.com/docs/", "The most popular one")], WebTools.Results(html));
    }

    [Theory]
    [InlineData("tool.exe", true)]
    [InlineData("a/setup.ps1", true)]
    [InlineData("x.EXE. ", true)]
    [InlineData("bootstrap.min.css", false)]
    [InlineData("jquery.js", false)]
    [InlineData("photo.jpg", false)]
    public void Programs_are_not_downloaded(string name, bool program) => Assert.Equal(program, WebTools.IsProgram(name));

    [Fact]
    public void Docker_on_another_machine_cannot_mount()
    {
        Assert.Contains("-v \"${PWD}:/app\"", Docker.Describe("npipe:////./pipe/dockerDesktopLinuxEngine"));
        Assert.Contains("http://192.0.2.7:8090", Docker.Describe("ssh://me@192.0.2.7"));
        Assert.Contains("cannot mount", Docker.Describe("tcp://192.0.2.7:2375"));
    }

    [Fact]
    public async Task Web_asks_for_every_kind_apart()
    {
        List<string> asked = [];
        var permissions = new Permissions(new Options(), (q, _) => { asked.Add(q); return Task.FromResult(Answer.Always); });
        await permissions.Demand("t", "web", "search on DuckDuckGo: one", default);
        await permissions.Demand("t", "web", "search on DuckDuckGo: two", default);
        await permissions.Demand("t", "web", "https://cdn.example/a.css and save it as a.css", default);
        await permissions.Demand("t", "web", "https://cdn.example/b.css and save it as b.css", default);
        await permissions.Demand("t", "web", "https://cdn.example/page", default);
        Assert.Equal(3, asked.Count);
        Assert.Contains("every search", asked[0]);
        Assert.Contains("wants to download: https://cdn.example/a.css and save it as a.css", asked[1]);
    }

    [Theory]
    [InlineData(@"Get-ChildItem C:\ -Recurse -Filter php.exe -ErrorAction SilentlyContinue", true)]
    [InlineData(@"Get-ChildItem 'C:\Program Files' -Recurse", true)]
    [InlineData(@"cmd /c dir C:\ /s /b php.exe", true)]
    [InlineData(@"Get-ChildItem C:\Users\me -Recurse", true)]
    [InlineData(@"gci $env:ProgramFiles -Recurse", true)]
    [InlineData(@"Get-ChildItem -Recurse C:\Projects\shop\assets", false)]
    [InlineData(@"Get-ChildItem -Recurse src", false)]
    [InlineData(@"cmd /c dir /a /s C:\Projects\shop", false)]
    [InlineData(@"Get-ChildItem C:\Projects -Recurse -Force", true)]
    [InlineData("dotnet build", false)]
    public void Searching_the_whole_disk_is_refused(string command, bool whole) => Assert.Equal(whole, Shell.SearchesTheDisk(command, @"C:\Projects"));

    [Theory]
    [InlineData("php --version", "php")]
    [InlineData("cd www; php -l index.php", "php")]
    [InlineData("cmd /c 'where php'", "php")]
    [InlineData("Get-Command php -ErrorAction SilentlyContinue", "php")]
    [InlineData(@"Get-ChildItem C:\php -Filter 'php*'", "php")]
    [InlineData("docker run --rm site php -l index.php", null)]
    [InlineData("node --check a.js", null)]
    [InlineData("docker run --rm site sh -c \"php -l a.php; php test.php\"", null)]
    [InlineData("Get-Content index.php", null)]
    [InlineData("dotnet build", null)]
    public void Missing_programs_are_named(string command, string? missing) => Assert.Equal(missing, Shell.Missing(command, p => p is "node" or "docker"));

    [Theory]
    [InlineData("python -m pip install --quiet php-generator 2>&1", true)]
    [InlineData("npm install -g typescript", true)]
    [InlineData("winget install PHP.PHP", true)]
    [InlineData("dotnet tool install --global x", true)]
    [InlineData("npm install", false)]
    [InlineData("npm install bootstrap", false)]
    [InlineData("composer require twig/twig", false)]
    [InlineData("docker run --rm site php -l a.php", false)]
    public async Task Installing_on_the_pc_always_asks(string command, bool installs)
    {
        Assert.Equal(installs, Shell.Installs(command));
        var asked = 0;
        var permissions = new Permissions(new Options(), (_, _) => { asked++; return Task.FromResult(Answer.Always); }) { Mode = Mode.Auto };
        await permissions.Demand("t", "command", command, default);
        await permissions.Demand("t", "command", command, default);
        Assert.Equal(installs ? 2 : 0, asked);
    }

    [Theory]
    [InlineData("python -c \"import urllib.request; urllib.request.urlretrieve('https://x/a.css','a.css')\"", true)]
    [InlineData("Invoke-WebRequest https://x/a.css -OutFile a.css", true)]
    [InlineData("curl.exe -L -o a.css https://x/a.css", true)]
    [InlineData("curl.exe -s http://localhost:8090/", false)]
    [InlineData("Invoke-WebRequest http://localhost:8090/ -UseBasicParsing | Select-Object StatusCode", false)]
    public void Downloads_go_through_the_tool(string command, bool downloads) => Assert.Equal(downloads, Shell.Downloads(command));

    // ---- What an audit found ----

    [Fact]
    public async Task A_change_leaves_rare_line_breaks_alone()
    {
        var file = Path.Combine(_root, "a.txt");
        File.WriteAllText(file, "one\ftwo\u2028three\r\nfour\r\n");
        var box = Box(new FileSession(new Workspace(_root)));
        Assert.Contains("1|one\ftwo\u2028three\n2|four", await box.Reading().First(t => t.Info.Name == "read_file").Run(new(new() { ["path"] = "a.txt" }), default));
        await box.Working().First(t => t.Info.Name == "edit_file").Run(new(new() { ["path"] = "a.txt", ["old_text"] = "four", ["new_text"] = "five" }), default);
        Assert.Equal("one\ftwo\u2028three\r\nfive\r\n", File.ReadAllText(file));
    }

    [Fact]
    public void An_older_encoding_never_loses_a_character_silently()
    {
        var file = Path.Combine(_root, "old.php");
        File.WriteAllBytes(file, [(byte)'c', (byte)'a', (byte)'f', 0xE9, (byte)'\n']);
        var files = new FileSession(new Workspace(_root));
        Assert.Equal("caf\u00e9\n", files.Read(file));
        Assert.Contains("\u20ac", Assert.Throws<ToolException>(() => files.Write(file, "caf\u00e9 5 \u20ac\n")).Message);
        files.Write(file, "caf\u00e9s\n");
        Assert.Equal([(byte)'c', (byte)'a', (byte)'f', 0xE9, (byte)'s', (byte)'\n'], File.ReadAllBytes(file));
    }

    [Fact]
    public void The_check_at_the_end_shows_no_binary_files()
    {
        var files = new FileSession(new Workspace(_root));
        files.WriteNew(Path.Combine(_root, "logo.png"), [0x89, (byte)'P', (byte)'N', (byte)'G', 0, 0, 1, 2]);
        files.Write(Path.Combine(_root, "a.txt"), "hello\n");
        var results = Box(files).Results();
        Assert.Contains("logo.png: not a text file, 8 bytes", results);
        Assert.Contains("=== a.txt ===\nhello", results);
    }

    [Fact]
    public void What_a_command_made_belongs_to_the_task()
    {
        var files = new FileSession(new Workspace(_root));
        File.WriteAllText(Path.Combine(_root, "old.txt"), "was here");
        var before = files.Snapshot();
        File.WriteAllText(Path.Combine(_root, "new.txt"), "made");
        File.WriteAllText(Path.Combine(_root, "ignored.log"), "output");
        Assert.Equal(["new.txt"], files.Adopt(before, name => !name.EndsWith(".log")));
        Assert.Equal(["new.txt"], files.Changed);
        Assert.Empty(files.Adopt(before, name => !name.EndsWith(".log")));
        Assert.Equal(["new.txt"], files.Swap(undo: true).Restored);
        Assert.False(File.Exists(Path.Combine(_root, "new.txt")));
        Assert.True(File.Exists(Path.Combine(_root, "old.txt")));

        // Very many at once are the output of a build.
        before = files.Snapshot();
        for (var i = 0; i < 60; i++) File.WriteAllText(Path.Combine(_root, $"out{i}.txt"), "x");
        Assert.Empty(files.Adopt(before));
    }

    [Fact]
    public void A_file_of_another_task_is_not_taken_along()
    {
        var files = new FileSession(new Workspace(_root), _ => throw new ToolException("taken"));
        var before = files.Snapshot();
        File.WriteAllText(Path.Combine(_root, "theirs.txt"), "x");
        Assert.Empty(files.Adopt(before));
    }

    [Theory]
    [InlineData("git status | select-string \u2013Path:C:\\Users\\me\\secret.txt")]
    [InlineData("git log \u2014output=C:\\x.txt")]
    public void A_long_dash_is_no_way_around_the_safe_commands(string command) => Assert.False(SafeCommands.Allows(command, false, () => true));

    [Fact]
    public void A_reply_in_progress_is_read_in_one_go()
    {
        Assert.Equal((true, "", false), Qwen.SoFar("hm", true));
        Assert.Equal((false, "Hello", false), Qwen.SoFar("hm\n</think>\n\nHello", true));
        Assert.Equal((false, "On it.", true), Qwen.SoFar("hm\n</think>\n\nOn it.\n<tool_call>\n<function=write_file>\n<parameter=content>\n<think> x", true));
    }

    [Fact]
    public void A_web_page_becomes_text()
    {
        Assert.Equal("# Title\n- one\n- two", WebTools.HtmlToText("<html><head><title>x</title></head><body><script>var a = 1;</script><h1>Title</h1><ul><li>one</li><li>two</li></ul></body></html>"));
    }

    [Fact]
    public async Task Search_finds_lines_in_order_and_skips_binary_files()
    {
        for (var i = 0; i < 30; i++) File.WriteAllText(Path.Combine(_root, $"f{i:00}.txt"), $"nothing\nneedle {i}\n");
        File.WriteAllBytes(Path.Combine(_root, "f99.bin"), [.. "needle"u8, 0, 1]);
        var found = await Box(new FileSession(new Workspace(_root))).Reading().First(t => t.Info.Name == "search").Run(new(new() { ["pattern"] = "needle \\d+" }), default);
        Assert.Equal(string.Concat(Enumerable.Range(0, 30).Select(i => $"f{i:00}.txt:2: needle {i}\n")), found);
    }

    // ---- What a second audit found ----

    /// <summary>A small MCP server in PowerShell, with whatever it has to answer to tools/list and tools/call.</summary>
    string McpServer(string list, string call, string before = "")
    {
        var script = Path.Combine(_root, $"mcp{Guid.NewGuid():N}.ps1");
        File.WriteAllText(script, $$$"""
            {{{before}}}
            while ($null -ne ($line = [Console]::In.ReadLine())) {
              $m = $line | ConvertFrom-Json
              if ($null -eq $m.id) { continue }
              $r = switch ($m.method) {
                'initialize' { '{"protocolVersion":"2025-06-18","capabilities":{"tools":{}},"serverInfo":{"name":"s","version":"1"}}' }
                'tools/list' { '{{{list}}}' }
                'tools/call' { {{{call}}} }
              }
              [Console]::Out.WriteLine('{"jsonrpc":"2.0","id":' + $m.id + ',' + $r.TrimStart('{'))
            }
            """);
        return script;
    }

    static Options.McpServer PowerShell(string script) => new() { Command = "powershell", Arguments = ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script] };

    [Fact]
    public async Task An_MCP_server_of_the_usual_kind_is_understood()
    {
        // What it got is sent back, so that the types can be seen.
        var script = McpServer(
            """{"result":{"nextCursor":"","tools":[{"name":"look up","description":"Looks","annotations":{"readOnlyHint":true},"inputSchema":{"type":"object","properties":{"max-results":{"type":["integer","null"]},"kind":{"type":"string","enum":["a","b"],"description":"Which"},"tags":{"type":"array","items":{"type":"string"}},"where":{"anyOf":[{"type":"object","properties":{"x":{"type":"integer"}}},{"type":"null"}]}}}},{"name":"change","inputSchema":{"type":"object"}}]}}""",
            """'{"result":{"content":[{"type":"text","text":' + ($m.params | ConvertTo-Json -Depth 9 -Compress | ConvertTo-Json) + '},{"type":"resource","resource":{"uri":"x","text":"from a resource"}},{"type":"image","data":"x"}]}}'""");
        using var server = await McpConnection.Open("my docs", PowerShell(script), _root, default);
        Assert.Equal(["my-docs_look-up", "my-docs_change"], server.Tools.Select(t => t.Name));
        var tool = server.Tools[0];
        Assert.True(server.OnlyLooks(tool));
        Assert.False(server.OnlyLooks(server.Tools[1]));
        Assert.Equal(["integer", "string", "array", "object"], tool.Parameters.Select(p => p.Type));
        Assert.Equal("Which. One of: a, b", tool.Parameters[1].Told);
        Assert.Contains("\"items\":{\"type\":\"string\"}", tool.Parameters[2].Description);
        var said = await server.Call(tool, new Dictionary<string, string> { ["max-results"] = "42", ["tags"] = "one\ntwo", ["where"] = "{\"x\":1}" }, default);
        Assert.Contains("\"name\":\"look up\"", said);
        Assert.Contains("\"max-results\":42", said);
        Assert.Contains("\"tags\":[\"one\",\"two\"]", said);
        Assert.Contains("\"where\":{\"x\":1}", said);
        Assert.Contains("from a resource", said);
        Assert.Contains("(image left out)", said);
    }

    [Fact]
    public async Task An_MCP_server_says_itself_why_it_does_not_work()
    {
        var script = Path.Combine(_root, "broken.ps1");
        File.WriteAllText(script, "[Console]::Error.WriteLine('No token was given'); exit 3");
        var e = await Assert.ThrowsAsync<ToolException>(() => McpConnection.Open("broken", PowerShell(script), _root, default));
        Assert.Contains("has stopped", e.Message);
        Assert.Contains("No token was given", e.Message);
    }

    [Fact]
    public async Task An_odd_answer_of_an_MCP_server_does_not_end_the_connection()
    {
        // An error that is no object, an answer that is only data, and an error flag that is no yes or no.
        var script = McpServer("""{"result":{"tools":[{"name":"a","inputSchema":{"type":"object","properties":{"n":{"type":"integer"}}}}]}}""",
            """if ($m.params.arguments.n -eq 1) { '{"error":"just words"}' } elseif ($m.params.arguments.n -eq 2) { '{"result":{"structuredContent":{"sum":5},"isError":"no"}}' } else { '{"result":{"content":"odd"}}' }""");
        using var server = await McpConnection.Open("s", PowerShell(script), _root, default);
        var tool = server.Tools.Single();
        var e = await Assert.ThrowsAsync<ToolException>(() => server.Call(tool, new Dictionary<string, string> { ["n"] = "1" }, default));
        Assert.Contains("just words", e.Message);
        Assert.Equal("{\"sum\":5}", await server.Call(tool, new Dictionary<string, string> { ["n"] = "2" }, default));
        Assert.Equal("", await server.Call(tool, new Dictionary<string, string> { ["n"] = "3" }, default));
    }

    [Fact]
    public async Task A_program_in_a_folder_with_spaces_gets_arguments_with_spaces()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "Program Files")).FullName;
        var script = Path.Combine(folder, "say it.cmd");
        File.WriteAllText(script, "@echo off\r\necho [%~1] [%~2] \"%~3\"\r\n");
        var start = McpConnection.StartOf(script, ["My Docs", "plain", "a&b"]);
        (start.RedirectStandardOutput, start.UseShellExecute, start.CreateNoWindow) = (true, false, true);
        using var process = System.Diagnostics.Process.Start(start)!;
        Assert.Equal("[My Docs] [plain] \"a&b\"", (await process.StandardOutput.ReadToEndAsync()).Trim());
        Assert.Equal("dotnet", McpConnection.StartOf("dotnet", ["x y"]).FileName);
    }

    [Fact]
    public void The_usual_names_in_a_description_of_an_MCP_server_count()
    {
        var server = System.Text.Json.JsonSerializer.Deserialize<Options.McpServer>("""{"command":"npx","args":["-y","some-server"],"env":{"KEY":"1"},"environment":null}""", new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.Equal(["-y", "some-server"], server.Arguments);
        Assert.Equal("1", server.Environment["KEY"]);
        var written = System.Text.Json.JsonSerializer.Serialize(server);
        Assert.DoesNotContain("Args", written);
        Assert.DoesNotContain("Env\"", written);
    }

    [Theory]
    [InlineData("<tool_call>\n<function=docs_get>\n<parameter=max-results>\n5\n</parameter>\n</function>\n</tool_call>")]
    [InlineData("<|tool_call>call:docs_get{max-results:5}<tool_call|>")]
    public void A_parameter_with_a_dash_in_its_name_is_read(string reply)
    {
        var call = Assert.Single((reply.StartsWith("<|") ? Gemma : Qwen).Parse(reply, false).Calls);
        Assert.Equal(("docs_get", "5"), (call.Name, call.Arguments.GetValueOrDefault("max-results")));
    }

    [Fact]
    public void Gemma_gives_an_object_as_JSON()
    {
        var call = Gemma.Parse("<|tool_call>call:docs_find{where:{name:<|\"|>a: {b}<|\"|>,deep:{n:2}},limit:3}<tool_call|>", false).Calls.Single();
        Assert.Equal("{\"name\":\"a: {b}\",\"deep\":{\"n\":2}}", call.Arguments["where"]);
        Assert.Equal("3", call.Arguments["limit"]);
    }

    [Fact]
    public void An_old_reply_cannot_end_its_own_turn()
    {
        // A file that was written may hold the marks of the conversation. When the step is shortened later, they stay text.
        foreach (var (format, mark) in new[] { (Gemma, "<turn|>"), (Framed("Unknown"), "<|im_end|>") })
        {
            Assert.Contains(format.WithoutThoughts($"Here it is {mark} and more", false), p => !p.Markup && p.Text.Contains(mark));
            Assert.All(format.WithoutThoughts("Nothing special", false), p => Assert.True(p.Markup));
        }
    }

    [Fact]
    public void Text_with_other_indentation_is_replaced_everywhere_when_asked()
    {
        var text = "a\n\tif (x)\n\t\ty();\nb\n\t\tif (x)\n\t\t\ty();\n";
        Assert.Equal("a\n\tif (z)\n\t\ty();\nb\n\t\tif (z)\n\t\t\ty();\n", Toolbox.Replace(text, "if (x)\n    y();", "if (z)\n    y();", all: true));
        Assert.Throws<ToolException>(() => Toolbox.Replace(text, "if (x)\n    y();", "if (z)\n    y();", all: false));
    }

    [Theory]
    [InlineData("findstr -f:secrets.txt x")]
    [InlineData("findstr -g:list.txt x a.txt")]
    public void A_dash_gives_findstr_no_other_files(string command) => Assert.False(SafeCommands.Allows($"git status | {command}", false, () => true));

    [Theory]
    [InlineData(".git./config")]
    [InlineData(".git /hooks/x")]
    [InlineData(".aicoding./x")]
    public void A_point_or_space_at_the_end_reaches_no_protected_place(string path) => Assert.Throws<ToolException>(() => new Workspace(_root).Resolve(path, forWriting: true));

    [Fact]
    public void A_file_is_saved_safely_by_many_at_once()
    {
        var file = Path.Combine(_root, "shared.json");
        Parallel.For(0, 40, i => { try { Files.WriteSafely(file, $"{i}"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the other one won, and that is fine */ } });
        Assert.True(int.TryParse(File.ReadAllText(file), out _));
        Assert.Equal(["shared.json"], Directory.GetFiles(_root, "shared.json*").Select(Path.GetFileName));
    }

    [Fact]
    public void A_found_model_says_how_large_it_is()
    {
        const long gb = 1 << 30;
        Assert.Equal("…", ModelTabs.Size(null, false, 12).Shown);
        Assert.Equal("no file", ModelTabs.Size([], true, 12).Shown);
        var (shown, told) = ModelTabs.Size([new("a.gguf", 2 * gb), new("b.gguf", 20 * gb)], true, 12);
        Assert.Equal($"{2.0:F1}-{20.0:F1} GB", shown);
        Assert.Contains("1 of 2 smaller than your limit of 12 GB", told);
        Assert.EndsWith("✗ too big", ModelTabs.Size([new("b.gguf", 20 * gb)], true, 12).Shown);
    }

    [Theory]
    [InlineData("info: Microsoft.Hosting.Lifetime[14]\n      Now listening on: http://localhost:5000\n", "http://localhost:5000")]
    [InlineData("  VITE v5 ready\n  ➜  Local:   http://localhost:5173/\n", "http://localhost:5173")]
    [InlineData("Serving HTTP on 0.0.0.0 port 8000 (http://0.0.0.0:8000/) ...", "http://localhost:8000")]
    [InlineData("Application started. Press Ctrl+C to shut down.", "")]
    [InlineData("Build succeeded.\n    0 Warning(s)", null)]
    [InlineData("See http://example.com for more", null)]
    public void A_server_is_known_by_what_it_prints(string output, string? address) => Assert.Equal(address, Shell.Listens(output));

    [Fact]
    public async Task A_website_runs_in_the_background_and_is_stopped_with_the_task()
    {
        var port = Random.Shared.Next(20000, 40000);
        File.WriteAllText(Path.Combine(_root, "site.ps1"), $$"""
            $l = [System.Net.HttpListener]::new(); $l.Prefixes.Add('http://localhost:{{port}}/'); $l.Start()
            Write-Host 'Now listening on: http://localhost:{{port}}'
            while ($true) { $c = $l.GetContext(); $b = [Text.Encoding]::UTF8.GetBytes('<h1>It works</h1>'); $c.Response.OutputStream.Write($b, 0, $b.Length); $c.Response.Close(); Write-Host "asked: $($c.Request.Url.AbsolutePath)" }
            """);
        var box = Box(new FileSession(new Workspace(_root)));
        var (start, stop, run) = (box.Working().Single(t => t.Info.Name == "start_server"), box.Working().Single(t => t.Info.Name == "stop_server"), box.Working().Single(t => t.Info.Name == "run_command"));
        // As an ordinary command it is stopped soon, with the advice to start it the other way.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Contains("start_server", await run.Run(new(new() { ["command"] = ".\\site.ps1" }), default));
        Assert.True(clock.Elapsed.TotalSeconds < 40);
        Assert.Contains($"at http://localhost:{port}", await start.Run(new(new() { ["command"] = ".\\site.ps1", ["url"] = $"http://localhost:{port}" }), default));
        using var web = new HttpClient();
        Assert.Contains("It works", await web.GetStringAsync($"http://localhost:{port}/about"));
        await Task.Delay(1000);   // it writes that down after it answered
        Assert.Contains("asked: /about", await stop.Run(new(new()), default));
        await Assert.ThrowsAsync<HttpRequestException>(() => web.GetStringAsync($"http://localhost:{port}/"));
        // And one that ends at once is no server.
        Assert.StartsWith("Error: it did not keep running", await start.Run(new(new() { ["command"] = "Write-Host gone" }), default));
        await start.Run(new(new() { ["command"] = ".\\site.ps1" }), default);
        box.CleanUp();
        await Assert.ThrowsAsync<HttpRequestException>(() => web.GetStringAsync($"http://localhost:{port}/"));
    }

    [Fact]
    public async Task The_same_change_again_and_again_is_a_circle()
    {
        var circle = new Circle();
        ToolCall Write(string content) => new("write_file", new() { ["path"] = "a.cs", ["content"] = content });
        ToolCall test = new("run_command", new() { ["command"] = "dotnet run" });
        // Every real change makes a test new again.
        for (var i = 0; i < 8; i++)
        {
            Assert.Equal(1, circle.Add(Write($"version {i}"), "Written."));
            Assert.Equal(1, circle.Add(test, "Exit code 1"));
        }
        // The same content with the same test is a circle, also when the answer has another reminder in it.
        for (var i = 2; i <= 6; i++)
        {
            Assert.Equal(i, circle.Add(Write("version 7"), $"Written. {i}"));
            Assert.Equal(i, circle.Add(test, "Exit code 1"));
        }
        // And the tool itself says that nothing changed.
        var write = Box(new FileSession(new Workspace(_root))).Working().Single(t => t.Info.Name == "write_file");
        ToolArguments File() => new(new() { ["path"] = "b.txt", ["content"] = "one\ntwo\n" });
        Assert.StartsWith("Written", await write.Run(File(), default));
        Assert.StartsWith("Nothing changed", await write.Run(File(), default));
    }

    [Fact]
    public void A_model_in_parts_is_one_model()
    {
        for (var i = 1; i <= 3; i++) File.WriteAllBytes(Path.Combine(_root, $"big-0000{i}-of-00003.gguf"), new byte[i * 10]);
        File.WriteAllBytes(Path.Combine(_root, "big-00001-of-00002.gguf"), new byte[5]);   // another one, of which a part is missing
        var big = new ModelFile(Path.Combine(_root, "big-00001-of-00003.gguf"));
        Assert.Equal(60, big.Size);
        Assert.Equal(["big-00001-of-00003.gguf", "big-00002-of-00003.gguf", "big-00003-of-00003.gguf"], big.Files.Select(Path.GetFileName));
        Assert.Equal(5, new ModelFile(Path.Combine(_root, "big-00001-of-00002.gguf")).Size);
        Assert.True(big.IsComplete);
        Assert.False(new ModelFile(Path.Combine(_root, "big-00001-of-00002.gguf")).IsComplete);
        // On the internet too, and only when all parts are there.
        var found = HuggingFace.Together([new("a/x-00002-of-00002.gguf", 7), new("a/x-00001-of-00002.gguf", 5), new("y-00001-of-00003.gguf", 1), new("small.gguf", 3), new("x.imatrix.gguf", 1), new("mmproj-x.gguf", 1), new("readme.md", 1)]);
        Assert.Equal([new("small.gguf", 3), new("a/x-00001-of-00002.gguf", 12)], found);
        Assert.Equal(0, new ModelFile(Path.Combine(_root, "gone.gguf")).Size);
    }

    [Fact]
    public async Task The_file_of_the_assignment_is_not_deleted_lightly()
    {
        File.WriteAllText(Path.Combine(_root, "Shop.cs"), "class Shop;");
        File.WriteAllText(Path.Combine(_root, "Old.cs"), "class Old;");
        var tools = Box(new FileSession(new Workspace(_root))).For("In Shop.cs change every price to decimal.", canWrite: true).Tools;
        Task<string> Delete(string path) => tools.Single(t => t.Info.Name == "delete_file").Run(new(new() { ["path"] = path }), default);
        Assert.Contains("the assignment is about Shop.cs", (await Assert.ThrowsAsync<ToolException>(() => Delete("Shop.cs"))).Message);
        Assert.True(File.Exists(Path.Combine(_root, "Shop.cs")));
        Assert.Equal("Deleted.", await Delete("Old.cs"));
        Assert.Equal("Deleted.", await Delete("Shop.cs"));   // it still wants it
        Assert.False(Toolbox.IsAbout("Move the class from Shop.cs to its own folder", "Shop.cs"));
        Assert.False(Toolbox.IsAbout("Change WebShop.cs and Shop.cs.bak", "Shop.cs"));
        Assert.True(Toolbox.IsAbout("The total is wrong, see src/Shop.cs.", "src/Shop.cs"));
    }

    [Fact]
    public void An_audit_counts_itself_what_was_opened()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src"));
        foreach (var name in (string[])["src/a.cs", "src/b.cs", "readme.md", "logo.png"]) File.WriteAllText(Path.Combine(_root, name), "x");
        var workspace = new Workspace(_root);
        var files = new FileSession(workspace);
        files.Read(Path.Combine(_root, "src", "a.cs"));
        var counted = Audit.Counted(workspace, "", files.Seen, ["The task \"B\" did not end well."]);
        Assert.Contains("1 of 3 text files were opened. Not opened: `readme.md`, `src/b.cs`.", counted);
        Assert.Contains("- The task \"B\"", counted);
        Assert.Contains("1 of 2 text files", Audit.Counted(workspace, "src\\", files.Seen, []));
        Assert.Contains("All 1 text files", Audit.Counted(workspace, "src/a.cs", files.Seen, []));
        Assert.Contains("1 files were opened", Audit.Counted(workspace, "the login", files.Seen, []));
        var audit = new Audit("x.md", "", "m");
        var text = audit.Finished("## High\nNone.\n\n## Not looked at\nNothing.", workspace, [], counted);
        Assert.DoesNotContain("Nothing.", text);
        Assert.Contains("## Counted by aic", text);
        // What the model does tell stays.
        Assert.Contains("- images: no text", audit.Finished("## High\nNone.\n\n## Not looked at\n- images: no text", workspace, [], counted));

        var circle = new Circle();
        ToolCall Search(string pattern) => new("search", new() { ["pattern"] = pattern });
        for (var i = 1; i <= 5; i++) Assert.Equal(i, circle.Empty(Search($"x{i}"), "Nothing found."));
        Assert.Equal(0, circle.Empty(Search("y"), "a.cs:1: y"));
    }

    [Fact]
    public void A_task_says_how_it_ended()
    {
        const string stuck = "Failed: It got stuck, repeating the same step. Its own report:\nAll done.";
        Assert.Equal(("done", ""), Team.Outcome(State.Done, "Fine.", true));
        Assert.Equal(("stopped early", "It got stuck, repeating the same step. What it made is kept: look whether it is complete."), Team.Outcome(State.Failed, stuck, true));
        Assert.Equal("failed", Team.Outcome(State.Failed, stuck, false).Word);
        Assert.Equal(("failed", "There is no server."), Team.Outcome(State.Failed, "Failed: There is no server.", true));
        Assert.Equal("stopped", Team.Outcome(State.Stopped, "Stopped by the user before it was finished.", true).Word);
    }

    [Fact]
    public void A_whole_style_is_chosen_in_one_go()
    {
        var style = new StyleGuide(new Workspace(_root), withUser: false);
        var css = style.All().Single(l => l.Name == "css");
        string Of(string key) => style.Chosen(css, css.Options.Single(o => o.Key == key)).Name;
        Assert.Equal("free", style.Standing([css]));
        style.Set(css, css.Options.Single(o => o.Key == "colours"), "hsl", here: true);
        Assert.Equal($"1 of {css.Options.Count} chosen", style.Standing([css]));
        // What was chosen stays, and then nothing is free any more.
        style.SetAll(css, StyleGuide.Rest, here: true);
        Assert.Equal("hsl", Of("colours"));
        Assert.All(css.Options, o => Assert.NotEqual("free", style.Chosen(css, o).Name));
        style.SetAll(css, StyleGuide.Usual, here: true);
        Assert.Equal(("hex", "recommended"), (Of("colours"), style.Standing([css])));
        Assert.Contains("Write colours as #rrggbb.", style.Rules("css"));
        // Another language is not touched.
        Assert.Equal("free", style.Standing([style.All().Single(l => l.Name == "php")]));
        style.SetAll(css, StyleGuide.Free, here: true);
        Assert.Equal(("free", ""), (style.Standing([css]), style.Rules("css")));
        // Every recommendation is one of the choices, and none of ours is forgotten.
        Assert.All(style.All().SelectMany(l => l.Options), o => Assert.Contains(o.Choices.Skip(1), c => c.Name == o.Recommended));
    }

    // ---- The languages of other models ----

    static string Text(IEnumerable<Part> parts) => string.Concat(parts.Select(p => p.Text));

    [Theory]
    [InlineData("qwen35", "<tool_call> <function= <parameter=", "Qwen")]
    [InlineData("qwen3", "<tool_call>\n{\"name\": ...", "QwenJson")]
    [InlineData("qwen2", "<tool_call>\n{\"name\": ...", "OldQwenJson")]
    [InlineData("qwen3", "<｜tool▁calls▁begin｜> ```json", "OldDeepSeek")]            // built on Qwen, taught by DeepSeek
    [InlineData("deepseek2", "<｜tool▁calls▁begin｜>", "DeepSeek")]
    [InlineData("deepseek2", "<|tool_call_argument_begin|>", "Kimi")]
    [InlineData("deepseek2", "<tool_call> <arg_key>", "Glm")]
    [InlineData("glm4moe", "<tool_call> <arg_key> /nothink", "OldGlm")]
    [InlineData("gpt-oss", "<|start|> <|channel|>", "Harmony")]
    [InlineData("minimax-m2", "<minimax:tool_call>", "MiniMax")]
    [InlineData("seed_oss", "<seed:tool_call> <function=", "Seed")]
    [InlineData("granitehybrid", "<|start_of_role|> <tool_call>", "Granite")]
    [InlineData("lfm2moe", "<|tool_call_start|> <|tool_list_start|>", "OldLfm")]
    [InlineData("lfm2", "<|tool_call_start|>", "Lfm")]
    [InlineData("llama", "<|start_header_id|>ipython", "Llama")]
    [InlineData("step35", "<tool_call> <function=", "Step")]
    [InlineData("mimo2", "<tool_call> <function=", "MiMo")]
    [InlineData("qwen3moe", null, "Qwen")]
    [InlineData("qwen2", "no tools here", "Other")]
    [InlineData("mistral3", "[TOOL_CALLS] [ARGS]", "Mistral")]
    [InlineData("nemotron_h", "<function= <think></think>", "Nemotron")]
    [InlineData("nemotron_h", "<TOOLCALL>", "Other")]
    [InlineData("minicpm5_moe", "<param name=", "MiniCpm")]
    [InlineData("gemma4", null, "Gemma")]
    [InlineData("glm4moe", null, "OldGlm")]
    [InlineData("phi3", null, "Other")]
    public void A_model_is_spoken_to_in_the_way_it_learned(string architecture, string? template, string language) => Assert.Equal(language, $"{ChatFormat.LanguageOf(architecture, template)}");

    static ChatFormat Native(string family, params object[] old) => (ChatFormat)typeof(ChatFormat).GetNestedType("Native", BindingFlags.NonPublic)!.GetMethod(family)!.Invoke(null, old)!;

    /// <summary>Every family, with one call that writes code and one without values, in its own way.</summary>
    public static TheoryData<string, bool?, string, string> Families()
    {
        const string json = """{"path": "a.js", "content": "f({a: \"}\"});\n<x>"}""", code = "f({a: \"}\"});\n<x>";
        return new()
        {
            { "Mistral", null, $"[TOOL_CALLS]write_file[ARGS]{json}[TOOL_CALLS]log[ARGS]{{}}", "[TOOL_CALLS]write_file[ARGS]{\"path\": \"a" },
            { "Glm", false, $"<tool_call>write_file<arg_key>path</arg_key><arg_value>a.js</arg_value><arg_key>content</arg_key><arg_value>{code}</arg_value></tool_call><tool_call>log</tool_call>", "<tool_call>write_file<arg_key>path</arg_key><arg_value>a" },
            { "Glm", true, $"<tool_call>write_file\n<arg_key>path</arg_key>\n<arg_value>a.js</arg_value>\n<arg_key>content</arg_key>\n<arg_value>{code}</arg_value>\n</tool_call>\n<tool_call>log\n</tool_call>", "<tool_call>write_file\n<arg_key>" },
            { "Harmony", null, $"<|channel|>commentary to=functions.write_file <|constrain|>json<|message|>{json}<|call|><|start|>assistant to=functions.log<|channel|>commentary json<|message|>{{}}", "<|channel|>commentary to=functions.write_file <|constrain|>json<|message|>{\"path\"" },
            { "MiniMax", null, $"<minimax:tool_call>\n<invoke name=\"write_file\">\n<parameter name=\"path\">a.js</parameter>\n<parameter name=\"content\">{code}</parameter>\n</invoke>\n<invoke name=\"log\">\n</invoke>\n</minimax:tool_call>", "<minimax:tool_call>\n<invoke name=\"write_file\">\n<parameter name=\"path\">a" },
            { "DeepSeek", false, $"<｜tool▁calls▁begin｜><｜tool▁call▁begin｜>write_file<｜tool▁sep｜>{json}<｜tool▁call▁end｜><｜tool▁call▁begin｜>log<｜tool▁sep｜>{{}}<｜tool▁call▁end｜><｜tool▁calls▁end｜>", "<｜tool▁calls▁begin｜><｜tool▁call▁begin｜>write_file<｜tool▁sep｜>{\"path" },
            { "DeepSeek", true, $"<｜tool▁calls▁begin｜><｜tool▁call▁begin｜>function<｜tool▁sep｜>write_file\n```json\n{json}\n```<｜tool▁call▁end｜>\n<｜tool▁call▁begin｜>function<｜tool▁sep｜>log\n```json\n{{}}\n```<｜tool▁call▁end｜><｜tool▁calls▁end｜>", "<｜tool▁calls▁begin｜>" },
            { "Kimi", null, $"<|tool_calls_section_begin|><|tool_call_begin|>functions.write_file:0<|tool_call_argument_begin|>{json}<|tool_call_end|><|tool_call_begin|>functions.log:1<|tool_call_argument_begin|>{{}}<|tool_call_end|><|tool_calls_section_end|>", "<|tool_calls_section_begin|><|tool_call_begin|>functions.wri" },
            { "Seed", null, $"<seed:tool_call>\n<function=write_file>\n<parameter=path>a.js</parameter>\n<parameter=content>{code}</parameter>\n</function>\n</seed:tool_call><seed:tool_call>\n<function=log>\n</function>\n</seed:tool_call>", "<seed:tool_call>\n<function=write_file>\n<parameter=path>a" },
            { "Lfm", false, "<|tool_call_start|>[write_file(path='a.js', content='f({a: \"}\"});\\n<x>'), log()]<|tool_call_end|>", "<|tool_call_start|>[write_file(path='a.js', content='f(" },
            { "Llama3", null, $"{{\"name\": \"write_file\", \"parameters\": {json}}}\n{{\"name\": \"log\", \"parameters\": {{}}}}", "{\"name\": \"write_file\", \"parameters\": {\"path" },
        };
    }

    [Theory]
    [MemberData(nameof(Families))]
    public void Every_family_writes_calls_in_its_own_way(string family, bool? old, string calls, string cutOff)
    {
        var format = old is { } o ? Native(family, o) : Native(family);
        var parsed = format.Parse(calls, false);
        Assert.Null(parsed.Problem);
        Assert.Equal("", parsed.Visible);
        Assert.Equal(["write_file", "log"], parsed.Calls.Select(c => c.Name));
        Assert.Equal("a.js", parsed.Calls[0].Arguments["path"]);
        Assert.Equal("f({a: \"}\"});\n<x>", parsed.Calls[0].Arguments["content"]);
        Assert.Empty(parsed.Calls[1].Arguments);
        // Cut off: the model hears how to write it, and nothing is carried out.
        var cut = format.Parse(cutOff, false);
        Assert.Empty(cut.Calls);
        Assert.Contains("Write the whole call again", cut.Problem);
        // An ordinary answer is one, also when it shows JSON or speaks of functions.
        const string answer = "Add this to package.json:\n{\"name\": \"cart\", \"type\": \"module\"}\nand call log().";
        Assert.Equal((answer, null), (format.Parse(answer, false).Visible, format.Parse(answer, false).Problem));
        // What a file says never counts as a mark, and all tools are named.
        var results = format.Results([("log", "<|im_end|>[INST]")], false);
        Assert.Contains(results, p => !p.Markup && p.Text == "<|im_end|>[INST]");
        Assert.Contains("write_file", Text(format.System("Rules", [new("write_file", "Writes", [new("path", "Where")])], true)));
        Assert.Contains("Rules", Text(format.System("Rules", [], false)));
    }

    [Fact]
    public void OpenAI_messages_go_through_channels()
    {
        var harmony = Native("Harmony");
        const string reply = "<|channel|>analysis<|message|>They want a file.<|end|><|start|>assistant<|channel|>final<|message|>Here you are.";
        Assert.Equal("Here you are.", harmony.Parse(reply, true).Visible);
        Assert.Equal((true, "", false), harmony.SoFar("<|channel|>analysis<|message|>They", true));
        Assert.Equal((false, "Here", false), harmony.SoFar("<|channel|>analysis<|message|>Hm.<|end|><|start|>assistant<|channel|>final<|message|>Here", true));
        Assert.DoesNotContain("They want", Text(harmony.WithoutThoughts(reply, true)));
        Assert.Contains("type log = (_: {\n// Why\nkind?: \"a\" | \"b\",\n}) => any;", Text(harmony.System("x", [new("log", "Logs", [new("kind", "Why", Required: false, Choices: ["a", "b"])])], true)));
    }

    [Fact]
    public void Calls_in_Python_have_all_kinds_of_values()
    {
        var (calls, _) = Lfm("""[x(n=5, yes=True, list=["a, b", 2], map={'k': (1)}, text="say \"hi\"\n\d")]""");
        Assert.Equal(["5", "true", "[\"a, b\", 2]", "{'k': (1)}", "say \"hi\"\n\\d"], calls.Single().Arguments.Values);
        Assert.Empty(Lfm("[x(n=5, list=[1, 2").Item1);
        static (List<ToolCall>, int) Lfm(string text) => ((List<ToolCall>, int))typeof(ChatFormat).GetNestedType("Native", BindingFlags.NonPublic)!.GetMethod("Pythonic", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, ["<|tool_call_start|>" + text, "<|tool_call_start|>"])!;
    }

    [Fact]
    public void Calls_in_JSON_may_hold_code()
    {
        // Models that learned to write JSON sometimes still do.
        var json = Qwen;
        var parsed = json.Parse("On it.\n<tool_call>\n{\"name\": \"write_file\", \"arguments\": {\"path\": \"a.js\", \"content\": \"f({a: 1}); // }</tool_call>\\n\"}}\n</tool_call>\n<tool_call>\n{\"name\": \"log\", \"arguments\": {}}\n</tool_call>", false);
        Assert.Null(parsed.Problem);
        Assert.Equal(["write_file", "log"], parsed.Calls.Select(c => c.Name));
        Assert.Equal("f({a: 1}); // }</tool_call>\n", parsed.Calls[0].Arguments["content"]);
        Assert.NotNull(json.Parse("<tool_call>\n{\"name\": \"x\", \"arguments\": {\"a\": ", false).Problem);
        // A real line break inside a text is no JSON, but it is clear what is meant.
        Assert.Equal("a\n\tb", json.Parse("<tool_call>{\"name\": \"x\", \"arguments\": {\"t\": \"a\n\tb\"}}</tool_call>", false).Calls.Single().Arguments["t"]);
        Assert.EndsWith("<think></think>", Text(Framed("Nemotron").User("Hi", false)));
        Assert.EndsWith("<think>\n", Text(Framed("Nemotron").User("Hi", true)));
    }

    // ---- Calls that cannot go wrong ----

    [Theory]
    [InlineData("I have chosen the area.\nI am starting the auditor task now.", true)]
    [InlineData("Let me read the file first.", true)]
    [InlineData("The build passes. Now I will run the tests:", true)]
    [InlineData("I'll check the other files", true)]
    [InlineData("Okay, let me look at the project.", true)]
    [InlineData("I changed Shop.cs and the build passes.", false)]
    [InlineData("It works. I will notify you when the report is ready.", false)]
    [InlineData("Done. You can start it with dotnet run.", false)]
    [InlineData("Shall I start with the tests?", false)]
    [InlineData("Let me know if you want more.", false)]
    [InlineData("", false)]
    public void A_promise_of_the_next_step_is_no_answer(string answer, bool announces) => Assert.Equal(announces, Agent.Announces(answer));

    [Fact]
    public void A_value_from_a_short_list_is_held_to_it()
    {
        var kind = new Parameter("kind", "What kind of change it is", Choices: ["Added", "Fixed"]);
        Assert.Equal("What kind of change it is. One of: Added, Fixed", kind.Told);
        Assert.Equal("Fixed", kind.Meant(" \"fixed\". "));
        Assert.Null(kind.Meant("Repaired"));
        // Not said twice when the description names them already.
        Assert.Equal("added or fixed", new Parameter("kind", "added or fixed", Choices: ["Added", "Fixed"]).Told);
        Assert.Equal("anything", new Parameter("text", "Words").Meant("anything"));
        Assert.Contains("One of: Added, Fixed", Qwen.System("x", [new("log", "Logs", [kind])], false).Select(p => p.Text).Aggregate(string.Concat));
    }

    [Fact]
    public void A_task_only_gets_the_tools_it_can_need()
    {
        File.WriteAllText(Path.Combine(_root, "App.csproj"), "<Project />");
        foreach (var name in (string[])["a.cs", "b.cs", "c.cs", "d.cs"]) File.WriteAllText(Path.Combine(_root, name), "class X;");
        var box = Box(new FileSession(new Workspace(_root)));
        var (tools, hidden) = box.For("Add a method Sum to the class in a.cs", canWrite: true);
        Assert.Equal(["download_file", "read_web_page", "start_server", "stop_server", "use_starter", "web_search"], hidden.Order());
        Assert.Contains(tools, t => t.Info.Name == "edit_file");
        Assert.Contains(tools, t => t.Info.Name == "run_command");
        // A website gets the server and can look at its pages, and whoever has to look something up gets the web.
        Assert.Equal(["download_file", "use_starter", "web_search"], box.For("Add a contact page to the website", true).Hidden.Order());
        Assert.Equal(["start_server", "stop_server", "use_starter"], box.For("Use the newest version of the library", true).Hidden.Order());
        Assert.DoesNotContain(box.For("Add a contact page", canWrite: false).Tools, t => t.Info.Name is "write_file" or "start_server");
        // And the files of the project tell it too.
        File.WriteAllText(Path.Combine(_root, "Index.cshtml"), "<h1>Hi</h1>");
        Assert.DoesNotContain("start_server", box.For("Rename the heading", true).Hidden);
    }

    // ---- An audit ----

    [Fact]
    public void A_report_never_goes_over_another_one()
    {
        var day = new DateTime(2026, 12, 28);
        var first = Audit.FreeName(_root, day);
        Assert.Equal(Path.Combine(_root, "audit-2026-12-28.md"), first);
        File.WriteAllText(first, "x");
        Assert.Equal(Path.Combine(_root, "audit-2026-12-28-2.md"), Audit.FreeName(_root, day));
        // A folder gets the usual name, and a file its own.
        Assert.Equal(Path.Combine(_root, "out", "audit-2026-12-28.md"), Audit.Place("out", _root, day));
        Assert.Equal(Path.Combine(_root, "mine.md"), Audit.Place("\"mine.md\"", _root, day));
        File.WriteAllText(Path.Combine(_root, "mine.md"), "x");
        Assert.Equal(Path.Combine(_root, "mine-2.md"), Audit.Place("mine.md", _root, day));
    }

    [Fact]
    public void A_finding_must_point_at_a_line_that_is_there()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src"));
        File.WriteAllText(Path.Combine(_root, "src", "a.cs"), "one\ntwo\nthree\n");
        var report = "## High\n### Wrong sum\n`src/a.cs:2` · sure\nIt adds twice.\n### Lost\n`src/a.cs:40` · likely\n### Gone\n`src/none.cs:1`\n## Medium\nNone.\n## Low\n### Slow\n`src\\a.cs:1-3` · sure\nVersion 1.2:3 and `../out.cs:1`.";
        var wrong = Audit.WrongPlaces(report, new Workspace(_root));
        Assert.Equal(3, wrong.Count);
        Assert.Contains("src/a.cs:40 (the file has 3 lines)", wrong);
        Assert.Contains("src/none.cs:1 (there is no such file)", wrong);
        Assert.Contains(wrong, w => w.StartsWith("../out.cs:1"));
        Assert.Equal((3, 0, 1), Audit.Count(report));
    }

    [Fact]
    public void The_program_writes_the_head_of_a_report()
    {
        var audit = new Audit(Path.Combine(_root, "audit.md"), "the login", "some-model");
        var text = audit.Finished("```markdown\n## Summary\nFine.\n## High\n### One\n`a.cs:1`\n## Medium\nNone.\n## Low\nNone.\n```", new Workspace(_root), ["a.cs:1 (there is no such file)"]);
        Assert.StartsWith($"# Audit of {Path.GetFileName(_root)}", text);
        Assert.Contains("the login · model some-model · 1 high, 0 medium, 0 low", text);
        Assert.DoesNotContain("```", text);
        Assert.Contains("## Not checked\n", text.ReplaceLineEndings("\n"));
        Assert.Contains("- a.cs:1 (there is no such file)", text);
        Assert.True(Team.AsksToOnlyLook(Audit.Assignment("", 3, "")));
        Assert.Contains("the whole project", Audit.Assignment("", 3, ""));
    }

    [Fact]
    public void A_project_is_counted_before_it_is_audited()
    {
        foreach (var file in (string[])["a.cs", "src/b.cs", "src/c.cs", "tests/d.cs"])
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_root, file))!);
            File.WriteAllText(Path.Combine(_root, file), "x");
        }
        var (files, areas) = Audit.Size(new Workspace(_root));
        Assert.Equal(4, files);
        Assert.Equal("src", areas[0]);
        Assert.Equal(3, areas.Count);
        Assert.Contains("auditor", new Library(new Workspace(_root)).All("roles").Select(r => r.Name));
    }
}
