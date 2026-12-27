using System.Diagnostics;
using System.Text;

namespace AiCoding.Ui;

/// <summary>The logo in large pixels, in the middle of the screen, while the model loads.</summary>
sealed partial class Screen
{
    /// <summary>How long it takes to fall into place, and to fade away again, in seconds.</summary>
    const double Building = 1.3, Leaving = 0.45;

    sealed class Splash(Func<string> doing)
    {
        public Stopwatch Clock { get; } = Stopwatch.StartNew();
        public Func<string> Doing { get; } = doing;
        /// <summary>What it waited for is done.</summary>
        public volatile bool Ready;
        /// <summary>Since when it fades away, in seconds.</summary>
        public double? LeavesSince;
    }

    Splash? _splash;
    Task _splashing = Task.CompletedTask;
    public bool ShowsSplash => _splash != null;

    /// <summary>Fills the screen with the logo, until <see cref="EndSplash"/> or a key.</summary>
    /// <param name="doing">What is going on in the meantime.</param>
    public void ShowSplash(Func<string> doing)
    {
        if (!Interactive || _splash != null) return;
        lock (_lock) { _splash = new(doing); ChooseScreen(); Draw(); }
        _splashing = Task.Run(async () =>
        {
            try
            {
                while (_splash is { } splash)
                {
                    var now = splash.Clock.Elapsed.TotalSeconds;
                    // The key itself stays, so that somebody who begins to type loses nothing.
                    if (Console.KeyAvailable || splash.LeavesSince is { } since && now - since > Leaving) break;
                    if (splash.Ready && splash.LeavesSince == null && (now > Building + 0.4 || !Theme.Animated)) splash.LeavesSince = Theme.Animated ? now : now - Leaving;
                    lock (_lock) Draw();
                    await Task.Delay(33);
                }
            }
            catch (Exception e) when (e is IOException or InvalidOperationException) { /* only a picture */ }
            lock (_lock) { _splash = null; _full = []; ChooseScreen(); Draw(); }
        });
    }

    /// <summary>Lets the logo finish its entrance and go, and waits for that.</summary>
    public Task EndSplash()
    {
        if (_splash is { } splash) splash.Ready = true;
        return _splashing;
    }

    void DrawSplash(Splash splash, int width, int height)
    {
        var now = splash.Clock.Elapsed.TotalSeconds;
        var lines = Logo.Paint(width, height - 3, Theme.Animated ? now : 100, splash.LeavesSince is { } since && Theme.Animated ? (now - since) / Leaving : 0, Theme.Animated);
        string Middle(string text) { text = Fit(text, width); return new string(' ', (width - Width(text)) / 2) + (now > Building * 0.7 || !Theme.Animated ? Theme.Shimmer(text) : ""); }
        // Right below the logo, and not at the far end of a large window.
        var below = Math.Min(height - 2, lines.FindLastIndex(l => l != "") + 2);
        if (splash.LeavesSince == null) { while (lines.Count <= below) lines.Add(""); lines[Math.Max(below, (height + Logo.Rows(width, height - 3)) / 2)] = Middle(splash.Doing()); }
        PaintFull(lines, width, height);
    }
}

/// <summary>The logo as pixels, two in every character. The same as docs/images/logo.svg.</summary>
static class Logo
{
    // B border, F inside, C the prompt, 1 to 4 the workers, N the name.
    static readonly string[] Mark =
    [
        "..BBBBBBBBBBBBBBBBBBBB..",
        ".BBBBBBBBBBBBBBBBBBBBBB.",
        "BBBFFFFFFFFFFFFFFFFFFBBB",
        "BBFFFFFFFFFFFFFFFFFFFFBB",
        "BBFFFFFFFFFFFFFFFFFFFFBB",
        "BBFFFFFFFFFFFFFFFFFFFFBB",
        "BBFCCFFFFFFFF111111FFFBB",
        "BBFCCCFFFFFFF111111FFFBB",
        "BBFFCCCFFFFFFFFFFFFFFFBB",
        "BBFFFCCCFFFFF2222FFFFFBB",
        "BBFFFFCCCFFFF2222FFFFFBB",
        "BBFFFFFCCCFFFFFFFFFFFFBB",
        "BBFFFFFCCCFFFFFFFFFFFFBB",
        "BBFFFFCCCFFFF333333FFFBB",
        "BBFFFCCCFFFFF333333FFFBB",
        "BBFFCCCFFFFFFFFFFFFFFFBB",
        "BBFCCCFFFFFFF444FFFFFFBB",
        "BBFCCFFFFFFFF444FFFFFFBB",
        "BBFFFFFFFFFFFFFFFFFFFFBB",
        "BBFFFFFFFFFFFFFFFFFFFFBB",
        "BBFFFFFFFFFFFFFFFFFFFFBB",
        "BBBFFFFFFFFFFFFFFFFFFBBB",
        ".BBBBBBBBBBBBBBBBBBBBBB.",
        "..BBBBBBBBBBBBBBBBBBBB..",
    ];
    static readonly string[] Name =
    [
        ".NNN..NNN..NNN.",
        "N...N..N..N...N",
        "N...N..N..N....",
        "NNNNN..N..N....",
        "N...N..N..N....",
        "N...N..N..N...N",
        "N...N.NNN..NNN.",
    ];
    const int Gap = 7;
    static readonly int WithName = Mark[0].Length + Gap + Name[0].Length * 2;

