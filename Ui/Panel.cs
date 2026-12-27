using System.Text;

namespace AiCoding.Ui;

/// <summary>One row of the settings.</summary>
/// <param name="Value">What is chosen now.</param>
/// <param name="Choices">What can be chosen. Without choices the user types the value.</param>
/// <param name="Set">Takes the new value. An ArgumentException is shown to the user.</param>
sealed record Setting(string Label, string Description, Func<string> Value, Action<string> Set, IReadOnlyList<(string Name, string About)>? Choices = null)
{
    /// <summary>Always shows the list, also when there are only a few choices.</summary>
    public bool AsList { get; init; }
    /// <summary>Called while the user walks through the list.</summary>
    public Action<string>? Preview { get; init; }
    /// <summary>A sign behind the value.</summary>
    public Func<string>? Mark { get; init; }
    /// <summary>For a row that does something instead of holding a value.</summary>
    public Action? Run { get; init; }
}

sealed record SettingGroup(string Title, IReadOnlyList<Setting> Settings);

sealed record SettingTab(string Name, IReadOnlyList<SettingGroup> Groups);

/// <summary>The settings: a full screen with tabs on top and grouped rows below them.</summary>
sealed partial class Screen
{
    sealed class PanelState(Func<IReadOnlyList<SettingTab>> build)
    {
        public string Title = "";
        public IReadOnlyList<SettingTab> Tabs = build();
        public int Tab, Row, ListAt;
        public bool ListOpen;
        public StringBuilder? Typing;
        public int Cursor;
        public string Problem = "";
        public bool Closing;

        public IReadOnlyList<Setting> Rows => [.. Tabs[Tab].Groups.SelectMany(g => g.Settings)];
        public Setting? Current => Rows is { Count: > 0 } rows ? rows[Math.Clamp(Row, 0, rows.Count - 1)] : null;

        /// <summary>The rows may be different after a change.</summary>
        public void Renew() { Tabs = build(); Row = Math.Clamp(Row, 0, Math.Max(0, Rows.Count - 1)); }
        public void Go(int tab) { Tab = (tab + Tabs.Count) % Tabs.Count; Row = 0; Problem = ""; }
    }

    PanelState? _panel;

    /// <summary>Something else covers the conversation now.</summary>
    bool IsCovered => _page != null || _panel != null || _splash != null || _aside != null;

    /// <summary>Opens the settings and returns when the user closes them.</summary>
    /// <param name="build">Makes the tabs. Called again after every change.</param>
    /// <param name="tab">Where to begin: the name of a tab, and optionally of a group.</param>
    public void OpenPanel(string title, Func<IReadOnlyList<SettingTab>> build, string tab = "", string group = "")
    {
        var panel = new PanelState(build) { Title = title };
        panel.Tab = Math.Max(0, panel.Tabs.ToList().FindIndex(t => t.Name.Split(" (")[0].Equals(tab, StringComparison.OrdinalIgnoreCase)));
        var groups = panel.Tabs[panel.Tab].Groups;
        panel.Row = groups.TakeWhile(g => !g.Title.Equals(group, StringComparison.OrdinalIgnoreCase)).Sum(g => g.Settings.Count) is var before && before < panel.Rows.Count ? before : 0;
        lock (_lock)
        {
            _panel = panel;
            ChooseScreen();
            Draw();
        }
        try
        {
            while (true)
            {
                var key = Console.ReadKey(intercept: true);
                lock (_lock)
                {
                    if (!PanelKey(panel, key) || panel.Closing) return;
                    if (!Console.KeyAvailable) Draw();
                }
            }
        }
        finally
        {
            lock (_lock)
            {
                _panel = null;
                ChooseScreen();
                Draw();
            }
        }
    }

    /// <summary>Closes the open screen, after a choice that ends it.</summary>
    public void ClosePanel() { if (_panel != null) _panel.Closing = true; }

    /// <summary>Goes to another tab of the open screen.</summary>
    public void GoToTab(string name)
    {
        if (_panel is { } panel && panel.Tabs.ToList().FindIndex(t => t.Name == name) is >= 0 and var tab) panel.Go(tab);
    }

    /// <summary>Shows rows that changed by themselves, such as the results of a search.</summary>
    public void RefreshPanel()
    {
        lock (_lock)
        {
            // Not while the user is choosing or typing: the row below their hands must not change.
            if (_panel is not { ListOpen: false, Typing: null } panel) return;
            panel.Renew();
            Draw();
        }
    }

