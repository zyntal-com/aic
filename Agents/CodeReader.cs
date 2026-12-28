using System.Text;
using System.Text.RegularExpressions;

namespace AiCoding.Agents;

/// <summary>
/// Finds the classes, methods and functions in a source file. No compiler: it knows just enough of every language to say what is where,
/// also in code that does not build at the moment.
/// </summary>
static partial class CodeReader
{
    enum Family { CSharp, Java, Script, Php, Python, Go, Rust, Cpp, PowerShell, Css, Sql, Pawn }

    static readonly Dictionary<string, Family> Families = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = Family.CSharp, [".java"] = Family.Java, [".kt"] = Family.Java,
        [".js"] = Family.Script, [".mjs"] = Family.Script, [".cjs"] = Family.Script, [".jsx"] = Family.Script, [".ts"] = Family.Script, [".tsx"] = Family.Script, [".mts"] = Family.Script, [".cts"] = Family.Script, [".vue"] = Family.Script, [".svelte"] = Family.Script,
        [".php"] = Family.Php, [".py"] = Family.Python, [".go"] = Family.Go, [".rs"] = Family.Rust,
        [".c"] = Family.Cpp, [".h"] = Family.Cpp, [".cpp"] = Family.Cpp, [".hpp"] = Family.Cpp, [".cc"] = Family.Cpp, [".cxx"] = Family.Cpp,
        [".ps1"] = Family.PowerShell, [".psm1"] = Family.PowerShell, [".css"] = Family.Css, [".scss"] = Family.Css, [".less"] = Family.Css, [".sql"] = Family.Sql, [".sp"] = Family.Pawn, [".inc"] = Family.Pawn,
    };

    /// <summary>Languages that are code too, but that this does not read.</summary>
    static readonly Dictionary<string, string> Others = new(StringComparer.OrdinalIgnoreCase)
    {
        [".rb"] = "Ruby", [".lua"] = "Lua", [".dart"] = "Dart", [".swift"] = "Swift", [".scala"] = "Scala", [".vb"] = "Visual Basic", [".fs"] = "F#", [".pas"] = "Pascal", [".dpr"] = "Pascal", [".pl"] = "Perl", [".pm"] = "Perl",
        [".r"] = "R", [".ex"] = "Elixir", [".exs"] = "Elixir", [".erl"] = "Erlang", [".hs"] = "Haskell", [".clj"] = "Clojure", [".zig"] = "Zig", [".m"] = "Objective-C", [".mm"] = "Objective-C", [".f90"] = "Fortran", [".asm"] = "Assembler",
        [".s"] = "Assembler", [".nim"] = "Nim", [".jl"] = "Julia", [".groovy"] = "Groovy", [".cbl"] = "COBOL", [".sh"] = "shell scripts", [".bat"] = "batch files", [".cmd"] = "batch files", [".gd"] = "GDScript", [".hx"] = "Haxe",
    };

    /// <summary>The name of a language that is not read, or null.</summary>
    public static string? Other(string extension) => Others.GetValueOrDefault(extension);

    public static bool Knows(string extension) => Families.ContainsKey(extension);

    public static List<Symbol> Read(string text, string extension)
    {
        if (!Families.TryGetValue(extension, out var family)) return [];
        text = Workspace.Lines(text);   // the same lines as read_file counts
        // This ending is used by two languages.
        if (family == Family.Pawn && text.AsSpan(0, Math.Min(500, text.Length)).Contains("<?", StringComparison.Ordinal)) family = Family.Php;
        // Code that a program made or squeezed together tells nobody anything.
        if (text.Length > 20000 && text.Length / (text.AsSpan().Count('\n') + 1) > 300) return [];
        var bare = Mask(text, family);
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++) if (text[i] == '\n') starts.Add(i + 1);
        int LineOf(int at) => starts.BinarySearch(at) is >= 0 and var exact ? exact + 1 : ~starts.BinarySearch(at);
        return family == Family.Python ? ReadPython(text, bare, starts) : ReadBraces(text, bare, family, LineOf);
    }

    // ---- Languages with braces ----

    static List<Symbol> ReadBraces(string text, string bare, Family family, Func<int, int> lineOf)
    {
        var found = new List<(int At, string Kind, string Name)>();
        foreach (Match m in Types(family).Matches(bare)) found.Add((m.Index + Lead(m), Kind(m.Groups["kind"].Value), m.Groups["name"].Value));
        var types = found.ToList();
        if (Functions(family) is { } functions) foreach (Match m in functions.Matches(bare)) if (family is not (Family.Cpp or Family.Pawn) || !NotNames.Contains(m.Groups["name"].Value)) found.Add((m.Index + Lead(m), family is Family.Css ? "rule" : "function", m.Groups["name"].Value.Trim()));

        // How deep every place is, and where every block ends.
        var depth = new int[bare.Length + 1];
        var ends = new Dictionary<int, int>();
        var open = new Stack<int>();
        for (var i = 0; i < bare.Length; i++)
        {
            depth[i] = open.Count;
            if (bare[i] == '{') open.Push(i);
            else if (bare[i] == '}' && open.TryPop(out var start)) { ends[start] = i; depth[i] = open.Count; }
        }
        depth[bare.Length] = open.Count;

        (int Body, int End) BlockOf(int at)
        {
            // Up to the body, or to the end of a declaration without one.
            var round = 0;
            for (var i = at; i < bare.Length; i++)
            {
                if (bare[i] is '(' or '[') round++;
                else if (bare[i] is ')' or ']') round--;
                else if (round <= 0 && bare[i] == '{') return (i, ends.GetValueOrDefault(i, bare.Length - 1));
                else if (round <= 0 && bare[i] == ';') return (i, i);
            }
            return (bare.Length, bare.Length - 1);
        }

        // Nobody nests types this deep. Without a limit, a broken file with thousands of open braces would take minutes.
        var blocks = types.Where(t => t.Kind != "table" && depth[t.At] < 8).Select(t => (t.At, t.Name, Block: BlockOf(t.At))).ToList();
        if (Members(family) is { } members)
            foreach (var (_, type, (body, end)) in blocks.Where(b => b.Block.End > b.Block.Body))
                foreach (Match m in members.Matches(bare[(body + 1)..end]))
                {
                    var at = body + 1 + m.Index + Lead(m);
                    // Only directly in the type: deeper are the insides of its methods.
                    if (depth[at] != depth[body] + 1 || family != Family.Script && NotNames.Contains(m.Groups["name"].Value) || NotNames.Contains(m.Groups["result"].Value.Trim())) continue;
                    var tail = m.Groups["tail"].Value;
                    found.Add((at, tail == "(" ? "method" : m.Value.Contains("const ") ? "constant" : tail is "{" or "=>" ? "property" : "field", m.Groups["name"].Value));
                }

        var symbols = new List<Symbol>();
        foreach (var (at, kind, name) in found.DistinctBy(f => f.At).OrderBy(f => f.At))
        {
            var (body, end) = BlockOf(at);
            if (family == Family.Sql || kind == "rule") body = bare.IndexOfAny(['{', '(', '\n'], at) is >= 0 and var stop ? stop : bare.Length;
            // The smallest type around it.
            var parent = blocks.Where(b => b.At < at && b.Block.Body < at && at < b.Block.End).OrderByDescending(b => b.Block.Body).Select(b => b.Name).FirstOrDefault() ?? "";
            if (family == Family.Go && Receiver().Match(bare, at, Math.Min(120, bare.Length - at)) is { Success: true } receiver) parent = receiver.Groups[1].Value;
            // "=> ..." is the inside of a short member, and not its declaration.
            var arrow = family is Family.CSharp ? bare.IndexOf("=>", at, Math.Max(0, Math.Min(body, bare.Length) - at), StringComparison.Ordinal) : -1;
            var until = arrow > 0 ? arrow : kind is "field" or "constant" && bare.IndexOf('=', at) is > 0 and var equals && equals < body ? equals : body;
            symbols.Add(new(kind, name, OneLine(text[at..Math.Clamp(until, at, text.Length)]), lineOf(at), kind is "field" or "constant" or "rule" ? lineOf(at) : lineOf(Math.Min(end, bare.Length - 1)), parent, About(text, at)));
        }
        return symbols;
    }

    static int Lead(Match m) => m.Value.Length - m.Value.TrimStart().Length;

    static string Kind(string word) => Regex.Replace(word.ToLowerInvariant(), @"\s+", " ") switch
    {
        "record struct" or "record class" => "record", "enum class" => "enum", "data class" or "sealed class" => "class", "procedure" or "function" => "function", "view" => "table", "mod" or "namespace" or "impl" => "type", "enum struct" => "struct", "methodmap" => "class", var other => other,
    };

    static string OneLine(string declaration)
    {
        var line = Spaces().Replace(declaration, " ").Trim().TrimEnd('=', ':', ',').TrimEnd();
        return line.Length <= 180 ? line : line[..180] + "...";
    }

    /// <summary>The first sentence of the comment above a declaration.</summary>
    static string About(string text, int at)
    {
        var lines = new List<string>();
        var end = text.LastIndexOf('\n', Math.Max(0, at - 1));
        while (end > 0 && lines.Count < 40)
        {
            var start = text.LastIndexOf('\n', end - 1) + 1;
            var line = text[start..end].Trim();
            if (line.StartsWith("///") || line.StartsWith("//") || line.StartsWith('*') || line.StartsWith("/*") || line.StartsWith('#') && !line.StartsWith("#[")) lines.Insert(0, line);
            // Attributes stand between a comment and what it is about.
            else if (!(line.StartsWith('[') || line.StartsWith('@') || line.StartsWith("#["))) break;
            end = start - 1;
        }
        var said = Spaces().Replace(CommentMarks().Replace(string.Join('\n', lines), " "), " ").Trim();
        if (Regex.Match(said, @"^(.+?[.!?])(?:\s|$)") is { Success: true } first) said = first.Groups[1].Value;
        return said.Length <= 140 ? said : said[..140] + "...";
    }

    // ---- Python ----

    static List<Symbol> ReadPython(string text, string bare, List<int> starts)
    {
        var symbols = new List<Symbol>();
        var around = new Stack<(int Indent, string Name, bool IsClass)>();
        var lines = bare.Split('\n');
        foreach (Match m in PythonDeclaration().Matches(bare))
        {
            var at = m.Index + m.Groups["indent"].Length;
            var indent = m.Groups["indent"].Length;
            var line = starts.BinarySearch(m.Index) is >= 0 and var exact ? exact : ~starts.BinarySearch(m.Index) - 1;
            while (around.Count > 0 && around.Peek().Indent >= indent) around.Pop();
            var isClass = m.Groups["kind"].Value == "class";
            // A function inside a function is nobody else's business.
            if (around.Count > 0 && !around.Peek().IsClass) continue;
            var parent = around.Count > 0 ? around.Peek().Name : "";
            var last = line;
            var end = DefinitionEnd(bare, at);
            for (var i = line + 1; i < lines.Length; i++)
            {
                if (lines[i].Trim() == "") continue;
                if (lines[i].Length - lines[i].TrimStart().Length <= indent && starts[i] > end) break;
                last = i;
            }
            var doc = Regex.Match(text[Math.Min(end + 1, text.Length)..Math.Min(text.Length, end + 400)], "^\\s*[rRuU]?(?:\"\"\"|''')\\s*(.+?)(?:\\.\\s|\\n|\"\"\"|''')", RegexOptions.Singleline);
            symbols.Add(new(isClass ? "class" : parent != "" ? "method" : "function", m.Groups["name"].Value, OneLine(text[at..end]), line + 1, last + 1, parent, doc.Success ? OneLine(doc.Groups[1].Value) : ""));
            around.Push((indent, m.Groups["name"].Value, isClass));
        }
        return symbols;

        static int DefinitionEnd(string bare, int at)
        {
            var round = 0;
            for (var i = at; i < bare.Length; i++)
                if (bare[i] is '(' or '[' or '{') round++; else if (bare[i] is ')' or ']' or '}') round--; else if (bare[i] == ':' && round <= 0) return i;
            return bare.Length;
        }
    }

    // ---- Texts and comments out ----

    /// <summary>The same text, with spaces instead of comments and texts, so that braces and words in those do not count.</summary>
    static string Mask(string text, Family family)
    {
        var bare = text.ToCharArray();
        var i = 0;
        void Blank(int to) { for (to = Math.Min(to, bare.Length); i < to; i++) if (bare[i] != '\n') bare[i] = ' '; }
        int After(string mark, int from) => text.IndexOf(mark, from, StringComparison.Ordinal) is >= 0 and var at ? at + mark.Length : text.Length;
        var hash = family is Family.Python or Family.PowerShell or Family.Php;
        var slashes = family is not (Family.Python or Family.PowerShell or Family.Sql);
        while (i < text.Length)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (slashes && c == '/' && next == '/' && !(family == Family.Css && i > 0 && text[i - 1] == ':')) Blank(After("\n", i) - 1);
            else if (c == '/' && next == '*' && (slashes || family == Family.Sql)) Blank(After("*/", i + 2));
            else if (family == Family.PowerShell && c == '<' && next == '#') Blank(After("#>", i + 2));
            else if (family == Family.Sql && c == '-' && next == '-') Blank(After("\n", i) - 1);
            else if (hash && c == '#' && !(family == Family.Php && next == '[')) Blank(Math.Max(i + 1, After("\n", i) - 1));
            else if (family is Family.CSharp or Family.Python or Family.Java && c == '"' && string.CompareOrdinal(text, i, "\"\"\"", 0, 3) == 0) Blank(After("\"\"\"", i + 3));
            else if (family == Family.Python && c == '\'' && string.CompareOrdinal(text, i, "'''", 0, 3) == 0) Blank(After("'''", i + 3));
            else if (family == Family.CSharp && c == '"' && i > 0 && (text[i - 1] == '@' || i > 1 && text[i - 1] == '$' && text[i - 2] == '@'))
            {
                var end = i + 1;
                while (end < text.Length && (text[end] != '"' || end + 1 < text.Length && text[end + 1] == '"')) end += text[end] == '"' ? 2 : 1;
                Blank(end + 1);
            }
            else if (c == '"' || c == '\'' && !(family == Family.Rust) || c == '`' && family is Family.Script or Family.Go)
            {
                if (c == '`' && !(family is Family.Script or Family.Go)) { i++; continue; }
                var end = i + 1;
                var escape = family == Family.PowerShell ? '`' : '\\';
                // A text on one line ends there, whatever is missing: otherwise one odd quote would hide the rest of the file.
                while (end < text.Length && text[end] != c && (text[end] != '\n' || c == '`' || family is Family.Php or Family.PowerShell)) end += text[end] == escape && !(c == '`' && family == Family.Go) ? 2 : 1;
                Blank(end + 1);
            }
            else i++;
        }
        return new string(bare);
    }

    // ---- What a declaration looks like ----

    static readonly HashSet<string> NotNames = ["if", "for", "foreach", "while", "switch", "catch", "return", "else", "using", "lock", "function", "new", "throw", "await", "case", "do", "try", "finally", "when", "where", "yield", "get", "set", "init", "add", "remove", "class", "struct", "record", "interface", "enum", "import", "export", "default", "typeof", "delete", "with", "fixed", "checked", "unchecked"];

    static Regex Types(Family family) => family switch
    {
        Family.CSharp => CSharpType(), Family.Java => JavaType(), Family.Script => ScriptType(), Family.Php => PhpType(), Family.Go => GoType(), Family.Rust => RustType(), Family.Cpp => CppType(), Family.Sql => SqlType(), Family.Pawn => PawnType(), _ => Nothing(),
    };

    static Regex? Functions(Family family) => family switch
    {
        Family.Script => ScriptFunction(), Family.Php => PhpFunction(), Family.Go => GoFunction(), Family.Rust => RustFunction(), Family.PowerShell => PowerShellFunction(), Family.Css => CssRule(), Family.Cpp => CppFunction(), Family.Pawn => PawnFunction(), Family.Java => KotlinFunction(), _ => null,
    };

    static Regex? Members(Family family) => family switch { Family.CSharp or Family.Java => TypedMember(), Family.Cpp or Family.Pawn => CppMember(), Family.Script => ScriptMember(), _ => null };

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"</?\w+[^>\n]*>|^\s*(?:///?|/\*+|\*+/?|#+)|\*+/", RegexOptions.Multiline, 1000)] private static partial Regex CommentMarks();
    [GeneratedRegex("(?!)")] private static partial Regex Nothing();
    [GeneratedRegex(@"^[ \t]*(?:(?:public|private|protected|internal|static|abstract|sealed|partial|readonly|ref|file|unsafe|new)[ \t]+)*(?<kind>record[ \t]+(?:struct|class)|class|struct|interface|enum|record)[ \t]+(?<name>\w+)", RegexOptions.Multiline, 1000)] private static partial Regex CSharpType();
    [GeneratedRegex(@"^[ \t]*(?:(?:public|private|protected|internal|static|abstract|final|sealed|open|inner|non-sealed)[ \t]+)*(?<kind>data[ \t]+class|sealed[ \t]+class|enum[ \t]+class|class|interface|enum|record|object)[ \t]+(?<name>\w+)", RegexOptions.Multiline, 1000)] private static partial Regex JavaType();
    [GeneratedRegex(@"^[ \t]*(?:export[ \t]+)?(?:default[ \t]+)?(?:declare[ \t]+)?(?:abstract[ \t]+)?(?:const[ \t]+(?=enum))?(?<kind>class|interface|enum|type|namespace)[ \t]+(?<name>\w+)(?=[ \t\n]*[<{=]|[ \t]+(?:extends|implements))", RegexOptions.Multiline, 1000)] private static partial Regex ScriptType();
    [GeneratedRegex(@"^[ \t]*(?:(?:abstract|final|readonly)[ \t]+)*(?<kind>class|interface|trait|enum)[ \t]+(?<name>\w+)", RegexOptions.Multiline, 1000)] private static partial Regex PhpType();
    [GeneratedRegex(@"^type[ \t]+(?<name>\w+)(?:\[[^\]]*\])?[ \t]+(?<kind>struct|interface)", RegexOptions.Multiline, 1000)] private static partial Regex GoType();
    [GeneratedRegex(@"^[ \t]*(?:pub(?:\([^)]*\))?[ \t]+)?(?:unsafe[ \t]+)?(?<kind>struct|enum|trait|impl|mod)(?:<[^>\n]*>)?[ \t]+(?:[\w:<>, ']+[ \t]+for[ \t]+)?(?<name>\w+)", RegexOptions.Multiline, 1000)] private static partial Regex RustType();
    [GeneratedRegex(@"^[ \t]*(?:template[ \t]*<[^>\n]*>[ \t]*)?(?:typedef[ \t]+)?(?<kind>enum[ \t]+class|class|struct|enum|namespace)[ \t]+(?:\w+[ \t]+(?=\w+[ \t]*(?:final[ \t]*)?[:{\n]))?(?<name>\w+)(?=[^;()\n]*(?:\{|\n))", RegexOptions.Multiline, 1000)] private static partial Regex CppType();
    [GeneratedRegex(@"^[ \t]*CREATE[ \t]+(?:OR[ \t]+(?:REPLACE|ALTER)[ \t]+)?(?:TEMP(?:ORARY)?[ \t]+)?(?<kind>TABLE|VIEW|PROCEDURE|FUNCTION)[ \t]+(?:IF[ \t]+NOT[ \t]+EXISTS[ \t]+)?(?:[\[`""]?\w+[\]`""]?\.)?[\[`""]?(?<name>\w+)", RegexOptions.Multiline | RegexOptions.IgnoreCase, 1000)] private static partial Regex SqlType();

    // A method, property or field of C# and Java, or a constructor, which has no type in front of it.
    [GeneratedRegex(@"^[ \t]*(?:(?:public|private|protected|internal|static|virtual|override|abstract|sealed|async|readonly|partial|extern|unsafe|new|required|const|volatile|final|synchronized|native|default|event|implicit|explicit)[ \t]+)*(?:(?<result>(?:[\w.]+|\([^()\n]*\))(?:<[^;={}\n]*>)?(?:\[[,\]]*)*\??)[ \t]+)?(?<name>\w+)(?:<[^>()\n]*>)?[ \t]*(?:\n[ \t]*)?(?<tail>\(|\{|=>|=|;)", RegexOptions.Multiline, 1000)] private static partial Regex TypedMember();
    [GeneratedRegex(@"^[ \t]*(?:(?:public|private|protected|static|readonly|abstract|override|async|get|set|declare)[ \t]+)*[*#]?(?<result>)(?<name>\w+)[ \t]*(?:<[^>()\n]*>)?(?:[?!]?:[^=;({\n]*(?==))?[ \t]*(?:=[ \t]*(?:async[ \t]*)?)?(?<tail>\()", RegexOptions.Multiline, 1000)] private static partial Regex ScriptMember();
    [GeneratedRegex(@"^(?:export[ \t]+)?(?:default[ \t]+)?(?:declare[ \t]+)?(?:async[ \t]+)?function[ \t]*\*?[ \t]*(?<name>\w+)|^(?:export[ \t]+)?(?:const|let|var)[ \t]+(?<name>\w+)[^=\n]*=[ \t]*(?:async[ \t]*)?(?:function\b|\([^)\n]*\)[^=\n]*=>|\w+[ \t]*=>|\(\s*$)", RegexOptions.Multiline, 1000)] private static partial Regex ScriptFunction();
    [GeneratedRegex(@"^[ \t]*(?:(?:public|private|protected|static|abstract|final)[ \t]+)*function[ \t]+&?(?<name>\w+)", RegexOptions.Multiline, 1000)] private static partial Regex PhpFunction();
    [GeneratedRegex(@"^func[ \t]+(?:\([^)\n]*\)[ \t]*)?(?<name>\w+)", RegexOptions.Multiline, 1000)] private static partial Regex GoFunction();
    [GeneratedRegex(@"\Gfunc[ \t]+\([ \t]*(?:\w+[ \t]+)?\*?(\w+)")] private static partial Regex Receiver();
    [GeneratedRegex(@"^[ \t]*(?:pub(?:\([^)]*\))?[ \t]+)?(?:(?:const|async|unsafe|extern)[ \t]+)*fn[ \t]+(?<name>\w+)", RegexOptions.Multiline, 1000)] private static partial Regex RustFunction();
    [GeneratedRegex(@"^[ \t]*(?:(?:public|private|protected|internal|override|open|suspend|inline|operator|abstract)[ \t]+)*fun[ \t]+(?:<[^>\n]*>[ \t]*)?(?:[\w<>?]+\.)?(?<name>\w+)(?=[ \t]*\()", RegexOptions.Multiline, 1000)] private static partial Regex KotlinFunction();
    [GeneratedRegex(@"^[ \t]*(?:function|filter)[ \t]+(?:\w+:)?(?<name>[\w-]+)", RegexOptions.Multiline | RegexOptions.IgnoreCase, 1000)] private static partial Regex PowerShellFunction();
    // Beginning at the left, with a body: a call inside a function stands further to the right.
    [GeneratedRegex(@"^(?!(?:if|for|while|switch|return|else|do|typedef|using|namespace|class|struct|enum)\b)[\w:*&<>,~ \t]+?[ \t*&](?<name>[\w:~]+)[ \t]*\([^;{}]{0,2000}?\)[^;{}()]{0,300}(?=\{)", RegexOptions.Multiline, 1000)] private static partial Regex CppFunction();
    [GeneratedRegex(@"^[ \t]*(?:(?:virtual|static|inline|const|constexpr|explicit|friend|public|property|unsigned)[ \t]+)*(?<result>[\w:]+(?:<[^;={}\n]*>)?[ \t*&]+)?(?<name>~?\w+)[ \t]*(?<tail>\()", RegexOptions.Multiline, 1000)] private static partial Regex CppMember();
    [GeneratedRegex(@"^(?<kind>enum[ \t]+struct|enum|methodmap|struct)[ \t]+(?<name>\w+)", RegexOptions.Multiline, 1000)] private static partial Regex PawnType();
    // Of SourceMod, with the new and the old way to write a type. Only a native or a forward has no body.
    [GeneratedRegex(@"^(?:(?:native|forward)[ \t]+(?:[\w\[\]]+(?:[ \t]+|:))?(?<name>\w+)[ \t]*\(|(?!(?:if|for|while|switch|return|else|do|enum|struct|methodmap)\b)(?:(?:public|stock|static)[ \t]+)*(?:[\w\[\]]+(?:[ \t]+|:))?(?<name>\w+)[ \t]*\([^;{}]{0,2000}?\)\s{0,100}(?=\{))", RegexOptions.Multiline, 1000)] private static partial Regex PawnFunction();
    [GeneratedRegex(@"^(?<name>[.#:@\w\[*][^{};\n]{0,300})(?=\{)", RegexOptions.Multiline, 1000)] private static partial Regex CssRule();
    [GeneratedRegex(@"^(?<indent>[ \t]*)(?:async[ \t]+)?(?<kind>def|class)[ \t]+(?<name>\w+)", RegexOptions.Multiline, 1000)] private static partial Regex PythonDeclaration();
}
