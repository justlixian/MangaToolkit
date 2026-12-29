using System.Text.RegularExpressions;

namespace MangaToolkit.Tests;

[Collection("StaticState")]
public sealed class ThemeTests
{
    [Fact]
    public void Both_themes_define_the_same_colour_names_as_hex_values()
    {
        var light = Theme.Themes["light"];
        var dark = Theme.Themes["dark"];
        Assert.Equal(light.Keys.Order().ToArray(), dark.Keys.Order().ToArray());
        Assert.Equal(23, light.Count);
        foreach (var color in light.Values.Concat(dark.Values))
            Assert.Matches(new Regex(@"^#[0-9A-F]{6}$"), color);
    }

    [Fact]
    public void Flag_pills_exist_for_every_flag_in_both_themes()
    {
        foreach (var theme in new[] { "light", "dark" })
            Assert.Equal(new[] { "Blank", "Duplicate", "Odd size", "Small", "Spread" },
                         Theme.Flags[theme].Keys.Order().ToArray());
        Assert.Equal(("#8C1D18", "#F9DEDC"), Theme.Flags["dark"]["Duplicate"]);
        Assert.Equal(("#F9DEDC", "#410E0B"), Theme.Flags["light"]["Duplicate"]);
    }

    [Theory]                                   // expected values from the original Python
    [InlineData("#FAFAFA", "#1B1B1B", 0.12, "#dfdfdf")]
    [InlineData("#FAFAFA", "#1B1B1B", 0.38, "#a5a5a5")]
    [InlineData("#121212", "#E3E3E3", 0.08, "#232323")]
    [InlineData("#303030", "#FFFFFF", 0.14, "#4d4d4d")]
    [InlineData("#000000", "#ffffff", 0.5, "#808080")]            // 127.5 rounds to the even 128, like Python
    [InlineData("#010203", "#fdfeff", 0.25, "#404142")]
    [InlineData("#303030", "#D0D0D0", 0.45, "#787878")]
    public void Blend_mixes_two_colours(string baseColor, string over, double amount, string expected)
    {
        Assert.Equal(expected, Theme.Blend(baseColor, over, amount));
    }

    [Fact]
    public void Switching_theme_changes_the_colours_and_tells_listeners()
    {
        var seen = new List<string>();
        void Listener(string name) => seen.Add(name);
        Theme.Changed += Listener;
        try
        {
            Theme.Set("dark");
            Assert.Equal("dark", Theme.Current);
            Assert.Equal("#121212", Theme.Colors["SURFACE"]);
            Assert.Equal("#8C1D18", Theme.FlagStyle["Duplicate"].Background);

            Theme.Set("light");
            Assert.Equal("#FAFAFA", Theme.Colors["SURFACE"]);
            Assert.Equal(new[] { "dark", "light" }, seen);
        }
        finally
        {
            Theme.Changed -= Listener;
        }
    }

    [Fact]
    public void The_system_theme_is_light_or_dark()
    {
        Assert.True(Theme.SystemTheme() is "light" or "dark");
    }
}