    /// <returns>False when the panel has to close.</returns>
    static bool PanelKey(PanelState panel, ConsoleKeyInfo key)
    {
        var isCancel = key.Key == ConsoleKey.Escape || key is { Key: ConsoleKey.C, Modifiers: ConsoleModifiers.Control };
        var setting = panel.Current;
        if (panel.Typing is { } text) { Type(); return true; }
        if (panel.ListOpen && setting?.Choices is { } choices) { Pick(); return true; }
        if (isCancel) return false;
        panel.Problem = "";
        var rows = Math.Max(1, panel.Rows.Count);
        switch (key.Key)
        {
            case ConsoleKey.LeftArrow: panel.Go(panel.Tab - 1); break;
            case ConsoleKey.Tab when key.Modifiers == ConsoleModifiers.Shift: panel.Go(panel.Tab - 1); break;
            case ConsoleKey.RightArrow or ConsoleKey.Tab: panel.Go(panel.Tab + 1); break;
            case ConsoleKey.UpArrow: panel.Row = (panel.Row + rows - 1) % rows; break;
            case ConsoleKey.DownArrow: panel.Row = (panel.Row + 1) % rows; break;
            case ConsoleKey.PageUp: panel.Row = Math.Max(0, panel.Row - 10); break;
            case ConsoleKey.PageDown: panel.Row = Math.Min(rows - 1, panel.Row + 10); break;
            case ConsoleKey.Home: panel.Row = 0; break;
            case ConsoleKey.End: panel.Row = rows - 1; break;
            case ConsoleKey.Enter or ConsoleKey.Spacebar when setting != null: Open(setting); break;
            default: if (key.KeyChar is >= '1' and <= '9' && key.KeyChar - '1' < panel.Tabs.Count) panel.Go(key.KeyChar - '1'); break;
        }
        return true;

        void Open(Setting s)
        {
            if (s.Run != null) { Try(s.Run); return; }
            if (s.Choices == null) { panel.Typing = new(s.Value()); panel.Cursor = panel.Typing.Length; return; }
            var at = s.Choices.ToList().FindIndex(c => c.Name == s.Value());
            // A switch or a few choices change at once. A longer list opens.
            if (s.Choices.Count <= 3 && !s.AsList) { Try(() => s.Set(s.Choices[(at + 1) % s.Choices.Count].Name)); return; }
            (panel.ListOpen, panel.ListAt) = (true, Math.Max(0, at));
        }

        void Pick()
        {
            var original = setting.Value();
            if (isCancel) { panel.ListOpen = false; setting.Preview?.Invoke(original); return; }
            switch (key.Key)
            {
                case ConsoleKey.UpArrow: panel.ListAt = (panel.ListAt + choices.Count - 1) % choices.Count; break;
                case ConsoleKey.DownArrow: panel.ListAt = (panel.ListAt + 1) % choices.Count; break;
                case ConsoleKey.Enter or ConsoleKey.Spacebar: panel.ListOpen = false; Try(() => setting.Set(choices[panel.ListAt].Name)); return;
            }
            setting.Preview?.Invoke(choices[panel.ListAt].Name);
        }

        void Type()
        {
            if (isCancel) { panel.Typing = null; panel.Problem = ""; return; }
            switch (key.Key)
            {
                case ConsoleKey.Enter: if (Try(() => setting!.Set(text.ToString().Trim()))) panel.Typing = null; break;
                case ConsoleKey.LeftArrow: panel.Cursor = Math.Max(0, panel.Cursor - 1); break;
                case ConsoleKey.RightArrow: panel.Cursor = Math.Min(text.Length, panel.Cursor + 1); break;
                case ConsoleKey.Home: panel.Cursor = 0; break;
                case ConsoleKey.End: panel.Cursor = text.Length; break;
                case ConsoleKey.Backspace when panel.Cursor > 0: text.Remove(--panel.Cursor, 1); break;
                case ConsoleKey.Delete when panel.Cursor < text.Length: text.Remove(panel.Cursor, 1); break;
                default: if (!char.IsControl(key.KeyChar)) text.Insert(panel.Cursor++, key.KeyChar); break;
            }
        }

        bool Try(Action change)
        {
            try { change(); panel.Problem = ""; panel.Renew(); return true; }
            catch (Exception e) when (e is ArgumentException or FormatException or IOException or InvalidOperationException) { panel.Problem = e.Message; return false; }
        }
    }

