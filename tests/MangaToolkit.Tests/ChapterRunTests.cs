using System.IO.Compression;
using System.Text;

namespace MangaToolkit.Tests;

/// <summary>Rename, merge and title fixing on real files in a temp folder. Title fixing goes through
/// SafeZip, whose test hooks are static, so these run in the same collection as the tests that set them.</summary>
[Collection("StaticState")]
public sealed class ChapterRunTests
{
    private const string Info01 = "<ComicInfo><Series>S</Series><Title>Chapter 01</Title></ComicInfo>";

    private static string Pages(string name) => string.Concat(Enumerable.Repeat(name, 200));

    private static List<ReportMessage> Capture(out Action<ReportMessage> sink)
    {
        var list = new List<ReportMessage>();
        sink = list.Add;
        return list;
    }

    private static string[] Files(string folder) =>
        Directory.GetFiles(folder).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal).ToArray();

    private static string Text(ReportMessage m) => string.Join(" | ", m.Lines);

    [Fact]
    public void Files_are_renamed_to_the_chapter_pattern()
    {
        using var dir = new TempDir();
        foreach (var n in new[] { "ch 01.cbz", "Chapter 2.cbz", "Vol 1 - 003.cbz", "notes.cbz" }) Cbz.Make(dir.File(n));

        var messages = Capture(out var sink);
        var stats = ChapterLib.Run(dir.Path, dryRun: false, merge: false, keep: false, maxPart: 4, sink: sink);

        Assert.Equal(new[] { "Chapter 1.cbz", "Chapter 2.cbz", "Chapter 3.cbz", "notes.cbz" }, Files(dir.Path));
        Assert.Equal(2, stats.Renamed);
        Assert.Equal(2, stats.Skipped);                              // "Chapter 2" already right, "notes" has no number
        Assert.Equal(0, stats.Problems);
        Assert.False(stats.Cancelled);

        var last = messages.Last(m => m.Kind == ReportKind.Progress);
        Assert.Equal(4, last.Total);
        Assert.Equal(4, last.Done);
    }

    [Fact]
    public void A_dry_run_changes_nothing()
    {
        using var dir = new TempDir();
        Cbz.Make(dir.File("ch 01.cbz"));
        var messages = Capture(out var sink);

        var stats = ChapterLib.Run(dir.Path, dryRun: true, merge: false, keep: false, maxPart: 4, sink: sink);

        Assert.Equal(new[] { "ch 01.cbz" }, Files(dir.Path));
        Assert.Equal(1, stats.Renamed);
        Assert.Contains(messages, m => m.Kind == ReportKind.Ok && Text(m).StartsWith("WOULD RENAME  ch 01.cbz  ->  Chapter 1.cbz"));
    }

    [Fact]
    public void Several_files_for_one_chapter_are_all_skipped()
    {
        using var dir = new TempDir();
        Cbz.Make(dir.File("Chapter 5.cbz"));
        Cbz.Make(dir.File("ch5 copy.cbz"));
        var messages = Capture(out var sink);

        var stats = ChapterLib.Run(dir.Path, false, false, false, 4, sink: sink);

        Assert.Equal(new[] { "Chapter 5.cbz", "ch5 copy.cbz" }, Files(dir.Path));
        Assert.Equal(2, stats.Problems);
        Assert.Contains(messages, m => m.Kind == ReportKind.Problem && Text(m).StartsWith("Several files are chapter 5, all skipped"));
    }

    [Fact]
    public void Another_word_renames_to_that_word()
    {
        using var dir = new TempDir();
        Cbz.Make(dir.File("Chapter 01.cbz"));
        Cbz.Make(dir.File("Issue 2.cbz"));

        ChapterLib.Run(dir.Path, false, false, false, 4, word: "Issue");

        Assert.Equal(new[] { "Issue 1.cbz", "Issue 2.cbz" }, Files(dir.Path));
    }

    [Fact]
    public void Subfolders_are_reported_with_their_relative_path_in_order()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(dir.File("B/sub"));
        Directory.CreateDirectory(dir.File("A"));
        Cbz.Make(dir.File("B/sub/Chapter 1.cbz"));
        Cbz.Make(dir.File("A/Chapter 1.cbz"));
        var messages = Capture(out var sink);

        ChapterLib.Run(dir.Path, true, false, false, 4, sink: sink);

        Assert.Equal(new[] { "A", Path.Combine("B", "sub") },
                     messages.Where(m => m.Kind == ReportKind.Folder).Select(m => m.Lines[0]).ToArray());
    }

    [Fact]
    public void A_cancelled_run_touches_nothing()
    {
        using var dir = new TempDir();
        Cbz.Make(dir.File("ch 01.cbz"));
        var messages = Capture(out var sink);

        var stats = ChapterLib.Run(dir.Path, false, false, false, 4, sink: sink, cancel: new CancellationToken(true));

        Assert.True(stats.Cancelled);
        Assert.Equal(new[] { "ch 01.cbz" }, Files(dir.Path));
        Assert.Contains(messages, m => m.Kind == ReportKind.Skipped && Text(m).StartsWith("Run cancelled"));
    }

    [Fact]
    public void Split_parts_are_merged_into_one_chapter()
    {
        using var dir = new TempDir();
        Cbz.Make(dir.File("Chapter 3.1.cbz"), new[] { "a1.jpg", "a2.jpg" });
        Cbz.Make(dir.File("Chapter 3.2.cbz"), new[] { "b1.jpg" }, new Dictionary<string, string> { ["ComicInfo.xml"] = Info01 });
        Cbz.Make(dir.File("Chapter 3.4.cbz"), new[] { "c1.jpg" });         // .3 is missing: the run stops at .2

        var stats = ChapterLib.Run(dir.Path, false, merge: true, keep: false, maxPart: 4);

        Assert.Equal(new[] { "Chapter 3.4.cbz", "Chapter 3.cbz" }, Files(dir.Path));
        Assert.Equal(1, stats.MergedGroups);
        Assert.Equal(2, stats.MergedFiles);

        var merged = dir.File("Chapter 3.cbz");
        Assert.Equal(new[] { "001.jpg", "002.jpg", "003.jpg", "ComicInfo.xml" }, Cbz.Names(merged));
        Assert.Equal(Encoding.UTF8.GetBytes(Pages("a1.jpg")), Cbz.Read(merged, "001.jpg"));   // image data untouched
        Assert.Equal(Encoding.UTF8.GetBytes(Pages("b1.jpg")), Cbz.Read(merged, "003.jpg"));
        Assert.Equal(Info01, Encoding.UTF8.GetString(Cbz.Read(merged, "ComicInfo.xml")));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.part"));
    }

    [Fact]
    public void Keeping_originals_leaves_the_parts()
    {
        using var dir = new TempDir();
        Cbz.Make(dir.File("Chapter 3.1.cbz"));
        Cbz.Make(dir.File("Chapter 3.2.cbz"));

        ChapterLib.Run(dir.Path, false, merge: true, keep: true, maxPart: 4);

        Assert.Equal(new[] { "Chapter 3.1.cbz", "Chapter 3.2.cbz", "Chapter 3.cbz" }, Files(dir.Path));
        Assert.Equal(4, Cbz.Names(dir.File("Chapter 3.cbz")).Count);
    }

    [Fact]
    public void A_whole_chapter_that_already_exists_gets_a_merged_name()
    {
        using var dir = new TempDir();
        Cbz.Make(dir.File("Chapter 3.cbz"));
        Cbz.Make(dir.File("Chapter 3.1.cbz"));
        Cbz.Make(dir.File("Chapter 3.2.cbz"));

        ChapterLib.Run(dir.Path, false, merge: true, keep: false, maxPart: 4);

        Assert.Equal(new[] { "Chapter 3-merged.cbz", "Chapter 3.cbz" }, Files(dir.Path));
    }

    [Fact]
    public void A_merge_dry_run_reports_but_writes_nothing()
    {
        using var dir = new TempDir();
        Cbz.Make(dir.File("Chapter 3.1.cbz"));
        Cbz.Make(dir.File("Chapter 3.2.cbz"));
        var messages = Capture(out var sink);

        ChapterLib.Run(dir.Path, true, merge: true, keep: false, maxPart: 4, sink: sink);

        Assert.Equal(new[] { "Chapter 3.1.cbz", "Chapter 3.2.cbz" }, Files(dir.Path));
        Assert.Contains(messages, m => m.Kind == ReportKind.Ok && Text(m).StartsWith("WOULD MERGE 4 images -> Chapter 3.cbz"));
    }

    [Fact]
    public void Cancelling_in_the_middle_of_a_merge_rolls_it_back()
    {
        using var dir = new TempDir();
        Cbz.Make(dir.File("Chapter 3.1.cbz"));
        Cbz.Make(dir.File("Chapter 3.2.cbz"));
        var messages = Capture(out var sink);
        var ctx = new RunContext(sink, new CancellationToken(true));

        Assert.Throws<OperationCanceledException>(() =>
            ChapterLib.MergeParts(ctx, dir.Path, new[] { "Chapter 3.1.cbz", "Chapter 3.2.cbz" }, "Chapter 3.cbz", false, false));

        Assert.Equal(new[] { "Chapter 3.1.cbz", "Chapter 3.2.cbz" }, Files(dir.Path));
        Assert.Contains(messages, m => m.Kind == ReportKind.Skipped && Text(m).StartsWith("Cancelled during merge"));
    }

    [Fact]
    public void A_part_that_is_not_a_zip_stops_the_merge_and_changes_nothing()
    {
        using var dir = new TempDir();
        Cbz.Make(dir.File("Chapter 3.1.cbz"));
        File.WriteAllText(dir.File("Chapter 3.2.cbz"), "not a zip");
        var messages = Capture(out var sink);

        var stats = ChapterLib.Run(dir.Path, false, merge: true, keep: false, maxPart: 4, sink: sink);

        Assert.Equal(new[] { "Chapter 3.1.cbz", "Chapter 3.2.cbz" }, Files(dir.Path));
        Assert.Equal(1, stats.Problems);
        Assert.Contains(messages, m => m.Kind == ReportKind.Problem && Text(m).StartsWith("Could not read parts, nothing changed"));
    }

    [Fact]
    public void Titles_are_fixed_inside_the_archive_and_the_file_is_renamed()
    {
        using var dir = new TempDir();
        var path = Cbz.Make(dir.File("Chapter 01.cbz"), new[] { "1.jpg", "2.jpg" },
                            new Dictionary<string, string> { ["ComicInfo.xml"] = Info01 });
        var page = Cbz.Read(path, "2.jpg");

        var stats = ChapterLib.Run(dir.Path, false, false, false, 4, word: "Issue", fixTitle: true);

        var renamed = dir.File("Issue 1.cbz");
        Assert.Equal(new[] { "Issue 1.cbz" }, Files(dir.Path));
        Assert.Equal(1, stats.Titles);
        Assert.Equal(1, stats.Renamed);
        Assert.Equal(new[] { "1.jpg", "2.jpg", "ComicInfo.xml" }, Cbz.Names(renamed));
        Assert.Equal(Info01.Replace("Chapter 01", "Issue 1"), Encoding.UTF8.GetString(Cbz.Read(renamed, "ComicInfo.xml")));
        Assert.Equal(page, Cbz.Read(renamed, "2.jpg"));
    }

    [Fact]
    public void A_title_only_fix_does_not_rename_and_a_dry_run_does_not_write()
    {
        using var dir = new TempDir();
        var path = Cbz.Make(dir.File("Chapter 1.cbz"), new[] { "1.jpg" },
                            new Dictionary<string, string> { ["ComicInfo.xml"] = Info01 });
        var before = File.ReadAllBytes(path);

        var dry = ChapterLib.Run(dir.Path, true, false, false, 4, fixTitle: true);
        Assert.Equal(1, dry.Titles);
        Assert.Equal(before, File.ReadAllBytes(path));

        var real = ChapterLib.Run(dir.Path, false, false, false, 4, fixTitle: true);
        Assert.Equal(1, real.Titles);
        Assert.Equal(0, real.Renamed);
        Assert.Equal(Info01.Replace("Chapter 01", "Chapter 1"), Encoding.UTF8.GetString(Cbz.Read(path, "ComicInfo.xml")));
        Assert.Empty(Directory.GetFiles(dir.Path).Where(f => f.EndsWith(".tmp")));
    }

    [Fact]
    public void Worker_cleans_the_word_and_reports_unexpected_errors()
    {
        using var dir = new TempDir();
        Cbz.Make(dir.File("ch 01.cbz"));
        ChapterLib.Worker(dir.Path, false, false, false, 4, null, default, word: "Is/sue?");
        Assert.Equal(new[] { "Issue 1.cbz" }, Files(dir.Path));

        var messages = Capture(out var sink);
        var stats = ChapterLib.Worker(dir.Path, false, false, false, 4, sink, default, word: "Chapter",
                                      fixTitle: false);
        Assert.NotNull(stats);
        Assert.Empty(messages.Where(m => m.Kind == ReportKind.Problem));
    }
}

