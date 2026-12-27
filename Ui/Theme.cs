using System.Text;

namespace AiCoding.Ui;

/// <summary>A set of colours with its own animation. Colours are red, green and blue from 0 to 255.</summary>
/// <param name="Frames">The pictures of the turning sign, one after the other.</param>
sealed record Theme(string Name, string Description, int Accent, int Busy, int Shine, int Good, int Error, int Warning, int Memory, int Dim, int[] Tasks, string[] Frames)
{
    static readonly string[] Stars = ["·", "✢", "✳", "✶", "✻", "✶", "✳", "✢"];
    static readonly string[] Dots = ["⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏"];
    static readonly string[] Waves = ["▁", "▂", "▃", "▄", "▅", "▆", "▇", "▆", "▅", "▄", "▃", "▂"];
    static readonly string[] Orbit = ["◐", "◓", "◑", "◒"];
    static readonly string[] Grow = [".", "o", "O", "°", "O", "o"];
    static readonly string[] Blocks = ["▖", "▘", "▝", "▗"];

    public static readonly Theme[] All =
    [
        new("ember", "warm orange, like glowing coals", 0x5FD7D7, 0xD9775A, 0xFFD2B8, 0x87D787, 0xFF6B6B, 0xE5C07B, 0xC792EA, 0x808080, [0x56B6C2, 0xE5C07B, 0xC678DD, 0x61AFEF], Stars),
        new("ocean", "calm blue and green", 0x4FC3F7, 0x29B6F6, 0xE1F5FE, 0x80CBC4, 0xEF9A9A, 0xFFE082, 0x9FA8DA, 0x6B8299, [0x4DD0E1, 0x81C784, 0x7986CB, 0x4DB6AC], Waves),
        new("forest", "green and earth", 0xA5D6A7, 0x8BC34A, 0xF1F8E9, 0xAED581, 0xE57373, 0xFFD54F, 0xBCAAA4, 0x7A8471, [0x9CCC65, 0xD4A373, 0x80CBC4, 0xDCE775], Grow),
        new("neon", "bright lights at night", 0x00F5FF, 0xFF2BD6, 0xFFFFFF, 0x39FF14, 0xFF3131, 0xFFF01F, 0xBC13FE, 0x7A6F9B, [0x00F5FF, 0xFFF01F, 0xFF2BD6, 0x39FF14], Blocks),
        new("dracula", "purple and pink", 0xBD93F9, 0xFF79C6, 0xF8F8F2, 0x50FA7B, 0xFF5555, 0xF1FA8C, 0xBD93F9, 0x7C89B3, [0x8BE9FD, 0xFFB86C, 0xFF79C6, 0x50FA7B], Dots),
        new("nordic", "cool and quiet", 0x88C0D0, 0x81A1C1, 0xECEFF4, 0xA3BE8C, 0xBF616A, 0xEBCB8B, 0xB48EAD, 0x7B869C, [0x8FBCBB, 0xEBCB8B, 0xB48EAD, 0x5E81AC], Orbit),
        new("daylight", "for a terminal with a light background", 0x00699E, 0xB3501F, 0xF09A6B, 0x2E7D32, 0xC62828, 0x8A6100, 0x7B1FA2, 0x757575, [0x00838F, 0x8A6100, 0x7B1FA2, 0x1565C0], Dots),
        new("mono", "no colours, only grey", 0xE0E0E0, 0xC0C0C0, 0xFFFFFF, 0xE0E0E0, 0xFFFFFF, 0xD0D0D0, 0xC0C0C0, 0x808080, [0xE0E0E0, 0xC8C8C8, 0xB0B0B0, 0xD8D8D8], Dots),
    ];

    public static Theme Current { get; private set; } = All[0];
    public static bool Animated { get; set; } = true;

    public static void Use(string name) => Current = All.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? All[0];

    public static string Code(int colour) => $"\e[38;2;{colour >> 16};{colour >> 8 & 255};{colour & 255}m";

    public static int Mix(int from, int to, double part)
    {
        int Channel(int shift) => (int)((from >> shift & 255) + ((to >> shift & 255) - (from >> shift & 255)) * Math.Clamp(part, 0, 1)) << shift;
        return Channel(16) | Channel(8) | Channel(0);
    }

    public static string Frame(double seconds) => Animated ? Current.Frames[(int)(seconds * 8) % Current.Frames.Length] : Current.Frames[^1];

    /// <summary>Colours a text with a light that travels over it.</summary>
    public static string Shimmer(string text)
    {
        if (!Animated) return Code(Current.Busy) + text + Color.Off;
        var result = new StringBuilder();
        var light = Environment.TickCount64 / 1000.0 * 22 % (Math.Max(text.Length, 30) + 24) - 8;
        var i = 0;
        foreach (var rune in text.EnumerateRunes())
            result.Append(Code(Mix(Current.Busy, Current.Shine, 1 - Math.Abs(i++ - light) / 5))).Append(rune);
        return result.Append(Color.Off).ToString();
    }

    /// <summary>The logo in two lines: a prompt with the four workers behind it, and the name. The same as docs/images/logo.svg.</summary>
    public static (string Top, string Bottom) Logo()
    {
        var tasks = Current.Tasks;
        string Name(string line) => Gradient(line, Current.Busy, Current.Accent, 11);
        return ($"{Code(Current.Busy)}▀▄ {Code(tasks[0])}━━ {Code(tasks[1])}━{Color.Off}   {Name("▄▀█ █ █▀▀")}",
            $"{Code(Current.Busy)}▄▀ {Code(tasks[2])}━ {Code(tasks[3])}━━{Color.Off}   {Name("█▀█ █ █▄▄")}");
    }

    /// <summary>Lets the colour of a text run from one to the other.</summary>
    public static string Gradient(string text, int from, int to, int width)
    {
        var result = new StringBuilder();
        var i = 0;
        foreach (var rune in text.EnumerateRunes()) result.Append(Code(Mix(from, to, i++ / (double)width))).Append(rune);
        return result.Append(Color.Off).ToString();
    }
}

/// <summary>The colours of the current theme, as terminal codes.</summary>
static class Color
{
    public const string Text = "", Selected = "\e[7m", Off = "\e[0m";
    /// <summary>Not a colour: the text gets the travelling light of the theme.</summary>
    public const string Busy = "shine";
    public static string Dim => Theme.Code(Theme.Current.Dim);
    public static string Error => Theme.Code(Theme.Current.Error);
    public static string Good => Theme.Code(Theme.Current.Good);
    public static string Warning => Theme.Code(Theme.Current.Warning);
    public static string Memory => Theme.Code(Theme.Current.Memory);
    public static string Accent => Theme.Code(Theme.Current.Accent);
    public static string Plan => Accent;
    public static string Task(int id) => Theme.Code(Theme.Current.Tasks[(id - 1) % Theme.Current.Tasks.Length]);
}
