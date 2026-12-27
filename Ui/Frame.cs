using System.Text;

namespace AiCoding.Ui;

/// <summary>Frames of rounded lines. Everything in them may already have colours.</summary>
static class Frame
{
    /// <summary>The upper edge, with a title in it.</summary>
    public static string Top(string title, int width, string color, string right = "") => Edge('╭', '╮', title, width, color, right);
    public static string Bottom(int width, string color, string text = "", string right = "") => Edge('╰', '╯', text, width, color, right);
    public static string Middle(int width, string color, string title = "") => Edge('├', '┤', title, width, color, "");

    static string Edge(char left, char right, string text, int width, string color, string atRight)
    {
        var (first, last) = (text == "" ? "" : $" {text}{Color.Off} ", atRight == "" ? "" : $" {atRight}{Color.Off} ");
        // When there is no room for both, the text on the right goes first.
        if (Screen.VisibleWidth(first) + Screen.VisibleWidth(last) > width - 4) last = "";
        if (Screen.VisibleWidth(first) > width - 4) first = "";
        var rest = Math.Max(0, width - 4 - Screen.VisibleWidth(first) - Screen.VisibleWidth(last));
        return $"{color}{left}─{Color.Off}{first}{color}{new string('─', rest)}{Color.Off}{last}{color}─{right}{Color.Off}";
    }

    /// <summary>One line between the edges. It must fit in the width minus 4.</summary>
    public static string Row(string text, int width, string color) =>
        $"{color}│{Color.Off} {text}{Color.Off}{new string(' ', Math.Max(0, width - 4 - Screen.VisibleWidth(text)))} {color}│{Color.Off}";

    public static IEnumerable<string> Box(string title, IEnumerable<string> rows, int width, string color, string footer = "") =>
        [Top(title, width, color), .. rows.Select(r => Row(r, width, color)), Bottom(width, color, footer)];
}
