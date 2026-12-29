using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using MangaToolkit.CbzMeta;

namespace MangaToolkit.Tests;

/// <summary>The local Mangabaka dump. Expected values were checked against the original Python.</summary>
[Collection("StaticState")]
public sealed class DumpTests : DataDirTest
{
    // ---- text helpers

    [Theory]
    [InlineData("Ōkami-san", "okami san")]                              // accents go, hyphens become spaces
    [InlineData("Café ‘Test’ – Dash — Em", "cafe 'test' dash em")]       // curly quotes straighten, dashes become spaces
    [InlineData("Thaiสวัสดี", "thaiสวสด")]                               // combining vowel marks go
    [InlineData("ｆｕｌｌ ｗｉｄｔｈ", "full width")]
    [InlineData("Ⅻ½²", "xii122")]
    [InlineData("A_B-C", "a_b c")]
    [InlineData("!?.:;'\"~@#", "!?.:;'")]
    [InlineData("tab\tspace   x", "tab space x")]
    [InlineData("", "")]
    public void Romaji_normalization(string text, string expected)
    {
        Assert.Equal(expected, Dump.NormalizeRomajiCached(text));
        Assert.Equal(expected, Dump.NormalizeRomajiCached(text));         // cached call gives the same
    }

    [Theory]
    [InlineData(null, "anilist", false)]
    [InlineData("", "anilist", false)]
    [InlineData("0", "kitsu", false)]
    [InlineData("null", "kitsu", false)]
    [InlineData("None", "other", false)]
    [InlineData("123", "anilist", true)]
    [InlineData("12-3", "anilist", true)]                      // dashes and underscores are ignored for these sources
    [InlineData("a b", "anilist", false)]
    [InlineData("\"x\"", "my_anime_list", true)]               // quotes are stripped first
    [InlineData("slug-1", "manga_updates", true)]
    [InlineData("sl ug", "manga_updates", false)]
    [InlineData("ab_c", "anime_planet", false)]                 // slugs allow only letters, digits and dashes
    [InlineData("anything at all", "other", true)]
    public void Source_ids(string? id, string source, bool valid)
    {
        Assert.Equal(valid, Dump.IsValidSourceId(id, source));
    }

    [Fact]
    public void Links_are_prefixed_filtered_and_deduplicated()
    {
        var cleaned = Dump.CleanLinks("https://amazon.co.jp/x; example.com/a/, EXAMPLE.com/a ; http://ok.example/b,https://ja.wikipedia.org/wiki/A");
        Assert.Equal("https://example.com/a/, http://ok.example/b", cleaned);       // blacklisted sites go, a trailing slash doesn't make a new link
        Assert.Equal("", Dump.CleanLinks("  ;; , "));
        Assert.Equal("", Dump.CleanLinks(null));
    }

    [Theory]
    [InlineData("a<br>b<br/>c<br />d</br>e<p>f</p>g", "a\nb\nc\nd\ne\nf\ng")]
    [InlineData("<i>x</i> <b>y</b>\n\n\n\nz", "x y\n\nz")]
    [InlineData("<span class='a'>t</span>\n \n \n \nend", "t\n\nend")]
    [InlineData("  plain  ", "plain")]
    [InlineData("", "")]
    public void Descriptions_lose_their_html(string html, string expected)
    {
        Assert.Equal(expected, Dump.CleanHtmlDescription(html));
    }

    // ---- extracting metadata from one entry

