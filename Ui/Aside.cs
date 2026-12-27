using System.Runtime.InteropServices;

namespace AiCoding.Ui;

/// <summary>A window on the left, beside everything else, with an input of its own.</summary>
/// <param name="Doing">What is going on in it now, or empty.</param>
/// <param name="Lines">What was said. Asked for again when the version is another one.</param>
sealed record Aside(string Title, string Hint, Func<string> Doing, Func<(long Version, Func<IEnumerable<(string Text, string Color)>> Lines)> Conversation, Action<string> Send);

sealed partial class Screen
{
    Aside? _aside;
    int _asideWidth, _asideBack, _asideRoom;
    string _asideDraft = "", _mainDraft = "";
    (long Version, int Width, List<string> Lines) _asideShown = (-1, 0, []);
    const string CloseSign = "✕ Esc";

    /// <summary>Opens a window on the left. What is typed goes there until it is closed.</summary>
    public void OpenAside(Aside aside)
    {
        lock (_lock)
        {
            if (!Interactive) return;
            if (_aside == null) { _mainDraft = _input.ToString(); _asideShown = (-1, 0, []); }
            (_aside, _asideBack, _full, _suggestions) = (aside, 0, [], []);
            Set(_asideDraft);
            Mouse(true);
            ChooseScreen();
            Draw();
        }
    }

    public void CloseAside()
    {
        lock (_lock)
        {
            if (_aside == null) return;
            _asideDraft = _input.ToString();
            (_aside, _full) = (null, []);
            Mouse(false);
            Set(_mainDraft);
            ChooseScreen();
            Draw();
        }
    }

    /// <summary>In a narrow window it takes everything, as two halves would be of no use.</summary>
    static int WidthOfAside(int width) => width < 100 ? width : Math.Clamp(width * 45 / 100, 46, 84);

    /// <summary>Handles a key while the window on the left is open.</summary>
    void AsideKey(ConsoleKeyInfo key)
    {
        switch (key.Key)
        {
            case ConsoleKey.Escape or ConsoleKey.C when key.Key == ConsoleKey.Escape || key.Modifiers == ConsoleModifiers.Control: CloseAside(); break;
            case ConsoleKey.PageUp: _asideBack += Math.Max(1, _asideRoom - 2); break;
            case ConsoleKey.PageDown: _asideBack = Math.Max(0, _asideBack - Math.Max(1, _asideRoom - 2)); break;
            case ConsoleKey.UpArrow: _asideBack++; break;
            case ConsoleKey.DownArrow: _asideBack = Math.Max(0, _asideBack - 1); break;
            case ConsoleKey.Tab: if (Console.KeyAvailable) Insert("    "); break;
            case ConsoleKey.Enter when Console.KeyAvailable || key.Modifiers != 0: Insert("\n"); break;
            case ConsoleKey.Enter:
                var text = _input.ToString().Trim();
                // Somebody who is used to it types the command again.
                if (text.StartsWith("/btw", StringComparison.OrdinalIgnoreCase)) text = text[4..].Trim();
                if (text == "") break;
                Set("");
                _asideBack = 0;
                _aside!.Send(text);
                break;
            default: EditKey(key); break;
        }
    }

    /// <summary>The window as lines of exactly this width, and where the cursor is.</summary>
    (List<string> Lines, int CursorLine, int Column) PaintAside(Aside aside, int width, int height)
    {
        var (edge, inner) = (Color.Memory, width - 4);
        var lines = new List<string> { Frame.Top(edge + aside.Title, width, edge, Color.Text + CloseSign) };
        var (version, conversation) = aside.Conversation();
        if (_asideShown.Version != version || _asideShown.Width != inner)
        {
            var before = _asideShown.Lines.Count;
            _asideShown = (version, inner, [.. conversation().SelectMany(l => Clean(l.Text).Split('\n').SelectMany(t => WrapIndented(t, inner)).Select(t => l.Color + t + Color.Off))]);
            if (_asideBack > 0) _asideBack = Math.Max(0, _asideBack + _asideShown.Lines.Count - before);
        }
        var doing = aside.Doing();
        var all = _asideShown.Lines;
        var room = _asideRoom = Math.Max(1, height - 4 - (doing == "" ? 0 : 1));
        _asideBack = Math.Clamp(_asideBack, 0, Math.Max(0, all.Count - room));
        var body = all.Count == 0 && doing == "" ? [.. Wrap(aside.Hint, inner).Select(l => Color.Dim + l)] : all.Skip(Math.Max(0, all.Count - room - _asideBack)).Take(room).ToList();
        lines.AddRange(body.Concat(Enumerable.Repeat("", Math.Max(0, room - body.Count))).Take(room).Select(l => Frame.Row(l, width, edge)));
        if (doing != "") lines.Add(Frame.Row(Tint(Fit($"{Theme.Frame(Environment.TickCount64 / 1000.0)} {doing}…", inner), Color.Busy), width, edge));
        lines.Add(Frame.Middle(width, edge, _asideBack > 0 ? $"{Color.Warning}↓ {_asideBack} lines below" : ""));
        const string lead = "› ";
        var typed = _input.ToString().Replace("\n", "⏎");
        var space = Math.Max(5, inner - Width(lead) - 1);
        var start = StartOf(typed, _cursor, space);
        lines.Add(Frame.Row($"{edge}{lead}{Color.Off}{(typed == "" ? Color.Dim + Fit("Ask on. Nothing here can change your project", space) : Fit(typed[start..Math.Min(typed.Length, start + space * 2)], space))}", width, edge));
        lines.Add(Frame.Bottom(width, edge, $"{Color.Dim}PgUp PgDn scroll"));
        return (lines, lines.Count - 2, 2 + Width(lead) + Width(typed[start.._cursor]));
    }

