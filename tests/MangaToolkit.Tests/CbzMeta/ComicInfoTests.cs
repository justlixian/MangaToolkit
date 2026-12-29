using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using MangaToolkit.CbzMeta;

namespace MangaToolkit.Tests;

[Collection("StaticState")]
public sealed class ComicInfoTests : DataDirTest
{
    private const string Decl = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n";
    private const string Open = "<ComicInfo xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\"";

    private static KeyValuePair<string, string?> P(string k, string? v) => new(k, v);

    // ---- creating the XML

    [Fact]
    public void Xml_has_the_original_layout()
    {
        var xml = ComicInfo.CreateComicInfoXml(new[] { P("Series", "Berserk"), P("Format", "(none)"), P("Genre", "Dark Fantasy") });
        Assert.Equal($"{Decl}{Open}><Series>Berserk</Series><Format /><Genre>Dark Fantasy</Genre></ComicInfo>", xml);
    }

    [Fact]
    public void Empty_values_and_null_words_are_left_out()
    {
        var xml = ComicInfo.CreateComicInfoXml(new[]
        {
            P("A", ""), P("B", "  "), P("C", "None"), P("D", "null"), P("E", "[]"), P("F", "{}"), P("G", null), P("H", "0"),
            P("I", "  spaced  "), P("J", "(NONE)"),     // only the exact lower-case marker clears a tag
        });
        Assert.Equal($"{Decl}{Open}><H>0</H><I>spaced</I><J>(NONE)</J></ComicInfo>", xml);
    }

    [Fact]
    public void Text_is_escaped_and_the_result_is_well_formed()
    {
        var xml = ComicInfo.CreateComicInfoXml(new[] { P("Summary", "A & B <i>x</i> > \"q\" 日本語\nline2") });
        Assert.Contains("<Summary>A &amp; B &lt;i&gt;x&lt;/i&gt; &gt; \"q\" 日本語\nline2</Summary>", xml);
        Assert.Equal("A & B <i>x</i> > \"q\" 日本語\nline2", XDocument.Parse(xml).Root!.Element("Summary")!.Value);
    }

    [Fact]
    public void No_values_make_an_empty_root()
    {
        Assert.Equal($"{Decl}{Open} />", ComicInfo.CreateComicInfoXml(new Metadata()));
    }

    // ---- merging

    private static string Merge(string? old, string fresh) =>
        ComicInfo.MergeComicInfo(old is null ? null : Encoding.UTF8.GetBytes(old), fresh);

    private static List<string> Tags(string xml) =>
        XDocument.Parse(xml).Root!.Elements().Select(e => $"{e.Name.LocalName}={e.Value}").ToList();

    [Fact]
    public void Without_an_existing_file_the_new_xml_is_used_minus_empty_format_and_age_rating()
    {
        var fresh = ComicInfo.CreateComicInfoXml(new[] { P("Series", "S"), P("Format", "(none)"), P("AgeRating", "(none)"), P("Genre", "(none)") });
        var merged = Merge(null, fresh);
        Assert.DoesNotContain("<Format />", merged);
        Assert.DoesNotContain("<AgeRating />", merged);
        Assert.Contains("<Genre />", merged);                   // only those two are special-cased, like the original
    }

    [Fact]
    public void New_tags_replace_old_ones_and_unlisted_tags_survive()
    {
        var old = "<ComicInfo><Series>Old</Series><Genre>G</Genre><Web>w</Web></ComicInfo>";
        var fresh = ComicInfo.CreateComicInfoXml(new[] { P("Series", "New"), P("Writer", "Me"), P("Web", "(none)") });

        Assert.Equal(new[] { "Genre=G", "Series=New", "Writer=Me" }, Tags(Merge(old, fresh)));   // an empty tag removes the old one
    }

