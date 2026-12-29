using MangaToolkit.CbzMeta;

namespace MangaToolkit.Tests;

public sealed class LogicTests
{
    private static Metadata M(params (string Key, string Value)[] pairs)
    {
        var m = new Metadata();
        foreach (var (k, v) in pairs) m[k] = v;
        return m;
    }

    [Fact]
    public void Options_sort_manga_first_novels_last_keeping_the_order_inside_a_group()
    {
        var options = new List<Metadata>
        {
            M(("type", "novel"), ("n", "1")), M(("type", "weird"), ("n", "2")), M(("type", "manga"), ("n", "3")),
            M(("type", "one_shot"), ("n", "4")), M(("type", ""), ("n", "5")), M(("type", "light_novel"), ("n", "6")),
        };
        var sorted = Logic.SortOptions(options);
        Assert.Same(options, sorted);
        Assert.Equal(new[] { "3", "4", "2", "5", "1", "6" }, sorted.Select(o => o["n"]).ToArray());
    }

    [Theory]
    [InlineData("S", "", "manga", "2019", "safe", "S (Manga) [2019] [Safe]")]
    [InlineData("", "T", "", "", "", "T")]
    [InlineData("", "", "", "", "", "Unknown")]
    [InlineData("X", "", "one_shot", "", "very_unsafe", "X (One_Shot) [Very_Unsafe]")]
    public void Option_labels(string series, string title, string type, string year, string rating, string expected)
    {
        var meta = M(("Series", series), ("Title", title), ("type", type), ("Year", year), ("content_rating", rating));
        Assert.Equal(expected, Logic.OptionLabel(meta));
    }

    [Theory]
    [InlineData("manga", @"E:\Manga\Webtoon\A.cbz", "12", "100", "12")]       // not a webcomic type: volumes first
    [InlineData("manhwa", @"E:\Manga\Webtoon\A.cbz", "12", "100", "100")]     // webcomic type in a webcomic folder: chapters first
    [InlineData("manhwa", @"E:\Manga\Shonen\A.cbz", "12", "100", "12")]       // webcomic type, ordinary folder
    [InlineData("OEL", @"D:\MANHWA\A.cbz", "", "100", "100")]
    [InlineData("manga", @"E:\A.cbz", "", "100", "100")]                      // falls back to the other total
    [InlineData("manga", @"E:\A.cbz", "", "", "")]
    public void Count_prefers_volumes_except_for_webcomics(string type, string path, string volumes, string chapters, string expected)
    {
        var meta = M(("type", type), ("_final_volume", volumes), ("_total_chapters", chapters));
        Logic.ApplyCount(meta, path);
        Assert.Equal(expected, meta["Count"]);
        Assert.False(meta.ContainsKey("_final_volume"));
        Assert.False(meta.ContainsKey("_total_chapters"));
    }

    [Fact]
    public void Combine_keeps_the_files_own_fields_on_top_of_new_metadata()
    {
        var current = M(("Title", "My T"), ("Number", ""), ("Volume", "2"), ("PageCount", "30"), ("Series", "Old"));
        var fresh = M(("Series", "New"), ("Title", "NT"), ("Volume", "9"), ("Summary", "s"), ("type", "manga"), ("_final_volume", "12"));

        var meta = Logic.Combine(current, fresh, @"E:\Bleach v03.cbz", new[] { "Title", "Series", "Number", "Count" });

        Assert.Equal("New", meta["Series"]);                  // new data wins ...
        Assert.Equal("My T", meta["Title"]);                  // ... except the file's own fields
        Assert.Equal("2", meta["Volume"]);
        Assert.Equal("30", meta["PageCount"]);
        Assert.Equal("", meta["Number"]);                     // empty fields stay empty
        Assert.Equal("12", meta["Count"]);
        Assert.Equal("s", meta["Summary"]);
    }

    [Fact]
    public void Combine_can_fill_a_missing_volume_from_the_file_name()
    {
        var empty = new Metadata();
        Assert.Equal("", Logic.Combine(empty, M(("Series", "S")), @"E:\Bleach v03.cbz", new[] { "Volume" })["Volume"]);
        Assert.Equal("03", Logic.Combine(empty, M(("Series", "S")), @"E:\Bleach v03.cbz", new[] { "Volume" }, fillVolume: true)["Volume"]);
        Assert.Equal("2", Logic.Combine(M(("Volume", "2")), M(("Series", "S")), @"E:\Bleach v03.cbz", new[] { "Volume" }, fillVolume: true)["Volume"]);
    }

    [Fact]
    public void A_series_template_blanks_the_per_file_fields()
    {
        var template = Logic.SeriesTemplate(M(("Title", "T"), ("Number", "5"), ("Volume", "2"), ("PageCount", "30"), ("Series", "S")));
        Assert.Equal(new[] { "Title=", "Number=", "Volume=", "PageCount=", "Series=S" },
                     template.Select(kv => $"{kv.Key}={kv.Value}").ToArray());
        Assert.False(Logic.SeriesTemplate(M(("Series", "S"))).ContainsKey("Volume"));    // only fields that are there
    }

    [Fact]
    public void Applying_a_series_keeps_the_files_volume_number_and_page_count()
    {
        var series = M(("Series", "S"), ("Volume", "7"), ("Number", "3"), ("PageCount", "9"), ("Count", "4"));

        var keep = Logic.ApplySeries(M(("Volume", "1"), ("Number", "2")), series, "Bleach v05.cbz");
        Assert.Equal(("1", "2", "", "4"), (keep["Volume"], keep["Number"], keep["PageCount"], keep["Count"]));

        var fromName = Logic.ApplySeries(new Metadata(), series, "Bleach v05.cbz");
        Assert.Equal("05", fromName["Volume"]);

        var none = Logic.ApplySeries(new Metadata(), series, "plain.cbz");
        Assert.Equal("", none["Volume"]);
    }
}
