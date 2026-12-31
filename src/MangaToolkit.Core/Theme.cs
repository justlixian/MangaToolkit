namespace MangaToolkit;

/// <summary>
/// Monochrome Android-style palettes, live light/dark switching and a few colour helpers (was theme.py).
/// The names (SURFACE, PRIMARY, ...) are keys of the current palette: <see cref="Colors"/> always holds the
/// current theme, and <see cref="Changed"/> tells every listener when it switches. The Qt stylesheet of the
/// original has no counterpart here: the WPF app builds brushes from these colours (src/MangaToolkit/Ui/ThemeResources.cs)
/// and its styles refer to them.
/// </summary>
public static class Theme
{
    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Themes =
        new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["light"] = new Dictionary<string, string>
            {
                ["SURFACE"] = "#FAFAFA",
                ["SURFACE_LOW"] = "#F4F4F4",
                ["SURFACE_C"] = "#EEEEEE",
                ["SURFACE_HIGH"] = "#E8E8E8",
                ["SURFACE_HIGHEST"] = "#E2E2E2",
                ["ON_SURFACE"] = "#1B1B1B",
                ["ON_SURFACE_VAR"] = "#474747",
                ["OUTLINE"] = "#777777",
                ["OUTLINE_VAR"] = "#C6C6C6",
                ["PRIMARY"] = "#303030",
                ["ON_PRIMARY"] = "#FFFFFF",
                ["PRIMARY_CONT"] = "#D0D0D0",
                ["ON_PRIMARY_CONT"] = "#111111",
                ["SECONDARY_CONT"] = "#DADADA",
                ["ON_SECONDARY_CONT"] = "#1E1E1E",
                ["ERROR"] = "#B3261E",
                ["ERROR_CONT"] = "#F9DEDC",
                ["ON_ERROR_CONT"] = "#410E0B",
                ["GOOD"] = "#2E6B2E",
                ["WARN"] = "#8A6D00",
                ["INV_SURFACE"] = "#303030",
                ["INV_ON_SURFACE"] = "#F0F0F0",
                ["INV_PRIMARY"] = "#D0D0D0",
            },
            ["dark"] = new Dictionary<string, string>
            {
                ["SURFACE"] = "#121212",
                ["SURFACE_LOW"] = "#181818",
                ["SURFACE_C"] = "#1E1E1E",
                ["SURFACE_HIGH"] = "#262626",
                ["SURFACE_HIGHEST"] = "#303030",
                ["ON_SURFACE"] = "#E3E3E3",
                ["ON_SURFACE_VAR"] = "#C6C6C6",
                ["OUTLINE"] = "#8E8E8E",
                ["OUTLINE_VAR"] = "#444444",
                ["PRIMARY"] = "#F0F0F0",
                ["ON_PRIMARY"] = "#1A1A1A",
                ["PRIMARY_CONT"] = "#4A4A4A",
                ["ON_PRIMARY_CONT"] = "#EAEAEA",
                ["SECONDARY_CONT"] = "#3A3A3A",
                ["ON_SECONDARY_CONT"] = "#E6E6E6",
                ["ERROR"] = "#F2B8B5",
                ["ERROR_CONT"] = "#8C1D18",
                ["ON_ERROR_CONT"] = "#F9DEDC",
                ["GOOD"] = "#A8DB8F",
                ["WARN"] = "#E6C65C",
                ["INV_SURFACE"] = "#E3E3E3",
                ["INV_ON_SURFACE"] = "#1B1B1B",
                ["INV_PRIMARY"] = "#4A4A4A",
            },
        };

    /// <summary>Suspect-page pills on thumbnails: (background, text) per flag and theme.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, (string Background, string Text)>> Flags =
        new Dictionary<string, IReadOnlyDictionary<string, (string, string)>>
        {
            ["dark"] = new Dictionary<string, (string, string)>
            {
                ["Duplicate"] = ("#8C1D18", "#F9DEDC"),
                ["Blank"] = ("#555555", "#F0F0F0"),
                ["Small"] = ("#3F3F3F", "#E6E6E6"),
                ["Odd size"] = ("#3F3F3F", "#E6E6E6"),
                ["Spread"] = ("#2A2A2A", "#D4D4D4"),
            },
            ["light"] = new Dictionary<string, (string, string)>
            {
                ["Duplicate"] = ("#F9DEDC", "#410E0B"),
                ["Blank"] = ("#BEBEBE", "#1E1E1E"),
                ["Small"] = ("#D2D2D2", "#1E1E1E"),
                ["Odd size"] = ("#D2D2D2", "#1E1E1E"),
                ["Spread"] = ("#E6E6E6", "#303030"),
            },
        };

    private static string _name = "";
    private static IReadOnlyDictionary<string, string> _colors = new Dictionary<string, string>();

    /// <summary>Called with the theme name after every switch.</summary>
    public static event Action<string>? Changed;

    /// <summary>"light" or "dark" ("" until a theme has been set).</summary>
    public static string Current => _name;

    /// <summary>The colours of the current theme, by name ("SURFACE", "PRIMARY", ...), as "#rrggbb".</summary>
    public static IReadOnlyDictionary<string, string> Colors => _colors;

    public static IReadOnlyDictionary<string, (string Background, string Text)> FlagStyle => Flags[_name];

    /// <summary>True in the WinUI mode.</summary>
    public static bool Native { get; private set; }

    private static string _lightAccent = "", _darkAccent = "";

    /// <summary>Use WinUI-like surfaces and the system accent colour. Call before the first <see cref="Set"/>.</summary>
    public static void UseNative(string lightAccent, string darkAccent)
    {
        Native = true;
        _lightAccent = lightAccent;
        _darkAccent = darkAccent;
    }

    private static IReadOnlyDictionary<string, string> NativeColors(string name)
    {
        var dark = name == "dark";
        var c = new Dictionary<string, string>(Themes[name])
        {
            ["SURFACE"] = dark ? "#1C1C1C" : "#F3F3F3",
            ["SURFACE_LOW"] = dark ? "#242424" : "#F9F9F9",
            ["SURFACE_C"] = dark ? "#2B2B2B" : "#FFFFFF",
            ["SURFACE_HIGH"] = dark ? "#333333" : "#FFFFFF",
            ["SURFACE_HIGHEST"] = dark ? "#3D3D3D" : "#EBEBEB",
            ["ON_SURFACE"] = dark ? "#FFFFFF" : "#1A1A1A",
            ["ON_SURFACE_VAR"] = dark ? "#D6D6D6" : "#404040",
            ["OUTLINE"] = dark ? "#9A9A9A" : "#767676",
            ["OUTLINE_VAR"] = dark ? "#606060" : "#BDBDBD",
            ["PRIMARY"] = dark ? _darkAccent : _lightAccent,
            ["ON_PRIMARY"] = dark ? "#000000" : "#FFFFFF",
            ["INV_PRIMARY"] = dark ? _lightAccent : _darkAccent,
        };
        c["SECONDARY_CONT"] = Blend(c["SURFACE"], c["PRIMARY"], .22);
        c["PRIMARY_CONT"] = Blend(c["SURFACE"], c["PRIMARY"], .34);
        return c;
    }

    public static void Set(string name)
    {
        _name = name;
        _colors = Native ? NativeColors(name) : Themes[name];
        Changed?.Invoke(name);
    }

    /// <summary>The Windows app colour mode ("light" if it can't be read).</summary>
    public static string SystemTheme()
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return "light";
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0 ? "dark" : "light";
        }
        catch (Exception)
        {
            return "light";
        }
    }

    /// <summary>"#rrggbb" <paramref name="over"/> mixed onto <paramref name="b"/> by <paramref name="a"/> (0 to 1).</summary>
    public static string Blend(string b, string over, double a)
    {
        string Mix(int i)
        {
            var from = Convert.ToInt32(b.Substring(i, 2), 16);
            var to = Convert.ToInt32(over.Substring(i, 2), 16);
            return ((int)Math.Round(from + (to - from) * a, MidpointRounding.ToEven)).ToString("x2");
        }
        return "#" + Mix(1) + Mix(3) + Mix(5);
    }
}