    void DrawPanel(PanelState panel, int width, int height)
    {
        var (outer, edge) = (width, Color.Accent);
        width -= 4;   // everything stands inside the frame
        var lines = new List<string> { Frame.Top(Theme.Gradient(panel.Title, Theme.Current.Busy, Theme.Current.Accent, 12), outer, edge) };
        void Row(string text) => lines.Add(Frame.Row(text, outer, edge));

        // The tabs. In a narrow window they start further on, so that the current one is always visible.
        var skip = 0;
        while (skip < panel.Tab && panel.Tabs.Skip(skip).Take(panel.Tab - skip + 1).Sum(t => t.Name.Length + 5) > width) skip++;
        var (tabs, used) = (new StringBuilder(), 0);
        for (var i = skip; i < panel.Tabs.Count; i++)
        {
            var name = $" {i + 1} {panel.Tabs[i].Name} ";
            if ((used += name.Length + 1) > width) break;
            tabs.Append(i == panel.Tab ? $"\e[1m{Color.Accent}{Color.Selected}{name}{Color.Off}" : $"{Color.Dim}{name}{Color.Off}").Append(' ');
        }
        Row(tabs.ToString());
        lines.Add(Frame.Middle(outer, edge));

        // The rows, with a heading above every group.
        var body = new List<string>();
        var (row, focus, cursor) = (0, 0, (Line: -1, Column: 0));
        var label = Math.Clamp(panel.Rows.Select(r => Width(r.Label)).DefaultIfEmpty(10).Max() + 3, 14, Math.Max(14, width / 2));
        foreach (var group in panel.Tabs[panel.Tab].Groups)
        {
            if (body.Count > 0) body.Add("");
            body.Add($" \e[1m{Color.Accent}{Fit(group.Title, width - 2)}{Color.Off}");
            foreach (var setting in group.Settings)
            {
                var selected = row++ == panel.Row;
                if (selected) focus = body.Count;
                var room = Math.Max(5, width - label - 6);
                if (selected && panel.Typing is { } typing)
                {
                    var text = typing.ToString();
                    var start = StartOf(text, panel.Cursor, room - 1);
                    cursor = (body.Count, 4 + label + Width(text[start..panel.Cursor]));
                    body.Add($" {Color.Accent}›{Color.Off} {Pad(Clean(setting.Label), label)} {Color.Warning}{Fit(text[start..Math.Min(text.Length, start + room * 2)], room)}{Color.Off}");
                    continue;
                }
                var value = Clean(setting.Value()).Replace('\n', ' ');
                var sign = value switch { "on" => "● ", "off" => "○ ", _ => "" };
                var shown = setting.Run != null && value == "" ? "↵" : $"{sign}{value}{setting.Mark?.Invoke()}";
                var colour = value switch { "on" or "allow" => Color.Good, "deny" => Color.Error, "off" or "free" or "" => Color.Dim, _ => "" };
                body.Add(selected ? $" {Color.Accent}›{Color.Off} {Color.Selected}{Pad(Clean(setting.Label), label)} {Fit(shown, room)} {Color.Off}" : $"   {Pad(Clean(setting.Label), label)} {colour}{Fit(shown, room)}{Color.Off}");
                if (!selected || !panel.ListOpen || setting.Choices is not { } choices) continue;
                // The list, in place. A long one shows the part around the choice.
                const int most = 10;
                var from = Math.Clamp(panel.ListAt - most / 2, 0, Math.Max(0, choices.Count - most));
                for (var i = from; i < Math.Min(choices.Count, from + most); i++)
                {
                    var line = Fit($" {(choices[i].Name == value ? "●" : "○")} {Pad(Clean(choices[i].Name), Math.Min(44, choices.Max(c => Width(c.Name)) + 2))}{Clean(choices[i].About)} ", width - 8);
                    if (i == panel.ListAt) focus = body.Count;
                    body.Add($"      {Color.Dim}│{Color.Off}{(i == panel.ListAt ? Color.Selected : "")}{line}{Color.Off}");
                }
            }
        }

        var description = panel.Problem != "" ? [Color.Error + Fit(panel.Problem, width - 2)] : Wrap(Clean(panel.Current?.Description ?? ""), width - 2).Take(3).Select(l => Color.Dim + l).ToList();
        while (description.Count < 3) description.Add("");
        var keys = panel.Typing != null ? "Enter save   Esc cancel" : panel.ListOpen ? "↑↓ choose   Enter take it   Esc cancel" : "←→ or 1-9 tabs   ↑↓ rows   Enter change   Esc close";
        if (_questions.Count > 0) keys = "An agent waits for your answer. Close the settings to give it.   " + keys;
        var space = Math.Max(3, height - lines.Count - description.Count - 2);
        var top = Math.Clamp(focus - space / 2, 0, Math.Max(0, body.Count - space));
        var bodyStart = lines.Count;
        var visible = body.Skip(top).Take(space).ToList();
        if (top > 0) visible[0] = $" {Color.Dim}↑ more";
        if (top + space < body.Count) visible[^1] = $" {Color.Dim}↓ more";
        foreach (var line in visible.Concat(Enumerable.Repeat("", space - visible.Count))) Row(line);
        lines.Add(Frame.Middle(outer, edge));
        foreach (var line in description) Row(line);
        lines.Add(Frame.Bottom(outer, edge, (_questions.Count > 0 ? Color.Warning : Color.Dim) + Fit(keys, width - 4)));
        if (cursor.Line >= 0) PaintFull(lines, outer, height, bodyStart + cursor.Line - top, cursor.Column + 2); else PaintFull(lines, outer, height);
    }
}
