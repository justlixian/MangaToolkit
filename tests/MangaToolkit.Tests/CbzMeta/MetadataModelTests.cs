using System.Text;
using System.Text.Json.Nodes;
using MangaToolkit.CbzMeta;

namespace MangaToolkit.Tests;

/// <summary>The Metadata screen's rules.</summary>
[Collection("StaticState")]
public sealed class MetadataModelTests : DataDirTest
{
    private static MetadataModel Model(bool individual = false, params string[] names)
    {
        var model = new MetadataModel(new MetadataSettings { Individual = individual });
        model.Load(names.Select(n => Path.Combine("lib", n)));
        return model;
    }

    private static string At(string name) => Path.Combine("lib", name);

    private static Metadata Meta(params (string Key, string Value)[] pairs) =>
        new(pairs.Select(p => new KeyValuePair<string, string>(p.Key, p.Value)));

    [Fact]
    public void Settings_fall_back_to_the_old_file_and_are_clamped()
    {
        var legacy = new JsonObject { ["backup"] = true, ["threads"] = 99, ["folder_name"] = "yes" };
        var s = MetadataSettings.Load(new JsonObject { ["md_mode"] = "individual" }, legacy);
        Assert.True(s.Backup);
        Assert.True(s.UseFolderName);                       // wrong type: the default stays
        Assert.Equal(16, s.Threads);
        Assert.True(s.Individual);
        Assert.Equal("individual", (string?)s.ToJson()["md_mode"]);
    }

    [Fact]
    public void Files_are_found_recursively_and_sorted_naturally()
    {
        Directory.CreateDirectory(Dir.File("a/b"));
        foreach (var n in new[] { "a/c10.cbz", "a/b/c2.CBZ", "a/note.txt" }) File.WriteAllText(Dir.File(n), "");
        var (found, skipped) = MetadataModel.CollectCbz(new[] { Dir.File("a"), Dir.File("a/note.txt") });
        Assert.Equal(2, found.Count);
        Assert.Single(skipped);

        var model = Model(false, "c10.cbz", "c2.cbz");
        Assert.Equal(At("c2.cbz"), model.Current);
        Assert.Equal("lib/c2.cbz", model.DisplayName(At("c2.cbz")));
    }

    [Fact]
    public void Edits_go_to_one_file_or_all_with_bulk_edit()
    {
        var model = Model(false, "1.cbz", "2.cbz");
        model.Edit("Series", "A");
        Assert.Equal("", model.Values[At("2.cbz")].Get("Series"));
        model.Bulk = true;
        model.Originals[At("2.cbz")]["Title"] = "Two";
        model.CopyField("Title");                           // each file copies its own original
        Assert.Equal("", model.Values[At("1.cbz")].Get("Title"));
        Assert.Equal("Two", model.Values[At("2.cbz")].Get("Title"));
        model.ClearField("Series");
        Assert.Equal("", model.Values[At("1.cbz")].Get("Series"));
    }

    [Fact]
    public void Originals_from_an_older_load_are_ignored()
    {
        var model = Model(false, "1.cbz");
        var old = model.Generation;
        model.Load(new[] { At("1.cbz") });
        Assert.False(model.SetOriginal(old, At("1.cbz"), Meta(("Series", "old"))));
        Assert.True(model.SetOriginal(model.Generation, At("1.cbz"), Meta(("Series", "new"))));
        Assert.Equal("new", model.Originals[At("1.cbz")].Get("Series"));
    }

    [Fact]
    public void The_original_is_read_from_comicinfo()
    {
        var path = Cbz.Make(Dir.File("a.cbz"), extra: new Dictionary<string, string>
        {
            ["ComicInfo.xml"] = "<ComicInfo><Series> Berserk </Series><Title/><Other>x</Other></ComicInfo>",
        });
        var found = new MetadataModel(new MetadataSettings()).ReadOriginal(path);
        Assert.Equal("Berserk", found.Get("Series"));
        Assert.Single(found);
        Assert.Empty(new MetadataModel(new MetadataSettings()).ReadOriginal(Cbz.Make(Dir.File("b.cbz"))));
    }

    [Fact]
    public void Each_title_is_searched_once_and_problems_are_reported()
    {
        var calls = 0;
        var files = new (string, string?)[] { (At("1.cbz"), "Berserk"), (At("2.cbz"), "Berserk"), (At("3.cbz"), "x"), (At("4.cbz"), "Nothing") };
        var result = MetadataModel.SearchEach(files, t =>
        {
            calls++;
            return t == "Berserk" ? new List<Metadata> { Meta(("Series", "Berserk")) } : new();
        });
        Assert.Equal(2, calls);
        var model = Model(true, "1.cbz", "2.cbz", "3.cbz", "4.cbz");
        var lines = model.ApplyIndividual(result);
        Assert.Equal("Fetched metadata for 2/4 files.", lines[0]);
        Assert.Contains("  - 3.cbz", lines);
        Assert.Contains("  - 4.cbz", lines);
        Assert.Equal("Berserk", model.Values[At("2.cbz")].Get("Series"));
        Assert.StartsWith("\u2713 ", model.DisplayName(At("2.cbz")));
        Assert.Equal(0, model.ShowOptionsForCurrent());
    }

