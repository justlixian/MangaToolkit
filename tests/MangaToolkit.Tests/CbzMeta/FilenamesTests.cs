using MangaToolkit.CbzMeta;

namespace MangaToolkit.Tests;

/// <summary>Expected values were checked against the original Python on thousands of generated names.</summary>
public sealed class FilenamesTests
{
    [Theory]
    [InlineData("Bleach v05.cbz", "05", null, "Bleach")]
    [InlineData("Naruto Vol. 3 (Digital).cbz", "3", null, "Naruto")]
    [InlineData("Naruto Volume 12.cbz", null, null, "Naruto")]         // the original does not read the full word "Volume"
    [InlineData("Naruto c05.cbz", null, "05", "Naruto")]
    [InlineData("Naruto Ch. 12.5.cbz", null, "12.5", "Naruto")]
    [InlineData("Naruto Episode 12.cbz", null, "12", "Naruto Episode 12")]
    [InlineData("Naruto 3rd Volume.cbz", "3", null, "Naruto 3rd Volume")]
    [InlineData("Naruto Season 2.cbz", "2", null, "Naruto Season 2")]
    [InlineData("Series Name 2019.cbz", null, null, "Series Name")]    // a year ends the title
    [InlineData("Batman Issue 1.cbz", null, "1", "Batman")]
    [InlineData("Batman Issue #12.5.cbz", null, "12.5", "Batman")]
    [InlineData("Plain Name.cbz", null, null, "Plain Name")]
    [InlineData("Solo Leveling S01 C07.5.cbz", "01", "07.5", "Solo Leveling")]
    public void Volume_chapter_and_title_come_out_of_a_file_name(string file, string? volume, string? chapter, string title)
    {
        Assert.Equal(volume, Filenames.ExtractVolumeFromFilename(file));
        Assert.Equal(chapter, Filenames.ExtractChapterFromFilename(file));
        Assert.Equal(title, Filenames.AutoExtractTitle(file));
    }

    [Fact]
    public void A_name_that_is_only_brackets_has_no_title()
    {
        Assert.Null(Filenames.AutoExtractTitle("(Digital).cbz"));
    }

    [Theory]
    [InlineData(@"E:\Manga\One Piece (2019)\One Piece v01.cbz", true, "One Piece")]
    [InlineData(@"E:\Manga\One Piece [Group]\x.cbz", true, "One Piece")]
    [InlineData("E:/Manga/Berserk Scans/ch1.cbz", true, "Berserk")]
    [InlineData(@"E:\Manga\One Piece\One Piece v01.cbz", false, "One Piece")]
    [InlineData(@"C:\Bleach v3.cbz", true, "Bleach v3.cbz")]         // a file in a drive root: no folder, so the file name as is
    public void Title_comes_from_the_folder_or_the_file(string path, bool useFolder, string expected)
    {
        Assert.Equal(expected, Filenames.TitleFromPath(path, useFolder));
    }

    [Theory]
    [InlineData("Naruto v03 final.cbz", "Naruto v03")]
    [InlineData("Naruto Volume 12.5 x.cbz", "Naruto Volume 12.5")]
    [InlineData("No Marker.cbz", "No Marker")]
    public void Title_field_guess_runs_up_to_the_volume_marker(string file, string expected)
    {
        Assert.Equal(expected, Filenames.TitleFromFilenameFallback(file));
    }

    [Fact]
    public void Paths_sort_naturally_with_folders_kept_together()
    {
        var paths = new[]
        {
            @"E:\M\B\Vol 10.cbz", @"E:\M\A\Vol 2.cbz", @"E:\M\B\Vol 2.cbz", @"E:\M\A\Vol 1.5.cbz", @"E:\M\A\Vol 10.cbz",
        };
        var sorted = paths.OrderBy(Filenames.NaturalSortKeyOf).ToArray();
        Assert.Equal(new[]
        {
            @"E:\M\A\Vol 1.5.cbz", @"E:\M\A\Vol 2.cbz", @"E:\M\A\Vol 10.cbz", @"E:\M\B\Vol 2.cbz", @"E:\M\B\Vol 10.cbz",
        }, sorted);
    }

    [Fact]
    public void Natural_sort_treats_slashes_alike_and_ignores_case()
    {
        Assert.Equal(0, Filenames.NaturalSortKeyOf(@"A\b 1.cbz").CompareTo(Filenames.NaturalSortKeyOf("a/B 1.CBZ")));
    }

    [Theory]
    [InlineData(@"C:\a\b.cbz", "b.cbz", @"C:\a")]
    [InlineData("a/b/c", "c", "a/b")]
    [InlineData("name", "name", "")]
    [InlineData(@"C:\x.cbz", "x.cbz", @"C:\")]
    [InlineData(@"C:\", "", @"C:\")]
    public void Windows_style_path_splitting_works_on_any_os(string path, string baseName, string dirName)
    {
        Assert.Equal(baseName, Util.BaseName(path));
        Assert.Equal(dirName, Util.DirName(path));
    }
}
