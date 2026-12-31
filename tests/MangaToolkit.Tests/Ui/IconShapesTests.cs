using MangaToolkit.Ui;

namespace MangaToolkit.Tests;

public sealed class IconShapesTests
{
    [Fact]
    public void Every_icon_the_original_had_is_there()
    {
        var expected = new[]
        {
            "folder", "files", "check", "close", "arrow_r", "trash", "edit", "menu", "chev_l", "chev_r", "plus", "minus",
            "flag", "undo", "refresh", "help", "circle", "check_circle", "alert", "image", "chev_d", "gear",
        };
        Assert.Equal(expected.Order().ToArray(), IconShapes.All.Keys.Order().ToArray());
    }

    [Fact]
    public void Icons_stay_on_the_24_unit_grid_and_have_at_least_a_line_each()
    {
        foreach (var (name, strokes) in IconShapes.All)
        {
            Assert.NotEmpty(strokes);
            foreach (var stroke in strokes)
            {
                Assert.True(stroke.Length >= 2, name);
                foreach (var p in stroke)
                    Assert.True(p.X is >= 0 and <= 24 && p.Y is >= 0 and <= 24, $"{name}: {p}");
            }
        }
    }

    [Fact]
    public void An_arc_runs_from_the_start_angle_to_the_end_angle()
    {
        var arc = IconShapes.Arc(12, 12, 8, 0, 180, 2);
        Assert.Equal(3, arc.Length);
        Assert.Equal(20, arc[0].X, 9);
        Assert.Equal(12, arc[0].Y, 9);
        Assert.Equal(12, arc[1].X, 9);
        Assert.Equal(20, arc[1].Y, 9);
        Assert.Equal(4, arc[2].X, 9);
    }

    [Fact]
    public void A_few_icons_have_the_exact_original_points()
    {
        Assert.Equal(new[] { 5.0, 10.0, 19.0 }, IconShapes.All["check"][0].Select(p => p.X).ToArray());
        Assert.Equal(new[] { 12.5, 17.5, 7.0 }, IconShapes.All["check"][0].Select(p => p.Y).ToArray());
        Assert.Equal(2, IconShapes.All["close"].Count);
        Assert.Equal(49, IconShapes.All["circle"][0].Length);          // 48 segments
        Assert.Equal(33, IconShapes.All["refresh"][0].Length);
    }
}