    private const string Aot = """
        {"id": 12345,
         "titles": [
           {"title": "Attack on Titan", "language": "en", "is_primary": true, "traits": ["official"]},
           {"title": "Shingeki no Kyojin", "language": "ja-Latn", "is_primary": true, "traits": []},
           {"title": "進撃の巨人", "language": "ja", "is_primary": true},
           {"title": "Attack on Titan", "language": "fr", "is_primary": false}],
         "description": "A <i>great</i><br>story",
         "authors": ["Hajime Isayama"], "artists": ["Hajime Isayama"], "genres": ["Action", "Drama"], "tags": ["Gore"],
         "publishers": [{"name": "Kodansha", "type": "English"}, {"name": "Bessatsu", "type": "Japanese"}],
         "published": {"start_date": "2009-09-09"},
         "content_rating": "suggestive", "status": "completed", "final_volume": 34, "total_chapters": 139,
         "type": "manga", "lang": "ja",
         "links_v2": [{"type": "info", "language": "en", "url": "https://shop.example/a"},
                      {"type": "retailer", "language": "ja", "url": "https://amazon.co.jp/z"},
                      {"type": "social", "language": "en", "url": "https://x.example"}],
         "source": {"anilist": {"id": 53390}, "manga_updates": {"id": "abc"}, "kitsu": {"id": 0}}}
        """;

    private static JsonObject Entry(string json) => (JsonObject)JsonNode.Parse(json)!;

    [Fact]
    public void A_full_entry_becomes_comicinfo_fields()
    {
        var m = Dump.ExtractMetadata(Entry(Aot));

        Assert.Equal("Attack on Titan", m["Series"]);
        Assert.Equal("Attack on Titan, Shingeki no Kyojin, 進撃の巨人", m["LocalizedSeries"]);
        Assert.Equal("A great\nstory", m["Summary"]);
        Assert.Equal("Hajime Isayama", m["Writer"]);
        Assert.Equal("Hajime Isayama", m["CoverArtist"]);
        Assert.Equal("Action, Drama", m["Genre"]);
        Assert.Equal("Gore", m["Tags"]);
        Assert.Equal("Kodansha", m["Publisher"]);
        Assert.Equal("Kodansha (English), Bessatsu (Japanese)", m["Imprint"]);
        Assert.Equal(("2009", "9", "9"), (m["Year"], m["Month"], m["Day"]));
        Assert.Equal("Teen", m["AgeRating"]);
        Assert.Equal("suggestive", m["content_rating"]);
        Assert.Equal(("34", "34", "139"), (m["Count"], m["_final_volume"], m["_total_chapters"]));
        Assert.Equal("ja", m["LanguageISO"]);
        Assert.Equal("manga", m["type"]);
        Assert.Equal("12345", m["entry_id"]);
        Assert.Equal("https://mangabaka.org/12345, https://shop.example/a, https://www.mangaupdates.com/series/abc, https://anilist.co/manga/53390", m["Web"]);
        Assert.Equal(new[] { "Title", "Volume", "Number", "GTIN", "PageCount", "Teams", "Locations", "Format" }.Select(_ => "").ToArray(),
                     new[] { "Title", "Volume", "Number", "GTIN", "PageCount", "Teams", "Locations", "Format" }.Select(k => m[k]).ToArray());
    }

    [Fact]
    public void An_unfinished_series_has_no_count_and_a_missing_entry_uses_defaults()
    {
        var m = Dump.ExtractMetadata(Entry("""{"id": 7, "status": "releasing", "final_volume": 5, "title": "Legacy"}"""));
        Assert.Equal(("", "", ""), (m["Count"], m["_final_volume"], m["_total_chapters"]));
        Assert.Equal("Legacy", m["Series"]);                      // the old single title field is the fallback
        Assert.Equal("en", m["LanguageISO"]);

        var bare = Dump.ExtractMetadata(Entry("{}"));
        Assert.Equal(("", "", "en", ""), (bare["Series"], bare["Web"], bare["LanguageISO"], bare["entry_id"]));
    }

    [Theory]
    [InlineData("""{"titles":[{"title":"Alt","language":"en","is_primary":true,"traits":["alternative"]},{"title":"Plain","language":"en","is_primary":true}]}""", "Alt")]
    [InlineData("""{"titles":[{"title":"Plain","language":"en","is_primary":true},{"title":"Off","language":"en","is_primary":true,"traits":["official"]}]}""", "Off")]
    [InlineData("""{"titles":[{"title":"Roma","language":"ja-Latn","is_primary":true},{"title":"Kor","language":"ko-Latn","is_primary":true}]}""", "Roma")]
    [InlineData("""{"titles":[{"title":"Roma","language":"ja-Latn","is_primary":false}],"title":"Old"}""", "Old")]
    public void The_series_title_follows_the_priority_rules(string json, string expected)
    {
        Assert.Equal(expected, Dump.ExtractMetadata(Entry(json))["Series"]);
    }

