using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AiCoding.Engine;

abstract partial class ChatFormat
{
    /// <summary>
    /// The conversations of the other families: each has its own marks, but they are all built in the same way. What is written
    /// here comes from the template that the makers publish with their model.
    /// </summary>
    sealed partial class Native : ChatFormat
    {
        /// <summary>What comes before the instructions, with the tools when those come first.</summary>
        public required Func<IReadOnlyList<ToolInfo>, bool, string> Begin { get; init; }
        /// <summary>The tools, when they come behind the instructions.</summary>
        public Func<IReadOnlyList<ToolInfo>, string> Tools { get; init; } = _ => "";
        public required string EndSystem { get; init; }
        /// <summary>What stands in the place of the tools when there are none.</summary>
        public string NoTools { get; init; } = "";
        public required string OpenUser { get; init; }
        /// <summary>Closes a message of the user and opens the reply.</summary>
        public required Func<bool, string> Reply { get; init; }
        public required string CloseReply { get; init; }
        /// <summary>Closes a reply that ended in a call, when that is another mark.</summary>
        public string? CloseCall { get; init; }
        public string BeforeResults { get; init; } = "";
        /// <summary>What stands around the answer of a tool. The number counts the answers of one step.</summary>
        public required Func<string, int, (string Before, string After)> Around { get; init; }
        /// <summary>Closes the answers of the tools and opens the reply to them.</summary>
        public required Func<bool, string> ReplyToResults { get; init; }
        public string Thought { get; init; } = "<think>";
        public string EndThought { get; init; } = "</think>";
        public bool InThought { get; init; }
        public required string[] Marks { get; init; }
        public required string[] Turns { get; init; }
        public required Func<string, (List<ToolCall> Calls, int End)> Read { get; init; }
        /// <summary>How a call is written, to show to a model that did it wrongly.</summary>
        public required string Example { get; init; }
        /// <summary>Whether what looks like a call may also be ordinary text. Then only a real call counts.</summary>
        public bool Loose { get; init; }
        public Func<string, string> Clean { get; init; } = text => text;

        public override string ThoughtStart => Thought;
        public override string ThoughtEnd => EndThought;
        public override bool StartsInThought => InThought;
        protected override string[] CallMarks => Marks;
        protected override IReadOnlyList<string> TurnMarks => _turns ??= [.. EndsOfText.Concat(Turns).Distinct()];
        IReadOnlyList<string>? _turns;
        protected override string Shown(string text) => Clean(text);

        public override Part[] System(string text, IReadOnlyList<ToolInfo> tools, bool thinking) =>
            [Begin(tools, thinking), Part.Plain(text.Trim()), (tools.Count == 0 ? NoTools : Tools(tools)) + EndSystem + OpenUser];
        public override Part[] User(string text, bool thinking) => [Part.Plain(text), Reply(thinking)];
        public override Part[] EndReply => [CloseReply + OpenUser];
        public override Part[] Results(IReadOnlyList<(string Tool, string Result)> results, bool thinking) =>
            [(CloseCall ?? CloseReply) + BeforeResults, .. results.SelectMany((r, i) => Around(r.Tool, i) is var (before, after) ? (Part[])[before, Part.Plain(r.Result), after] : []), ReplyToResults(thinking)];

        protected override Parsed ParseCalls(string text)
        {
            var (calls, end) = Read(text);
            var first = FirstCall(text);
            if (Loose && calls.Count == 0 && (!text.TrimStart().StartsWith('{') && !text.Contains("<|python_tag|>") || first < 0 || ReadObject(text, text.IndexOf('{', first)) != null)) return new(text.Trim(), [], null);
            var isCutOff = first >= 0 && (calls.Count == 0 || FirstCall(text[end..]) >= 0);
            return new(Clean(first < 0 ? text : text[..first]).Trim(), calls, isCutOff
                ? $"Your function call was not complete, or not in the right form. Write the whole call again, like this: {Example} If the content was very long, write the file in smaller parts." : null);
        }

