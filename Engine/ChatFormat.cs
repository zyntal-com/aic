using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LLama;

namespace AiCoding.Engine;

/// <summary>A piece of a prompt. Only markup may contain control tokens; everything else is read as plain text.</summary>
readonly record struct Part(string Text, bool Markup)
{
    public static implicit operator Part(string markup) => new(markup, true);
    public static Part Plain(string text) => new(text, false);
}

/// <param name="Choices">The only values it can have, when there are only a few. The model is told, and the program holds it to them.</param>
record Parameter(string Name, string Description, string Type = "string", bool Required = true, string[]? Choices = null)
{
    /// <summary>What the model reads about it.</summary>
    public string Told => Choices is not { Length: > 0 } || Choices.All(c => Description.Contains(c, StringComparison.OrdinalIgnoreCase)) ? Description
        : $"{Description.TrimEnd('.', ' ')}. One of: {string.Join(", ", Choices)}".TrimStart('.', ' ');

    /// <summary>The choice that was meant: models write Fixed for fixed, or put quotes around it. Null when it is none of them.</summary>
    public string? Meant(string value)
    {
        if (Choices is not { Length: > 0 }) return value;
        var clean = value.Trim().Trim('"', '\'', '`', '.', ' ');
        return Choices.FirstOrDefault(c => c.Equals(clean, StringComparison.OrdinalIgnoreCase));
    }
}

record ToolInfo(string Name, string Description, Parameter[] Parameters);

record ToolCall(string Name, Dictionary<string, string> Arguments)
{
    /// <summary>Why it cannot be carried out, when it was not complete. The model is told.</summary>
    public string? Problem { get; init; }
}

/// <param name="Visible">The reply without thoughts and tool calls.</param>
/// <param name="Problem">Set when the model tried to call a tool but wrote it wrongly.</param>
record Parsed(string Visible, List<ToolCall> Calls, string? Problem);

/// <summary>
/// Every family of models marks who is speaking, its thoughts and its tool calls in its own way, and performs badly in the wrong one.
/// The families in <see cref="Language"/> are spoken natively. Any other model gets its own chat template from the model file, with the tool calls explained to it.
/// </summary>
abstract partial class ChatFormat
{
    public abstract Part[] System(string text, IReadOnlyList<ToolInfo> tools, bool thinking);

    /// <summary>A message from the user, up to where the model starts its reply.</summary>
    public abstract Part[] User(string text, bool thinking);

    /// <summary>Closes a reply of the model, before a user message.</summary>
    public abstract Part[] EndReply { get; }

    /// <summary>What the tools answered, up to where the model continues. Includes closing its reply.</summary>
    public abstract Part[] Results(IReadOnlyList<(string Tool, string Result)> results, bool thinking);

    public abstract string ThoughtStart { get; }
    public abstract string ThoughtEnd { get; }

    /// <summary>What a call of a tool begins with.</summary>
    protected abstract string[] CallMarks { get; }

    /// <param name="thinking">Whether the reply was started in the middle of a thought.</param>
    public bool IsThinking(string reply, bool thinking) => Split(reply, thinking).Thinking;

    /// <summary>The text for the user in a reply that is still being written: without thoughts, and up to the first call.</summary>
    public string VisibleSoFar(string reply, bool thinking)
    {
        var said = Split(reply, thinking).Said;
        return Shown(FirstCall(said) is >= 0 and var call ? said[..call] : said).Trim();
    }

    /// <summary>How a reply that is still being written stands, found in one go: whether it is in a thought, the text for the user, and whether a call has begun.</summary>
    public (bool Thinking, string Visible, bool Calls) SoFar(string reply, bool thinking)
    {
        var (said, inThought) = Split(reply, thinking);
        var call = FirstCall(said);
        return (inThought, Shown(call >= 0 ? said[..call] : said).Trim(), call >= 0);
    }

    /// <summary>Takes away the marks of a family that stand in the middle of an ordinary answer.</summary>
    protected virtual string Shown(string text) => text;

