using MangaToolkit.Editor;

namespace MangaToolkit.Tests;

public sealed class PageModelTests
{
    private static Page P(string name = "p.jpg", int w = 800, int h = 1200, long size = 500_000, double std = 40, ulong? hash = null, bool analyzed = true) =>
        new(name, "/nonexistent/" + name) { W = w, H = h, Size = size, Std = std, Hash = hash, Analyzed = analyzed };

    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(1023L, "1023 B")]
    [InlineData(1024L, "1 KB")]
    [InlineData(1536L, "2 KB")]
    [InlineData(2560L, "2 KB")]                    // exact halves round to even, like the original
    [InlineData(3584L, "4 KB")]
    [InlineData(1048575L, "1024 KB")]
    [InlineData(1048576L, "1.0 MB")]
    [InlineData(1310720L, "1.2 MB")]
    [InlineData(1572864L, "1.5 MB")]
    [InlineData(5295309L, "5.1 MB")]
    [InlineData(123456789L, "117.7 MB")]
    public void File_sizes(long bytes, string expected) => Assert.Equal(expected, PageRules.FmtSize(bytes));

    [Fact]
    public void Every_page_gets_its_own_id_and_reads_its_file_stats()
    {
        using var dir = new TempDir();
        File.WriteAllBytes(dir.File("a.jpg"), new byte[321]);
        var a = new Page("a.jpg", dir.File("a.jpg"));
        var b = new Page("b.jpg", dir.File("missing.jpg"));

        Assert.NotEqual(a.Uid, b.Uid);
        Assert.Equal(321, a.Size);
        Assert.True(a.MTime > 1_000_000_000);
        Assert.Equal(0, b.Size);                                       // a missing file keeps the defaults

        File.WriteAllBytes(dir.File("a.jpg"), new byte[500]);
        a.RefreshStat();
        Assert.Equal(500, a.Size);
    }

    [Fact]
    public void Only_blank_small_odd_and_duplicate_flags_count_as_suspect()
    {
        Assert.False(PageRules.IsSuspect(new Page("x", "/n") { Flags = new() { "Spread" } }));
        Assert.True(PageRules.IsSuspect(new Page("x", "/n") { Flags = new() { "Spread", "Blank" } }));
        Assert.False(PageRules.IsSuspect(new Page("x", "/n")));
    }

    [Fact]
    public void Pages_that_were_not_analysed_have_no_flags()
    {
        var pages = new List<Page> { P(analyzed: false), P(std: 1) };
        PageRules.RecomputeFlags(pages);
        Assert.Empty(pages[0].Flags);
        Assert.Equal(new[] { "Blank" }, pages[1].Flags);
        PageRules.RecomputeFlags(new List<Page>());                    // nothing to do, no error
    }

    [Fact]
    public void Blank_wide_odd_small_and_duplicate_pages_are_flagged()
    {
        // hashes that are all far apart from each other (many differing bits)
        var far64 = new[] { 0x00000000FFFFFFFFUL, 0xFFFFFFFF00000000UL, 0x0000FFFF0000FFFFUL, 0xFFFF0000FFFF0000UL, 0x00FF00FF00FF00FFUL, 0xFF00FF00FF00FF00UL };
        var normal = Enumerable.Range(0, 6).Select(i => P($"n{i}.jpg", hash: far64[i])).ToList();
        var spread = P("spread.jpg", w: 1700, h: 1200);
        var odd = P("odd.jpg", w: 400, h: 600, hash: 0x5555555555555555UL);
        var small = P("small.jpg", size: 20_000, hash: 0xAAAAAAAAAAAAAAAAUL);
        var blank = P("blank.jpg", std: 2, hash: 12345);
        var dup = P("dup.jpg", hash: normal[0].Hash!.Value ^ 0b11);       // 2 bits away from the first page
        var far = P("far.jpg", hash: normal[0].Hash!.Value ^ 0b11100);    // 3 bits from the first page and 5 from "dup": not a duplicate
        var pages = normal.Concat(new[] { spread, odd, small, blank, dup, far }).ToList();

        PageRules.RecomputeFlags(pages);

        Assert.Equal(new[] { "Spread" }, spread.Flags);
        Assert.Equal(new[] { "Odd size" }, odd.Flags);
        Assert.Equal(new[] { "Small" }, small.Flags);
        Assert.Equal(new[] { "Blank" }, blank.Flags);                 // a blank page is never "small" or a duplicate
        Assert.Equal(new[] { "Duplicate" }, dup.Flags);
        Assert.Empty(far.Flags);
        Assert.All(normal, p => Assert.Empty(p.Flags));
    }

    [Fact]
    public void Small_is_only_judged_when_there_are_at_least_six_analysed_pages()
    {
        var few = Enumerable.Range(0, 4).Select(_ => P()).Append(P(size: 1000)).ToList();
        PageRules.RecomputeFlags(few);
        Assert.Empty(few[4].Flags);
    }

    [Fact]
    public void The_file_type_list_matches_the_original()
    {
        Assert.Equal(new[] { ".png", ".jpg", ".jpeg", ".jfif", ".gif", ".bmp", ".tiff", ".tif", ".webp", ".avif" }, PageRules.ImageExtensions.ToArray());
        Assert.Equal(new[] { "Duplicate", "Blank", "Small", "Odd size", "Spread" }, PageRules.FlagOrder.ToArray());
    }
}

public sealed class PageTimeTests
{
    [Fact]
    public void Reading_the_modification_time_gives_the_same_value_the_page_stores()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("a.jpg"), "x");
        var page = new MangaToolkit.Editor.Page("a.jpg", dir.File("a.jpg"));

        Assert.Equal(page.MTime, MangaToolkit.Editor.Page.ReadMTime(page.Path));
        File.SetLastWriteTimeUtc(page.Path, DateTime.UtcNow.AddMinutes(5));
        Assert.NotEqual(page.MTime, MangaToolkit.Editor.Page.ReadMTime(page.Path));
        Assert.Null(MangaToolkit.Editor.Page.ReadMTime(dir.File("missing.jpg")));
    }
}