        // ---- Ways to write a call ----

        /// <summary>A mark, the name of the tool, and its values as one JSON object: Mistral, DeepSeek, Kimi and gpt-oss.</summary>
        static (List<ToolCall>, int) NameAndJson(string text, string mark)
        {
            var (calls, end) = (new List<ToolCall>(), 0);
            for (var at = 0; (at = text.IndexOf(mark, at, StringComparison.Ordinal)) >= 0;)
            {
                at += mark.Length;
                var values = text.IndexOf('{', at);
                if (values < 0 || values - at > 300 || NameInHead().Match(text[at..values]) is not { Success: true } name || ReadObject(text, values) is not var (given, close)) continue;
                calls.Add(new(name.Groups[1].Value, given.ToDictionary(p => p.Key, p => Plain(p.Value))));
                at = end = close;   // behind the whole object, as a file that is written may hold the same mark
            }
            return (calls, end);
        }

        // DeepSeek V3 writes "function" and a mark first, Kimi "functions." and a number behind the name.
        [GeneratedRegex(@"^\s*(?:function<[^>]+>)?(?:functions\.)?([\w\-.]+)")]
        private static partial Regex NameInHead();

        /// <summary>One JSON object that holds the name as well: Llama 3.</summary>
        static (List<ToolCall>, int) WholeJson(string text)
        {
            var (calls, end) = (new List<ToolCall>(), 0);
            foreach (Match m in ObjectWithName().Matches(text))
            {
                if (m.Index < end || ReadObject(text, m.Index) is not var (call, close)) continue;
                // Something else that has a name, such as a package.json in an answer, is no call.
                if (!(call.TryGetValue("parameters", out var given) || call.TryGetValue("arguments", out given)) || given.ValueKind != JsonValueKind.Object || call["name"].ValueKind != JsonValueKind.String) continue;
                var arguments = new Dictionary<string, string>();
                foreach (var p in given.EnumerateObject()) arguments[p.Name] = Plain(p.Value);
                calls.Add(new(call["name"].GetString()!, arguments));
                end = close;
            }
            return (calls, end);
        }

        [GeneratedRegex(@"\{\s*""name""\s*:")]
        private static partial Regex ObjectWithName();

        /// <summary>A block with a pair of tags for every value, in which code needs no escaping.</summary>
        static (List<ToolCall>, int) Tagged(string text, Regex call, Regex value)
        {
            var (calls, end) = (new List<ToolCall>(), 0);
            foreach (Match m in call.Matches(text))
            {
                var arguments = new Dictionary<string, string>();
                foreach (Match p in value.Matches(m.Groups["body"].Value)) arguments[p.Groups["name"].Value] = p.Groups["value"].Value;
                calls.Add(new(m.Groups["name"].Value, arguments));
                end = m.Index + m.Length;
            }
            return (calls, end);
        }

        const RegexOptions Lines = RegexOptions.Singleline;
        // A value ends at the closing tag that has another value or the end of the call behind it: a file may hold these tags too.
        [GeneratedRegex(@"<tool_call>\s*(?<name>[\w\-.]+)\s*(?<body>(?><arg_key>[\w\-]+</arg_key>\s*<arg_value>.*?</arg_value>(?=\s*(?:<arg_key>|</tool_call>))\s*)*)</tool_call>", Lines)]
        private static partial Regex GlmCall();
        [GeneratedRegex(@"<arg_key>(?<name>[\w\-]+)</arg_key>\s*<arg_value>(?<value>.*?)</arg_value>(?=\s*(?:<arg_key>|$))", Lines)]
        private static partial Regex GlmValue();
        [GeneratedRegex(@"<invoke name=""(?<name>[\w\-.]+)"">\s*(?<body>(?><parameter name=""[\w\-]+"">.*?</parameter>(?=\s*(?:<parameter name=|</invoke>))\s*)*)</invoke>", Lines)]
        private static partial Regex MiniMaxCall();
        [GeneratedRegex(@"<parameter name=""(?<name>[\w\-]+)"">(?<value>.*?)</parameter>(?=\s*(?:<parameter name=|$))", Lines)]
        private static partial Regex MiniMaxValue();
        [GeneratedRegex(@"<function=(?<name>[\w\-.]+)>\s*(?<body>(?><parameter=[\w\-]+>.*?</parameter>(?=\s*(?:<parameter=|</function>))\s*)*)</function>", Lines)]
        private static partial Regex SeedCall();
        [GeneratedRegex(@"<parameter=(?<name>[\w\-]+)>(?<value>.*?)</parameter>(?=\s*(?:<parameter=|$))", Lines)]
        private static partial Regex SeedValue();

