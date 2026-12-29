using System.Text.Json.Nodes;
using MangaToolkit.Tabs;

namespace MangaToolkit.Tests;

public sealed class RenameModelTests
{
    private static ReportMessage Msg(ReportKind kind, params string[] lines) => new(kind, lines);

    // ---- saved options

    [Fact]
    public void Missing_options_take_their_defaults()
    {
        var s = RenameSettings.FromConfig(new JsonObject());
        Assert.Equal((false, false, true, false, 4, "Chapter", false), (s.Dry, s.AutoCheck, s.Merge, s.Keep, s.MaxPart, s.LabelWord, s.FixTitle));
    }

    [Fact]
    public void Options_of_the_wrong_type_fall_back_and_numbers_are_clamped()
    {
        var cfg = new JsonObject { ["dry"] = "yes", ["merge"] = 0, ["keep"] = true, ["max_part"] = 99, ["label_word"] = 5, ["fix_title"] = true };
        var s = RenameSettings.FromConfig(cfg);
        Assert.False(s.Dry);
        Assert.True(s.Merge);                       // 0 is not a bool, so the default (true) stays
        Assert.True(s.Keep);
        Assert.Equal(20, s.MaxPart);
        Assert.Equal("Chapter", s.LabelWord);
        Assert.True(s.FixTitle);

        Assert.Equal(2, RenameSettings.FromConfig(new JsonObject { ["max_part"] = 1 }).MaxPart);
        Assert.Equal(4, RenameSettings.FromConfig(new JsonObject { ["max_part"] = 4.5 }).MaxPart);
        Assert.Equal(4, RenameSettings.FromConfig(new JsonObject { ["max_part"] = true }).MaxPart);
        Assert.Equal("Issue", RenameSettings.FromConfig(new JsonObject { ["label_word"] = "Is/sue?" }).LabelWord);
    }

    [Fact]
    public void Options_round_trip_through_json()
    {
        var s = new RenameSettings { Dry = true, AutoCheck = true, Merge = false, Keep = true, MaxPart = 7, LabelWord = "Episode", FixTitle = true };
        var again = RenameSettings.FromConfig(s.ToJson());
        Assert.Equal(("Episode", 7, true, true, false, true, true), (again.LabelWord, again.MaxPart, again.Dry, again.AutoCheck, again.Merge, again.Keep, again.FixTitle));
        Assert.Equal(new[] { "dry", "merge", "keep", "max_part", "auto_check", "label_word", "fix_title" },
                     s.ToJson().Select(kv => kv.Key).ToArray());
    }

    // ---- sorting a run's messages into lists

    [Fact]
    public void Entries_get_their_folder_as_a_heading_once_per_list()
    {
        var results = new RenameResults();
        Assert.Empty(results.Apply(Msg(ReportKind.Folder, "Series A")));

        var first = results.Apply(Msg(ReportKind.Ok, "RENAMED  a  ->  b", "title: x  ->  y"));
        Assert.Equal(new[]
        {
            new LogLine("ok", "[Series A]", "head"), new LogLine("ok", "  RENAMED  a  ->  b", "ok"), new LogLine("ok", "      title: x  ->  y", "detail"),
        }, first);

        var second = results.Apply(Msg(ReportKind.Ok, "RENAMED  c  ->  d"));
        Assert.Equal(new[] { new LogLine("ok", "  RENAMED  c  ->  d", "ok") }, second);          // same folder: no new heading

        var problem = results.Apply(Msg(ReportKind.Problem, "Target already exists", "from: x"));
        Assert.Equal("[Series A]", problem[0].Text);                                              // every list has its own heading

        results.Apply(Msg(ReportKind.Folder, "Series B"));
        Assert.Equal("[Series B]", results.Apply(Msg(ReportKind.Ok, "x"))[0].Text);
    }

    [Fact]
    public void Counts_titles_and_progress_follow_the_messages()
    {
        var results = new RenameResults();
        results.Apply(Msg(ReportKind.Folder, "F"));
        results.Apply(Msg(ReportKind.Ok, "a"));
        results.Apply(Msg(ReportKind.Ok, "b"));
        results.Apply(Msg(ReportKind.Skipped, "c"));
        Assert.Empty(results.Apply(new ReportMessage(ReportKind.Progress, Array.Empty<string>(), 2, 5)));

        Assert.Equal((2, 0, 1), (results.Count("ok"), results.Count("problem"), results.Count("skipped")));
        Assert.Equal("OK  2", results.TabTitle("ok"));
        Assert.Equal("Problems  0", results.TabTitle("problem"));
        Assert.Equal("Skipped  1", results.TabTitle("skipped"));
        Assert.Equal("2 / 5 files", results.ProgressText());
        Assert.Equal(0, results.TabToShow());

        results.Apply(Msg(ReportKind.Problem, "bad"));
        Assert.Equal(1, results.TabToShow());                                                   // jump to Problems

        results.Reset();
        Assert.Equal(("", 0, null), (results.ProgressText(), results.Count("ok"), results.CurrentFolder));
    }

    // ---- status line

    private static RenameParams Run(bool merge = true, bool fixTitle = false) => new(@"E:\M", merge, false, 4, "Chapter", fixTitle);

    [Fact]
    public void Summary_texts()
    {
        var s = new RunStats { MergedGroups = 2, MergedFiles = 5, Renamed = 7, Titles = 3, Skipped = 1, Problems = 4 };
        Assert.Equal("Finished: 2 merged (5 files), 7 renamed, 1 skipped, 4 problems.", RenameText.Summary(s, false, Run(), 10));
        Assert.Equal("Preview: 7 renamed, 3 titles fixed, 1 skipped, 4 problems.", RenameText.Summary(s, true, Run(merge: false, fixTitle: true), 10));
        s.Cancelled = true;
        Assert.StartsWith("Cancelled: ", RenameText.Summary(s, false, Run(), 10));
        Assert.Equal("No .cbz files found in that folder.", RenameText.Summary(s, false, Run(), 0));
        Assert.Equal("Finished: 0 merged (0 files), 0 renamed, 0 skipped, 0 problems.", RenameText.Summary(null, false, Run(), 3));
    }

    [Fact]
    public void Only_a_finished_preview_that_would_change_something_can_be_applied()
    {
        Assert.True(RenameText.CanApplyPreview(new RunStats { Renamed = 1 }, true));
        Assert.True(RenameText.CanApplyPreview(new RunStats { MergedGroups = 1 }, true));
        Assert.True(RenameText.CanApplyPreview(new RunStats { Titles = 1 }, true));
        Assert.False(RenameText.CanApplyPreview(new RunStats { Skipped = 3, Problems = 2 }, true));    // nothing would change
        Assert.False(RenameText.CanApplyPreview(new RunStats { Renamed = 1 }, false));                 // a real run
        Assert.False(RenameText.CanApplyPreview(new RunStats { Renamed = 1, Cancelled = true }, true));
        Assert.False(RenameText.CanApplyPreview(null, true));
    }
}
