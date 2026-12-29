namespace MangaToolkit.Tests;

public sealed class WindowGeometryTests
{
    private static readonly WindowGeometry.Bounds Full = new(0, 0, 1920, 1080);

    [Theory]
    [InlineData("1240x900+100+50", 1240, 900, 100, 50)]
    [InlineData("1240x900+-100+50", 1240, 900, -100, 50)]       // how a negative position was saved
    [InlineData("800x600-5-7", 800, 600, -5, -7)]
    public void Saved_strings_parse(string text, int w, int h, int x, int y)
    {
        Assert.Equal(new WindowGeometry.Bounds(x, y, w, h), WindowGeometry.Parse(text));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("garbage")]
    [InlineData("1240x900")]
    [InlineData("1240x900+1+1 extra")]
    public void Anything_else_is_not_a_geometry(string? text)
    {
        Assert.Null(WindowGeometry.Parse(text));
    }

    [Fact]
    public void Formatting_round_trips_including_negative_positions()
    {
        var b = new WindowGeometry.Bounds(-120, 40, 1240, 900);
        Assert.Equal("1240x900+-120+40", WindowGeometry.Format(b));
        Assert.Equal(b, WindowGeometry.Parse(WindowGeometry.Format(b)));
    }

    [Theory]                                     // expected values come from the original Python logic
    [InlineData("1240x900+100+50", 100, 50, 1240, 900)]               // fits: kept
    [InlineData("", 340, 90, 1240, 900)]                              // nothing saved: default size, centred
    [InlineData("garbage", 340, 90, 1240, 900)]
    [InlineData("800x600+10+10", 10, 10, 980, 700)]                   // too small: raised to the minimum
    [InlineData("3000x2000+0+0", 0, 0, 1920, 1080)]                   // too big: cut to the screen
    [InlineData("1240x900+1900+50", 340, 90, 1240, 900)]              // mostly off the right edge: centred
    [InlineData("1240x900+1800+50", 340, 90, 1240, 900)]              // 1800 > 1919 - 120
    [InlineData("1240x900+1799+50", 1799, 50, 1240, 900)]            // 1799 is still allowed
    [InlineData("1240x900+100+1010", 340, 90, 1240, 900)]             // title bar below the bottom
    [InlineData("1240x900+-1300+0", 340, 90, 1240, 900)]              // wholly off the left edge
    public void Restoring_keeps_the_window_on_screen(string saved, int x, int y, int w, int h)
    {
        Assert.Equal(new WindowGeometry.Bounds(x, y, w, h), WindowGeometry.Restore(saved, Full));
    }

    [Fact]
    public void A_second_monitor_to_the_left_counts_as_screen_space()
    {
        var both = new WindowGeometry.Bounds(-1920, 0, 3840, 1080);
        Assert.Equal(new WindowGeometry.Bounds(-1800, 100, 1240, 900), WindowGeometry.Restore("1240x900+-1800+100", both));
    }
}