    [Fact]
    public void An_unreadable_old_file_is_replaced_by_the_new_xml()
    {
        var fresh = ComicInfo.CreateComicInfoXml(new[] { P("Series", "S") });
        Assert.Equal(fresh, Merge("not xml at all <<", fresh));
    }

    [Fact]
    public void Merging_keeps_namespace_declarations_and_content_of_the_old_file()
    {
        var old = "<?xml version=\"1.0\"?>\n<ComicInfo xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">\n  <Volume>3</Volume>\n</ComicInfo>";
        var merged = Merge(old, ComicInfo.CreateComicInfoXml(new[] { P("Series", "S") }));
        Assert.Equal(new[] { "Volume=3", "Series=S" }, Tags(merged));
        Assert.Contains("xmlns:xsi=", merged);
    }

    // ---- writing into archives

    private string MakeCbz(string name, IDictionary<string, string>? extra = null) => Cbz.Make(Dir.File(name), extra: extra);

    private static string Xml(params (string Key, string Value)[] tags) =>
        ComicInfo.CreateComicInfoXml(tags.Select(t => P(t.Key, t.Value)));

    [Fact]
    public void Inserting_into_a_file_without_comicinfo_adds_it_and_keeps_every_page_untouched()
    {
        var cbz = MakeCbz("a.cbz");
        var page = Cbz.Read(cbz, "002.jpg");

        ComicInfo.InsertComicInfoIntoCbz(cbz, Xml(("Series", "Berserk")));

        Assert.Equal(new[] { "001.jpg", "002.jpg", "ComicInfo.xml" }, Cbz.Names(cbz));
        Assert.Equal(new[] { "Series=Berserk" }, Tags(Encoding.UTF8.GetString(Cbz.Read(cbz, "ComicInfo.xml"))));
        Assert.Equal(page, Cbz.Read(cbz, "002.jpg"));
        Assert.Empty(Dir.Leftovers());
    }

    [Fact]
    public void Inserting_into_a_file_with_comicinfo_merges_and_keeps_the_other_entries()
    {
        var cbz = MakeCbz("a.cbz", new Dictionary<string, string> { ["ComicInfo.xml"] = "<ComicInfo><Series>Old</Series><Genre>G</Genre></ComicInfo>" });
        var page = Cbz.Read(cbz, "001.jpg");

        ComicInfo.InsertComicInfoIntoCbz(cbz, Xml(("Series", "New")));

        Assert.Equal(new[] { "001.jpg", "002.jpg", "ComicInfo.xml" }, Cbz.Names(cbz).Order().ToArray());
        Assert.Equal(new[] { "Genre=G", "Series=New" }, Tags(Encoding.UTF8.GetString(Cbz.Read(cbz, "ComicInfo.xml"))));
        Assert.Equal(page, Cbz.Read(cbz, "001.jpg"));
        Assert.Empty(Dir.Leftovers());
    }

    [Fact]
    public void A_failed_insert_leaves_the_file_alone_and_keeps_the_undo_log_clean()
    {
        var cbz = MakeCbz("a.cbz");
        var before = File.ReadAllBytes(cbz);
        SafeZip.MoveOver = (_, _) => throw new IOException("disk error");

        Assert.Throws<IOException>(() => ComicInfo.InsertComicInfoIntoCbz(cbz, Xml(("Series", "S"))));

        Assert.Equal(before, File.ReadAllBytes(cbz));
        Assert.Empty(Dir.Leftovers());
        Assert.Empty(ComicInfo.UndoSnapshot());                // nothing was written, so nothing to undo
        Assert.False(File.Exists(ComicInfo.UndoPath));
        Assert.Contains("Failed to insert metadata into", File.ReadAllText(Log.LogFile));
    }