    int FirstCall(string text)
    {
        var first = -1;
        foreach (var mark in CallMarks) if (text.IndexOf(mark, StringComparison.Ordinal) is >= 0 and var at && (first < 0 || at < first)) first = at;
        return first;
    }

    /// <summary>
    /// Takes the thoughts out of a reply. Only before the first call: after that, the same marks are part of a file that is being written.
    /// </summary>
    (string Said, bool Thinking) Split(string reply, bool thinking)
    {
        var (start, end) = (ThoughtStart.Trim(), ThoughtEnd.Trim());
        var said = new StringBuilder();
        var inThought = thinking && StartsInThought && !reply.AsSpan().TrimStart().StartsWith(start);
        while (true)
        {
            if (inThought)
            {
                var closes = reply.IndexOf(end, StringComparison.Ordinal);
                if (closes < 0) return (said.ToString(), true);
                reply = reply[(closes + end.Length)..];
                inThought = false;
            }
            var call = FirstCall(reply);
            var before = call < 0 ? reply : reply[..call];
            var opens = before.IndexOf(start, StringComparison.Ordinal);
            if (opens < 0) return (said.Append(before.Replace(end, "")).Append(call < 0 ? "" : reply[call..]).ToString(), false);
            said.Append(before[..opens]);
            reply = reply[(opens + start.Length)..];
            inThought = true;
        }
    }

    /// <summary>Whether a reply begins in the middle of a thought, without a mark.</summary>
    public virtual bool StartsInThought => false;

    public Parsed Parse(string reply, bool thinking)
    {
        var visible = Split(reply, thinking).Said.Trim();
        var parsed = ParseCalls(visible);
        // Sometimes a model forgets to close its thoughts before it acts.
        return parsed.Calls.Count == 0 && visible.Trim() == "" && ParseCalls(reply) is { Calls.Count: > 0 } hidden ? hidden with { Visible = "" } : parsed;
    }

    /// <summary>An older reply, to be read again without its thoughts.</summary>
    public Part[] WithoutThoughts(string reply, bool thinking)
    {
        var said = Split(reply, thinking).Said.Trim();
        var before = thinking && StartsInThought ? ThoughtEnd : "";
        // Its own marks for calls have to be read as marks again. But a file that it wrote may hold the marks that end a turn,
        // and those must stay the text of that file: otherwise the file could speak as the user or the system.
        if (!TurnMarks.Any(mark => said.Contains(mark, StringComparison.Ordinal))) return [before + said];
        var pieces = Regex.Split(said, $"({string.Join('|', TurnMarks.OrderByDescending(m => m.Length).Select(Regex.Escape))})");
        return [before, .. pieces.Where(p => p != "").Select((p, i) => TurnMarks.Contains(p) ? Part.Plain(p) : (Part)p)];
    }

    /// <summary>The marks that begin or end a turn in the conversation. The model cannot write them in a reply without ending it.</summary>
    protected abstract IReadOnlyList<string> TurnMarks { get; }

    static readonly string[] EndsOfText = ["<|endoftext|>", "<|im_start|>", "<|im_end|>", "<|eot_id|>", "<|start_header_id|>", "<start_of_turn>", "<end_of_turn>"];

    protected abstract Parsed ParseCalls(string text);

