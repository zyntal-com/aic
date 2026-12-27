using System.Text.RegularExpressions;

namespace AiCoding.Agents;

/// <summary>One step: ' ' is open, '~' busy, 'x' done and '-' skipped, with the reason.</summary>
/// <summary>Notices that a worker gets no further: it keeps trying, and no step of its plan is finished. Repeating exactly the same is noticed elsewhere.</summary>
sealed class Progress
{
    const int First = 16, Again = 10;
    int _closed = -1, _since, _told;

    /// <param name="step">How many steps the worker has taken.</param>
    /// <param name="closed">How many steps of its plan are finished.</param>
    /// <returns>What to tell it, or null.</returns>
    public string? After(int step, int closed)
    {
        if (closed != _closed) (_closed, _since, _told) = (closed, step, 0);
        var stuck = step - _since;
        if (stuck < First + _told * Again) return null;
        return ++_told == 1
            ? $"You have tried for {stuck} steps now without finishing a step of your plan. If the work is really done, update the plan. If not, this way does not work: stop checking the same thing again, and write no more scripts for it. Think about the cause in two sentences, and then take a really different and simpler way. Do not count or line up characters yourself: let the program do that when it runs."
            : $"Still no step finished after {stuck} steps. Make the simplest version that works, even if it is less beautiful, test that once, and go on with the next step. Say in your report what is left.";
    }
}

sealed record PlanStep(char State, string Text, string Why = "")
{
    public bool IsOver => State is 'x' or '-';
    /// <summary>The step as the user sees it.</summary>
    public string Shown => State == '-' ? $"{Text} (skipped: {Why})" : Text;
    public string Mark(bool current) => State switch { 'x' => "✓", '-' => "–", _ => current ? "▸" : " " };
}

/// <summary>The plan of one task. Once made, its steps stay as they are: they are ticked off or skipped with a reason, and new ones come at the end.</summary>
sealed class WorkPlan
{
    const int Most = 20;

    /// <summary>Replaced as a whole, as the screen reads it while the worker goes on.</summary>
    public IReadOnlyList<PlanStep> Steps { get; private set; } = [];

    public string Open => string.Join('\n', Steps.Select((s, i) => (s, i)).Where(s => !s.s.IsOver).Select(s => $"{s.i + 1}. {s.s.Text}"));

