using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace MangaToolkit.Tests;

[Collection("StaticState")]
public sealed class MangaDexTests : IDisposable
{
    private readonly List<TimeSpan> _sleeps = new();

    public MangaDexTests()
    {
        MangaDex.ResetHooks();
        MangaDex.Sleep = _sleeps.Add;                                // never really wait
    }

    public void Dispose() => MangaDex.ResetHooks();

    private FakeHttp Fake(Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        var fake = new FakeHttp(answer);
        MangaDex.Http = new HttpClient(fake);
        return fake;
    }

    // ---- text helpers (expected values come from the original Python)

    [Fact]
    public void ParseLocales_lowercases_dedupes_and_collects_bad_entries()
    {
        var (codes, bad) = MangaDex.ParseLocales(" JA, en zh-hk;en bad1 x ");
        Assert.Equal(new[] { "ja", "en", "zh-hk" }, codes);
        Assert.Equal(new[] { "bad1", "x" }, bad);
        Assert.Empty(MangaDex.ParseLocales("  ").Codes);
    }

    [Theory]
    [InlineData("Re:Zero − Starting Life!", "rezerostartinglife")]
    [InlineData("ＡＢＣ１２３", "abc123")]                               // full-width letters and digits
    [InlineData("Straße", "strasse")]
    [InlineData("Ⅻ", "xii")]                                          // NFKC turns the numeral into letters
    public void Norm(string text, string expected) => Assert.Equal(expected, MangaDex.Norm(text));

    [Theory]
    [InlineData("Re:Zero_ - Life!", "Re Zero Life")]
    [InlineData("  a   b  ", "a b")]
    public void SearchQuery(string text, string expected) => Assert.Equal(expected, MangaDex.SearchQuery(text));

    [Theory]
    [InlineData("abcd", "bcde", 0.75)]
    [InlineData("tide", "diet", 0.25)]
    [InlineData("diet", "tide", 0.5)]
    [InlineData("", "", 1.0)]
    [InlineData("abc", "", 0.0)]
    [InlineData("one piece", "one piece", 1.0)]
    public void SequenceMatcher_ratio_matches_difflib(string a, string b, double expected)
    {
        Assert.Equal(expected, SequenceMatcher.Ratio(a, b), 12);
    }