/// <summary>The missing-chapter scan.</summary>
public sealed class MissingScanTests
{
    private static void Series(TempDir dir, string folder, params string[] files)
    {
        Directory.CreateDirectory(dir.File(folder));
        foreach (var f in files) File.WriteAllText(dir.File(Path.Combine(folder, f)), "x");
    }

    [Fact]
    public void Gaps_are_reported_as_ranges()
    {
        using var dir = new TempDir();
        Series(dir, "Series", "Chapter 1.cbz", "Chapter 2.cbz", "Chapter 5.cbz", "Chapter 6.cbz", "Chapter 7.cbz", "Chapter 12.cbz");

        var result = ChapterLib.ScanMissing(dir.Path, fromLowest: false, lenient: false, default);

        var row = Assert.Single(result.Missing);
        Assert.Equal("3-4, 8-11", row.MissingText);
        Assert.Equal(6, row.Count);
        Assert.Equal("Series", row.Series);
        Assert.Equal(Path.GetFileName(dir.Path), row.Parent);        // a series directly under the root names the root
        Assert.Equal(1, result.Series);
        Assert.False(result.Stopped);
    }

    [Fact]
    public void Counting_can_start_at_the_lowest_chapter()
    {
        using var dir = new TempDir();
        Series(dir, "S", "Chapter 3.cbz", "Chapter 5.cbz");

        Assert.Equal("1-2, 4", Assert.Single(ChapterLib.ScanMissing(dir.Path, false, false, default).Missing).MissingText);
        Assert.Equal("4", Assert.Single(ChapterLib.ScanMissing(dir.Path, true, false, default).Missing).MissingText);
    }

