using System.Text;
using System.Text.RegularExpressions;

namespace AiCoding.Ui;

/// <summary>Makes the raw conversation of an agent pleasant to read: thoughts dimmed, code coloured, tool calls in words, long results folded.</summary>
static partial class Transcript
{
    public enum Kind { Text, Thought, Call, Code, Removed, Added, Result, Asked }

    public readonly record struct Line(string Text, Kind Kind);

    const int FoldResults = 14, FoldQuestions = 24;

    public static List<Line> Read(string log)
    {
        // The way Gemma calls tools, written as the way of Qwen.
        log = GemmaCall().Replace(log, "\n<function=$1>\n");
        log = GemmaValue().Replace(log, "\n<parameter=$1>\n$2\n</parameter>\n");
        log = log.Replace("}<tool_call|>", "\n</function>\n").Replace("<|channel>thought", "\n<think>\n").Replace("<channel|>", "\n</think>\n");

        // And that of MiniCPM.
        log = NamedMark().Replace(log, m => m.Groups[1].Value == "function" ? $"\n<function={m.Groups[2].Value}>\n" : $"\n<parameter={m.Groups[2].Value}>\n").Replace("</param>", "\n</parameter>\n").Replace("</function>", "\n</function>\n").Replace("<![CDATA[", "").Replace("]]>", "");

        var lines = new List<Line>();
        var (section, thinking, parameter, folded, count) = ("", false, "", 0, 0);
        void Unfold() { if (folded > 0) lines.Add(new($"  … {folded} more lines", Kind.Result)); (folded, count) = (0, 0); }
        foreach (var raw in log.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (Section().Match(line) is { Success: true } s)
            {
                while (lines.Count > 0 && section is not ("model" or "") && (lines[^1].Text.Trim() is "" or "»")) lines.RemoveAt(lines.Count - 1);
                Unfold();
                (section, thinking, parameter) = (s.Groups[1].Value, false, "");
                if (section == "asked") lines.Add(new("", Kind.Text));
                continue;
            }
            if (section != "model")
            {
                var kind = section == "asked" ? Kind.Asked : Kind.Result;
                if (line == "" && count == 0) continue;
                if (++count > (kind == Kind.Asked ? FoldQuestions : FoldResults)) folded++;
                else lines.Add(new((kind == Kind.Asked ? "» " : "  ") + line, kind));
                continue;
            }
            var tag = line.Trim();
            if (tag == "<think>") { thinking = true; continue; }
            if (tag.EndsWith("</think>")) { if (tag != "</think>") lines.Add(new(line.Replace("</think>", ""), Kind.Thought)); thinking = false; continue; }
            if (parameter == "" && Function().Match(tag) is { Success: true } f) { thinking = false; lines.Add(new($"▶ {f.Groups[1].Value.Replace('_', ' ')}", Kind.Call)); continue; }
            if (parameter == "" && Parameter().Match(tag) is { Success: true } p)
            {
                parameter = p.Groups[1].Value;
                if (parameter is not ("content" or "old_text" or "new_text")) lines.Add(new($"  {parameter.Replace('_', ' ')}:", Kind.Call));
                continue;
            }
            if (tag == "</parameter>") { parameter = ""; continue; }
            if (parameter == "" && tag is "<tool_call>" or "</tool_call>" or "</function>" or "<|tool_response>" or "<turn|>") continue;
            if (line == "" && lines.Count > 0 && lines[^1].Text == "" && parameter == "") continue;
            lines.Add(parameter switch
            {
                "" => new(line, thinking ? Kind.Thought : Kind.Text),
                "old_text" => new("  - " + line, Kind.Removed),
                "new_text" => new("  + " + line, Kind.Added),
                _ => new("    " + line, Kind.Code),
            });
        }
        Unfold();
        return lines;
    }

    public static string Paint(Line line) => line.Kind switch
    {
        Kind.Thought => $"\e[3m{Color.Dim}{line.Text}{Color.Off}",
        Kind.Call => $"\e[1m{Color.Accent}{line.Text}{Color.Off}",
        Kind.Asked => Color.Warning + line.Text + Color.Off,
        Kind.Result => Color.Dim + line.Text + Color.Off,
        Kind.Removed => Color.Error + line.Text + Color.Off,
        Kind.Added => Color.Good + line.Text + Color.Off,
        Kind.Code => Highlight(line.Text),
        _ => line.Text,
    };

    /// <summary>Colours code of any common language well enough to read it quickly.</summary>
    static string Highlight(string line) => Tokens().Replace(line, m =>
        (m.Groups["comment"].Success ? Color.Dim : m.Groups["text"].Success ? Color.Good : m.Groups["word"].Success ? Color.Task(3) : Color.Warning) + m.Value + Color.Off);

    [GeneratedRegex(@"^── (.+?)(?: answered)? ──$")]
    private static partial Regex Section();
    [GeneratedRegex(@"^(?:<tool_call>)?<function=([\w\-.]+)>$")]
    private static partial Regex Function();
    [GeneratedRegex(@"^<parameter=(\w+)>$")]
    private static partial Regex Parameter();
    [GeneratedRegex(@"<\|tool_call>\s*call:([\w\-.]+)\{")]
    private static partial Regex GemmaCall();
    [GeneratedRegex(@"<(function|param) name=""([\w\-.]+)"">")]
    private static partial Regex NamedMark();
    // The last value may still be being written.
    [GeneratedRegex(@",?(\w+):<\|""\|>(.*?)(?:<\|""\|>|$)", RegexOptions.Singleline)]
    private static partial Regex GemmaValue();
    [GeneratedRegex(@"(?<comment>(?<![:\w""'])//.*$|^\s*#(?!\w*\s*\{).*$|/\*.*?(\*/|$)|<!--.*?(-->|$)|^\s*\*.*$)|(?<text>""(\\.|[^""\\])*""|'(\\.|[^'\\])*'|`[^`]*`)|(?<word>\b(abstract|async|await|bool|break|case|catch|class|const|continue|declare|def|default|do|echo|elif|else|enum|except|export|extends|false|finally|fn|for|foreach|from|function|if|implements|import|in|int|interface|internal|is|let|match|namespace|new|None|not|null|or|and|override|param|private|protected|public|readonly|record|return|sealed|self|static|string|struct|switch|this|throw|True|true|False|try|type|use|using|var|virtual|void|while|with|yield|SELECT|FROM|WHERE|INSERT|UPDATE|DELETE|JOIN|CREATE|TABLE)\b)|(?<number>\b\d+(\.\d+)?\b|#[0-9a-fA-F]{3,8}\b)")]
    private static partial Regex Tokens();
}
