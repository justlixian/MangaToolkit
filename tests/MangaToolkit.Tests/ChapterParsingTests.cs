using System.Numerics;
using System.Text;

namespace MangaToolkit.Tests;

/// <summary>File-name parsing. The expected values were produced by the original Python code.</summary>
public sealed class ChapterParsingTests
{
    private static string Show(Chapter? c) => c is null ? "none" : c.Value.ToString();

    [Theory]
    [InlineData("Chapter 12.cbz", "Chapter", "12")]
    [InlineData("Vol.3 Ch.45.cbz", "Chapter", "45")]                 // the volume number is ignored
    [InlineData("Volume 2 - Chapter 7.cbz", "Chapter", "7")]
    [InlineData("One Piece - 1010.cbz", "Chapter", "1010")]          // a bare 2-4 digit number
    [InlineData("Chapter 4.5.cbz", "Chapter", "4.5")]
    [InlineData("Chapter 4.0.cbz", "Chapter", "4")]                  // ".0" is not a decimal chapter
    [InlineData("chapter 007.50.cbz", "Chapter", "7.50")]
    [InlineData("Issue 3.cbz", "Chapter", "3")]
    [InlineData("第１２話.cbz", "Chapter", "12")]                      // full-width digits
    [InlineData("Episode 7.cbz", "Episode", "7")]                    // a custom word wins over "Chapter"
    [InlineData("Chapter 3 Episode 9.cbz", "Episode", "9")]
    [InlineData("Cover.cbz", "Chapter", "none")]
    [InlineData("v2.cbz", "Chapter", "none")]                        // only a volume
    public void ParseChapter(string file, string word, string expected)
    {
        Assert.Equal(expected, Show(ChapterLib.ParseChapter(file, word)));
    }

    [Fact]
    public void Huge_chapter_numbers_do_not_overflow()
    {
        var ch = ChapterLib.ParseChapter("Chapter 99999999999999999999.cbz");
        Assert.Equal(BigInteger.Parse("99999999999999999999"), ch!.Value.Whole);
    }

    [Theory]
    [InlineData("Chapter 5.cbz", "Chapter", "5")]
    [InlineData("issue 12.cbz", "Chapter", "12")]
    [InlineData("Chapter_6.cbz", "Chapter", "6")]
    [InlineData("Ep 5.cbz", "Chapter", "none")]
    [InlineData("Foo 12.cbz", "Chapter", "none")]
    [InlineData("Episode 5.cbz", "Episode", "5")]
    [InlineData("Chapter 5.cbz", "Episode", "5")]                    // Chapter and Issue are always recognised
    public void ParseChapterStrict(string file, string word, string expected)
    {
        Assert.Equal(expected, Show(ChapterLib.ParseChapterStrict(file, word)));
    }

    [Fact]
    public void Chapters_sort_by_number_then_decimal()
    {
        var sorted = new[] { new Chapter(10, ""), new Chapter(2, "5"), new Chapter(2, ""), new Chapter(1, "") }.Order().ToList();
        Assert.Equal(new[] { "1", "2", "2.5", "10" }, sorted.Select(c => c.ToString()).ToArray());
    }

    [Theory]
    [InlineData(" Chapter ", "Chapter")]
    [InlineData("Is/sue?", "Issue")]
    [InlineData("..", "Chapter")]
    [InlineData("", "Chapter")]
    [InlineData("a b.c-d_e", "a b.c-d_e")]
    [InlineData("Épisode 1", "Épisode 1")]
    [InlineData("x*y", "xy")]
    public void CleanWord(string raw, string expected)
    {
        Assert.Equal(expected, ChapterLib.CleanWord(raw));
        Assert.Equal("Chapter", ChapterLib.CleanWord(null));
    }

    [Fact]
    public void WordNames_adds_a_custom_word_once()
    {
        Assert.Equal(new[] { "Chapter", "Issue" }, ChapterLib.WordNames("issue"));
        Assert.Equal(new[] { "Chapter", "Issue", "Episode" }, ChapterLib.WordNames("Episode"));
    }