        /// <summary>Calls written as in Python, in a list: [read_file(path="a.cs", start_line=5)]. LFM.</summary>
        internal static (List<ToolCall>, int) Pythonic(string text, string mark)
        {
            var (calls, end) = (new List<ToolCall>(), 0);
            for (var at = 0; (at = text.IndexOf(mark, at, StringComparison.Ordinal)) >= 0;)
            {
                at += mark.Length;
                void Skip() { while (at < text.Length && (char.IsWhiteSpace(text[at]) || text[at] == ',')) at++; }
                Skip();
                if (at < text.Length && text[at] == '[') at++;
                while (true)
                {
                    Skip();
                    if (FunctionName().Match(text, at) is not { Success: true } name) break;
                    at += name.Length;
                    var arguments = new Dictionary<string, string>();
                    while (true)
                    {
                        Skip();
                        if (at < text.Length && text[at] == ')') { at++; calls.Add(new(name.Groups[1].Value, arguments)); end = at; break; }
                        if (ArgumentName().Match(text, at) is not { Success: true } key) return (calls, end);
                        at += key.Length;
                        if (PythonValue(text, ref at) is not { } value) return (calls, end);
                        arguments[key.Groups[1].Value] = value;
                    }
                }
            }
            return (calls, end);
        }

        [GeneratedRegex(@"\G([\w\-.]+)\s*\(")]
        private static partial Regex FunctionName();
        [GeneratedRegex(@"\G([\w\-]+)\s*=\s*")]
        private static partial Regex ArgumentName();

        /// <summary>One value of a call in Python, as text. Null when it is cut off.</summary>
        static string? PythonValue(string text, ref int at)
        {
            if (at >= text.Length) return null;
            if (text[at] is '"' or '\'')
            {
                var quote = text[at..].StartsWith(new string(text[at], 3)) ? new string(text[at], 3) : text[at].ToString();
                at += quote.Length;
                var value = new StringBuilder();
                for (; at < text.Length; at++)
                {
                    if (string.CompareOrdinal(text, at, quote, 0, quote.Length) == 0) { at += quote.Length; return value.ToString(); }
                    if (text[at] != '\\' || at + 1 >= text.Length) { value.Append(text[at]); continue; }
                    var c = text[++at];
                    // Python keeps the backslash before a letter that means nothing, such as in \d.
                    value.Append(c switch { 'n' => "\n", 'r' => "\r", 't' => "\t", '\\' or '"' or '\'' => c.ToString(), '\n' => "", _ => $"\\{c}" });
                }
                return null;
            }
            // A number, True, or a list or object with other values in it.
            var (from, depth, inText) = (at, 0, '\0');
            for (; at < text.Length; at++)
            {
                var c = text[at];
                if (inText != '\0') { if (c == '\\') at++; else if (c == inText) inText = '\0'; continue; }
                if (c is '"' or '\'') inText = c;
                else if (c is '[' or '{' or '(') depth++;
                else if (depth > 0 && c is ']' or '}') depth--;
                else if (depth > 0 && c == ')') depth--;
                else if (depth == 0 && c is ',' or ')') break;
            }
            return at >= text.Length ? null : text[from..at].Trim() switch { "True" => "true", "False" => "false", "None" => "", var value => value };
        }

        // ---- The families ----

        static string List(IReadOnlyList<ToolInfo> tools, string between) => string.Join(between, tools.Select(Describe));