    [Fact]
    public void Hidden_means_a_dot_name_or_the_hidden_attribute()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(dir.File(".git"));
        Directory.CreateDirectory(dir.File("Visible"));
        Assert.True(MangaDex.IsHidden(dir.File(".git"), ".git"));
        Assert.False(MangaDex.IsHidden(dir.File("Visible"), "Visible"));
        Assert.False(MangaDex.IsHidden(dir.File("missing"), "missing"));
    }

    // ---- titles

    private static JsonNode Attrs(string json) => JsonNode.Parse(json)!;

    [Fact]
    public void PickTitle_prefers_english_then_any_then_a_placeholder()
    {
        Assert.Equal("Eng", MangaDex.PickTitle(Attrs("""{"title":{"ja":"JP","en":"Eng"}}""")));
        Assert.Equal("JP", MangaDex.PickTitle(Attrs("""{"title":{"ja":"JP"}}""")));
        Assert.Equal("(untitled)", MangaDex.PickTitle(Attrs("""{"title":{}}""")));
        Assert.Equal("(untitled)", MangaDex.PickTitle(Attrs("{}")));
    }

    [Fact]
    public void AllTitles_includes_alternative_titles()
    {
        var titles = MangaDex.AllTitles(Attrs("""{"title":{"en":"A"},"altTitles":[{"ja":"B"},{"fr":"C"}]}"""));
        Assert.Equal(new[] { "A", "B", "C" }, titles);
    }

    // ---- API access

    [Fact]
    public void ApiGet_retries_after_a_network_error_and_after_rate_limiting()
    {
        var calls = 0;
        var fake = Fake(_ => ++calls switch
        {
            1 => throw new HttpRequestException("boom"),
            2 => FakeHttp.Status((HttpStatusCode)429),
            _ => FakeHttp.Json("""{"ok":true}"""),
        });

        var r = MangaDex.ApiGet("https://api.mangadex.org/x");

        Assert.Equal(200, r!.StatusCode);
        Assert.Equal(3, fake.Requests.Count);
        Assert.Equal(new[] { TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3) }, _sleeps);
    }

    [Fact]
    public void ApiGet_gives_up_after_four_tries()
    {
        var fake = Fake(_ => throw new HttpRequestException("down"));
        Assert.Null(MangaDex.ApiGet("https://api.mangadex.org/x"));
        Assert.Equal(4, fake.Requests.Count);
    }

    [Fact]
    public void ApiGet_returns_other_statuses_untouched_and_encodes_the_query()
    {
        var fake = Fake(_ => FakeHttp.Status(HttpStatusCode.InternalServerError));
        var r = MangaDex.ApiGet("https://api.mangadex.org/manga",
            new[] { KeyValuePair.Create("title", "Re:Zero & co"), KeyValuePair.Create("contentRating[]", "safe") });

        Assert.Equal(500, r!.StatusCode);
        Assert.Single(fake.Requests);
        Assert.Equal("https://api.mangadex.org/manga?title=Re%3AZero%20%26%20co&contentRating%5B%5D=safe", fake.Requests[0]);
    }

    // ---- searching

    private static string MangaJson(string id, string title, params string[] alt) =>
        new JsonObject
        {
            ["id"] = id,
            ["attributes"] = new JsonObject
            {
                ["title"] = new JsonObject { ["en"] = title },
                ["altTitles"] = new JsonArray(alt.Select(a => (JsonNode)new JsonObject { ["en"] = a }).ToArray()),
            },
        }.ToJsonString();

    private static HttpResponseMessage Results(params string[] manga) =>
        FakeHttp.Json("{\"data\":[" + string.Join(",", manga) + "]}");

    [Fact]
    public void A_single_exact_title_match_is_matched()
    {
        var fake = Fake(_ => Results(MangaJson("id-1", "One Piece"), MangaJson("id-2", "One Punch Man")));

        var found = MangaDex.SearchManga("one-piece");

        Assert.Equal(MatchStatus.Matched, found.Status);
        Assert.Equal(new Candidate("id-1", "One Piece"), found.Picked);
        Assert.Equal(2, found.Candidates.Count);
        var url = fake.Requests[0];
        Assert.Contains("title=one-piece", url);
        Assert.Contains("limit=10", url);
        Assert.Contains("contentRating%5B%5D=pornographic", url);
    }

    [Fact]
    public void Alternative_titles_count_for_an_exact_match()
    {
        Fake(_ => Results(MangaJson("id-1", "Shingeki no Kyojin", "Attack on Titan")));
        Assert.Equal(MatchStatus.Matched, MangaDex.SearchManga("Attack on Titan").Status);
    }

    [Fact]
    public void Several_exact_matches_are_uncertain()
    {
        Fake(_ => Results(MangaJson("a", "Berserk"), MangaJson("b", "Berserk"), MangaJson("c", "Other")));
        var found = MangaDex.SearchManga("Berserk");
        Assert.Equal(MatchStatus.Uncertain, found.Status);
        Assert.Null(found.Picked);
        Assert.Equal(new[] { "a", "b" }, found.Candidates.Select(c => c.Id).ToArray());
        Assert.Equal("several exact matches", found.Note);
    }

    [Fact]
    public void Close_titles_are_uncertain_best_first()
    {
        // "Berserkk" vs "berserk" scores 0.93; "Berseker" scores lower but is still over 0.75
        Fake(_ => Results(MangaJson("low", "Berseker"), MangaJson("high", "Berserkk"), MangaJson("far", "Naruto")));
        var found = MangaDex.SearchManga("Berserk");
        Assert.Equal(MatchStatus.Uncertain, found.Status);
        Assert.Equal(new[] { "high", "low" }, found.Candidates.Select(c => c.Id).ToArray());
        Assert.Equal("close matches only", found.Note);
    }

    [Fact]
    public void Unrelated_results_mean_not_found_but_keep_the_candidates()
    {
        Fake(_ => Results(MangaJson("x", "Naruto")));
        var found = MangaDex.SearchManga("Berserk");
        Assert.Equal(MatchStatus.NotFound, found.Status);
        Assert.Equal(new[] { "x" }, found.Candidates.Select(c => c.Id).ToArray());
    }

    [Fact]
    public void An_empty_first_search_retries_with_a_cleaned_up_query()
    {
        var calls = 0;
        var fake = Fake(_ => ++calls == 1 ? Results() : Results(MangaJson("id", "Re Zero")));

        var found = MangaDex.SearchManga("Re:Zero!");

        Assert.Equal(MatchStatus.Matched, found.Status);
        Assert.Equal(2, fake.Requests.Count);
        Assert.Contains("title=Re%3AZero%21", fake.Requests[0]);
        Assert.Contains("title=Re%20Zero", fake.Requests[1]);
    }

    [Fact]
    public void Network_and_server_failures_are_reported_in_the_note()
    {
        Fake(_ => throw new HttpRequestException("down"));
        Assert.Equal("search failed (network)", MangaDex.SearchManga("X").Note);

        Fake(_ => FakeHttp.Status(HttpStatusCode.ServiceUnavailable));
        var found = MangaDex.SearchManga("X");
        Assert.Equal(MatchStatus.NotFound, found.Status);
        Assert.Equal("search failed (server error 503)", found.Note);
    }

    [Fact]
    public void FetchMangaTitle_returns_the_title_or_null()
    {
        Fake(_ => FakeHttp.Json("""{"data":{"attributes":{"title":{"en":"Berserk"}}}}"""));
        Assert.Equal("Berserk", MangaDex.FetchMangaTitle("id"));
        Fake(_ => FakeHttp.Status(HttpStatusCode.NotFound));
        Assert.Null(MangaDex.FetchMangaTitle("id"));
    }

    // ---- scan worker

    [Fact]
    public void ScanWorker_reuses_saved_and_cached_results_and_only_searches_new_folders()
    {
        using var dir = new TempDir();
        foreach (var n in new[] { "Saved One", "Cached One", "Brand New", ".hidden" }) Directory.CreateDirectory(dir.File(n));
        File.WriteAllText(dir.File("loose.txt"), "x");

        var fake = Fake(_ => Results(MangaJson("new-id", "Brand New")));
        var saved = new Dictionary<string, SavedMatch> { ["Saved One"] = new("s-id", "Saved Title") };
        var cached = new Dictionary<string, CachedResult>
        {
            ["Cached One"] = new(MatchStatus.Uncertain, new[] { new Candidate("c1", "Maybe") }, "close matches only"),
        };
        var messages = new List<MangaDexMessage>();

        MangaDex.ScanWorker(dir.Path, saved, cached, research: false, messages.Add, default);

        Assert.Equal(new ScanTotal(3), messages[0]);
        var rows = messages.OfType<ScanRow>().ToList();
        Assert.Equal(new[] { "Saved One", "Cached One", "Brand New" }, rows.Select(r => r.Name).ToArray());
        Assert.Equal((MatchStatus.Saved, "s-id", "Saved Title"), (rows[0].Status, rows[0].Id, rows[0].Title));
        Assert.Equal((MatchStatus.Uncertain, (string?)null), (rows[1].Status, rows[1].Id));
        Assert.Equal("c1", rows[1].Candidates[0].Id);
        Assert.Equal((MatchStatus.Matched, "new-id"), (rows[2].Status, rows[2].Id));
        Assert.Equal(new ScanSaved(1, 1, 1), messages.OfType<ScanSaved>().Single());
        Assert.Equal(new ScanProgress(3, "Brand New"), messages.OfType<ScanProgress>().Single());
        Assert.IsType<ScanDone>(messages[^1]);
        Assert.Single(fake.Requests);                                // only "Brand New" was searched
    }

    [Fact]
    public void ScanWorker_research_searches_cached_folders_again_and_cancel_stops_searching()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(dir.File("Cached One"));
        var fake = Fake(_ => Results(MangaJson("id", "Cached One")));
        var cached = new Dictionary<string, CachedResult> { ["Cached One"] = new(MatchStatus.NotFound, [], "") };
        var none = new Dictionary<string, SavedMatch>();

        var messages = new List<MangaDexMessage>();
        MangaDex.ScanWorker(dir.Path, none, cached, research: true, messages.Add, default);
        Assert.Equal(MatchStatus.Matched, messages.OfType<ScanRow>().Single().Status);
        Assert.Single(fake.Requests);

        messages.Clear();
        MangaDex.ScanWorker(dir.Path, none, cached, research: true, messages.Add, new CancellationToken(true));
        Assert.Empty(messages.OfType<ScanRow>());
        Assert.IsType<ScanDone>(messages[^1]);
    }

    [Fact]
    public void ScanWorker_reports_an_unreadable_root()
    {
        var messages = new List<MangaDexMessage>();
        MangaDex.ScanWorker(Path.Combine(Path.GetTempPath(), "no-such-" + Guid.NewGuid().ToString("N")),
                            new Dictionary<string, SavedMatch>(), new Dictionary<string, CachedResult>(), false,
                            messages.Add, default);
        Assert.IsType<ScanError>(Assert.Single(messages));
    }

    // ---- covers

    [Fact]
    public void WriteNewFile_never_overwrites_and_creates_the_folder()
    {
        using var dir = new TempDir();
        var covers = dir.File("Covers");

        Assert.True(MangaDex.WriteNewFile(covers, "a.jpg", new byte[] { 1, 2, 3 }));
        Assert.False(MangaDex.WriteNewFile(covers, "a.jpg", new byte[] { 9 }));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(covers, "a.jpg")));
        Assert.Empty(Directory.GetFiles(covers, "*.part"));
    }

    private static string CoverList(int offset, int total, params string[] covers) =>
        "{\"offset\":" + offset + ",\"limit\":100,\"total\":" + total + ",\"data\":[" + string.Join(",", covers) + "]}";

    private static string CoverJson(string id, string file, string? volume, string? locale) =>
        new JsonObject
        {
            ["id"] = id,
            ["type"] = "cover_art",
            ["attributes"] = new JsonObject { ["fileName"] = file, ["volume"] = volume, ["locale"] = locale },
        }.ToJsonString();

    [Fact]
    public void DownloadCovers_names_files_by_volume_and_language_and_skips_existing_ones()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(dir.File("Covers"));
        File.WriteAllText(dir.File("Covers/Volume 02 [JA].png"), "already here");

        var fake = Fake(req =>
        {
            var url = req.RequestUri!.ToString();
            if (url.StartsWith("https://api.mangadex.org/cover"))
                return FakeHttp.Json(CoverList(0, 4,
                    CoverJson("11111111-aaaa", "a.jpg", "1", "ja"),
                    CoverJson("22222222-bbbb", "b.png", "2", "ja"),         // exists: skipped
                    CoverJson("33333333-cccc", "c.jpg", "1", "ja"),         // same name as the first: gets an id suffix
                    CoverJson("44444444-dddd", "d.jpg", null, null)));      // no volume, no language
            return FakeHttp.Bytes(Encoding.UTF8.GetBytes("img:" + url.Split('/')[^1]));
        });
        var messages = new List<MangaDexMessage>();

        var counts = MangaDex.DownloadCovers("manga-id", dir.Path, new[] { "ja" }, messages.Add, default);

        Assert.Equal(new DownloadCounts(3, 1, 0), counts);
        Assert.Equal(new[]
        {
            "Volume 01 [JA] (33333333).jpg", "Volume 01 [JA].jpg", "Volume 02 [JA].png", "Volume NA [UNKNOWN].jpg",
        }, Directory.GetFiles(dir.File("Covers")).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("already here", File.ReadAllText(dir.File("Covers/Volume 02 [JA].png")));   // untouched
        Assert.Equal("img:a.jpg", File.ReadAllText(dir.File("Covers/Volume 01 [JA].jpg")));
        Assert.Equal(new[] { "Volume 01 [JA].jpg", "Volume 01 [JA] (33333333).jpg", "Volume NA [UNKNOWN].jpg" },
                     messages.OfType<CoverFile>().Select(m => m.Name).ToArray());
        Assert.Equal(new[] { "Volume 02 [JA].png" }, messages.OfType<CoverSkipped>().Select(m => m.Name).ToArray());
        Assert.Contains("locales%5B%5D=ja", fake.Requests[0]);
        Assert.Contains("manga%5B%5D=manga-id", fake.Requests[0]);
    }

    [Fact]
    public void DownloadCovers_pages_through_the_list()
    {
        using var dir = new TempDir();
        var fake = Fake(req =>
        {
            var url = req.RequestUri!.ToString();
            if (!url.StartsWith("https://api.mangadex.org/cover")) return FakeHttp.Bytes(new byte[] { 1 });
            return url.Contains("offset=100")
                ? FakeHttp.Json(CoverList(100, 101, CoverJson("bbbbbbbb", "b.jpg", "2", "en")))
                : FakeHttp.Json(CoverList(0, 101, CoverJson("aaaaaaaa", "a.jpg", "1", "en")));
        });

        var counts = MangaDex.DownloadCovers("m", dir.Path, null, new List<MangaDexMessage>().Add, default);

        Assert.Equal(2, counts.Ok);
        Assert.DoesNotContain(fake.Requests, u => u.Contains("locales"));       // null = every language
    }

    [Fact]
    public void DownloadCovers_counts_failures_after_retrying()
    {
        using var dir = new TempDir();
        var imageTries = 0;
        Fake(req =>
        {
            if (req.RequestUri!.ToString().StartsWith("https://api.mangadex.org/cover"))
                return FakeHttp.Json(CoverList(0, 1, CoverJson("aaaaaaaa", "a.jpg", "1", "en")));
            imageTries++;
            return FakeHttp.Status(HttpStatusCode.BadGateway);
        });
        var messages = new List<MangaDexMessage>();

        var counts = MangaDex.DownloadCovers("m", dir.Path, null, messages.Add, default);

        Assert.Equal(new DownloadCounts(0, 0, 1), counts);
        Assert.Equal(3, imageTries);
        Assert.Equal("Volume 01 [EN].jpg  -  failed (server error 502)", messages.OfType<CoverError>().Single().Text);
        Assert.False(Directory.Exists(dir.File("Covers")) && Directory.GetFiles(dir.File("Covers")).Length > 0);
    }

    [Fact]
    public void DownloadCovers_reports_a_failed_cover_list()
    {
        using var dir = new TempDir();
        Fake(_ => FakeHttp.Status(HttpStatusCode.Forbidden));
        var messages = new List<MangaDexMessage>();

        var counts = MangaDex.DownloadCovers("m", dir.Path, null, messages.Add, default);

        Assert.Equal(1, counts.Errors);
        Assert.Equal("cover list  -  server error 403", messages.OfType<CoverError>().Single().Text);
    }

    [Fact]
    public void DownloadWorker_goes_folder_by_folder_and_stops_on_cancel()
    {
        using var a = new TempDir();
        using var b = new TempDir();
        Fake(req => req.RequestUri!.ToString().StartsWith("https://api.mangadex.org/cover")
            ? FakeHttp.Json(CoverList(0, 1, CoverJson("aaaaaaaa", "a.jpg", "1", "en")))
            : FakeHttp.Bytes(new byte[] { 7 }));
        var jobs = new[] { ("A", a.Path, "ida"), ("B", b.Path, "idb") };

        var messages = new List<MangaDexMessage>();
        MangaDex.DownloadWorker(jobs, null, messages.Add, default);
        Assert.Equal(new DownloadTotal(2), messages[0]);
        Assert.Equal(new FolderStart("B", 2), messages.OfType<FolderStart>().Last());
        Assert.Equal(new FolderDone("A", 1, 0, 0), messages.OfType<FolderDone>().First());
        Assert.Equal(new DownloadDone(false), messages[^1]);

        messages.Clear();
        MangaDex.DownloadWorker(jobs, null, messages.Add, new CancellationToken(true));
        Assert.Empty(messages.OfType<FolderStart>());
        Assert.Equal(new DownloadDone(true), messages[^1]);
    }

    [Fact]
    public void AvailabilityWorker_counts_covers_and_manga_per_language()
    {
        var fake = Fake(_ => FakeHttp.Json(CoverList(0, 3,
            """{"id":"1","type":"cover_art","attributes":{"locale":"JA"},"relationships":[{"id":"m1","type":"manga"}]}""",
            """{"id":"2","type":"cover_art","attributes":{"locale":"ja"},"relationships":[{"id":"m1","type":"manga"}]}""",
            """{"id":"3","type":"cover_art","attributes":{"locale":null},"relationships":[{"id":"m2","type":"manga"}]}""")));
        var messages = new List<MangaDexMessage>();

        MangaDex.AvailabilityWorker(new[] { "m1", "m2", "m1" }, messages.Add, default);

        var done = messages.OfType<AvailDone>().Single();
        Assert.Equal("", done.Error);
        Assert.Equal((2, 1), done.Counts["ja"]);                     // two covers, one manga
        Assert.Equal((1, 1), done.Counts["unknown"]);
        Assert.Equal(new AvailProgress(2, 2), messages.OfType<AvailProgress>().Single());
        Assert.Single(fake.Requests);                                // duplicate ids collapse into one batch
    }

    [Fact]
    public void AvailabilityWorker_reports_errors()
    {
        Fake(_ => FakeHttp.Status(HttpStatusCode.InternalServerError));
        var messages = new List<MangaDexMessage>();
        MangaDex.AvailabilityWorker(new[] { "m1" }, messages.Add, default);
        Assert.Equal("server error 500", messages.OfType<AvailDone>().Single().Error);
        Assert.Empty(messages.OfType<AvailProgress>());
    }
}