    [Fact]
    public void Decimal_chapters_are_ignored_and_complete_series_are_not_listed()
    {
        using var dir = new TempDir();
        Series(dir, "Gap", "Chapter 1.cbz", "Chapter 2.5.cbz", "Chapter 3.cbz");
        Series(dir, "Complete", "Chapter 1.cbz", "Chapter 2.cbz");

        var result = ChapterLib.ScanMissing(dir.Path, false, false, default);

        Assert.Equal(new[] { "Gap" }, result.Missing.Select(r => r.Series).ToArray());
        Assert.Equal("2", result.Missing[0].MissingText);
        Assert.Equal(2, result.Series);
    }

    [Fact]
    public void Oneshot_and_covers_folders_are_skipped()
    {
        using var dir = new TempDir();
        Series(dir, "Solo", "Oneshot.cbz");
        Series(dir, "Real/Covers", "Chapter 1.cbz", "Chapter 9.cbz");
        Series(dir, "Real", "Chapter 1.cbz");

        var result = ChapterLib.ScanMissing(dir.Path, false, false, default);

        Assert.Empty(result.Missing);
        Assert.Equal(1, result.Series);                              // only "Real" counts
    }

    [Fact]
    public void Strict_mode_wants_a_label_and_lenient_mode_takes_any_number()
    {
        using var dir = new TempDir();
        Series(dir, "S", "Chapter 1.cbz", "Foo 3.cbz");

        var strict = ChapterLib.ScanMissing(dir.Path, false, false, default);
        Assert.Empty(strict.Missing);
        var problem = Assert.Single(strict.Problems);
        Assert.Equal("S", problem.Folder);
        Assert.StartsWith("1 file(s) not recognized: Foo 3.cbz", problem.Reason);

        var lenient = ChapterLib.ScanMissing(dir.Path, false, true, default);
        Assert.Equal("2", Assert.Single(lenient.Missing).MissingText);
        Assert.Empty(lenient.Problems);
    }