        /// <summary>Mistral, Ministral and Devstral, since the end of 2025.</summary>
        public static Native Mistral() => new()
        {
            Begin = (_, _) => "[SYSTEM_PROMPT]", Tools = tools => $"[/SYSTEM_PROMPT][AVAILABLE_TOOLS][{List(tools, ", ")}][/AVAILABLE_TOOLS]", EndSystem = "", NoTools = "[/SYSTEM_PROMPT]",
            OpenUser = "[INST]", Reply = _ => "[/INST]", CloseReply = "</s>", Around = (_, _) => ("[TOOL_RESULTS]", "[/TOOL_RESULTS]"), ReplyToResults = _ => "",
            Thought = "[THINK]", EndThought = "[/THINK]", Marks = ["[TOOL_CALLS]"], Read = text => NameAndJson(text, "[TOOL_CALLS]"), Example = "[TOOL_CALLS]name[ARGS]{\"key\": \"value\"}.",
            Turns = ["<s>", "</s>", "[INST]", "[/INST]", "[SYSTEM_PROMPT]", "[/SYSTEM_PROMPT]", "[AVAILABLE_TOOLS]", "[/AVAILABLE_TOOLS]", "[TOOL_RESULTS]", "[/TOOL_RESULTS]"],
        };

        /// <param name="old">GLM 4.5 and 4.6, which have line breaks in other places and another way to skip thinking.</param>
        public static Native Glm(bool old)
        {
            var n = old ? "\n" : "";
            string Open(bool thinking) => $"<|assistant|>{n}" + (thinking ? "<think>" : old ? "<think></think>" : "</think>");
            return new()
            {
                Begin = (tools, _) => "[gMASK]<sop>" + (tools.Count == 0 ? "" : $"<|system|>\n# Tools\n\nYou may call one or more functions to assist with the user query.\n\nYou are provided with function signatures within <tools></tools> XML tags:\n<tools>\n{List(tools, "\n")}\n</tools>\n\nFor each function call, output the function name and arguments within the following XML format:\n"
                    + (old ? "<tool_call>{function-name}\n<arg_key>{arg-key-1}</arg_key>\n<arg_value>{arg-value-1}</arg_value>\n<arg_key>{arg-key-2}</arg_key>\n<arg_value>{arg-value-2}</arg_value>\n...\n</tool_call>" : "<tool_call>{function-name}<arg_key>{arg-key-1}</arg_key><arg_value>{arg-value-1}</arg_value><arg_key>{arg-key-2}</arg_key><arg_value>{arg-value-2}</arg_value>...</tool_call>")) + $"<|system|>{n}",
                EndSystem = "", OpenUser = $"<|user|>{n}", Reply = thinking => (old && !thinking ? "/nothink" : "") + Open(thinking), CloseReply = "",
                BeforeResults = "<|observation|>", Around = (_, _) => ($"{n}<tool_response>{n}", $"{n}</tool_response>"), ReplyToResults = Open,
                InThought = true, Marks = ["<tool_call>"], Read = text => Tagged(text, GlmCall(), GlmValue()), Example = "<tool_call>name<arg_key>key</arg_key><arg_value>value</arg_value></tool_call>",
                Turns = ["[gMASK]", "<sop>", "<|system|>", "<|user|>", "<|assistant|>", "<|observation|>"],
            };
        }

