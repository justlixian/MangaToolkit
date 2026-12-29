using System.Text.RegularExpressions;

namespace MangaToolkit;

/// <summary>
/// The window position saved in config.json ("1240x900+100+50") and the rules for restoring it on screen
/// (the pure part of app.py's _restore_window).
/// </summary>
public static partial class WindowGeometry
{
    public const int MinWidth = 980;
    public const int MinHeight = 700;

    private const int DefaultWidth = 1240;
    private const int DefaultHeight = 900;

    /// <summary>A window rectangle.</summary>
    public readonly record struct Bounds(int X, int Y, int Width, int Height);

    [GeneratedRegex(@"\A(\d+)x(\d+)([+-]-?\d+)([+-]-?\d+)\z")]
    private static partial Regex Pattern();

    /// <summary>"WxH+X+Y". A negative X or Y is written "+-5", which is what the original saved.</summary>
    public static string Format(Bounds b) => $"{b.Width}x{b.Height}+{b.X}+{b.Y}";

    /// <summary>The size and position in a saved string, or null if it isn't one.</summary>
    public static Bounds? Parse(string? text)
    {
        var m = Pattern().Match(text ?? "");
        if (!m.Success) return null;
        static int Offset(string s) => int.Parse(s.Replace("+-", "-"), System.Globalization.CultureInfo.InvariantCulture);
        return new Bounds(Offset(m.Groups[3].Value), Offset(m.Groups[4].Value),
                          int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
    }

    /// <summary>
    /// Where to put the window: the saved size (at least the minimum, at most the screen) at the saved position,
    /// or centred when there is no saved position or it would leave the window off screen.
    /// <paramref name="screen"/> is the combined area of all monitors.
    /// </summary>
    public static Bounds Restore(string? saved, Bounds screen)
    {
        int w = DefaultWidth, h = DefaultHeight;
        int? x = null, y = null;
        if (Parse(saved) is { } p)
        {
            (w, h, x, y) = (p.Width, p.Height, p.X, p.Y);
        }

        w = Math.Min(Math.Max(w, MinWidth), screen.Width);
        h = Math.Min(Math.Max(h, MinHeight), screen.Height);

        var right = screen.X + screen.Width - 1;                  // inclusive, like Qt's QRect.right()
        var bottom = screen.Y + screen.Height - 1;
        if (x is null || y is null || x + w < screen.X + 120 || x > right - 120 || y < screen.Y || y > bottom - 80)
        {
            x = screen.X + (screen.Width - w) / 2;
            y = screen.Y + (screen.Height - h) / 2;
        }
        return new Bounds(x.Value, y.Value, w, h);
    }
}