    static (int Scale, bool Named) Fits(int width, int rows)
    {
        var named = width >= WithName + 4;
        return (Math.Clamp(Math.Min((width - 4) / (named ? WithName : Mark[0].Length), rows * 2 / (Mark.Length + 2)), 0, 3), named);
    }

    /// <summary>How many lines the logo takes in a window of this size.</summary>
    public static int Rows(int width, int rows) => Fits(width, rows).Scale * Mark.Length / 2;

    /// <summary>Draws the logo in the middle.</summary>
    /// <param name="now">Seconds since it began: the pixels fall into place, and after that the workers are at work.</param>
    /// <param name="gone">From 0 to 1, how much of it has faded away.</param>
    /// <param name="moves">Whether it moves at all.</param>
    public static List<string> Paint(int width, int rows, double now, double gone, bool moves)
    {
        rows = Math.Max(1, rows);
        var (scale, named) = Fits(width, rows);
        if (scale == 0) return [.. Enumerable.Repeat("", rows)];
        var pixels = new int[rows * 2, width];
        for (var y = 0; y < rows * 2; y++) for (var x = 0; x < width; x++) pixels[y, x] = -1;
        var left = (width - scale * (named ? WithName : Mark[0].Length)) / 2;
        // On a whole line, so that the edges are clean.
        var top = Math.Max(0, (rows + 3 - scale * Mark.Length / 2) / 2 * 2);

        void Put(string[] picture, int atX, int atY, int size)
        {
            for (var y = 0; y < picture.Length * size; y++)
                for (var x = 0; x < picture[0].Length * size; x++)
                {
                    var kind = picture[y / size][x / size];
                    if (kind == '.') continue;
                    var (column, row) = (atX + x, atY + y);
                    // Every block of the logo falls by itself, a little after the one to its left.
                    var (blockX, blockY) = ((column - left) / scale, y / size);
                    var luck = Luck(blockX, blockY);
                    if (gone > 0 && luck < gone * 1.1) continue;
                    var way = moves ? Math.Clamp((now - blockX * 0.008 - luck * 0.45) / 0.4, 0, 1) : 1;
                    if (way <= 0) continue;
                    var ease = 1 - Math.Pow(1 - way, 3);
                    row -= (int)Math.Round((1 - ease) * (row + 4));
                    if (row < 0 || row >= rows * 2 || column < 0 || column >= width) continue;
                    pixels[row, column] = Colour(kind, x / size, blockX, blockY, now, way, moves);
                }
        }
        Put(Mark, left, top, scale);
        if (named) Put(Name, left + (Mark[0].Length + Gap) * scale, top + (Mark.Length - Name.Length * 2) / 2 * scale, 2 * scale);

        var lines = new List<string>();
        for (var y = 0; y < rows; y++)
        {
            var line = new StringBuilder();
            var last = -1;
            for (var x = 0; x < width; x++) if (pixels[y * 2, x] >= 0 || pixels[y * 2 + 1, x] >= 0) last = x;
            var (fore, back) = (-1, -1);
            for (var x = 0; x <= last; x++)
            {
                var (upper, lower) = (pixels[y * 2, x], pixels[y * 2 + 1, x]);
                var (sign, f, b) = upper < 0 && lower < 0 ? (' ', fore, -1) : upper == lower ? ('█', upper, -1) : upper < 0 ? ('▄', lower, -1) : ('▀', upper, lower);
                if (b != back) line.Append(b < 0 ? "\e[49m" : $"\e[48;2;{b >> 16};{b >> 8 & 255};{b & 255}m");
                if (f != fore) line.Append(Theme.Code(f));
                (fore, back) = (f, b);
                line.Append(sign);
            }
            lines.Add(last < 0 ? "" : line.Append(Color.Off).ToString());
        }
        return lines;
    }

    static int Colour(char kind, int x, int blockX, int blockY, double now, double way, bool moves)
    {
        var theme = Theme.Current;
        const int inside = 0x24201E;
        var colour = kind switch
        {
            'B' => theme.Busy, 'F' => inside, 'C' => Theme.Mix(theme.Busy, theme.Shine, 0.35), 'N' => Theme.Mix(theme.Busy, theme.Accent, (blockX - 31) / 30.0),
            var worker => theme.Tasks[(worker - '1') % theme.Tasks.Length],
        };
        if (!moves) return colour;
        if (kind is >= '1' and <= '4' && now > Written)
            // The workers write: their line grows, and begins again.
            return x - 13 <= (now - Written + (kind - '1') * 0.37) * 5 % 8 ? colour : inside;
        // Bright while it falls, and after that a light travels over the whole logo.
        if (way < 1) return Theme.Mix(theme.Shine, colour, way);
        var light = (now - Written) * 45 % 110 - 8;
        return kind == 'F' ? colour : Theme.Mix(colour, theme.Shine, 0.75 * (1 - Math.Abs(blockX + blockY * 0.6 - light) / 6));
    }

    const double Written = 1.3;

    /// <summary>The same number between 0 and 1 for the same place every time.</summary>
    static double Luck(int x, int y) => (uint)(x * 73856093 ^ y * 19349663 ^ 0x5bd1e995) * 2654435761 % 1000 / 1000.0;
}