        /// <summary>gpt-oss of OpenAI: every message says for whom it is and through which channel it goes.</summary>
        public static Native Harmony()
        {
            const string open = "<|start|>assistant";
            return new()
            {
                // It cannot stop thinking altogether, but it can do it shortly.
                Begin = (tools, thinking) => $"<|start|>system<|message|>You are ChatGPT, a large language model trained by OpenAI.\nKnowledge cutoff: 2024-06\nCurrent date: {DateTime.Now:yyyy-MM-dd}\n\nReasoning: {(thinking ? "medium" : "low")}\n\n# Valid channels: analysis, commentary, final. Channel must be included for every message."
                    + (tools.Count == 0 ? "" : "\nCalls to these tools must go to the commentary channel: 'functions'.") + "<|end|><|start|>developer<|message|># Instructions\n\n",
                Tools = tools => $"\n\n# Tools\n\n## functions\n\nnamespace functions {{\n\n{string.Concat(tools.Select(TypeScript))}}} // namespace functions",
                EndSystem = "<|end|>", OpenUser = "<|start|>user<|message|>", Reply = _ => "<|end|>" + open, CloseReply = "<|end|>", CloseCall = "<|call|>",
                Around = (tool, _) => ($"<|start|>functions.{tool} to=assistant<|channel|>commentary<|message|>", "<|end|>"), ReplyToResults = _ => open,
                Thought = "<|channel|>analysis<|message|>", EndThought = "<|end|>" + open,
                Marks = ["to=functions."], Read = text => NameAndJson(text, "to=functions."), Clean = text => Channels().Replace(text, ""),
                Example = "<|channel|>commentary to=functions.name <|constrain|>json<|message|>{\"key\": \"value\"}<|call|>",
                Turns = ["<|start|>", "<|end|>", "<|call|>", "<|return|>"],
            };
        }

        static string TypeScript(ToolInfo tool)
        {
            static string Type(Parameter p) => p.Choices is { Length: > 0 } choices ? string.Join(" | ", choices.Select(c => $"\"{c}\"")) : p.Type switch { "integer" or "number" => "number", "boolean" => "boolean", "array" => "any[]", "object" => "object", _ => "string" };
            static string Comment(string text) => $"// {text.ReplaceLineEndings(" ")}\n";
            return $"{Comment(tool.Description)}type {tool.Name} = ({(tool.Parameters.Length == 0 ? "" : $"_: {{\n{string.Concat(tool.Parameters.Select(p => $"{Comment(p.Description)}{p.Name}{(p.Required ? "" : "?")}: {Type(p)},\n"))}}}")}) => any;\n\n";
        }

        [GeneratedRegex(@"<\|start\|>assistant|<\|channel\|>(?:analysis|commentary|final)?|<\|constrain\|>\w*|<\|(?:message|end|return|call)\|>")]
        private static partial Regex Channels();

        public static Native MiniMax()
        {
            string Open(bool thinking) => "]~b]ai\n<think>\n" + (thinking ? "" : "\n</think>\n\n");
            return new()
            {
                Begin = (_, _) => "]~!b[]~b]system\n",
                Tools = tools => $"\n\n# Tools\nYou may call one or more tools to assist with the user query.\nHere are the tools available in JSONSchema format:\n\n<tools>\n{string.Concat(tools.Select(t => $"<tool>{DescribeInside(t)}</tool>\n"))}</tools>\n\nWhen making tool calls, use XML format to invoke tools and pass parameters:\n\n<minimax:tool_call>\n<invoke name=\"tool-name-1\">\n<parameter name=\"param-key-1\">param-value-1</parameter>\n<parameter name=\"param-key-2\">param-value-2</parameter>\n...\n</invoke>\n</minimax:tool_call>",
                EndSystem = "[e~[\n", OpenUser = "]~b]user\n", Reply = thinking => "[e~[\n" + Open(thinking), CloseReply = "[e~[\n",
                BeforeResults = "]~b]tool", Around = (_, _) => ("\n<response>", "</response>"), ReplyToResults = thinking => "[e~[\n" + Open(thinking),
                InThought = true, Marks = ["<minimax:tool_call>"], Read = text => Tagged(text, MiniMaxCall(), MiniMaxValue()),
                Example = "<minimax:tool_call><invoke name=\"name\"><parameter name=\"key\">value</parameter></invoke></minimax:tool_call>",
                Turns = ["]~!b[", "]~b]", "[e~["],
            };
        }

