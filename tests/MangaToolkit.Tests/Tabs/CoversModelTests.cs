using System.Text.Json.Nodes;
using MangaToolkit.Tabs;

namespace MangaToolkit.Tests;

[Collection("StaticState")]
public sealed class CoversModelTests : DataDirTest
{
    public CoversModelTests() => Theme.Set("light");

    private static ScanRow Row(string name, string status, string? id = null, string title = "", string note = "", params string[] cands) =>
        new(name, status, id, title, cands.Select(c => new Candidate(c, "Title " + c)).ToList(), note);

    // ---- options

    [Fact]
    public void Options_are_read_and_written_like_the_original()
    {
        var s = CoversSettings.FromConfig(new JsonObject());
        Assert.Equal(("ja", "ja, en"), (s.Lang, s.LangCustom));
        Assert.Equal("all", CoversSettings.FromConfig(new JsonObject { ["lang"] = "all" }).Lang);
        Assert.Equal("custom", CoversSettings.FromConfig(new JsonObject { ["lang"] = "custom", ["lang_custom"] = "fr" }).Lang);
        Assert.Equal("ja", CoversSettings.FromConfig(new JsonObject { ["lang"] = "klingon" }).Lang);
        Assert.Equal("12", CoversSettings.FromConfig(new JsonObject { ["lang_custom"] = 12 }).LangCustom);
        Assert.Equal(new[] { "lang", "lang_custom" }, new CoversSettings().ToJson().Select(kv => kv.Key).ToArray());
    }

    [Fact]
    public void Language_choice_becomes_a_list_of_codes()
    {
        Assert.Equal(new[] { "ja" }, CoversSettings.ResolveLocales("ja", "ignored", out var e1));
        Assert.Null(e1);
        Assert.Null(CoversSettings.ResolveLocales("all", "", out var e2));
        Assert.Null(e2);                                                                      // null codes, no error: every language
        Assert.Equal(new[] { "ja", "en", "zh-hk" }, CoversSettings.ResolveLocales("custom", "JA, en zh-hk", out var e3));
        Assert.Null(e3);

        Assert.Null(CoversSettings.ResolveLocales("custom", "ja, xx1, y", out var bad));
        Assert.Equal("Not a language code: xx1, y", bad);
        Assert.Null(CoversSettings.ResolveLocales("custom", "  ", out var none));
        Assert.Equal("Type at least one code, or press Supported languages.", none);
    }

    // ---- rows

    [Fact]
    public void Rows_show_their_status_match_text_and_tint()
    {
        var uncertain = new CoverRow("A", "uncertain", null, "", new[] { new Candidate("1", "x"), new Candidate("2", "y") }, "close matches only");
        Assert.Equal("Uncertain", uncertain.StatusLabel);
        Assert.Equal("close matches only  -  2 candidate(s), right-click to fix", uncertain.MatchText);
        Assert.Equal(Theme.Blend("#FAFAFA", Theme.Colors["WARN"], .16), uncertain.TintHex);
        Assert.False(uncertain.Checked);
        Assert.False(uncertain.HasId);

        var noNote = new CoverRow("B", "notfound", null, "", new[] { new Candidate("1", "x") }, "");
        Assert.Equal("1 candidate(s), right-click to fix", noNote.MatchText);
        Assert.Equal(Theme.Blend("#FAFAFA", Theme.Colors["ERROR"], .16), noNote.TintHex);

        var matched = new CoverRow("C", "matched", "id", "Berserk", Array.Empty<Candidate>(), "");
        Assert.Equal("Berserk", matched.MatchText);
        Assert.Null(matched.TintHex);
        Assert.True(matched.Checked);                                    // matched and saved rows start ticked
        Assert.Equal("Matched (saved)", new CoverRow("D", "saved", "i", "t", Array.Empty<Candidate>(), "").StatusLabel);

        var failed = new CoverRow("E", "notfound", null, "", Array.Empty<Candidate>(), "search failed (network)");
        Assert.Equal("search failed (network)", failed.MatchText);
        Assert.Equal("Not found", failed.StatusLabel);
    }

    [Fact]
    public void Tints_follow_the_theme()
    {
        var row = new CoverRow("A", "uncertain", null, "", Array.Empty<Candidate>(), "");
        var light = row.TintHex;
        Theme.Set("dark");
        Assert.NotEqual(light, row.TintHex);
        Assert.Equal(Theme.Blend("#121212", Theme.Colors["WARN"], .16), row.TintHex);
        Theme.Set("light");
    }