    [Fact]
    public void Folders_without_chapters_are_problems()
    {
        using var dir = new TempDir();
        Series(dir, "Empty");
        Series(dir, "Text", "readme.txt", "other.txt");
        Series(dir, "Junk", "random.cbz");

        var result = ChapterLib.ScanMissing(dir.Path, false, false, default);

        var reasons = result.Problems.ToDictionary(p => p.Folder, p => p.Reason);
        Assert.Equal("Empty folder", reasons["Empty"]);
        Assert.Equal("No .cbz files", reasons["Text"]);
        Assert.StartsWith("No file name matches 'Chapter N', 'Issue N'", reasons["Junk"]);
    }

    [Fact]
    public void Nested_series_name_their_parent_folder()
    {
        using var dir = new TempDir();
        Series(dir, "Library/Series A", "Chapter 1.cbz", "Chapter 3.cbz");

        var row = Assert.Single(ChapterLib.ScanMissing(dir.Path, false, false, default).Missing);

        Assert.Equal("Library", row.Parent);
        Assert.Equal("Series A", row.Series);
        Assert.Equal(dir.File(Path.Combine("Library", "Series A")), row.FullPath);
    }

    [Fact]
    public void A_stopped_scan_says_so()
    {
        using var dir = new TempDir();
        Series(dir, "S", "Chapter 1.cbz", "Chapter 3.cbz");

        var result = ChapterLib.ScanMissing(dir.Path, false, false, new CancellationToken(true));

        Assert.True(result.Stopped);
        Assert.Empty(result.Missing);
    }
}