        /// <param name="old">V3 and R1, which name the kind of a call and put its JSON in a block of code.</param>
        public static Native DeepSeek(bool old)
        {
            const string begin = "<｜tool▁calls▁begin｜>", end = "<｜tool▁calls▁end｜>", call = "<｜tool▁call▁begin｜>", close = "<｜tool▁call▁end｜>", sep = "<｜tool▁sep｜>", stop = "<｜end▁of▁sentence｜>";
            var form = old ? $"{begin}{call}function{sep}tool_name\n```json\n{{\"key\": \"value\"}}\n```{close}{end}" : $"{begin}{call}tool_name{sep}{{\"key\": \"value\"}}{close}{end}";
            string Open(bool thinking) => "<｜Assistant｜>" + (old ? thinking ? "<think>\n" : "" : thinking ? "<think>" : "</think>");
            return new()
            {
                Begin = (_, _) => "<｜begin▁of▁sentence｜>",
                Tools = tools => $"\n\n## Tools\nYou have access to the following tools:\n\n{string.Concat(tools.Select(t => $"### {t.Name}\nDescription: {t.Description}\n\nParameters: {DescribeInside(t)}\n\n"))}IMPORTANT: ALWAYS adhere to this exact format for tool use:\n{form}\n\nWhere the tool name is one of the tools above, and its values are one valid JSON object. More calls go one after the other between the outer marks.",
                EndSystem = "", OpenUser = "<｜User｜>", Reply = Open, CloseReply = stop, CloseCall = stop,
                BeforeResults = old ? "<｜tool▁outputs▁begin｜>" : "", Around = (_, _) => ("<｜tool▁output▁begin｜>", "<｜tool▁output▁end｜>"), ReplyToResults = _ => old ? "<｜tool▁outputs▁end｜>" : "",
                InThought = true, Marks = [begin, call], Read = text => NameAndJson(text, call), Example = form,
                Turns = ["<｜begin▁of▁sentence｜>", stop, "<｜User｜>", "<｜Assistant｜>", "<｜tool▁output▁begin｜>", "<｜tool▁output▁end｜>", "<｜tool▁outputs▁begin｜>", "<｜tool▁outputs▁end｜>"],
            };
        }

        public static Native Kimi()
        {
            const string open = "<|im_end|><|im_assistant|>assistant<|im_middle|>", call = "<|tool_call_begin|>";
            return new()
            {
                Begin = (tools, _) => (tools.Count == 0 ? "" : $"<|im_system|>tool_declare<|im_middle|>[{List(tools, ",")}]<|im_end|>") + "<|im_system|>system<|im_middle|>",
                EndSystem = "<|im_end|>", OpenUser = "<|im_user|>user<|im_middle|>", Reply = _ => open, CloseReply = "<|im_end|>",
                Around = (tool, i) => ($"{(i > 0 ? "<|im_end|>" : "")}<|im_system|>{tool}<|im_middle|>## Return of functions.{tool}:{i}\n", ""), ReplyToResults = _ => open,
                Marks = ["<|tool_calls_section_begin|>", call], Read = text => NameAndJson(text, call),
                Example = "<|tool_calls_section_begin|><|tool_call_begin|>functions.name:0<|tool_call_argument_begin|>{\"key\": \"value\"}<|tool_call_end|><|tool_calls_section_end|>",
                Turns = ["<|im_system|>", "<|im_user|>", "<|im_assistant|>", "<|im_middle|>", "<|im_end|>", "[EOS]", "[BOS]"],
            };
        }