    [Theory]
    [InlineData("""{"published":{"start_date":"2019-7-5"}}""", "2019", "7", "5")]
    [InlineData("""{"published":{"start_date":"2019-07"}}""", "2019", "7", "")]
    [InlineData("""{"published":{"start_date":"2019"}}""", "2019", "", "")]
    [InlineData("""{"published":{"start_date":"x-y-z"}}""", "x", "", "")]
    [InlineData("""{"published":{"start_date":null}}""", "", "", "")]
    public void Dates_split_into_year_month_day(string json, string year, string month, string day)
    {
        var m = Dump.ExtractMetadata(Entry(json));
        Assert.Equal((year, month, day), (m["Year"], m["Month"], m["Day"]));
    }

    [Theory]
    [InlineData("""{"publishers":[{"name":"Solo","type":"x"}]}""", "Solo", "")]
    [InlineData("""{"publishers":[{"name":"A","type":"jp"},{"name":"B","type":"en"}]}""", "B", "A (jp), B (en)")]
    [InlineData("""{"publishers":[{"name":"A","type":"jp"},{"name":"B","type":"fr"}]}""", "A", "A (jp), B (fr)")]
    [InlineData("""{"publishers":[{"name":"NoType"}]}""", "", "")]
    public void Publisher_and_imprint(string json, string publisher, string imprint)
    {
        var m = Dump.ExtractMetadata(Entry(json));
        Assert.Equal((publisher, imprint), (m["Publisher"], m["Imprint"]));
    }

    [Fact]
    public void A_file_name_adds_number_and_a_fallback_series()
    {
        var m = Dump.ExtractMetadata(Entry("{}"), @"E:\x\Bleach Vol 3 ch12.5 (Digital).cbz");
        Assert.Equal("12.5", m["Number"]);
        Assert.Equal("Bleach", m["Series"]);
        var withTitle = Dump.ExtractMetadata(Entry("""{"title":"Real Title"}"""), "Bleach c5.cbz");
        Assert.Equal(("Real Title", "5"), (withTitle["Series"], withTitle["Number"]));
    }

    // ---- merge chains and searching

    private static DumpEntry E(long id, string title, string state = "active", long? mergedWith = null, params string[] secondary) =>
        new() { Id = id, State = state, MergedWith = mergedWith, Title = title, SecondaryTitles = secondary, Offset = id * 10 };

    [Fact]
    public void Merge_chains_are_followed_and_loops_are_stopped()
    {
        var (map, active) = Dump.BuildMergeMap(new[]
        {
            E(1, "a", "merged", 2), E(2, "b", "merged", 3), E(3, "c"), E(4, "d", "MERGED", 0), E(5, "e", "Active"),
        });
        Assert.Equal(new Dictionary<long, long> { [1] = 2, [2] = 3 }, map);      // merged_with 0 means "none"
        Assert.Equal(new long[] { 3, 5 }, active.Order().ToArray());

        Assert.Equal(3, Dump.ResolveMergedEntry(1, map));
        Assert.Equal(3, Dump.ResolveMergedEntry(3, map));
        Assert.Null(Dump.ResolveMergedEntry(null, map));

        var loop = new Dictionary<long, long> { [1] = 2, [2] = 1 };
        Assert.Equal(1, Dump.ResolveMergedEntry(1, loop));                      // a loop ends where it started
        Assert.Equal(0, Dump.ResolveMergedEntry(0, loop));
    }

    private static List<long?> Search(string title) => Dump.FindBestMatchCachedMergeAware(title).Select(e => e.Id).ToList();