    [Fact]
    public void A_row_announces_changes_to_a_bound_list()
    {
        var row = new CoverRow("A", "matched", "id", "t", Array.Empty<Candidate>(), "");
        var changed = new List<string?>();
        row.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        row.Checked = false;
        row.Checked = false;                                           // no change, no event
        row.Refresh();
        Assert.Equal(new string?[] { "Checked", null }, changed);
    }

    // ---- scanning

    [Fact]
    public void Scan_rows_remember_good_matches_and_undecided_folders_and_end_up_sorted_and_saved()
    {
        var model = new CoversModel();
        model.AddScanRow(Row("zeta", "matched", "id-z", "Zeta"));
        model.AddScanRow(Row("Alpha", "saved", "id-a", "Alpha"));
        model.AddScanRow(Row("mid", "uncertain", note: "several exact matches", cands: new[] { "c1", "c2" }));
        model.AddScanRow(Row("lost", "notfound"));
        model.AddScanRow(Row("flaky", "notfound", note: "search failed (network)"));        // a failed search is not remembered

        Assert.Equal(new[] { "zeta" }, model.Matches.Keys.ToArray());                      // "saved" rows were already known
        Assert.Equal(new[] { "mid", "lost" }, model.Unresolved.Keys.ToArray());
        Assert.False(File.Exists(Settings.MatchesFile));                                    // nothing written until the scan ends

        model.CompleteScan();

        Assert.Equal(new[] { "flaky", "lost", "mid", "zeta", "Alpha" }.OrderBy(n => n).Count(), model.Rows.Count);
        Assert.Equal(new[] { "mid", "flaky", "lost", "zeta", "Alpha" }, model.Rows.Select(r => r.Name).ToArray());   // uncertain, not found, matched, saved

        var matches = (JsonObject)Settings.LoadJson(Settings.MatchesFile)!;
        Assert.Equal("id-z", (string?)matches["zeta"]!["id"]);
        var unresolved = (JsonObject)Settings.LoadJson(Settings.UnresolvedFile)!;
        Assert.Equal("uncertain", (string?)unresolved["mid"]!["status"]);
        Assert.Equal("c2", (string?)unresolved["mid"]!["cands"]![1]![0]);
        Assert.Equal("several exact matches", (string?)unresolved["mid"]!["note"]);
    }

    [Fact]
    public void A_match_found_later_clears_the_undecided_entry()
    {
        File.WriteAllText(Settings.UnresolvedFile, """{"X": {"status": "notfound", "cands": [], "note": ""}}""");
        var model = new CoversModel();
        Assert.Contains("X", model.Unresolved.Keys);
        model.AddScanRow(Row("X", "matched", "id", "X title"));
        Assert.DoesNotContain("X", model.Unresolved.Keys);
    }

    [Fact]
    public void Saved_files_from_the_original_app_are_read()
    {
        File.WriteAllText(Settings.MatchesFile, """{"One Piece": {"id": "abc", "title": "One Piece"}, "bad": 5, "no id": {"title": "x"}}""");
        File.WriteAllText(Settings.UnresolvedFile,
            """{"Mystery": {"status": "uncertain", "cands": [["id1", "First"], ["id2", "Second"]], "note": "close matches only"}}""");

        var model = new CoversModel();

        Assert.Equal(new[] { "One Piece" }, model.Matches.Keys.ToArray());
        Assert.Equal(new SavedMatch("abc", "One Piece"), model.Matches["One Piece"]);
        var cached = model.Unresolved["Mystery"];
        Assert.Equal(("uncertain", "close matches only"), (cached.Status, cached.Note));
        Assert.Equal(new[] { new Candidate("id1", "First"), new Candidate("id2", "Second") }, cached.Candidates.ToArray());
    }

    // ---- reviewing

    private CoversModel Review()
    {
        var model = new CoversModel();
        model.AddScanRow(Row("A", "matched", "id-a", "A"));
        model.AddScanRow(Row("B", "uncertain", note: "x", cands: new[] { "c" }));
        model.AddScanRow(Row("C", "saved", "id-c", "C"));
        model.AddScanRow(Row("D", "notfound"));
        return model;
    }

    [Fact]
    public void Summary_counts_what_is_matched_uncertain_missing_and_ticked()
    {
        var model = Review();
        Assert.Equal("2 matched  \u00b7  1 uncertain  \u00b7  1 not found  \u00b7  2 ticked", model.Summary());
        Assert.True(model.CanDownload);
    }

    [Fact]
    public void Ticking_works_only_for_rows_with_a_match()
    {
        var model = Review();
        model.Toggle("A");
        Assert.False(model.Find("A")!.Checked);
        model.Toggle("B");                                              // no match: nothing happens
        Assert.False(model.Find("B")!.Checked);

        model.SetAll(true);
        Assert.Equal(new[] { true, false, true, false }, model.Rows.Select(r => r.Checked).ToArray());
        model.SetAll(false);
        Assert.False(model.CanDownload);
        Assert.Equal(0, model.TickedCount);
    }