    /// <param name="calls">own: in the way the model learned. common: in the way of Qwen, explained to it. auto: what did best here.</param>
    public static ChatFormat For(LLamaWeights model, string calls = "auto")
    {
        var language = LanguageOf(model.Metadata.GetValueOrDefault("general.architecture", ""), model.Metadata.GetValueOrDefault("tokenizer.chat_template", ""));
        if (calls == "common" && language is not (Language.Gemma or Language.Qwen or Language.MiniCpm or Language.Nemotron)) return Framed.FromTemplate(model);
        return language switch
        {
            // Tried both ways: 3 of 3 tasks in 40 steps with the tags of Qwen, and 2 of 3 in 64 with its own JSON.
            Language.Mistral => calls == "own" ? Native.Mistral() : Framed.FromTemplate(model),
            Language.QwenJson => ChatMl(Dialect.JsonThinking),
            Language.OldQwenJson => ChatMl(Dialect.Json),
            Language.Granite => new Framed("<|start_of_role|>system<|end_of_role|>", "<|end_of_text|>\n<|start_of_role|>user<|end_of_role|>", "<|end_of_text|>\n<|start_of_role|>assistant<|end_of_role|>", "<|end_of_text|>\n<|start_of_role|>user<|end_of_role|>", Dialect.Json),
            Language.Step => new Framed("<|im_start|>system\n", "<|im_end|>\n<|im_start|>user\n", "<|im_end|>\n<|im_start|>assistant\n", "<|im_end|>\n<|im_start|>user\n", Dialect.Qwen) { BeforeResults = "<|im_end|>\n<|im_start|>tool_response\n" },
            Language.MiMo => new Framed("<|im_start|>system\n", "<|im_end|><|im_start|>user\n", "<|im_end|><|im_start|>assistant\n", "<|im_end|><|im_start|>user\n", Dialect.Nemotron) { BeforeResults = "<|im_end|><|im_start|>tool\n" },
            Language.Glm => Native.Glm(old: false),
            Language.OldGlm => Native.Glm(old: true),
            Language.Harmony => Native.Harmony(),
            Language.MiniMax => Native.MiniMax(),
            Language.DeepSeek => Native.DeepSeek(old: false),
            Language.OldDeepSeek => Native.DeepSeek(old: true),
            Language.Kimi => Native.Kimi(),
            Language.Seed => Native.Seed(),
            Language.Lfm => Native.Lfm(old: false),
            Language.OldLfm => Native.Lfm(old: true),
            Language.Llama => Native.Llama3(),
            Language.Gemma => new Gemma4(),
            Language.Qwen => ChatMl(Dialect.Qwen),
            Language.Nemotron => ChatMl(Dialect.Nemotron),
            Language.MiniCpm => ChatMl(Dialect.MiniCpm),
            _ => Framed.FromTemplate(model),
        };
    }

    /// <summary>The ways of calling tools that are spoken here just as the model learned them.</summary>
    public enum Language { Other, Gemma, Qwen, Nemotron, MiniCpm, QwenJson, OldQwenJson, Granite, Step, MiMo, Mistral, Glm, OldGlm, Harmony, MiniMax, DeepSeek, OldDeepSeek, Kimi, Seed, Lfm, OldLfm, Llama }

    /// <summary>The ones that were seen to work here, with a real model.</summary>
    public static bool IsProven(Language language) => language is Language.Gemma or Language.Qwen or Language.Nemotron or Language.MiniCpm;