    [Theory]
    [InlineData("Chapter 01", "Issue", "Issue 1")]
    [InlineData("Chapter 000", "Chapter", "Chapter 0")]
    [InlineData("chapter 007: Bob", "Chapter", "Chapter 7: Bob")]
    [InlineData("Chapter With Bob", "Issue", "Chapter With Bob")]     // a label not followed by a number stays
    [InlineData("Ⅻchapter 000", "Chapter", "Ⅻchapter 000")]          // glued to a word character: not a label
    public void NormalizeTitle(string title, string word, string expected)
    {
        Assert.Equal(expected, ChapterLib.NormalizeTitle(title, word));
    }

    [Fact]
    public void FixTitleBytes_keeps_the_bom_and_leaves_the_rest_alone()
    {
        var xml = "<ComicInfo><Series>S</Series><Title>Chapter 01</Title></ComicInfo>";
        var withBom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(xml)).ToArray();

        var (data, old, fresh) = ChapterLib.FixTitleBytes(withBom, "Issue")!.Value;
        Assert.Equal("Chapter 01", old);
        Assert.Equal("Issue 1", fresh);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, data.Take(3).ToArray());
        Assert.Equal(xml.Replace("Chapter 01", "Issue 1"), Encoding.UTF8.GetString(data, 3, data.Length - 3));

        Assert.Null(ChapterLib.FixTitleBytes(Encoding.UTF8.GetBytes("<ComicInfo><Title>Issue 1</Title></ComicInfo>"), "Issue"));
        Assert.Null(ChapterLib.FixTitleBytes(Encoding.UTF8.GetBytes("<ComicInfo/>"), "Issue"));
    }

    [Fact]
    public void FormatRanges_collapses_runs()
    {
        var numbers = new BigInteger[] { 2, 5, 6, 7, 12 };
        Assert.Equal("2, 5-7, 12", ChapterLib.FormatRanges(numbers));
        Assert.Equal("4", ChapterLib.FormatRanges(new BigInteger[] { 4 }));
    }

    [Fact]
    public void ListImages_skips_junk_and_sorts_naturally()
    {
        using var dir = new TempDir();
        var cbz = Cbz.Make(dir.File("a.cbz"),
            names: new[] { "10.jpg", "2.jpg", "__MACOSX/2.jpg", "sub/._3.jpg", "notes.txt", "1.PNG", "folder/" });
        using var zip = System.IO.Compression.ZipFile.OpenRead(cbz);
        Assert.Equal(new[] { "1.PNG", "2.jpg", "10.jpg" }, ChapterLib.ListImages(zip).Select(e => e.FullName).ToArray());
    }

    [Fact]
    public void Occupied_ignores_a_case_only_rename_of_the_same_file()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("chapter 1.cbz"), "x");
        Assert.False(ChapterLib.Occupied(dir.File("Chapter 1.cbz"), dir.File("chapter 1.cbz")));
        Assert.True(ChapterLib.Occupied(dir.File("chapter 1.cbz")));
        Assert.False(ChapterLib.Occupied(dir.File("missing.cbz")));
    }

    [Theory]
    [InlineData("Chapter 2.cbz", "Chapter 10.cbz", -1)]
    [InlineData("a.jpg", "A.jpg", 0)]
    [InlineData("第２話", "第１０話", -1)]                              // full-width digits sort by value too
    public void Natural_compare_matches_the_original(string a, string b, int expected)
    {
        Assert.Equal(expected, Math.Sign(Util.NaturalCompare(a, b)));
    }

    [Theory]
    [InlineData("a/b.tar.gz", "a/b.tar", ".gz")]
    [InlineData(".bashrc", ".bashrc", "")]
    [InlineData("name", "name", "")]
    [InlineData("dir.d/name", "dir.d/name", "")]
    [InlineData("Chapter 1.5.cbz", "Chapter 1.5", ".cbz")]
    public void SplitExt_matches_os_path_splitext(string path, string root, string ext)
    {
        Assert.Equal((root, ext), Util.SplitExt(path));
    }
}
