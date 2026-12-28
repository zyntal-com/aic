using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using AiCoding.Agents;

namespace AiCoding.Ui;

record Suggestion(string Insert, string Label, string Description = "");

record MenuItem(string Label, string Value = "", string Description = "");

/// <summary>One agent to look into.</summary>
/// <param name="Head">What stands above the conversation, such as the plan.</param>
/// <param name="Send">What to do with what the user types here.</param>
record Page(string Key, string Title, string Color, Func<IEnumerable<(string Text, string Color)>> Head, Func<(long Version, Func<string> Finished, string Live)> Conversation, Action<string> Send);

/// <summary>
/// The console: text scrolls by above, and at the bottom stay the running tasks, the input line and the status.
/// Drawn directly with the terminal codes that Windows understands.
/// </summary>
sealed partial class Screen
{
    readonly Lock _lock = new();
    readonly StringBuilder _input = new();
    readonly List<string> _history = [];
    string _draft = "";
    /// <param name="Choices">Empty for a question about permission.</param>
    sealed record Pending(string Question, IReadOnlyList<(string Label, string Description)> Choices, TaskCompletionSource<string> Answer)
    {
        public int Selected { get; set; }
        /// <summary>The first line of a long question that is shown, and whether its end was.</summary>
        public int Top { get; set; }
        public bool Seen { get; set; }
    }

    readonly Queue<Pending> _questions = [];
    long _questionSince;
    int _cursor, _historyAt, _selected;
    List<Suggestion> _suggestions = [];
    string _dismissed = "\0";
    (string Title, IReadOnlyList<MenuItem> Items, int Selected, string Filter)? _menu;
    string? _prompt;
    bool _hidden;
    Timer? _timer;
    // Until when one more Ctrl+C closes the app.
    long _leavesUntil;
    long _lastDraw;

    // Straight to the terminal: Console.Write sends long text in small pieces, and then half a picture can be seen.
    readonly Stream _output = Console.OpenStandardOutput();

    void Emit(string text) => _output.Write(Encoding.UTF8.GetBytes(text));

    public bool Interactive { get; }

    /// <summary>What is going on right now.</summary>
    public Func<IEnumerable<(string Text, string Color)>> Tasks { get; set; } = () => [];
    /// <summary>Below the input, for a given room: text on the left and on the right, with their own colours.</summary>
    public Func<int, (string Left, string Right)> Status { get; set; } = _ => ("", "");
    /// <summary>What always stands at the top in the fixed layout, for a given width.</summary>
    public Func<int, IReadOnlyList<string>> Header { get; set; } = _ => [];
    /// <summary>Stands on the frame around the input, which also gets its colour.</summary>
    public Func<(string Text, string Color)> Mode { get; set; } = () => ("", Color.Dim);
    /// <summary>What can complete the text before the cursor.</summary>
    public Func<string, List<Suggestion>> Suggest { get; set; } = _ => [];
    /// <summary>The agents that Tab walks through.</summary>
    public Func<IReadOnlyList<Page>> Pages { get; set; } = () => [];
    /// <summary>0 shows only what matters, 1 every step, 2 every detail.</summary>
    public int Level { get; set; } = 1;
    /// <summary>Called with everything the user sends, to remember it.</summary>
    public Action<string>? OnTyped { get; set; }

    /// <summary>What was typed earlier, for the up arrow.</summary>
    public void LoadHistory(IEnumerable<string> typed) { lock (_lock) { _history.Clear(); _history.AddRange(typed); _historyAt = _history.Count; } }

    public Action? OnEscape { get; set; }
    public Action? OnSwitchMode { get; set; }