    [Fact]
    public void Search_ranks_exact_then_substring_then_word_overlap_and_skips_merged_entries()
    {
        Dump.SetIndexForTests(new List<DumpEntry>
        {
            E(1, "Attack on Titan"),
            E(2, "Attack on Titan (Old)", "merged", 1),
            E(3, "Attack on Titan: Junior High"),
            E(4, "Berserk"),
            E(5, "Berserk of Gluttony"),
            E(6, "Shingeki no Kyojin", secondary: new[] { "Attack on Titan Final Season" }),
            E(7, "Cooking Papa"),
        });

        Assert.Equal(new long?[] { 1, 3, 6 }, Search("Attack on Titan").ToArray());     // exact first; 3 and 6 tie, so file order decides
        Assert.Equal(new long?[] { 4 }, Search("Berserk").ToArray());                   // "Berserk of Gluttony" is too long a match
        Assert.Empty(Search("No Such Series"));
        Assert.Empty(Search("   "));
    }

    [Fact]
    public void Search_finds_native_romanized_and_secondary_titles()
    {
        Dump.SetIndexForTests(new List<DumpEntry>
        {
            new() { Id = 1, State = "active", Title = "Titan", NativeTitle = "進撃の巨人", RomanizedTitle = "Shingeki no Kyojin", Offset = 0 },
            new() { Id = 2, State = "active", Title = "Other", SecondaryTitles = new[] { "L'Attaque des Titans" }, Offset = 10 },
        });
        Assert.Equal(new long?[] { 1 }, Search("進撃の巨人").ToArray());
        Assert.Equal(new long?[] { 1 }, Search("shingeki no kyojin").ToArray());
        Assert.Equal(new long?[] { 2 }, Search("l'attaque des titans").ToArray());
    }

    [Fact]
    public void Search_results_are_cached_and_the_cache_is_dropped_when_the_index_changes()
    {
        Dump.SetIndexForTests(new List<DumpEntry> { E(1, "Berserk") });
        Assert.Equal(new long?[] { 1 }, Search("Berserk").ToArray());

        Dump.SetIndexForTests(new List<DumpEntry> { E(2, "Berserk") });          // a new dump: old answers must not survive
        Assert.Equal(new long?[] { 2 }, Search("Berserk").ToArray());
    }

    [Fact]
    public void An_empty_index_matches_nothing()
    {
        Dump.SetIndexForTests(new List<DumpEntry>());
        Assert.Empty(Search("Anything"));
    }

    // ---- the dump file: indexing, cache, reading entries by offset