    /// <returns>What the worker should know, and what is new for the user.</returns>
    public (string Answer, List<string> News) Update(string text)
    {
        // Other ways to write the same marks.
        text = Regex.Replace(Regex.Replace(text, @"\[\]", "[ ]"), "\\[[✓✔✅]\\]", "[x]");
        // The end of a list that some models put around the steps.
        text = Regex.Replace(text, @"(?m)^([^\r\n]*\S)\s+\][ \t]*$", "$1");
        // Some models write all steps behind each other.
        text = Regex.Replace(text, @"(?<=\S)\s+(?=(\d+[.)]\s*)?\[[ ~xX-]\]\s)", "\n");
        var sent = Regex.Matches(text, @"^\s*(?:[-*]\s+)?(?:(\d+)[.)])?\s*\[([ ~xX-])\]\s*(?:(\d+)[.)]\s*)?(.+)$", RegexOptions.Multiline).Select(m => Read(m)).Where(s => int.TryParse(s.Text, out _) || s.Text.Count(char.IsLetter) >= 2).ToList();
        if (sent.Count == 0) throw new ToolException("Write one step per line, such as:\n[x] Read the code\n[~] Change the form\n[ ] Build and test");

        var steps = Steps.ToList();
        List<string> news = [], notes = [];
        if (steps.Count == 0)
        {
            steps = [.. sent.Take(Most).Select(s => new PlanStep(s.State == '-' ? ' ' : s.State, s.Text))];
            news.Add("plan:\n" + string.Join('\n', steps.Select((s, i) => $"  {i + 1}. {s.Text}")));
        }
        else
        {
            // First the lines that name a step exactly, so that a new line cannot take its place.
            var at = Enumerable.Repeat(-1, sent.Count).ToArray();
            void Match(Func<int, int> find) { for (var i = 0; i < sent.Count; i++) if (at[i] < 0 && find(i) is >= 0 and var n && n < Steps.Count && !at.Contains(n)) at[i] = n; }
            Match(i => steps.FindIndex(s => Plain(s.Text) == Plain(sent[i].Text)));
            Match(i => int.TryParse(sent[i].Text, out var only) ? only - 1 : sent[i].Number - 1);
            if (sent.Count == steps.Count) Match(i => i);
            Match(i => steps.FindIndex(s => Alike(s.Text, sent[i].Text)));

            for (var i = 0; i < sent.Count; i++)
            {
                var (_, state, words, why) = sent[i];
                if (at[i] is >= 0 and var n)
                {
                    if (state == '-' && why == "") { if (steps[n].State != '-') notes.Add($"Step {n + 1} is still open: to skip it, give the reason, as [-] {steps[n].Text} | why it is not needed."); continue; }
                    if (state == '-' && steps[n].State != '-') news.Add($"skips step {n + 1}, {steps[n].Text}: {why}");
                    steps[n] = steps[n] with { State = state, Why = why };
                }
                else if (state == '-' || int.TryParse(words, out _)) notes.Add($"There is no step \"{words}\".");
                else if (steps.Count >= Most) notes.Add($"The plan is full, so this was not added: {words}");
                else { steps.Add(new(state, words)); news.Add($"adds step {steps.Count}: {words}"); }
            }
            // Said only when it matters, as the worker reads it every time.
            if (sent.Where((s, i) => at[i] < 0 || Plain(steps[at[i]].Text) != Plain(s.Text) && !int.TryParse(s.Text, out _)).Any())
                notes.Add($"The steps themselves are fixed. The plan is:\n{string.Join('\n', steps.Select((s, i) => $"{i + 1}. [{s.State}] {s.Shown}"))}");
        }
        Steps = steps;
        var next = steps.FirstOrDefault(s => s.State == '~') ?? steps.FirstOrDefault(s => !s.IsOver);
        notes.Add(next != null ? $"Noted. Now: {next.Text}" : steps.Any(s => s.State == '-') ? "No steps are open. Say in your report what was skipped and why." : "All steps are done.");
        return (string.Join('\n', notes), news);
    }

    static (int Number, char State, string Text, string Why) Read(Match line)
    {
        var (state, text, why) = (char.ToLowerInvariant(line.Groups[2].Value[0]), Tidy(line.Groups[4].Value), "");
        if (state == '-' && Regex.Match(text, @"^(.+?)\s*(?:\||\(skipped:|\bbecause\b)\s*(.+?)\)?$") is { Success: true } reason) (text, why) = (reason.Groups[1].Value, reason.Groups[2].Value.Trim());
        return (int.TryParse(line.Groups[1].Value + line.Groups[3].Value, out var number) ? number : 0, state, text, why);
    }

    /// <summary>Without what is left of the marks and brackets that some models put around a step.</summary>
    static string Tidy(string text)
    {
        text = Regex.Replace(text.Trim(), @"\s*(\]\]>|\[(done|x|~| )\])\s*$", "", RegexOptions.IgnoreCase);
        while (text.EndsWith(']') && text.Count(c => c == ']') > text.Count(c => c == '[')) text = text[..^1].TrimEnd();
        return text;
    }

    static string Plain(string text) => string.Join(' ', Words(text));
    static IEnumerable<string> Words(string text) => Regex.Matches(text.ToLowerInvariant(), @"\w+").Select(w => w.Value);

    internal static bool Alike(string one, string other)
    {
        var (a, b) = (Words(one).ToHashSet(), Words(other).ToHashSet());
        return a.Count > 0 && b.Count > 0 && a.Intersect(b).Count() * 2 > Math.Max(a.Count, b.Count);
    }
}
