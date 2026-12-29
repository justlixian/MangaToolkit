using System.Text.Json.Nodes;
using MangaToolkit.Tabs;

namespace MangaToolkit.Tests;

public sealed class MissingModelTests
{
    private static ScanResult Result(IEnumerable<MissingRow> missing, IEnumerable<ProblemRow> problems, int series = 3) =>
        new(missing.ToList(), problems.ToList(), series, false);

    private static MissingRow Row(string parent, string series, string text, int count) => new(parent, series, text, count, "p");

    [Fact]
    public void Options_round_trip_and_ignore_other_types()
    {
        Assert.Equal((false, false), (MissingSettings.FromConfig(new JsonObject()).Lowest, MissingSettings.FromConfig(new JsonObject()).Lenient));
        var s = MissingSettings.FromConfig(new JsonObject { ["check_lowest"] = true, ["check_lenient"] = "yes" });
        Assert.Equal((true, false), (s.Lowest, s.Lenient));
        Assert.Equal(new[] { "check_lowest", "check_lenient" }, s.ToJson().Select(kv => kv.Key).ToArray());
    }

    [Fact]
    public void Copied_lines_name_the_series_and_what_is_missing()
    {
        var lines = MissingText.CopyLines(new[] { Row("Library", "Berserk", "3-4, 8", 3), Row("", "Naruto", "2", 1) });
        Assert.Equal(new[] { $"Library{Path.DirectorySeparatorChar}Berserk: 3-4, 8", "Naruto: 2" }, lines);
        Assert.Empty(MissingText.CopyLines(Array.Empty<MissingRow>()));
    }

    [Fact]
    public void Summary_and_titles()
    {
        var result = Result(new[] { Row("", "A", "1", 1), Row("", "B", "3-4", 2) }, new[] { new ProblemRow("C", "Empty folder", "p") }, series: 5);
        Assert.Equal("Scanned 5 series folder(s): 2 with missing chapters (3 missing in total), 1 problem(s).", MissingText.Summary(result));
        Assert.Equal("Missing  2", MissingText.MissingTitle(2));
        Assert.Equal("Problems  1", MissingText.ProblemsTitle(1));
    }

    [Fact]
    public void The_problems_tab_is_shown_only_when_nothing_is_missing_but_there_are_problems()
    {
        var problem = new ProblemRow("C", "x", "p");
        Assert.Equal(0, MissingText.TabToShow(Result(new[] { Row("", "A", "1", 1) }, new[] { problem })));
        Assert.Equal(0, MissingText.TabToShow(Result(Array.Empty<MissingRow>(), Array.Empty<ProblemRow>())));
        Assert.Equal(1, MissingText.TabToShow(Result(Array.Empty<MissingRow>(), new[] { problem })));
    }
}