    private static string Line(long id, string title, string state = "active", long? mergedWith = null, string? native = null)
    {
        var o = new JsonObject
        {
            ["id"] = id, ["state"] = state, ["merged_with"] = mergedWith, ["title"] = title, ["native_title"] = native,
            ["secondary_titles"] = new JsonObject { ["en"] = new JsonArray(new JsonObject { ["title"] = title + " (alt)" }) },
        };
        return o.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    /// <summary>A dump with non-ASCII text (so byte offsets differ from character offsets), a blank line and CRLF endings.</summary>
    private string WriteDump(params string[] lines)
    {
        var path = Dir.File("series.jsonl");
        File.WriteAllText(path, string.Join("\n", lines) + "\n", new UTF8Encoding(false));
        return path;
    }

    [Fact]
    public void The_dump_is_indexed_and_entries_are_read_back_by_offset()
    {
        var path = WriteDump(Line(1, "進撃の巨人 Attack on Titan", native: "進撃の巨人"), "", "   ", Line(2, "Berserk") + "\r", Line(3, "ベルセルク Old", "merged", 2));

        Assert.True(Dump.IsAvailable());
        Assert.Equal(path, Dump.DumpPath);
        var progress = new List<string>();
        Assert.Equal(3, Dump.EnsureLoaded((_, _, text) => progress.Add(text)));

        Assert.Equal(new long?[] { 1, 2, 3 }, Dump.LocalDump.Select(e => e.Id).ToArray());
        Assert.Equal(new[] { "進撃の巨人 Attack on Titan (alt)" }, Dump.LocalDump[0].SecondaryTitles.ToArray());
        Assert.Equal(("merged", 2L), (Dump.LocalDump[2].State, Dump.LocalDump[2].MergedWith!.Value));
        Assert.Equal("Indexing series", progress[0]);

        // the offsets point at the real lines even after multi-byte text, blank lines and a CRLF
        var bytes = File.ReadAllBytes(path);
        foreach (var e in Dump.LocalDump)
            Assert.StartsWith("{\"id\":" + e.Id + ",", Encoding.UTF8.GetString(bytes, (int)e.Offset, 12));

        var found = Dump.GetMetadataFromDump("Berserk");
        Assert.Equal("Berserk", Assert.Single(found)["Series"]);
        Assert.Equal("2", found[0]["entry_id"]);

        Assert.Empty(Dump.GetMetadataFromDump("Nothing Here"));
        Assert.Empty(Dump.GetMetadataFromDump("  "));
    }

    [Fact]
    public void Entries_found_by_id_follow_merges()
    {
        WriteDump(Line(1, "Target Series"), Line(2, "Old Duplicate", "merged", 1), Line(3, "Third"));
        Dump.EnsureLoaded();

        Assert.Equal("Target Series", Dump.GetMetadataFromDumpById(2)!["Series"]);
        Assert.Equal("Target Series", Dump.GetMetadataFromDumpById(" 1 ")!["Series"]);
        Assert.Null(Dump.GetMetadataFromDumpById(99));
        Assert.Null(Dump.GetMetadataFromDumpById("abc"));
        Assert.Contains("Error fetching by ID", File.ReadAllText(Log.LogFile));
    }

    [Fact]
    public void The_index_cache_is_reused_until_the_dump_changes()
    {
        var path = WriteDump(Line(1, "First"), Line(2, "Second"));
        Assert.Equal(2, Dump.EnsureLoaded());
        Assert.True(File.Exists(Dump.IndexCachePath));

        // A cache hit does not read the dump: corrupt the line bytes but keep size and timestamp identical
        var stamp = File.GetLastWriteTimeUtc(path);
        var bytes = File.ReadAllBytes(path);
        bytes[bytes.Length / 2] = (byte)'#';
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, stamp);
        Dump.ResetState();
        Assert.Equal(2, Dump.EnsureLoaded());                       // served from the cache: no JSON error

        // A different size invalidates the cache, and the broken line now fails the rebuild
        File.AppendAllText(path, Line(3, "Third") + "\n");
        Dump.ResetState();
        Assert.Equal(0, Dump.EnsureLoaded());
        Assert.Contains("Failed to load local dump", File.ReadAllText(Log.LogFile));
    }

    [Fact]
    public void An_old_or_damaged_cache_file_is_ignored()
    {
        WriteDump(Line(1, "First"));
        File.WriteAllBytes(Dump.IndexCachePath, new byte[] { 0x80, 0x04, 0x95, 1, 2, 3 });     // e.g. a Python pickle
        Assert.Equal(1, Dump.EnsureLoaded());

        Dump.ResetState();
        var cache = File.ReadAllBytes(Dump.IndexCachePath);
        File.WriteAllBytes(Dump.IndexCachePath, cache[..(cache.Length - 5)]);                   // cut short
        Assert.Equal(1, Dump.EnsureLoaded());
    }

    [Fact]
    public void A_missing_dump_loads_nothing()
    {
        Assert.False(Dump.IsAvailable());
        Assert.Equal(0, Dump.EnsureLoaded());
        Assert.Empty(Dump.GetMetadataFromDump("Berserk"));
        Assert.Null(Dump.GetMetadataFromDumpById(1));
    }

    // ---- downloading