    /// <summary>Which of them a model speaks. Its own template says so best; the kind of model is the next best thing.</summary>
    /// <param name="template">Null when it is not known.</param>
    public static Language LanguageOf(string architecture, string? template)
    {
        if (architecture.StartsWith("gemma4")) return Language.Gemma;
        if (template == null)
            return architecture switch
            {
                "mistral3" => Language.Mistral, "gpt-oss" => Language.Harmony, "glm4moe" => Language.OldGlm, "minimax-m2" => Language.MiniMax, "seed_oss" => Language.Seed, "step35" => Language.Step, "mimo2" => Language.MiMo,
                _ when architecture.StartsWith("qwen3") => Language.Qwen,
                _ when architecture.StartsWith("nemotron_h") => Language.Nemotron,
                _ when architecture.StartsWith("minicpm5") => Language.MiniCpm,
                _ => Language.Other,
            };
        bool Has(string mark) => template.Contains(mark, StringComparison.Ordinal);
        // The marks come before the kind: many models are built on that of somebody else, and taught in another way.
        if (Has("<param name=")) return Language.MiniCpm;
        if (Has("[TOOL_CALLS]") && Has("[ARGS]")) return Language.Mistral;
        if (Has("<arg_key>")) return Has("/nothink") ? Language.OldGlm : Language.Glm;
        if (Has("<|channel|>") && Has("<|start|>")) return Language.Harmony;
        if (Has("<minimax:tool_call>")) return Language.MiniMax;
        if (Has("<seed:tool_call>")) return Language.Seed;
        if (Has("<|tool_call_argument_begin|>")) return Language.Kimi;
        if (Has("<｜tool▁calls▁begin｜>")) return Has("```json") ? Language.OldDeepSeek : Language.DeepSeek;
        if (Has("<|tool_call_start|>")) return Has("<|tool_list_start|>") ? Language.OldLfm : Language.Lfm;
        if (Has("<|start_of_role|>") && Has("<tool_call>")) return Language.Granite;
        if (Has("<|start_header_id|>ipython")) return Language.Llama;
        var json = Has("<tool_call>") && !Has("<function=");
        return architecture == "step35" && Has("<function=") ? Language.Step
            : architecture == "mimo2" && Has("<function=") ? Language.MiMo
            // Qwen 3 Coder and Qwen 3.5 write tags, and the other Qwen 3 write JSON.
            : architecture.StartsWith("qwen3") ? json ? Language.QwenJson : Language.Qwen
            : architecture.StartsWith("qwen2") && json ? Language.OldQwenJson
            : architecture.StartsWith("nemotron_h") && Has("<function=") && Has("<think></think>") ? Language.Nemotron
            : Language.Other;
    }

    /// <summary>How a model with these marks thinks and calls tools.</summary>
    enum Dialect { Qwen, MiniCpm, Unknown, Json, JsonThinking, Nemotron }

    /// <summary>
    /// Reads the JSON object that begins at this place, also when text follows it. Models often forget to write a line break
    /// inside a text as \n: that is repaired, as it is clear what was meant.
    /// </summary>
    /// <returns>Its values as text, and where it ends. Null when it is cut off or is no object.</returns>
    internal static (Dictionary<string, JsonElement> Values, int End)? ReadObject(string text, int at)
    {
        while (at < text.Length && char.IsWhiteSpace(text[at])) at++;
        if (at >= text.Length || text[at] != '{') return null;
        var clean = new StringBuilder();
        var (depth, inText) = (0, false);
        for (var i = at; i < text.Length; i++)
        {
            var c = text[i];
            if (inText)
            {
                if (c == '\\' && i + 1 < text.Length) { clean.Append(c).Append(text[++i]); continue; }
                if (c < ' ') { clean.Append(c switch { '\n' => "\\n", '\r' => "\\r", '\t' => "\\t", _ => $"\\u{(int)c:x4}" }); continue; }
                if (c == '"') inText = false;
                clean.Append(c);
                continue;
            }
            clean.Append(c);
            if (c == '"') inText = true;
            else if (c is '{' or '[') depth++;
            else if (c is '}' or ']' && --depth == 0)
                try
                {
                    using var json = JsonDocument.Parse(clean.ToString());
                    var values = new Dictionary<string, JsonElement>();
                    foreach (var p in json.RootElement.EnumerateObject()) values[p.Name] = p.Value.Clone();
                    return (values, i + 1);
                }
                catch (JsonException) { return null; }
        }
        return null;
    }