    public Screen(bool interactive)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Interactive = interactive && !Console.IsInputRedirected && !Console.IsOutputRedirected;
        if (!Console.IsOutputRedirected && GetConsoleMode(GetStdHandle(-11), out var mode)) SetConsoleMode(GetStdHandle(-11), mode | 4);   // ENABLE_VIRTUAL_TERMINAL_PROCESSING
        if (!Interactive) return;
        Console.InputEncoding = Encoding.Unicode;
        Console.TreatControlCAsInput = true;
        _timer = new Timer(_ =>
        {
            // When the screen is busy this picture is skipped. Waiting for it would let the pictures pile up behind a slow terminal.
            if (!_lock.TryEnter()) return;
            try { if (_page != null || _aside != null || Tasks().Any() && _panel == null || Environment.TickCount64 - _lastDraw > 500) Draw(); }
            catch (Exception e) when (e is not OutOfMemoryException) { /* this picture is skipped, the next one comes in a moment */ }
            finally { _lock.Exit(); }
        }, null, 100, 100);
    }

    public void Close()
    {
        lock (_lock)
        {
            _timer?.Dispose();
            _timer = null;
            (_page, _panel, _splash, _aside) = (null, null, null, null);
            Mouse(false);
            ChooseScreen();
            if (Interactive) { Emit(Erase() + _above); _above.Clear(); }
        }
    }

    /// <summary>Adds text above the input line.</summary>
    /// <param name="tag">The number of a task, or empty.</param>
    /// <param name="level">How much detail this is. See <see cref="Level"/>.</param>
    public void Print(string tag, string text, string color, int level = 0)
    {
        if (level > Level) return;
        text = Clean(text).TrimEnd('\n');
        var plain = Console.IsOutputRedirected;
        var lead = tag == "" ? "" : plain ? $"[{tag}] " : $"{tag} │ ";
        if (plain) { lock (_lock) foreach (var (line, i) in text.Split('\n').Select((l, i) => (l, i))) Console.WriteLine((i == 0 ? lead : new string(' ', lead.Length)) + line); return; }
        Show(width => text.Split('\n').SelectMany(l => WrapIndented(l, width - lead.Length)).Select(l => $"{color}{lead}{l}{Color.Off}"));
    }

    /// <summary>Adds several lines at once, each in its own colour. The screen is drawn once for all of them.</summary>
    public void PrintLines(string tag, IReadOnlyList<(string Text, string Color)> lines, int level = 0)
    {
        if (level > Level || lines.Count == 0) return;
        if (Console.IsOutputRedirected) { foreach (var (text, color) in lines) Print(tag, text, color, level); return; }
        var lead = tag == "" ? "" : $"{tag} │ ";
        List<(string Text, string Color)> clean = [.. lines.Select(l => (Clean(l.Text).TrimEnd('\n'), l.Color))];
        Show(width => clean.SelectMany(l => l.Text.Split('\n').SelectMany(t => WrapIndented(t, width - lead.Length)).Select(t => $"{l.Color}{lead}{t}{Color.Off}")));
    }

    /// <summary>Adds text in a frame.</summary>
    public void PrintBox(string title, string text, string color, string textColor = "", int level = 0)
    {
        if (level > Level) return;
        text = Clean(text).Trim('\n');
        if (Console.IsOutputRedirected) { Print("", title == "" ? text : $"{title}\n{text}", color); return; }
        Show(width => Frame.Box(color + Clean(title), text.Split('\n').SelectMany(l => WrapIndented(l, width - 4)).Select(l => textColor + l), width, color));
    }

    /// <summary>Adds lines that already have their own colours, in a frame.</summary>
    public void PrintPainted(IReadOnlyList<string> lines, string color) => Show(width => Frame.Box("", lines, width, color));

    // Everything that was shown, as a way to paint it, so that it can be painted again for another width.
    readonly List<Func<int, IEnumerable<string>>> _log = [];
    const int MostLog = 4000;
    List<string> _logLines = [];
    int _logWidth, _notInTerminal, _back;

    /// <summary>Takes away everything that was shown. The header, the input and the tasks stay.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            if (!Interactive) return;
            _log.Clear();
            (_logLines, _logWidth, _notInTerminal, _back) = ([], 0, 0, 0);
            _above.Clear();
            // In the flowing layout the text stands in the terminal itself, with what can be scrolled back to.
            if (!_onSecondScreen) { Emit("\e[2J\e[3J\e[H"); _bottom = []; }
            Draw();
        }
    }

    /// <summary>Puts something above what stays at the bottom.</summary>
    void Show(Func<int, IEnumerable<string>> paint)
    {
        lock (_lock)
        {
            if (!Interactive) { Emit(string.Concat(paint(WindowWidth).Select(l => l + "\e[K\r\n"))); return; }
            _log.Add(paint);
            if (_log.Count > MostLog + 500) { _log.RemoveRange(0, 500); _logWidth = 0; }
            if (_logWidth != 0)
            {
                var before = _logLines.Count;
                _logLines.AddRange(paint(_logWidth));
                // Whoever is reading further up keeps the same text in front of them.
                if (_back > 0) _back += _logLines.Count - before;
            }
            if (_onSecondScreen) { _notInTerminal++; if (!IsCovered || _aside != null) Draw(); return; }
            // The new text is written over the old bottom, which follows right below it. So nothing is ever empty in between.
            _above.Append(string.Concat(paint(WindowWidth).Select(l => l + "\e[K\r\n")));
            Draw();
        }
    }

    // ---- The second screen of the terminal: for the fixed layout, the settings and the agents ----

    bool _onSecondScreen, _fixed;

    /// <summary>The top and the bottom stay where they are, and only the middle moves.</summary>
    public bool Fixed
    {
        get => _fixed;
        set { lock (_lock) { if (_fixed == value) return; (_fixed, _full) = (value, []); ChooseScreen(); Draw(); } }
    }

    /// <summary>Goes to the screen that is needed now.</summary>
    void ChooseScreen()
    {
        var second = Interactive && _timer != null && (_fixed || IsCovered);
        if (second == _onSecondScreen) return;
        _onSecondScreen = second;
        if (second) { Emit(Erase() + "\e[?1049h"); _full = []; return; }
        Emit("\e[?1049l\e[?25h");
        _bottom = [];
        // What was shown in the meantime still has to come into the normal terminal.
        foreach (var paint in _log.TakeLast(_notInTerminal)) _above.Append(string.Concat(paint(WindowWidth).Select(l => l + "\e[K\r\n")));
        _notInTerminal = 0;
    }

    readonly StringBuilder _above = new();

    static int WindowWidth { get { try { return Math.Max(20, Console.WindowWidth - 1); } catch (IOException) { return 100; } } }

    /// <summary>How many columns a text takes, without its colours.</summary>
    public static int VisibleWidth(string painted) => Width(Controls().Replace(painted, ""));

    /// <summary>Breaks a line between words, and keeps the next lines below the text instead of below its number or dash.</summary>
    static IEnumerable<string> WrapIndented(string line, int width)
    {
        if (Width(line) <= width) return [line];
        var indent = Math.Min(Indent().Match(line).Length, width / 3);
        return Wrap(line[indent..], width - indent).Select((l, i) => (i == 0 ? line[..indent] : new string(' ', indent)) + l);
    }

    // Also the second column of a table, such as the explanations in /help.
    [GeneratedRegex(@"^(?:\s*(?:[-*•▸✓○●]|\d+[.)])\s+|\s*\S.{0,26}?\s{2,}(?=\S)|\s*)")]
    private static partial Regex Indent();

    /// <summary>Removes control characters, so that no text from outside can play tricks on the terminal.</summary>
    static string Clean(string text) => Controls().Replace(text.ReplaceLineEndings("\n").Replace("\t", "    "), "");

    [GeneratedRegex(@"\e\[[0-9;?]*[ -/]*[@-~]|[\x00-\x09\x0B-\x1F\x7F-\x9F]")]
    private static partial Regex Controls();

    /// <summary>What stands at the bottom now, so that only the differences have to be written.</summary>
    List<string> _bottom = [];
    int _bottomCursor, _bottomColumn, _bottomWidth;

    /// <summary>The way up from the cursor to the first line of the bottom.</summary>
    string ToTop()
    {
        if (_bottom.Count == 0) return "\r";
        // After the window became narrower, the terminal has folded the lines that were too long.
        var columns = Math.Max(1, WindowWidth + 1);
        var up = _bottom.Take(_bottomCursor).Sum(l => columns > _bottomWidth ? 1 : Math.Max(1, (VisibleWidth(l) + columns - 1) / columns));
        return up > 0 ? $"\r\e[{up}A" : "\r";
    }

    string Erase()
    {
        var code = _bottom.Count == 0 ? "" : ToTop() + "\e[J";
        _bottom = [];
        return code;
    }

    /// <summary>Writes the new text and the bottom below it. Lines that did not change are left alone.</summary>
    void PaintBottom(List<string> lines, int cursor, int column, int width)
    {
        var code = new StringBuilder();
        var fresh = _above.Length > 0 || width != _bottomWidth || _bottom.Count == 0;
        if (fresh)
        {
            code.Append(ToTop());
            if (width != _bottomWidth) code.Append("\e[J");
            code.Append(_above).AppendJoin("\e[K\r\n", lines).Append("\e[K\e[J");
            _above.Clear();
        }
        else
        {
            var at = _bottomCursor;
            void Go(int row) { if (row != at) code.Append(row < at ? $"\e[{at - row}A" : $"\e[{row - at}B"); at = row; }
            for (var i = 0; i < Math.Min(lines.Count, _bottom.Count); i++)
                if (lines[i] != _bottom[i]) { Go(i); code.Append('\r').Append(lines[i]).Append("\e[K"); }
            if (lines.Count > _bottom.Count)
            {
                Go(_bottom.Count - 1);
                foreach (var line in lines.Skip(_bottom.Count)) code.Append("\r\n").Append(line).Append("\e[K");
            }
            else if (lines.Count < _bottom.Count) { Go(lines.Count); code.Append("\r\e[J"); }
            if (code.Length == 0 && cursor == _bottomCursor && column == _bottomColumn) return;
            // From here on the way to the cursor is the same as after writing everything.
            if (lines.Count > _bottom.Count) at = lines.Count - 1;
            Go(cursor);
            Finish();
            return;
        }
        if (lines.Count - 1 - cursor is > 0 and var up) code.Append($"\e[{up}A");
        Finish();

        void Finish()
        {
            code.Append('\r').Append(column > 0 ? $"\e[{column}C" : "");
            // Together with the hidden cursor, "2026" lets the terminal show everything at one moment.
            Emit($"\e[?2026h\e[?25l{code}\e[?25h\e[?2026l");
            (_bottom, _bottomCursor, _bottomColumn, _bottomWidth) = (lines, cursor, column, width);
        }
    }

    string[] _full = [];
    (int, int, int, int) _fullState;

    /// <summary>Writes a whole screen, but only the lines that changed.</summary>
    void PaintFull(List<string> lines, int width, int height, int cursorLine = -1, int column = 0)
    {
        while (lines.Count < height) lines.Add("");
        if (_aside is { } aside && _panel == null && _splash == null) PutAside(aside, ref lines, ref width, height, ref cursorLine, ref column);
        var state = (width, height, cursorLine, column);
        var code = new StringBuilder();
        var fresh = _full.Length != height || _fullState.Item1 != width;
        for (var i = 0; i < height; i++)
            if (fresh || _full[i] != lines[i]) code.Append($"\e[{i + 1};1H{lines[i]}{(VisibleWidth(lines[i]) > width ? "" : "\e[K")}");
        if (code.Length == 0 && state == _fullState) return;
        Emit($"\e[?2026h\e[?25l{(fresh ? "\e[2J" : "")}{code}{(cursorLine >= 0 ? $"\e[{cursorLine + 1};{column + 1}H\e[?25h" : "")}\e[?2026l");
        (_full, _fullState) = ([.. lines.Take(height)], state);
    }

    static string Tint(string text, string color) => color == Color.Busy ? Theme.Shimmer(text) : color + text + Color.Off;

    /// <summary>Shows how everything stands. A picture that fails is skipped: it may never stop the work that asked for it.</summary>
    void Draw()
    {
        try { Paint(); }
        catch (Exception e) when (e is not OutOfMemoryException) { _full = []; }
    }

    void Paint()
    {
        if (!Interactive || _timer == null) return;
        _lastDraw = Environment.TickCount64;
        int height;
        try { height = Console.WindowHeight; } catch (IOException) { return; }
        var width = WindowWidth;
        if (_splash is { } splash) { DrawSplash(splash, width, height); return; }
        if (_panel is { } panel) { DrawPanel(panel, width, height); return; }
        if (_aside != null)
        {
            _asideWidth = WidthOfAside(width);
            if ((width -= _asideWidth) <= 0) { PaintFull([], 0, height); return; }
        }
        var inner = width - 4;
        var lines = new List<string>();

        // What is going on: the first line is the title of the frame.
        if (_page == null && Tasks().Take(_questions.Count > 0 ? 1 : Math.Max(3, height / 2 - 3)).ToList() is [var title, .. var work])
            lines.AddRange(work.Count == 0 ? [$"  {Tint(Fit(title.Text, inner), title.Color)}"] : Frame.Box(Tint(Fit(title.Text, inner - 4), title.Color), work.Select(t => Tint(Fit(t.Text, inner), t.Color)), width, Color.Dim));

        if (_menu is { } menu) lines.AddRange(MenuBox(menu.Title, menu.Items, menu.Selected, menu.Filter, width, Math.Clamp(height - 12, 4, 18)));
        else if (_questions.TryPeek(out var question) && _prompt == null) lines.AddRange(QuestionBox(question, width, Math.Clamp(height - 15, 3, 14)));

        // The input, with the mode above it and the status below it.
        var (mode, edge) = Mode();
        lines.Add(Frame.Top(edge + mode, width, edge, Environment.TickCount64 < _leavesUntil ? $"{Color.Warning}Ctrl+C once more closes aic" : _page != null ? Color.Dim + "Enter tells this agent" : _fixed && _back > 0 ? $"{Color.Warning}↓ {_back} lines below · PgDn or Esc" : ""));
        var lead = _prompt ?? "› ";
        // What is being typed belongs to the window on the left while that is open.
        var typed = _hidden ? new string('•', _input.Length) : (_aside != null ? _mainDraft : _input.ToString()).Replace("\n", "⏎");
        var cursor = _aside != null ? typed.Length : _cursor;
        var room = Math.Max(5, inner - Width(lead) - 1);
        var start = StartOf(typed, cursor, room);
        lines.Add(Frame.Row($"{Color.Accent}{lead}{Color.Off}{(typed == "" && _prompt == null && _page == null ? Color.Dim + Fit("Type what you want, / for commands or @ for files", room) : Fit(typed[start..Math.Min(typed.Length, start + room * 2)], room))}", width, edge));
        var inputLine = lines.Count - 1;
        var column = 2 + Width(lead) + Width(typed[start..cursor]);
        if (_menu == null && _suggestions.Count > 0)
        {
            // In the fixed layout they stand above the input, so that the input itself does not move.
            var above = _onSecondScreen;
            var list = new List<string>();
            const int most = 8;
            var from = Math.Clamp(_selected - most + 1, 0, Math.Max(0, _suggestions.Count - most));
            var label = Math.Min(inner / 2, _suggestions.Max(s => Width(s.Label)) + 2);
            for (var i = from; i < Math.Min(_suggestions.Count, from + most); i++)
                list.Add(Frame.Row(Tint(Pad($"{Pad(_suggestions[i].Label, label)}{_suggestions[i].Description}", inner), i == _selected ? Color.Selected : Color.Dim), width, edge));
            if (above) { lines.InsertRange(inputLine, [.. list, Frame.Middle(width, edge)]); inputLine += list.Count + 1; }
            else lines.AddRange([Frame.Middle(width, edge), .. list]);
        }
        var (left, right) = _page == null ? Status(inner - 6) : (Color.Dim + Fit("Tab next agent   ↑↓ PgUp PgDn scroll   Esc back", inner - 4), "");
        lines.Add(Frame.Bottom(width, edge, left, right));

        if (_page != null) { DrawPage(lines, inputLine, column, width, height); return; }
        if (lines.Count > height - 1)
        {
            // In a very small window the input matters most.
            var drop = Math.Min(lines.Count - (height - 1), Math.Max(0, inputLine - 1));
            lines.RemoveRange(0, drop);
            inputLine -= drop;
        }
        if (_fixed || _aside != null) { DrawFixed(lines, inputLine, column, width, height); return; }
        PaintBottom(lines, inputLine, column, width);
    }

    /// <summary>The header on top, the input at the bottom, and between them as much of the conversation as fits.</summary>
    void DrawFixed(List<string> bottom, int inputLine, int column, int width, int height)
    {
        var lines = Header(width).ToList();
        if (height - lines.Count - bottom.Count < 5) lines.Clear();   // a small window needs its room for the work
        if (_logWidth != width) (_logLines, _logWidth) = ([.. _log.SelectMany(paint => paint(width))], width);
        var room = Math.Max(0, height - lines.Count - bottom.Count);
        _room = room;
        var most = Math.Max(0, _logLines.Count - room);
        _back = Math.Clamp(_back, 0, most);
        var from = most - _back;
        // The bar on the right shows which part this is.
        var size = most == 0 ? 0 : Math.Max(1, room * room / _logLines.Count);
        var at = most == 0 ? 0 : (int)Math.Round((room - size) * (double)from / most);
        for (var i = 0; i < room; i++)
        {
            var line = from + i < _logLines.Count ? _logLines[from + i] : "";
            lines.Add(most == 0 ? line : $"{line}{new string(' ', Math.Max(0, width - VisibleWidth(line)))}{(i >= at && i < at + size ? Color.Accent + "┃" : Color.Dim + "│")}{Color.Off}");
        }
        var top = lines.Count;
        lines.AddRange(bottom);
        PaintFull(lines, width, height, top + inputLine, column);
    }

    int _room;
    long _lastArrow;

    /// <summary>
    /// In the second screen the terminal turns the mouse wheel into arrow keys, a few at the same moment. Nobody types that fast,
    /// so those scroll, and a single arrow still brings back what was typed before.
    /// </summary>
    bool IsWheel()
    {
        var now = Environment.TickCount64;
        var fast = now - _lastArrow < 12 || Console.KeyAvailable;
        _lastArrow = now;
        return _fixed && fast;
    }

    static IEnumerable<string> MenuBox(string title, IReadOnlyList<MenuItem> items, int selected, string filter, int width, int most)
    {
        var inner = width - 4;
        var from = Math.Clamp(selected - most / 2, 0, Math.Max(0, items.Count - most));
        var column = Math.Min(inner / 2, items.Max(i => Width(i.Label)) + 2);
        yield return Frame.Top(Color.Accent + title, width, Color.Accent, filter == "" ? "" : $"{Color.Warning}filter: {filter}");
        for (var i = from; i < Math.Min(items.Count, from + most); i++)
            yield return Frame.Row(Tint(Pad($"{(i == selected ? "›" : " ")} {Pad(items[i].Label, column)}{items[i].Value}", inner), i == selected ? Color.Selected : ""), width, Color.Accent);
        if (items[selected].Description != "")
        {
            yield return Frame.Middle(width, Color.Accent);
            foreach (var line in Wrap(items[selected].Description, inner).Take(3)) yield return Frame.Row(Color.Dim + line, width, Color.Accent);
        }
        yield return Frame.Bottom(width, Color.Accent, Color.Dim + "↑↓ choose   Enter take it   Esc back");
    }

    /// <param name="most">How many lines of the question fit. A longer one can be scrolled, and permission only be given when its end was seen.</param>
    IEnumerable<string> QuestionBox(Pending question, int width, int most)
    {
        var inner = width - 4;
        var choices = question.Choices;
        var color = choices.Count > 0 ? Color.Accent : Color.Warning;
        var text = Wrap(Clean(question.Question), inner).ToList();
        question.Top = Math.Clamp(question.Top, 0, Math.Max(0, text.Count - most));
        question.Seen |= question.Top + most >= text.Count;
        yield return Frame.Top(color + (choices.Count > 0 ? "a question for you" : "may this?"), width, color, text.Count <= most ? "" : $"{Color.Error}lines {question.Top + 1}-{Math.Min(text.Count, question.Top + most)} of {text.Count} · PgDn PgUp");
        foreach (var line in text.Skip(question.Top).Take(most)) yield return Frame.Row(line, width, color);
        if (choices.Count > 0) yield return Frame.Middle(width, color);
        for (var i = 0; i < choices.Count; i++)
            yield return Frame.Row(Tint(Pad($"{(i == question.Selected ? "›" : " ")} {i + 1}. {Clean(choices[i].Label)}{(choices[i].Description == "" ? "" : $"  {Clean(choices[i].Description)}")}", inner), i == question.Selected ? Color.Selected : ""), width, color);
        yield return Frame.Bottom(width, color, color + (_aside != null ? "Close the window on the left (Esc), then answer" : choices.Count > 0 ? "↑↓ and Enter, or a number. Or type your own answer." : _input.Length > 0 ? "Send or clear your text first, then: y yes   n no   a always" : question.Seen ? "[y] yes   [n] no   [a] always" : "PgDn shows the rest. After that you can say yes.   [n] no"));
    }

    string? _page;
    int _scroll;
    (string Page, long Version, int Width, List<Transcript.Line> Lines) _shown = ("", 0, 0, []);

    /// <summary>Opens the live view of an agent, or closes it.</summary>
    void ShowPage(string? key)
    {
        if (key == _page) return;
        _scroll = 0;
        // The terminal has a second screen for this; the first one stays as it is.
        _page = key;
        ChooseScreen();
    }

    void NextPage()
    {
        var pages = Pages();
        var at = pages.ToList().FindIndex(p => p.Key == _page);
        ShowPage(at + 1 < pages.Count ? pages[at + 1].Key : null);
    }

    void DrawPage(List<string> bottom, int inputLine, int column, int width, int height)
    {
        var pages = Pages();
        if (pages.FirstOrDefault(p => p.Key == _page) is not { } page) { ShowPage(null); return; }
        var inner = width - 4;
        // The tabs, starting so that the current one is visible.
        var (tabs, used) = (new StringBuilder(), 0);
        foreach (var p in pages.Skip(Math.Max(0, pages.ToList().IndexOf(page) - 3)))
        {
            var title = $" {Fit(p.Title, 28)} ";
            if ((used += Width(title) + 1) > inner) break;
            tabs.Append(p.Color).Append(p == page ? Color.Selected : "").Append(title).Append(Color.Off).Append(' ');
        }
        var edge = page.Color;
        var lines = new List<string> { Frame.Top(edge + "agents", width, edge), Frame.Row(tabs.ToString(), width, edge), Frame.Middle(width, edge) };
        lines.AddRange(page.Head().Take(height / 3).Select(h => Frame.Row(Tint(Fit(h.Text, inner), h.Color), width, edge)));
        lines.Add(Frame.Middle(width, edge));

        // What is finished stays as it is, so only what is being written now is read again for every picture.
        var (version, finished, live) = page.Conversation();
        List<Transcript.Line> Lay(string text) => [.. Transcript.Read(Clean(text)).SelectMany(l => WrapIndented(l.Text, inner).Select(w => l with { Text = w }))];
        if (_shown.Page != page.Key || _shown.Version != version || _shown.Width != inner) _shown = (page.Key, version, inner, Lay(finished()));
        var writing = live == "" ? [] : Lay(live);
        var count = _shown.Lines.Count + writing.Count;
        var room = Math.Max(1, height - lines.Count - bottom.Count - 1);
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, count - room));
        var from = Math.Max(0, count - room - _scroll);
        var body = _shown.Lines.Skip(from).Concat(writing.Skip(Math.Max(0, from - _shown.Lines.Count))).Take(room).Select(Transcript.Paint).ToList();
        lines.AddRange(body.Concat(Enumerable.Repeat("", room - body.Count)).Select(l => Frame.Row(l, width, edge)));
        lines.Add(Frame.Bottom(width, edge, _scroll > 0 ? $"{Color.Warning}↓ {_scroll} more lines" : ""));
        var top = lines.Count;
        lines.AddRange(bottom);
        PaintFull(lines, width, height, top + inputLine, column);
    }

    static int Width(Rune rune) => Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format ? 0
        : rune.Value is >= 0x1100 and (<= 0x115F or >= 0x2E80 and <= 0xA4CF or >= 0xAC00 and <= 0xD7A3 or >= 0xF900 and <= 0xFAFF or >= 0xFE30 and <= 0xFE6F or >= 0xFF00 and <= 0xFF60 or >= 0x1F300 and <= 0x1FAFF or >= 0x20000) || Pictures.Contains(rune.Value) ? 2 : 1;

    // Older signs that a terminal shows as a picture of two columns.
    static readonly HashSet<int> Pictures = [0x231A, 0x231B, 0x23E9, 0x23EA, 0x23EB, 0x23EC, 0x23F0, 0x23F3, 0x25FD, 0x25FE, 0x2614, 0x2615, 0x267F, 0x2693, 0x26A1, 0x26AA, 0x26AB, 0x26BD, 0x26BE, 0x26C4, 0x26C5, 0x26CE, 0x26D4, 0x26EA, 0x26F2, 0x26F3, 0x26F5, 0x26FA, 0x26FD, 0x2705, 0x270A, 0x270B, 0x2728, 0x274C, 0x274E, 0x2753, 0x2754, 0x2755, 0x2757, 0x2795, 0x2796, 0x2797, 0x27B0, 0x27BF, 0x2B1B, 0x2B1C, 0x2B50, 0x2B55, .. Enumerable.Range(0x2648, 12)];

    static int Width(string text)
    {
        // Nearly all text is plain, and this is asked for very often.
        if (!text.AsSpan().ContainsAnyExceptInRange(' ', '~')) return text.Length;
        var (sum, last) = (0, 0);
        foreach (var rune in text.EnumerateRunes())
            // This sign turns the one before it into a picture, which is wider.
            if (rune.Value == 0xFE0F) { sum += 2 - last; last = 2; } else sum += last = Width(rune);
        return sum;
    }

    /// <summary>From where a line has to be shown, so that the cursor is still in view.</summary>
    static int StartOf(string text, int cursor, int room)
    {
        var start = cursor;
        for (var used = 0; start > 0; start--)
        {
            var isPair = start > 1 && char.IsLowSurrogate(text[start - 1]);
            if ((used += Width(isPair ? text[(start - 2)..start] : text[(start - 1)..start])) > room) break;
            if (isPair) start--;
        }
        return start;
    }

    static string Pad(string text, int width) => Fit(text, width) is var fit ? fit + new string(' ', Math.Max(0, width - Width(fit))) : "";

    static string Fit(string text, int width)
    {
        // Names of files, tasks and commands may come from somebody else, and must not steer the terminal.
        if (text.AsSpan().ContainsAnyInRange('\0', '\x1f') || text.AsSpan().ContainsAnyInRange('\x7f', '\x9f')) text = Clean(text).Replace('\n', ' ');
        if (Width(text) <= width) return text;
        var result = new StringBuilder();
        var used = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if ((used += Width(rune)) > width - 1) break;
            result.Append(rune);
        }
        return result + "…";
    }

    static IEnumerable<string> Wrap(string text, int width)
    {
        foreach (var paragraph in text.Split('\n'))
        {
            var rest = paragraph;
            while (Width(rest) > width)
            {
                var fits = Math.Min(rest.Length, width);
                while (fits > 1 && Width(rest[..fits]) > width) fits--;
                var cut = fits < rest.Length && rest[fits] == ' ' ? fits : rest.LastIndexOf(' ', fits - 1);
                if (cut < fits / 2 || cut <= 0) cut = char.IsHighSurrogate(rest[fits - 1]) && fits > 1 ? fits - 1 : fits;
                yield return rest[..cut];
                rest = rest[cut..].TrimStart();
            }
            yield return rest;
        }
    }

    /// <summary>A question is waiting for the user.</summary>
    public bool IsAsking => _questions.Count > 0;

    /// <summary>Asks for permission. Without a user the answer is no.</summary>
    public async Task<Answer> Ask(string question, CancellationToken cancel) =>
        !Interactive ? Answer.No : Enum.Parse<Answer>(await Wait(new(question, [], new(TaskCreationOptions.RunContinuationsAsynchronously)), cancel));

    /// <summary>Asks a question with choices. The answer is one of the labels, or what the user typed.</summary>
    public Task<string> Ask(string question, IReadOnlyList<(string Label, string Description)> choices, CancellationToken cancel) =>
        Wait(new(question, choices, new(TaskCreationOptions.RunContinuationsAsynchronously)), cancel);

    async Task<string> Wait(Pending question, CancellationToken cancel)
    {
        lock (_lock)
        {
            if (_questions.Count == 0) _questionSince = Environment.TickCount64;
            _questions.Enqueue(question);
            Emit("\a");
            Draw();
        }
        using var _ = cancel.Register(() => { question.Answer.TrySetCanceled(cancel); lock (_lock) DropAnswered(); });
        return await question.Answer.Task;
    }

    /// <summary>Lets a key answer the question that is on the screen.</summary>
    /// <returns>False when the key is meant for the input line.</returns>
    bool AnswerWith(ConsoleKeyInfo key)
    {
        // A key that was already on its way when the question appeared does not count.
        if (!_questions.TryPeek(out var question) || _prompt != null) return false;
        // Not an answer yet, as it may have been meant for something else. But it is no text for the input either.
        if (Environment.TickCount64 - _questionSince < 500) return question.Choices.Count == 0 && _input.Length == 0 && !Console.KeyAvailable && (char.ToLowerInvariant(key.KeyChar) is 'y' or 'n' or 'a');
        string? answer = null;
        if (key.Key is ConsoleKey.PageDown or ConsoleKey.PageUp) { question.Top += key.Key == ConsoleKey.PageDown ? 3 : -3; return true; }
        if (question.Choices.Count == 0)
        {
            if (_input.Length > 0 || Console.KeyAvailable) return false;
            // Nobody approves what they could not see.
            if (!question.Seen && char.ToLowerInvariant(key.KeyChar) is ('y' or 'a')) { question.Top += 3; return true; }
            answer = char.ToLowerInvariant(key.KeyChar) switch { 'y' => nameof(Answer.Yes), 'n' => nameof(Answer.No), 'a' => nameof(Answer.Always), _ => null };
        }
        else if (_input.Length > 0)
        {
            // An own answer. Commands stay commands.
            if (key.Key != ConsoleKey.Enter || key.Modifiers != 0 || _input[0] == '/' || _suggestions.Count > 0 || Console.KeyAvailable) return false;
            answer = _input.ToString().Trim();
            Set("");
        }
        else if (key.Key is ConsoleKey.UpArrow or ConsoleKey.DownArrow)
        {
            question.Selected = (question.Selected + (key.Key == ConsoleKey.UpArrow ? question.Choices.Count - 1 : 1)) % question.Choices.Count;
            return true;
        }
        else if (key.Key == ConsoleKey.Enter) answer = question.Choices[question.Selected].Label;
        else if (key.KeyChar is >= '1' and <= '9' && key.KeyChar - '1' < question.Choices.Count && !Console.KeyAvailable) answer = question.Choices[key.KeyChar - '1'].Label;
        if (string.IsNullOrEmpty(answer)) return false;
        question.Answer.TrySetResult(answer);
        DropAnswered();
        if (question.Choices.Count > 0) PrintBox("answered", $"{question.Question}\n› {answer}", Color.Accent);
        return true;
    }

    void DropAnswered()
    {
        var open = _questions.Where(q => !q.Answer.Task.IsCompleted).ToList();
        _questions.Clear();
        foreach (var q in open) _questions.Enqueue(q);
        _questionSince = Environment.TickCount64;
    }

    /// <summary>Reads one message or command from the user. Null means that they want to leave.</summary>
    public string? ReadLine()
    {
        var search = false;
        while (true)
        {
            if (search)
            {
                search = false;
                List<string> latest = [.. Enumerable.Reverse(_history)];
                var found = Choose("What you typed before", [.. latest.Select(t => new MenuItem(t.Replace('\n', ' '), "", "Type to search. Enter puts it in the input, where you can still change it."))]);
                lock (_lock) { if (found >= 0) { Set(latest[found]); _suggestions = []; } Draw(); }
            }
            var key = NextKey();
            lock (_lock)
            {
                // Before the questions: a "y" that begins a sentence here must never approve a command.
                if (_aside != null) { AsideKey(key); if (!Console.KeyAvailable) Draw(); continue; }
                if (AnswerWith(key)) { Draw(); continue; }
                if (key is { Key: ConsoleKey.C, Modifiers: ConsoleModifiers.Control })
                {
                    // The first one empties the input, and the next one within a moment leaves. The frame says so as long as that counts.
                    if (Environment.TickCount64 < _leavesUntil) return null;
                    _leavesUntil = Environment.TickCount64 + 2000;
                    if (_input.Length > 0) Set(""); else { OnEscape?.Invoke(); _prompt = null; }
                    Draw();
                    continue;
                }
                switch (key.Key)
                {
                    // With more behind it, this is text that was pasted.
                    case ConsoleKey.Tab when Console.KeyAvailable: Insert("    "); break;
                    case ConsoleKey.Tab when key.Modifiers == ConsoleModifiers.Shift: OnSwitchMode?.Invoke(); break;
                    case ConsoleKey.Tab when _suggestions.Count == 0: NextPage(); break;
                    case ConsoleKey.Tab: Accept(); break;
                    case ConsoleKey.UpArrow when _suggestions.Count > 0: _selected = (_selected + _suggestions.Count - 1) % _suggestions.Count; break;
                    case ConsoleKey.DownArrow when _suggestions.Count > 0: _selected = (_selected + 1) % _suggestions.Count; break;
                    case ConsoleKey.PageUp when _page != null: _scroll += 15; break;
                    case ConsoleKey.PageDown when _page != null: _scroll -= 15; break;
                    case ConsoleKey.PageUp when _fixed: _back += Math.Max(1, _room - 2); break;
                    case ConsoleKey.PageDown when _fixed: _back = Math.Max(0, _back - Math.Max(1, _room - 2)); break;
                    case ConsoleKey.UpArrow when _page != null && _input.Length == 0: _scroll++; break;
                    case ConsoleKey.DownArrow when _page != null && _input.Length == 0: _scroll--; break;
                    case ConsoleKey.UpArrow when _page == null && _suggestions.Count == 0 && IsWheel(): _back++; break;
                    case ConsoleKey.DownArrow when _page == null && _suggestions.Count == 0 && IsWheel(): _back = Math.Max(0, _back - 1); break;
                    // What was typed before. A text that was not sent yet comes back at the end.
                    case ConsoleKey.UpArrow when _historyAt > 0:
                        if (_historyAt == _history.Count) _draft = _input.ToString();
                        Set(_history[--_historyAt]);
                        _suggestions = [];
                        break;
                    case ConsoleKey.DownArrow when _historyAt < _history.Count:
                        Set(++_historyAt < _history.Count ? _history[_historyAt] : _draft);
                        _suggestions = [];
                        break;
                    case ConsoleKey.R when key.Modifiers == ConsoleModifiers.Control: search = _history.Count > 0; break;
                    case ConsoleKey.Escape:
                        if (_suggestions.Count > 0) { _suggestions = []; _dismissed = _input.ToString(); }
                        else if (_input.Length > 0) Set("");
                        else if (_page != null) ShowPage(null);
                        else if (_fixed && _back > 0) _back = 0;
                        else OnEscape?.Invoke();
                        break;
                    // Pasted text arrives at once, so a line break with more behind it belongs to the text. Ctrl+Enter makes one by hand.
                    case ConsoleKey.Enter when Console.KeyAvailable || key.Modifiers != 0: Insert("\n"); break;
                    case ConsoleKey.Enter:
                        if (_suggestions.Count > 0 && Accept()) break;
                        var text = _input.ToString().Trim();
                        if (text == "") break;
                        _history.Remove(text);
                        _history.Add(text);
                        (_historyAt, _draft) = (_history.Count, "");
                        if (text != "/exit") OnTyped?.Invoke(text); else _history.Remove(text);
                        _back = 0;
                        Set("");
                        _suggestions = [];
                        if (_page != null && !text.StartsWith('/') && Pages().FirstOrDefault(p => p.Key == _page) is { } open) { open.Send(text); Draw(); break; }
                        ShowPage(null);
                        if (text.StartsWith('/') || text.StartsWith('!')) Print("", $"\n› {text}", Color.Accent); else PrintBox("you", text, Color.Accent);
                        return text;
                    default: EditKey(key); break;
                }
                if (!Console.KeyAvailable) Draw();
            }
        }
    }

    /// <returns>False when the suggestion was already written in full, so Enter may send it.</returns>
    bool Accept()
    {
        var chosen = _suggestions[Math.Min(_selected, _suggestions.Count - 1)];
        var before = _input.ToString(0, _cursor);
        var start = Math.Max(before.LastIndexOfAny([' ', '\n']) + 1, 0);
        if (before[start..].Equals(chosen.Insert.TrimEnd(), StringComparison.OrdinalIgnoreCase)) { _suggestions = []; return false; }
        _input.Remove(start, _cursor - start).Insert(start, chosen.Insert);
        _cursor = start + chosen.Insert.Length;
        Refresh();
        // A command without anything behind it can be sent right away.
        return chosen.Insert.EndsWith(' ') || !chosen.Insert.StartsWith('/');
    }

    void Set(string text) { _input.Clear().Append(text); _cursor = text.Length; Refresh(); }
    void Insert(string text) { _input.Insert(_cursor, text); _cursor += text.Length; if (!Console.KeyAvailable) Refresh(); }

    void Refresh()
    {
        _selected = 0;
        _suggestions = _prompt != null || _aside != null || _input.ToString() == _dismissed ? [] : Suggest(_input.ToString(0, _cursor));
    }

    void EditKey(ConsoleKeyInfo key)
    {
        var text = _input.ToString();
        var control = key.Modifiers.HasFlag(ConsoleModifiers.Control);
        int WordLeft() { var i = _cursor; while (i > 0 && char.IsWhiteSpace(text[i - 1])) i--; while (i > 0 && !char.IsWhiteSpace(text[i - 1])) i--; return i; }
        int WordRight() { var i = _cursor; while (i < text.Length && !char.IsWhiteSpace(text[i])) i++; while (i < text.Length && char.IsWhiteSpace(text[i])) i++; return i; }
        switch (key.Key)
        {
            case ConsoleKey.LeftArrow: _cursor = control ? WordLeft() : Math.Max(0, _cursor - 1); break;
            case ConsoleKey.RightArrow: _cursor = control ? WordRight() : Math.Min(text.Length, _cursor + 1); break;
            case ConsoleKey.Home: _cursor = 0; break;
            case ConsoleKey.End: _cursor = text.Length; break;
            case ConsoleKey.Backspace when _cursor > 0:
                var from = control ? WordLeft() : _cursor - 1;
                _input.Remove(from, _cursor - from);
                _cursor = from;
                Refresh();
                break;
            case ConsoleKey.Delete when _cursor < text.Length: _input.Remove(_cursor, 1); Refresh(); break;
            default: if (!char.IsControl(key.KeyChar)) Insert(key.KeyChar.ToString()); break;
        }
    }

    /// <summary>Shows a list to choose from. Typing filters it. Returns -1 when the user goes back.</summary>
    /// <param name="preview">Called for every item that the user walks over.</param>
    public int Choose(string title, IReadOnlyList<MenuItem> items, int selected = 0, Action<int>? preview = null)
    {
        if (items.Count == 0) return -1;
        var filter = "";
        List<int> visible = [.. Enumerable.Range(0, items.Count)];
        var at = Math.Clamp(selected, 0, items.Count - 1);
        try
        {
            while (true)
            {
                preview?.Invoke(visible[at]);
                lock (_lock) { _menu = (title, [.. visible.Select(i => items[i])], at, filter); Draw(); }
                var key = Console.ReadKey(intercept: true);
                switch (key.Key)
                {
                    case ConsoleKey.UpArrow: at = (at + visible.Count - 1) % visible.Count; break;
                    case ConsoleKey.DownArrow: at = (at + 1) % visible.Count; break;
                    case ConsoleKey.PageUp: at = Math.Max(0, at - 10); break;
                    case ConsoleKey.PageDown: at = Math.Min(visible.Count - 1, at + 10); break;
                    case ConsoleKey.Enter: return visible[at];
                    case ConsoleKey.Escape or ConsoleKey.C when key.Key == ConsoleKey.Escape || key.Modifiers == ConsoleModifiers.Control: return -1;
                    case ConsoleKey.Backspace when filter != "": Filter(filter[..^1]); break;
                    default: if (!char.IsControl(key.KeyChar)) Filter(filter + key.KeyChar); break;
                }
            }
        }
        finally { lock (_lock) { _menu = null; Draw(); } }

        void Filter(string wanted)
        {
            List<int> matches = [.. Enumerable.Range(0, items.Count).Where(i => $"{items[i].Label} {items[i].Value}".Contains(wanted, StringComparison.OrdinalIgnoreCase))];
            if (matches.Count == 0) return;
            (filter, visible, at) = (wanted, matches, 0);
        }
    }

    /// <summary>Asks for a line of text. Null when the user goes back.</summary>
    /// <param name="hidden">Shows dots, for a key or a password.</param>
    public string? Prompt(string label, string initial, bool hidden = false)
    {
        lock (_lock) { (_prompt, _hidden) = (label + ": ", hidden); Set(initial); Draw(); }
        try
        {
            while (true)
            {
                var key = Console.ReadKey(intercept: true);
                lock (_lock)
                {
                    if (key.Key == ConsoleKey.Enter) return _input.ToString();
                    if (key.Key == ConsoleKey.Escape || key is { Key: ConsoleKey.C, Modifiers: ConsoleModifiers.Control }) return null;
                    EditKey(key);
                    Draw();
                }
            }
        }
        finally { lock (_lock) { (_prompt, _hidden) = (null, false); Set(""); Draw(); } }
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetStdHandle(int which);
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetConsoleMode(nint handle, out uint mode);
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetConsoleMode(nint handle, uint mode);
}