    [Fact]
    public void Fixing_a_match_saves_it_and_clears_the_undecided_entry()
    {
        var model = Review();
        model.Unresolved["B"] = new CachedResult("uncertain", Array.Empty<Candidate>(), "");

        model.SetMatch("B", "new-id", "New Title");

        var row = model.Find("B")!;
        Assert.Equal(("saved", "new-id", "New Title", "", true), (row.Status, row.Id, row.Title, row.Note, row.Checked));
        Assert.Equal(new SavedMatch("new-id", "New Title"), model.Matches["B"]);
        Assert.DoesNotContain("B", model.Unresolved.Keys);
        Assert.Equal("new-id", (string?)((JsonObject)Settings.LoadJson(Settings.MatchesFile)!)["B"]!["id"]);
        Assert.Equal("New Title", row.MatchText);
    }

    [Fact]
    public void Forgetting_a_match_unticks_the_row_and_removes_the_saved_entry()
    {
        var model = Review();
        model.SetMatch("A", "id-a", "A");
        model.Forget("A");

        var row = model.Find("A")!;
        Assert.Equal(("unmatched", false, false), (row.Status, row.Checked, row.HasId));
        Assert.Equal("Not matched", row.StatusLabel);
        Assert.Equal("saved match cleared (scan again, or right-click > Fix match)", row.MatchText);
        Assert.DoesNotContain("A", model.Matches.Keys);
        Assert.DoesNotContain("A", ((JsonObject)Settings.LoadJson(Settings.MatchesFile)!).Select(kv => kv.Key));
    }

    [Fact]
    public void The_download_list_has_one_job_per_ticked_folder()
    {
        var model = Review();
        model.Toggle("C");
        Assert.Equal(new[] { ("A", Path.Combine("root", "A"), "id-a") }, model.Jobs("root").ToArray());
        Assert.Equal(new[] { "id-a" }, model.TickedMangaIds().ToArray());
    }

    [Fact]
    public void Clearing_forgets_the_rows_but_not_the_saved_matches()
    {
        var model = Review();
        model.CompleteScan();
        model.Clear();
        Assert.Empty(model.Rows);
        Assert.Null(model.Find("A"));
        Assert.Contains("A", model.Matches.Keys);
    }

    [Fact]
    public void Result_rows_are_tinted_only_when_something_failed()
    {
        Assert.Null(new CoverResultRow("A", 3, 1, 0).TintHex);
        Assert.Equal(Theme.Blend("#FAFAFA", Theme.Colors["ERROR"], .14), new CoverResultRow("B", 0, 0, 2).TintHex);
    }

    // ---- languages

    [Fact]
    public void The_language_list_has_every_language_then_custom_codes_all_correctly_ticked()
    {
        var rows = LanguageChoices.Build(new[] { "ja", "xx", "en" });
        Assert.Equal(MangaDex.Languages.Count + 1, rows.Count);
        Assert.Equal(("ja", "Japanese", true), (rows[0].Code, rows[0].Language, rows[0].Checked));
        Assert.False(rows.Single(r => r.Code == "ko").Checked);
        Assert.Equal(("xx", "xx", true), (rows[^1].Code, rows[^1].Language, rows[^1].Checked));
        Assert.Equal(new[] { "ja", "en", "xx" }, LanguageChoices.Selected(rows).ToArray());
    }

    [Fact]
    public void Availability_sorts_the_languages_by_manga_then_covers()
    {
        var rows = LanguageChoices.Build(new[] { "ja" });
        var counts = new Dictionary<string, (int Covers, int Manga)>
        {
            ["en"] = (5, 2), ["ja"] = (30, 3), ["unknown"] = (1, 1), ["xx"] = (2, 2), ["ko"] = (9, 2),
        };

        var (sorted, found) = LanguageChoices.ApplyCounts(rows, counts);

        Assert.Equal(new[] { "ja", "ko", "en", "xx" }, sorted.Take(4).Select(r => r.Code).ToArray());   // 3 manga; then 2 manga by covers 9 / 5 / 2
        Assert.Equal(sorted.Count, MangaDex.Languages.Count + 1);                                         // "xx" was added, "unknown" was not
        Assert.Equal(4, found);                                                                           // unknown doesn't count
        Assert.Equal("30 cover(s) in 3 manga", sorted[0].Available);
        Assert.Equal("none", sorted.Last(r => r.Code != "xx").Available);
        Assert.False(sorted.Single(r => r.Code == "xx").Checked);                                        // new codes start unticked
    }
}