    /// <summary>Puts the window on the left before the lines of the rest.</summary>
    void PutAside(Aside aside, ref List<string> lines, ref int width, int height, ref int cursorLine, ref int column)
    {
        var (left, line, at) = PaintAside(aside, _asideWidth, height);
        var (rest, beside) = (lines, width > 0);
        lines = [.. left.Take(height).Select((l, i) => beside && i < rest.Count ? l + rest[i] : l)];
        (width, cursorLine, column) = (width + _asideWidth, Math.Min(line, height - 1), at);
    }

    // ---- The mouse. Console.ReadKey throws its events away, so while it is needed they are taken out first. ----

    uint? _inputMode;

    void Mouse(bool on)
    {
        var input = GetStdHandle(-10);
        if (on && _inputMode == null && GetConsoleMode(input, out var mode))
        {
            _inputMode = mode;
            SetConsoleMode(input, mode & ~0x40u | 0x10 | 0x80);   // mouse input, and no selecting of text, which would keep it
        }
        else if (!on && _inputMode is { } before) { SetConsoleMode(input, before); _inputMode = null; }
    }

    /// <summary>Waits for a key. Clicks and the wheel are handled in the meantime.</summary>
    ConsoleKeyInfo NextKey()
    {
        const ushort isKey = 1, isMouse = 2, alt = 0x12;
        var input = GetStdHandle(-10);
        while (_inputMode != null)
        {
            if (!PeekConsoleInputW(input, out var next, 1, out var count)) break;
            if (count == 0)
            {
                // Something that .NET took out before, such as a repeated key.
                if (Console.KeyAvailable) break;
                WaitForSingleObject(input, 250);
                continue;
            }
            if (next.Type == isKey && (next.KeyDown != 0 || next.VirtualKey == alt)) break;
            ReadConsoleInputW(input, out next, 1, out _);
            if (next.Type == isMouse) OnMouse(next.MouseX, next.MouseY, next.Buttons, next.MouseEvent);
        }
        return Console.ReadKey(intercept: true);
    }

    void OnMouse(int x, int y, uint buttons, uint what)
    {
        const uint clicked = 0, doubleClicked = 2, wheel = 4;
        lock (_lock)
        {
            if (_aside == null) return;
            if (what == wheel)
            {
                var up = (short)(buttons >> 16) > 0;
                if (x < _asideWidth) _asideBack = Math.Max(0, _asideBack + (up ? 3 : -3)); else _back = Math.Max(0, _back + (up ? 3 : -3));
                Draw();
            }
            // The sign in the corner, with a little around it.
            else if (what is clicked or doubleClicked && (buttons & 1) != 0 && y - WindowTop == 0 && x < _asideWidth && x >= _asideWidth - Width(CloseSign) - 5) CloseAside();
        }
    }

    static int WindowTop { get { try { return Console.WindowTop; } catch (IOException) { return 0; } } }

    /// <summary>INPUT_RECORD of Windows, with the fields of a key and of the mouse over each other.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 20)]
    struct InputRecord
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(4)] public int KeyDown;
        [FieldOffset(10)] public ushort VirtualKey;
        [FieldOffset(4)] public short MouseX;
        [FieldOffset(6)] public short MouseY;
        [FieldOffset(8)] public uint Buttons;
        [FieldOffset(16)] public uint MouseEvent;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PeekConsoleInputW(nint handle, out InputRecord record, uint length, out uint read);
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReadConsoleInputW(nint handle, out InputRecord record, uint length, out uint read);
    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForSingleObject(nint handle, uint milliseconds);
}