        /// <summary>Seed-OSS of ByteDance, which reads its tools as functions in Python.</summary>
        public static Native Seed()
        {
            const string bos = "<seed:bos>", eos = "<seed:eos>";
            string Open(bool thinking) => $"{eos}{bos}assistant\n" + (thinking ? "" : "<seed:think>\n<seed:cot_budget_reflect>The current thinking budget is 0, so I will directly start answering the question.</seed:cot_budget_reflect>\n</seed:think>");
            static string Type(string type) => type switch { "integer" or "number" => "int", "boolean" => "bool", "array" => "list", "string" => "str", _ => "Any" };
            return new()
            {
                Begin = (_, _) => bos + "system\n",
                Tools = tools => string.Concat(tools.Select(t => $"\n\nFunction:\ndef {t.Name}({string.Join(",", t.Parameters.Select(p => $"{p.Name}: {Type(p.Type)}"))}):\n    \"\"\"\n    {t.Description}\n\n    Args:{string.Concat(t.Parameters.Select(p => $"\n    - {p.Name} ({Type(p.Type)}) [{(p.Required ? "必填" : "选填")}]: {p.Told}"))}\n\n    \"\"\""))
                    + "\n工具调用请遵循如下格式:\n<seed:tool_call>\n<function=example_function_name>\n<parameter=example_parameter_1>value_1</parameter>\n<parameter=example_parameter_2>This is the value for the second parameter\nthat can span\nmultiple lines</parameter>\n</function>\n</seed:tool_call>\n",
                EndSystem = eos, OpenUser = bos + "user\n", Reply = Open, CloseReply = eos,
                Around = (_, i) => ($"{(i > 0 ? eos : "")}{bos}tool\n", ""), ReplyToResults = Open,
                Thought = "<seed:think>", EndThought = "</seed:think>", Marks = ["<seed:tool_call>"], Read = text => Tagged(text, SeedCall(), SeedValue()),
                Example = "<seed:tool_call><function=name><parameter=key>value</parameter></function></seed:tool_call>", Turns = [bos, eos],
            };
        }

        /// <param name="old">LFM 2, which has marks around the list of tools and around every answer.</param>
        public static Native Lfm(bool old) => new()
        {
            Begin = (_, _) => "<|startoftext|><|im_start|>system\n", Tools = tools => $"\nList of tools: {(old ? "<|tool_list_start|>" : "")}[{List(tools, ", ")}]{(old ? "<|tool_list_end|>" : "")}",
            EndSystem = "<|im_end|>\n", OpenUser = "<|im_start|>user\n", Reply = _ => "<|im_end|>\n<|im_start|>assistant\n", CloseReply = "<|im_end|>\n",
            Around = (_, i) => ($"{(i > 0 ? "<|im_end|>\n" : "")}<|im_start|>tool\n{(old ? "<|tool_response_start|>" : "")}", old ? "<|tool_response_end|>" : ""), ReplyToResults = _ => "<|im_end|>\n<|im_start|>assistant\n",
            Marks = ["<|tool_call_start|>"], Read = text => Pythonic(text, "<|tool_call_start|>"), Example = "<|tool_call_start|>[name(key='value')]<|tool_call_end|>",
            Turns = ["<|startoftext|>", "<|tool_response_start|>", "<|tool_response_end|>"],
        };

        public static Native Llama3()
        {
            const string open = "<|eot_id|><|start_header_id|>assistant<|end_header_id|>\n\n";
            return new()
            {
                Begin = (tools, _) => "<|begin_of_text|><|start_header_id|>system<|end_header_id|>\n\n" + (tools.Count == 0 ? "" : $"Environment: ipython\n\nYou have access to the following functions. To call a function, please respond with JSON for a function call. Respond in the format {{\"name\": function name, \"parameters\": dictionary of argument name and its value}}. Do not use variables.\n\n{List(tools, "\n\n")}\n\n"),
                EndSystem = "<|eot_id|>", OpenUser = "<|start_header_id|>user<|end_header_id|>\n\n", Reply = _ => open, CloseReply = "<|eot_id|>",
                Around = (_, i) => ($"{(i > 0 ? "<|eot_id|>" : "")}<|start_header_id|>ipython<|end_header_id|>\n\n", ""), ReplyToResults = _ => open,
                Marks = ["<|python_tag|>", "{\"name\":", "{\"name\" :"], Read = WholeJson, Example = "{\"name\": \"name\", \"parameters\": {\"key\": \"value\"}}",
                Turns = ["<|begin_of_text|>", "<|end_header_id|>", "<|eom_id|>"], Loose = true,
            };
        }
    }
}
