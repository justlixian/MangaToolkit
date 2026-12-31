using System.Windows;
using System.Windows.Media;

namespace MangaToolkit.Ui;

/// <summary>
/// Puts the current theme into the application's resources as frozen brushes, so every style can say
/// {DynamicResource PRIMARY} and follow a light/dark switch. This replaces the Qt stylesheet builder (theme.qss()).
/// Keys: every palette name (SURFACE, ON_SURFACE, PRIMARY, ...), plus the derived colours below.
/// </summary>
public static class ThemeResources
{
    /// <summary>Filled / tonal / outlined / text / danger / fab pill buttons: (background, text, border); null = transparent.</summary>
    private static readonly (string Kind, string? Bg, string Fg, string? Border)[] ButtonKinds =
    {
        ("filled", "PRIMARY", "ON_PRIMARY", null),
        ("tonal", "SECONDARY_CONT", "ON_SECONDARY_CONT", null),
        ("outlined", null, "PRIMARY", "OUTLINE"),
        ("text", null, "PRIMARY", null),
        ("danger", "ERROR_CONT", "ON_ERROR_CONT", null),
        ("fab", "PRIMARY_CONT", "ON_PRIMARY_CONT", null),
    };

    /// <summary>Round icon buttons: (background, icon colour); null = transparent.</summary>
    private static readonly (string Kind, string? Bg, string Fg)[] IconKinds =
    {
        ("standard", null, "ON_SURFACE_VAR"),
        ("tonal", "SECONDARY_CONT", "ON_SECONDARY_CONT"),
        ("filled", "PRIMARY", "ON_PRIMARY"),
        ("danger", "ERROR_CONT", "ON_ERROR_CONT"),
    };

    private static bool _hooked;

    /// <summary>Fill the resources from <see cref="Theme.Colors"/> and keep them current on every theme switch.</summary>
    public static void Apply()
    {
        if (!_hooked)
        {
            _hooked = true;
            Theme.Changed += _ => Apply();
        }
        Fill(Application.Current.Resources);
    }

    private static void Fill(ResourceDictionary r)
    {
        var t = Theme.Colors;
        string S = t["SURFACE"], ON = t["ON_SURFACE"], SEC = t["SECONDARY_CONT"], ONSEC = t["ON_SECONDARY_CONT"];
        var offBg = Theme.Blend(S, ON, .12);
        var offFg = Theme.Blend(S, ON, .38);

        foreach (var (key, hex) in t) r[key] = Brush(hex);
        r["Radius.Medium"] = new CornerRadius(Theme.Native ? 8 : 12);
        r["Radius.Large"] = new CornerRadius(Theme.Native ? 8 : 16);
        r["Radius.Help"] = new CornerRadius(Theme.Native ? 8 : 20);
        r["Radius.XLarge"] = new CornerRadius(Theme.Native ? 8 : 24);
        r["Radius.Bar"] = new CornerRadius(Theme.Native ? 8 : 28);
        r["OFF_BG"] = Brush(offBg);
        r["OFF_FG"] = Brush(offFg);
        r["Hover06"] = Brush(Theme.Blend(S, ON, .06));
        r["Hover08"] = Brush(Theme.Blend(S, ON, .08));

        string Colour(string? name) => name is null ? "transparent" : t[name];

        // corners by their Material You size; WinUI uses 8 for surfaces and 4 for controls
        foreach (var size in new[] { 6, 8, 12, 16, 19, 20 })
            r[$"R{size}"] = new CornerRadius(!Theme.Native ? size : size == 12 || size == 16 ? 8 : 4);
        r["Surface.Border"] = Brush(Theme.Native ? t["OUTLINE_VAR"] : "transparent");
        r["Surface.Thickness"] = new Thickness(Theme.Native ? 1 : 0);

        foreach (var (kind, bgName, fgName, borderName) in ButtonKinds)
        {
            var bg = Colour(bgName);
            var fg = t[fgName];
            var border = Colour(borderName);
            if (Theme.Native && kind is "tonal" or "outlined" or "text")
            {
                // neutral buttons with a visible edge
                fg = ON;
                border = t[kind == "text" ? "OUTLINE_VAR" : "OUTLINE"];
                if (kind == "tonal") bg = t["SURFACE_HIGHEST"];
            }
            var hoverBase = bg != "transparent" ? bg : S;
            r[$"Btn.{kind}.Bg"] = Brush(bg);
            r[$"Btn.{kind}.Fg"] = Brush(fg);
            r[$"Btn.{kind}.Border"] = Brush(border);
            r[$"Btn.{kind}.BgHover"] = Brush(Theme.Blend(hoverBase, fg, .08));
            r[$"Btn.{kind}.BgPressed"] = Brush(Theme.Blend(hoverBase, fg, .14));
            r[$"Btn.{kind}.BgOff"] = Brush(bg != "transparent" ? offBg : "transparent");
            r[$"Btn.{kind}.FgOff"] = Brush(offFg);
            r[$"Btn.{kind}.BorderOff"] = Brush(border != "transparent" ? offBg : "transparent");
        }

        foreach (var (kind, bgName, fgName) in IconKinds)
        {
            var bg = Colour(bgName);
            var fg = t[fgName];
            var hoverBase = bg != "transparent" ? bg : S;
            r[$"Ico.{kind}.Bg"] = Brush(bg);
            r[$"Ico.{kind}.BgHover"] = Brush(Theme.Blend(hoverBase, fg, .10));
            r[$"Ico.{kind}.BgPressed"] = Brush(Theme.Blend(hoverBase, fg, .16));
            r[$"Ico.{kind}.BgOff"] = Brush(bg != "transparent" ? offBg : "transparent");
        }

        // segmented buttons
        r["Seg.Bg"] = Brush("transparent");
        r["Seg.Fg"] = Brush(ON);
        r["Seg.Border"] = Brush(t["OUTLINE"]);
        r["Seg.BgHover"] = Brush(Theme.Blend(S, ON, .08));
        r["Seg.CheckedBg"] = Brush(SEC);
        r["Seg.CheckedFg"] = Brush(ONSEC);
        r["Seg.CheckedHover"] = Brush(Theme.Blend(SEC, ONSEC, .08));

        // switch, combo box, scroll bar
        r["Sw.OnTrackOff"] = Brush(offBg);
        r["Sw.EdgeOff"] = Brush(Theme.Blend(S, ON, .20));
        r["Combo.BgHover"] = Brush(Theme.Blend(t["SURFACE_C"], ON, .06));
        r["Scroll.Thumb"] = Brush(Theme.Blend(S, ON, .30));
        r["Scroll.ThumbHover"] = Brush(Theme.Blend(S, ON, .45));
    }

    private static readonly Dictionary<string, SolidColorBrush> BrushCache = new();

    /// <summary>A frozen brush for "#rrggbb" or "#aarrggbb" (cached), or the transparent brush for "transparent".</summary>
    public static SolidColorBrush Brush(string hex)
    {
        if (hex == "transparent") return Brushes.Transparent;
        lock (BrushCache)
        {
            if (BrushCache.TryGetValue(hex, out var cached)) return cached;
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return BrushCache[hex] = brush;
        }
    }
}