    private static byte[] TarGz(string entryName, string content)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        using (var tar = new TarWriter(gz))
        {
            var entry = new PaxTarEntry(TarEntryType.RegularFile, entryName)
            {
                DataStream = new MemoryStream(new UTF8Encoding(false).GetBytes(content)),
            };
            tar.WriteEntry(entry);
        }
        return ms.ToArray();
    }

    [Fact]
    public void Downloading_unpacks_swaps_in_the_new_dump_and_reindexes()
    {
        File.WriteAllText(Dir.File("series.jsonl"), Line(9, "Old Dump") + "\n");
        var archive = TarGz("export/series.jsonl", Line(1, "New One") + "\n" + Line(2, "New Two") + "\n");
        var fake = new FakeHttp(_ => FakeHttp.Bytes(archive));
        Dump.Http = new HttpClient(fake);
        var progress = new List<string>();

        var count = Dump.DownloadDump((_, _, text) => progress.Add(text), CancellationToken.None);

        Assert.Equal(2, count);
        Assert.Equal(Dump.DumpUrl, fake.Requests[0]);
        Assert.Equal(new long?[] { 1, 2 }, Dump.LocalDump.Select(e => e.Id).ToArray());
        Assert.Contains(progress, t => t.StartsWith("Downloading "));
        Assert.Contains(progress, t => t.StartsWith("Unpacking "));
        Assert.Contains("New One", File.ReadAllText(Dir.File("series.jsonl")));
        Assert.Empty(Directory.GetFiles(Dir.Path, "*.part"));
    }

    [Fact]
    public void A_cut_short_download_keeps_the_old_dump()
    {
        File.WriteAllText(Dir.File("series.jsonl"), Line(9, "Old Dump") + "\n");
        var archive = TarGz("series.jsonl", Line(1, "New One") + "\n");
        Dump.Http = new HttpClient(new FakeHttp(_ =>
        {
            var response = FakeHttp.Bytes(archive[..(archive.Length / 2)]);
            response.Content.Headers.ContentLength = archive.Length;               // promised more than arrived
            return response;
        }));

        Assert.Throws<InvalidDataException>(() => Dump.DownloadDump((_, _, _) => { }, CancellationToken.None));

        Assert.Contains("Old Dump", File.ReadAllText(Dir.File("series.jsonl")));
        Assert.Empty(Directory.GetFiles(Dir.Path, "*.part"));
    }

    [Fact]
    public void A_truncated_archive_with_the_right_length_is_rejected_too()
    {
        File.WriteAllText(Dir.File("series.jsonl"), Line(9, "Old Dump") + "\n");
        var archive = TarGz("series.jsonl", string.Concat(Enumerable.Repeat(Line(1, "New One") + "\n", 200)));
        Dump.Http = new HttpClient(new FakeHttp(_ => FakeHttp.Bytes(archive[..(archive.Length - 40)])));

        Assert.ThrowsAny<Exception>(() => Dump.DownloadDump((_, _, _) => { }, CancellationToken.None));

        Assert.Contains("Old Dump", File.ReadAllText(Dir.File("series.jsonl")));
    }

    [Fact]
    public void An_archive_without_a_jsonl_file_is_rejected()
    {
        Dump.Http = new HttpClient(new FakeHttp(_ => FakeHttp.Bytes(TarGz("readme.txt", "hello"))));
        var ex = Assert.Throws<InvalidDataException>(() => Dump.DownloadDump((_, _, _) => { }, CancellationToken.None));
        Assert.Contains(".jsonl", ex.Message);
        Assert.False(File.Exists(Dir.File("series.jsonl")));
    }

    [Fact]
    public void A_server_error_is_reported_and_a_cancel_stops_the_download()
    {
        Dump.Http = new HttpClient(new FakeHttp(_ => FakeHttp.Status(HttpStatusCode.ServiceUnavailable)));
        Assert.Throws<HttpRequestException>(() => Dump.DownloadDump((_, _, _) => { }, CancellationToken.None));

        var archive = TarGz("series.jsonl", Line(1, "New One") + "\n");
        Dump.Http = new HttpClient(new FakeHttp(_ => FakeHttp.Bytes(archive)));
        Assert.Throws<DownloadCancelled>(() => Dump.DownloadDump((_, _, _) => { }, new CancellationToken(true)));
        Assert.False(File.Exists(Dir.File("series.jsonl")));
        Assert.Empty(Directory.GetFiles(Dir.Path, "*.part"));
    }
}