    [Fact]
    public void Broken_new_xml_is_caught_before_anything_is_swapped_in()
    {
        var cbz = MakeCbz("a.cbz");
        var before = File.ReadAllBytes(cbz);
        var bad = ComicInfo.CreateComicInfoXml(new[] { P("Series", "bad \u0001 char") });

        Assert.ThrowsAny<Exception>(() => ComicInfo.InsertComicInfoIntoCbz(cbz, bad));

        Assert.Equal(before, File.ReadAllBytes(cbz));
        Assert.Empty(Dir.Leftovers());
    }

    [Fact]
    public void An_insert_records_what_to_undo()
    {
        var cbz = MakeCbz("a.cbz");

        ComicInfo.InsertComicInfoIntoCbz(cbz, Xml(("Series", "First")));
        Assert.Null(ComicInfo.UndoSnapshot()[Path.GetFullPath(cbz)]);            // it had no ComicInfo before

        var first = Encoding.UTF8.GetString(Cbz.Read(cbz, "ComicInfo.xml"));
        ComicInfo.ClearUndoLog();
        ComicInfo.InsertComicInfoIntoCbz(cbz, Xml(("Series", "Second")));
        Assert.Equal(first, ComicInfo.UndoSnapshot()[Path.GetFullPath(cbz)]);    // ... and now it had "First"

        var onDisk = (JsonObject)Settings.LoadJson(ComicInfo.UndoPath)!;
        Assert.Equal(first, (string?)onDisk[Path.GetFullPath(cbz)]);
    }

    [Fact]
    public void Undo_text_round_trips_the_old_bytes_exactly()
    {
        var oldBytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("<ComicInfo><Series>日本語</Series></ComicInfo>")).ToArray();
        var cbz = Cbz.Make(Dir.File("a.cbz"));
        ComicInfo.WriteComicInfo(cbz, oldBytes);
        ComicInfo.ClearUndoLog();

        ComicInfo.InsertComicInfoIntoCbz(cbz, Xml(("Series", "New")));