    [Fact]
    public void A_picked_match_goes_to_files_with_the_same_title_only()
    {
        var model = Model(true, "1.cbz", "2.cbz", "3.cbz");
        var options = new List<Metadata> { Meta(("Series", "A")), Meta(("Series", "B")) };
        var other = new List<Metadata> { Meta(("Series", "C")) };
        model.ApplyIndividual(new(new()
        {
            [At("1.cbz")] = new(options, "a"), [At("2.cbz")] = new(options, "a"), [At("3.cbz")] = new(other, "c"),
        }, new(), new()));
        model.ApplyOption(1, options[1]);
        Assert.Equal("B", model.Values[At("2.cbz")].Get("Series"));
        Assert.Equal("C", model.Values[At("3.cbz")].Get("Series"));
    }

    [Fact]
    public void A_picked_match_goes_to_every_file_in_batch_mode_and_fills_the_volume()
    {
        var model = Model(false, "A v01.cbz", "A v02.cbz");
        model.ApplyOption(0, Meta(("Series", "A")));
        Assert.Equal("A", model.Values[At("A v02.cbz")].Get("Series"));
        Assert.NotEqual(model.Values[At("A v01.cbz")].Get("Volume"), model.Values[At("A v02.cbz")].Get("Volume"));
    }

    [Fact]
    public void Web_ids_group_the_files_and_refresh_them()
    {
        var model = Model(false, "1.cbz", "2.cbz", "3.cbz");
        model.Values[At("1.cbz")]["Web"] = "https://mangabaka.org/12";
        model.Originals[At("2.cbz")]["Web"] = "https://mangabaka.dev/manga/12";
        model.Values[At("3.cbz")]["Web"] = "https://mangabaka.org/99";
        var byId = model.GroupByWebId();
        Assert.Equal(2, byId["12"].Count);
        var (updated, failed) = model.ApplyRefresh(byId, new Dictionary<string, Metadata?> { ["12"] = Meta(("Series", "S")) });
        Assert.Equal(2, updated);
        Assert.Equal("99", Assert.Single(failed));
    }

    [Fact]
    public void Series_to_save_and_apply()
    {
        var model = Model(true, "1.cbz", "2.cbz");
        model.Values[At("1.cbz")]["Series"] = "Same";
        model.Values[At("2.cbz")]["Series"] = "Same";
        Assert.Single(model.SeriesToSave(""));

        model.ApplySaved(Meta(("Series", "Saved")), toAll: false);
        Assert.Equal("Saved", model.Values[At("1.cbz")].Get("Series"));
        Assert.Equal("Same", model.Values[At("2.cbz")].Get("Series"));
    }

    [Fact]
    public void Writing_drops_empty_fields_joins_links_and_counts_pages()
    {
        var path = Cbz.Make(Dir.File("a.cbz"));
        var model = new MetadataModel(new MetadataSettings());
        model.Load(new[] { path });
        model.Edit("Web", "https://a.example\nhttps://b.example,\n https://c.example");
        var prepared = model.PrepareWrite();
        Assert.Equal("https://a.example, https://b.example, https://c.example", prepared[0].Meta.Get("Web"));
        Assert.Single(prepared[0].Meta);

        var result = MetadataModel.WriteAll(prepared, 2, CancellationToken.None);
        Assert.Equal(1, result.Ok);
        Assert.False(result.Cancelled);
        var xml = Encoding.UTF8.GetString(Cbz.Read(path, "ComicInfo.xml"));
        Assert.Contains("<PageCount>2</PageCount>", xml);

        var log = MetadataModel.LoadUndoLog();
        var (file, old) = Assert.Single(log);
        MetadataModel.Restore(file, old);
        Assert.DoesNotContain("ComicInfo.xml", Cbz.Names(path));
    }

    [Fact]
    public void A_cancelled_write_touches_nothing_and_a_bad_file_is_reported()
    {
        var path = Cbz.Make(Dir.File("a.cbz"));
        var files = new List<(string, Metadata)> { (path, Meta(("Series", "S"))) };
        var cancelled = MetadataModel.WriteAll(files, 1, new CancellationToken(true));
        Assert.True(cancelled.Cancelled);
        Assert.DoesNotContain("ComicInfo.xml", Cbz.Names(path));

        File.WriteAllText(Dir.File("bad.cbz"), "not a zip");
        var bad = MetadataModel.WriteAll(new List<(string, Metadata)> { (Dir.File("bad.cbz"), Meta(("Series", "S"))) }, 1, CancellationToken.None);
        Assert.Equal(0, bad.Ok);
        Assert.StartsWith("bad.cbz: ", Assert.Single(bad.Errors));
    }

    [Fact]
    public void Imported_xml_keeps_or_drops_the_per_file_fields()
    {
        const string xml = "<ComicInfo><Series>S</Series><Title>T</Title><Number>1</Number><PageCount>9</PageCount><Empty/><Pages><Page/></Pages></ComicInfo>";
        static Stream Of(string s) => new MemoryStream(Encoding.UTF8.GetBytes(s));
        var keep = MetadataModel.ImportXml(Of(xml), copyFileFields: false);
        Assert.Equal("<ComicInfo><Series>S</Series></ComicInfo>", keep);
        var copy = MetadataModel.ImportXml(Of(xml), copyFileFields: true);
        Assert.Equal("<ComicInfo><Series>S</Series><Title>T</Title><Number>1</Number></ComicInfo>", copy);
        Assert.Throws<InvalidDataException>(() => MetadataModel.ImportXml(Of("<Other/>"), false));
    }
}