    static string Plain(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();

    /// <summary>A tool in the way of OpenAI, which most models know.</summary>
    static string Describe(ToolInfo tool) => JsonSerializer.Serialize(new
    {
        type = "function",
        function = new
        {
            name = tool.Name, description = tool.Description,
            parameters = new
            {
                type = "object",
                properties = tool.Parameters.ToDictionary(p => p.Name, p => new { type = p.Type, description = p.Told }),
                required = tool.Parameters.Where(p => p.Required).Select(p => p.Name),
            },
        },
    }, Readable);

    /// <summary>The same without the frame around it, as some families want it.</summary>
    static string DescribeInside(ToolInfo tool) { using var json = JsonDocument.Parse(Describe(tool)); return json.RootElement.GetProperty("function").GetRawText(); }

    static readonly JsonSerializerOptions Readable = new() { Encoder = global::System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    static Framed ChatMl(Dialect dialect) => new("<|im_start|>system\n", "<|im_end|>\n<|im_start|>user\n", "<|im_end|>\n<|im_start|>assistant\n", "<|im_end|>\n<|im_start|>user\n", dialect);

    /// <summary>The way Qwen calls tools. Values are written as they are, so code needs no escaping. Also the easiest for other models to learn.</summary>
    sealed partial class Framed(string beforeSystem, string beforeFirstUser, string beforeReply, string beforeUser, Dialect dialect) : ChatFormat
    {
        public override string ThoughtStart => "<think>\n";
        public override string ThoughtEnd => "\n</think>\n\n";

        // Also what its own frames are made of, for a model whose marks are not known here.
        protected override IReadOnlyList<string> TurnMarks { get; } = [.. EndsOfText, .. new[] { beforeSystem, beforeFirstUser, beforeReply, beforeUser }.SelectMany(f => Regex.Matches(f, @"<[^<>\s]{2,40}>|\[/?[A-Z_]{3,20}\]").Select(m => m.Value)).Distinct()];
        public override bool StartsInThought => dialect is not (Dialect.Unknown or Dialect.Json);

        /// <summary>What opens the answers of the tools, when that is not a message of the user.</summary>
        public string? BeforeResults { get; init; }

        protected override string[] CallMarks => ["<tool_call>", "<function=", "<function name="];

        string Opening(bool thinking) => !StartsInThought ? "" : thinking ? "<think>\n" : dialect == Dialect.Nemotron ? "<think></think>" : "<think>\n\n</think>\n\n";

        public static ChatFormat FromTemplate(LLamaWeights model)
        {
            // Fill the model's own template with markers, and see what it puts between them.
            try
            {
                var template = new LLamaTemplate(model) { AddAssistant = true };
                template.Add("system", "@@S@@").Add("user", "@@U@@").Add("assistant", "@@A@@").Add("user", "@@V@@");
                var pieces = Regex.Split(Encoding.UTF8.GetString(template.Apply()), "@@[SUAV]@@");
                if (pieces.Length == 5) return new Framed(pieces[0], pieces[1], pieces[4], pieces[3], Dialect.Unknown);
            }
            catch (Exception) { /* llama.cpp does not know this template */ }
            return ChatMl(Dialect.Unknown);
        }

        public override Part[] System(string text, IReadOnlyList<ToolInfo> tools, bool thinking)
        {
            if (dialect == Dialect.MiniCpm)
                return tools.Count == 0 ? [beforeSystem, Part.Plain(text), beforeFirstUser] : [beforeSystem, Part.Plain(text), $"\n\n# Tools\n\nYou are provided with function signatures within <tools></tools> XML tags:\n<tools>\n{string.Join('\n', tools.Select(Describe))}\n</tools>\n\nTool usage guidelines:\n- You may call zero or more functions. If no function calls are needed, just answer normally and do not include any <function ... </function>.\n- When calling a function, return an XML object within <function ... </function> using:\n<function name=\"function-name\"><param name=\"param-name\">param-value</param></function>\n- param-value may be multi-line. If it contains <, & or newline characters, wrap it in a CDATA block: <param name=\"param-name\"><![CDATA[...multi-line value...]]></param>{beforeFirstUser}"];
            if (dialect is Dialect.Json or Dialect.JsonThinking)
                return tools.Count == 0 ? [beforeSystem, Part.Plain(text), beforeFirstUser] : [beforeSystem, Part.Plain(text), $"\n\n# Tools\n\nYou may call one or more functions to assist with the user query.\n\nYou are provided with function signatures within <tools></tools> XML tags:\n<tools>\n{string.Join('\n', tools.Select(Describe))}\n</tools>\n\nFor each function call, return a json object with function name and arguments within <tool_call></tool_call> XML tags:\n<tool_call>\n{{\"name\": <function-name>, \"arguments\": <args-json-object>}}\n</tool_call>{beforeFirstUser}"];
            var intro = new StringBuilder();
            if (tools.Count > 0)
            {
                intro.Append("# Tools\n\nYou have access to the following functions:\n\n<tools>");
                foreach (var tool in tools) intro.Append('\n').Append(Describe(tool));
                intro.Append("\n</tools>\n\nIf you choose to call a function ONLY reply in the following format with NO suffix:\n\n<tool_call>\n<function=example_function_name>\n<parameter=example_parameter_1>\nvalue_1\n</parameter>\n<parameter=example_parameter_2>\nThis is the value for the second parameter\nthat can span\nmultiple lines\n</parameter>\n</function>\n</tool_call>\n\n<IMPORTANT>\nReminder:\n- Function calls MUST follow the specified format: an inner <function=...></function> block must be nested within <tool_call></tool_call> XML tags\n- Required parameters MUST be specified\n- You may provide optional reasoning for your function call in natural language BEFORE the function call, but NOT after\n- If there is no function call available, answer the question like normal with your current knowledge and do not tell the user about function calls\n</IMPORTANT>\n\n");
            }
            return [beforeSystem + intro, Part.Plain(text), beforeFirstUser];
        }

        public override Part[] User(string text, bool thinking) => [Part.Plain(text), beforeReply + Opening(thinking)];

        public override Part[] EndReply => [beforeUser];

        public override Part[] Results(IReadOnlyList<(string Tool, string Result)> results, bool thinking) =>
            [BeforeResults ?? beforeUser, .. results.SelectMany((r, i) => (Part[])[(i > 0 ? "\n" : "") + "<tool_response>\n", Part.Plain(r.Result), "\n</tool_response>"]), beforeReply + Opening(thinking)];

        protected override Parsed ParseCalls(string text)
        {
            var calls = new List<ToolCall>();
            var end = 0;
            // Its own way first. A file that is being written may hold a call in the other way, and that is only text.
            if (dialect == Dialect.MiniCpm) { Named(); if (calls.Count == 0) Tagged(); } else { Tagged(); if (calls.Count == 0) Named(); }

            void Tagged()
            {
                foreach (Match call in Call().Matches(text))
                {
                    var arguments = new Dictionary<string, string>();
                    foreach (Match p in Argument().Matches(call.Groups["body"].Value)) arguments[p.Groups["name"].Value] = p.Groups["value"].Value;
                    calls.Add(new(call.Groups["name"].Value, arguments));
                    end = call.Index + call.Length;
                }
            }

            void Named()
            {
                foreach (Match call in NamedCall().Matches(text))
                {
                    var arguments = new Dictionary<string, string>();
                    foreach (Match p in NamedArgument().Matches(call.Groups["body"].Value))
                        // Only outside of CDATA are the special characters written as codes.
                        arguments[p.Groups["name"].Value] = p.Groups["data"].Success ? OneLineBreak().Replace(p.Groups["data"].Value, "") : global::System.Net.WebUtility.HtmlDecode(p.Groups["value"].Value.Trim('\r', '\n'));
                    calls.Add(new(call.Groups["name"].Value, arguments));
                    end = call.Index + call.Length;
                }
            }

            // Some models were taught to write JSON instead.
            if (calls.Count == 0)
                for (var at = 0; (at = text.IndexOf("<tool_call>", at, StringComparison.Ordinal)) >= 0;)
                {
                    at += "<tool_call>".Length;
                    // What is not right is reported below.
                    if (ReadObject(text, at) is not var (call, close) || !call.TryGetValue("name", out var name) || name.ValueKind != JsonValueKind.String
                        || !call.TryGetValue("arguments", out var given) || given.ValueKind != JsonValueKind.Object) continue;
                    var arguments = new Dictionary<string, string>();
                    foreach (var p in given.EnumerateObject()) arguments[p.Name] = Plain(p.Value);
                    calls.Add(new(name.GetString()!, arguments));
                    // Behind the whole object, so that a mark inside a file that is written is not taken for a call.
                    at = end = close;
                }
            var first = FirstCall(text);
            // Also when only the last of several calls was cut off.
            var isCutOff = first >= 0 && (calls.Count == 0 || FirstCall(text[end..]) >= 0);
            return new((first < 0 ? text : text[..first]).Trim(), calls, isCutOff
                ? dialect == Dialect.MiniCpm ? "Your function call was not complete. Write it again as <function name=\"...\"><param name=\"...\">value</param></function>, with <![CDATA[ and ]]> around code. If the content was very long, write the file in smaller parts."
                : dialect is Dialect.Json or Dialect.JsonThinking ? "Your function call was not complete, or not valid JSON. Write it again as <tool_call>{\"name\": \"...\", \"arguments\": {...}}</tool_call>. Inside a text write \\n for a line break and \\\" for a quote. If the content was very long, write the file in smaller parts."
                : "Your function call was not complete. Write it again as <tool_call>, <function=name>, one <parameter=name> block for each parameter, </function>, </tool_call>. If the content was very long, write the file in smaller parts." : null);
        }

        [GeneratedRegex(@"<function=(?<name>[\w\-.]+)>(?<body>.*?)</function>(?=\s*(</tool_call>|<tool_call>|<function=|$))", RegexOptions.Singleline)]
        private static partial Regex Call();
        [GeneratedRegex(@"<parameter=(?<name>[\w\-]+)>\r?\n?(?<value>.*?)\r?\n?</parameter>(?=\s*(<parameter=[\w\-]+>|$))", RegexOptions.Singleline)]
        private static partial Regex Argument();
        [GeneratedRegex(@"<function name=""(?<name>[\w\-.]+)"">(?<body>(?>\s*<param name=""[\w\-]+"">(?>\s*<!\[CDATA\[.*?\]\]>\s*</param>|(?!\s*<!\[CDATA\[).*?</param>))*\s*)</function>", RegexOptions.Singleline)]
        private static partial Regex NamedCall();
        [GeneratedRegex(@"<param name=""(?<name>[\w\-]+)"">(?>\s*<!\[CDATA\[(?<data>.*?)\]\]>\s*</param>|(?!\s*<!\[CDATA\[)(?<value>.*?)</param>)", RegexOptions.Singleline)]
        private static partial Regex NamedArgument();
        // One line break after the opening and one before the closing belong to the marks and not to the text.
        [GeneratedRegex(@"\A\r?\n|\r?\n\z")]
        private static partial Regex OneLineBreak();
    }

    sealed partial class Gemma4 : ChatFormat
    {
        const string Quote = "<|\"|>";

        protected override string[] CallMarks => ["<|tool_call>"];
        protected override IReadOnlyList<string> TurnMarks { get; } = [.. EndsOfText, "<|turn>", "<turn|>", "<|tool_response>", "<tool_response|>", "<|tool>", "<tool|>", "<|think|>"];
        public override string ThoughtStart => "<|channel>thought\n";
        public override string ThoughtEnd => "\n<channel|>";

        public override Part[] System(string text, IReadOnlyList<ToolInfo> tools, bool thinking)
        {
            var declared = string.Concat(tools.Select(t => $"<|tool>declaration:{t.Name}{{description:{Quote}{t.Description}{Quote},parameters:{{properties:{{"
                + string.Join(",", t.Parameters.OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => $"{p.Name}:{{description:{Quote}{p.Told}{Quote},type:{Quote}{p.Type.ToUpperInvariant()}{Quote}}}"))
                + $"}},required:[{string.Join(",", t.Parameters.Where(p => p.Required).Select(p => Quote + p.Name + Quote))}],type:{Quote}OBJECT{Quote}}}}}<tool|>"));
            return ["<|turn>system\n" + (thinking ? "<|think|>\n" : ""), Part.Plain(text.Trim()), declared + "<turn|>\n<|turn>user\n"];
        }

        // Without thinking, the model gets an empty thought that is already finished.
        public override Part[] User(string text, bool thinking) => [Part.Plain(text.Trim()), "<turn|>\n<|turn>model\n" + (thinking ? "" : "<|channel>thought\n<channel|>")];

        public override Part[] EndReply => ["<turn|>\n<|turn>user\n"];

        public override Part[] Results(IReadOnlyList<(string Tool, string Result)> results, bool thinking) =>
            [.. results.SelectMany(r => (Part[])[$"<|tool_response>response:{r.Tool}{{value:{Quote}", Part.Plain(r.Result), $"{Quote}}}<tool_response|>"])];

        protected override Parsed ParseCalls(string text)
        {
            var calls = new List<ToolCall>();
            foreach (Match call in Call().Matches(text))
            {
                var arguments = new Dictionary<string, string>();
                foreach (Match p in Argument().Matches(call.Groups["body"].Value))
                    arguments[p.Groups["name"].Value] = p.Groups["text"].Success ? p.Groups["text"].Value
                        // A list becomes one item per line, which is what the tools ask for.
                        : p.Groups["list"].Success ? string.Join('\n', Item().Matches(p.Groups["list"].Value).Select(i => i.Groups["text"].Success ? i.Groups["text"].Value : i.Value.Trim()).Where(i => i != ""))
                        // An object, for the tools of a server that ask for one, in the way that everybody else writes it.
                        : p.Groups["object"].Success ? InObject().Replace(p.Groups["object"].Value, m => m.Groups["text"].Success ? JsonSerializer.Serialize(m.Groups["text"].Value) : $"\"{m.Groups["key"].Value}\"")
                        : p.Groups["plain"].Value.Trim();
                calls.Add(new(call.Groups["name"].Value, arguments));
            }
            var first = FirstCall(text);
            var end = Call().Matches(text).LastOrDefault() is { } last ? last.Index + last.Length : 0;
            var visible = (first < 0 ? text : text[..first]).Replace("<|tool_response>", "").Replace("<turn|>", "").Trim();
            return new(visible, calls, first >= 0 && (calls.Count == 0 || FirstCall(text[end..]) >= 0) ? "Your function call was not complete. Write the whole call again. If the content was very long, write the file in smaller parts." : null);
        }

        [GeneratedRegex(@"<\|tool_call>\s*call:(?<name>[\w\-.]+)\{(?<body>(?>(?><\|""\|>.*?<\|""\|>)|\{(?>(?><\|""\|>.*?<\|""\|>)|\{[^{}<]*\}|[^<{}])*\}|[^<{}])*)\}\s*(<tool_call\|>|$)", RegexOptions.Singleline)]
        private static partial Regex Call();
        [GeneratedRegex(@"(?<name>[\w\-]+)\s*:\s*(?:<\|""\|>(?<text>.*?)<\|""\|>|\[(?<list>(?>(?><\|""\|>.*?<\|""\|>)|[^\]<])*)\]|(?<object>\{(?>(?><\|""\|>.*?<\|""\|>)|\{[^{}<]*\}|[^<{}])*\})|(?<plain>[^,<]*))", RegexOptions.Singleline)]
        private static partial Regex Argument();
        [GeneratedRegex(@"<\|""\|>(?<text>.*?)<\|""\|>|[^,<]+", RegexOptions.Singleline)]
        private static partial Regex Item();
        [GeneratedRegex(@"<\|""\|>(?<text>.*?)<\|""\|>|(?<key>[A-Za-z_][\w\-]*)(?=\s*:)", RegexOptions.Singleline)]
        private static partial Regex InObject();
    }
}