        var remembered = ComicInfo.UndoSnapshot()[Path.GetFullPath(cbz)]!;
        Assert.Equal(oldBytes, Encoding.Latin1.GetBytes(remembered));            // how "Undo last write" restores it
    }

    [Fact]
    public void WriteComicInfo_replaces_or_removes_the_entry()
    {
        var cbz = MakeCbz("a.cbz", new Dictionary<string, string> { ["ComicInfo.xml"] = "<ComicInfo/>" });

        ComicInfo.WriteComicInfo(cbz, Encoding.UTF8.GetBytes("<ComicInfo><Series>X</Series></ComicInfo>"));
        Assert.Equal(new[] { "Series=X" }, Tags(Encoding.UTF8.GetString(Cbz.Read(cbz, "ComicInfo.xml"))));

        ComicInfo.WriteComicInfo(cbz, null);
        Assert.Equal(new[] { "001.jpg", "002.jpg" }, Cbz.Names(cbz));
        Assert.Null(ComicInfo.ReadComicInfo(cbz));
        Assert.Empty(Dir.Leftovers());
    }

    [Fact]
    public void Backup_before_write_keeps_a_copy_of_the_original()
    {
        var cbz = MakeCbz("a.cbz");
        var before = File.ReadAllBytes(cbz);
        ComicInfo.BackupBeforeWrite = true;

        ComicInfo.InsertComicInfoIntoCbz(cbz, Xml(("Series", "S")));

        Assert.Equal(before, File.ReadAllBytes(cbz + ".bak"));
        Assert.Contains("ComicInfo.xml", Cbz.Names(cbz));
    }

    [Fact]
    public void Pages_are_counted_without_macos_junk_and_non_images()
    {
        var cbz = Cbz.Make(Dir.File("a.cbz"), new[] { "1.jpg", "2.PNG", "__MACOSX/1.jpg", "notes.txt", "3.webp", "dir/" },
                           new Dictionary<string, string> { ["ComicInfo.xml"] = "<ComicInfo/>" });
        Assert.Equal(3, ComicInfo.CountPagesInCbz(cbz));
        Assert.Equal(0, ComicInfo.CountPagesInCbz(Dir.File("missing.cbz")));
        Assert.Contains("Error counting pages", File.ReadAllText(Log.LogFile));
    }

    // ---- AniList

    [Theory]
    [InlineData("Editor", "Editor")]
    [InlineData(" EDITORIAL ", "Editor")]
    [InlineData("Editing (English)", "Editor")]
    [InlineData("Lettering (English)", "Letterer")]
    [InlineData("Touch-up Art & Lettering", "Letterer")]
    [InlineData("Translation", "Translator")]
    [InlineData("Translator (English)", "Translator")]
    [InlineData("Story & Art", null)]
    [InlineData("Original Creator", null)]
    public void Staff_roles_map_to_comicinfo_fields(string role, string? field)
    {
        Assert.Equal(field, ComicInfo.AnilistCreditField(role));
    }

    private static string Edges(params (string Role, string? Name)[] staff) =>
        new JsonObject
        {
            ["data"] = new JsonObject
            {
                ["Media"] = new JsonObject
                {
                    ["staff"] = new JsonObject
                    {
                        ["edges"] = new JsonArray(staff.Select(s => (JsonNode)new JsonObject
                        {
                            ["role"] = s.Role,
                            ["node"] = new JsonObject { ["name"] = new JsonObject { ["full"] = s.Name } },
                        }).ToArray()),
                    },
                },
            },
        }.ToJsonString();

    [Fact]
    public void Credits_come_from_the_anilist_link_and_are_cached()
    {
        var bodies = new List<string>();
        var fake = new FakeHttp(req =>
        {
            bodies.Add(req.Content!.ReadAsStringAsync().Result);
            return FakeHttp.Json(Edges(("Editing (English)", "Ed One"), ("Editor", "Ed Two"), ("Lettering (English)", "Let"),
                                       ("Editor", "Ed One"), ("Story & Art", "Author"), ("Translation", null)));
        });
        ComicInfo.Http = new HttpClient(fake);

        var credits = ComicInfo.FetchAnilistCredits("https://x.example, https://anilist.co/manga/30002/Berserk");

        Assert.Equal(new Dictionary<string, string> { ["Editor"] = "Ed One, Ed Two", ["Letterer"] = "Let" }, credits);
        Assert.Single(fake.Requests);
        Assert.Equal("https://graphql.anilist.co/", fake.Requests[0]);
        Assert.Contains("\"id\":30002", bodies[0]);

        ComicInfo.FetchAnilistCredits("anilist.co/manga/30002");               // same id: no second request
        Assert.Single(fake.Requests);
    }

    [Fact]
    public void No_link_or_a_failed_lookup_gives_no_credits_and_is_not_cached()
    {
        var fake = new FakeHttp(_ => FakeHttp.Status(HttpStatusCode.InternalServerError));
        ComicInfo.Http = new HttpClient(fake);

        Assert.Empty(ComicInfo.FetchAnilistCredits("https://example.com"));
        Assert.Empty(ComicInfo.FetchAnilistCredits(null));
        Assert.Empty(fake.Requests);

        Assert.Empty(ComicInfo.FetchAnilistCredits("https://anilist.co/manga/1"));
        Assert.Contains("AniList credits lookup failed for 1", File.ReadAllText(Log.LogFile));

        ComicInfo.Http = new HttpClient(new FakeHttp(_ => FakeHttp.Json("""{"data":{"Media":null}}""")));
        Assert.Empty(ComicInfo.FetchAnilistCredits("https://anilist.co/manga/1"));    // the failure was not cached
    }

    [Fact]
    public void The_log_lines_have_the_original_format()
    {
        Log.Info("hello");
        Log.Warning("careful");
        var lines = File.ReadAllLines(Log.LogFile);
        Assert.Matches(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d,\d{3} INFO:hello$", lines[0]);
        Assert.Matches(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d,\d{3} WARNING:careful$", lines[1]);
    }
}
