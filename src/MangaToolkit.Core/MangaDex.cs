using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MangaToolkit;

// MangaDex - lookups and cover downloads behind the "Covers" tab (was mangadex.py, no GUI here).
//
// ScanWorker matches every folder under a manga root to a MangaDex series (saved matches are reused);
// DownloadWorker saves missing covers into each manga's "Covers" folder and never overwrites an
// existing file. Both are blocking: run them on a background thread. They report progress by calling
// a sink with one of the message records below (on that thread) and stop through a CancellationToken.

/// <summary>A MangaDex series: its id and display title.</summary>
public sealed record Candidate(string Id, string Title);

/// <summary>A match the user already confirmed for a folder.</summary>
public sealed record SavedMatch(string Id, string Title);

/// <summary>What an earlier search found for a folder that was not matched ("uncertain" / "notfound").</summary>
public sealed record CachedResult(string Status, IReadOnlyList<Candidate> Candidates, string Note);

/// <summary>The result of searching for one folder name.</summary>
public sealed record SearchOutcome(string Status, Candidate? Picked, IReadOnlyList<Candidate> Candidates, string Note);

/// <summary>Row statuses. "Saved" comes from a stored match; the others from a search.</summary>
public static class MatchStatus
{
    public const string Saved = "saved";
    public const string Matched = "matched";
    public const string Uncertain = "uncertain";
    public const string NotFound = "notfound";
}

/// <summary>Messages from <see cref="MangaDex.ScanWorker"/>, <see cref="MangaDex.AvailabilityWorker"/> and
/// <see cref="MangaDex.DownloadWorker"/>.</summary>
public abstract record MangaDexMessage;
public sealed record ScanError(string Text) : MangaDexMessage;
public sealed record ScanTotal(int Folders) : MangaDexMessage;
public sealed record ScanRow(string Name, string Status, string? Id, string Title, IReadOnlyList<Candidate> Candidates, string Note) : MangaDexMessage;
public sealed record ScanSaved(int Saved, int Cached, int New) : MangaDexMessage;
public sealed record ScanProgress(int Index, string Name) : MangaDexMessage;
public sealed record ScanDone : MangaDexMessage;
public sealed record AvailProgress(int Done, int Total) : MangaDexMessage;
public sealed record AvailDone(IReadOnlyDictionary<string, (int Covers, int Manga)> Counts, string Error) : MangaDexMessage;
public sealed record DownloadTotal(int Folders) : MangaDexMessage;
public sealed record FolderStart(string Name, int Index) : MangaDexMessage;
public sealed record CoverFile(string Name) : MangaDexMessage;
public sealed record CoverSkipped(string Name) : MangaDexMessage;
public sealed record CoverError(string Text) : MangaDexMessage;
public sealed record FolderDone(string Name, int Ok, int Skipped, int Errors) : MangaDexMessage;
public sealed record DownloadDone(bool Cancelled) : MangaDexMessage;

/// <summary>A response from the MangaDex API.</summary>
public sealed record ApiResponse(int StatusCode, string Body)
{
    public JsonNode Json() => JsonNode.Parse(Body)!;
}

/// <summary>What a cover download of one series came to.</summary>
public readonly record struct DownloadCounts(int Ok, int Skipped, int Errors);

public static partial class MangaDex
{
    public const string UuidPattern = "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}";
    public const string Api = "https://api.mangadex.org";
    public static readonly IReadOnlyList<string> Ratings = new[] { "safe", "suggestive", "erotica", "pornographic" };
    public const string CoversDirName = "Covers";

    /// <summary>Cover language codes MangaDex uses. Custom codes outside this list still work.</summary>
    public static readonly IReadOnlyDictionary<string, string> Languages = new Dictionary<string, string>
    {
        ["ja"] = "Japanese", ["en"] = "English", ["ko"] = "Korean", ["zh"] = "Chinese (Simplified)",
        ["zh-hk"] = "Chinese (Traditional)", ["ms"] = "Malay", ["id"] = "Indonesian", ["th"] = "Thai",
        ["vi"] = "Vietnamese", ["tl"] = "Filipino", ["my"] = "Burmese", ["hi"] = "Hindi", ["bn"] = "Bengali",
        ["ta"] = "Tamil", ["es"] = "Spanish (Spain)", ["es-la"] = "Spanish (Latin America)",
        ["pt"] = "Portuguese (Portugal)", ["pt-br"] = "Portuguese (Brazil)", ["fr"] = "French",
        ["de"] = "German", ["it"] = "Italian", ["ru"] = "Russian", ["uk"] = "Ukrainian", ["pl"] = "Polish",
        ["nl"] = "Dutch", ["tr"] = "Turkish", ["ar"] = "Arabic", ["fa"] = "Persian", ["he"] = "Hebrew",
        ["cs"] = "Czech", ["sk"] = "Slovak", ["hu"] = "Hungarian", ["ro"] = "Romanian", ["bg"] = "Bulgarian",
        ["el"] = "Greek", ["hr"] = "Croatian", ["sr"] = "Serbian", ["lt"] = "Lithuanian", ["sv"] = "Swedish",
        ["da"] = "Danish", ["no"] = "Norwegian", ["fi"] = "Finnish", ["ca"] = "Catalan", ["mn"] = "Mongolian",
        ["kk"] = "Kazakh", ["ka"] = "Georgian", ["la"] = "Latin",
    };

    // ---------------------------------------------------------------- hooks (swapped in tests)

    internal static HttpClient Http = CreateHttpClient();
    internal static Action<TimeSpan> Sleep = Thread.Sleep;

    private static HttpClient CreateHttpClient() => HttpFactory.Create(TimeSpan.FromSeconds(15));

    internal static void ResetHooks()
    {
        Http = CreateHttpClient();
        Sleep = Thread.Sleep;
    }

    // ---------------------------------------------------------------- text helpers

    [GeneratedRegex(@"[,;\s]+")]
    private static partial Regex LocaleSeparators();

    [GeneratedRegex(@"\A[a-z]{2,3}(-[a-z]{2,4})?\z")]
    private static partial Regex LocaleCode();

    [GeneratedRegex(@"[^\p{L}\p{N}\s]")]
    private static partial Regex Symbols();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    /// <summary>"JA, en zh-hk" -> (["ja", "en", "zh-hk"], bad entries).</summary>
    public static (List<string> Codes, List<string> Bad) ParseLocales(string text)
    {
        var codes = new List<string>();
        var bad = new List<string>();
        foreach (var c in LocaleSeparators().Split(text.Trim().ToLowerInvariant()))
        {
            if (c.Length == 0) continue;
            if (!LocaleCode().IsMatch(c)) bad.Add(c);
            else if (!codes.Contains(c)) codes.Add(c);
        }
        return (codes, bad);
    }

    /// <summary>Lowercase, keep only letters/numbers, so symbols and Windows-swapped characters don't matter.</summary>
    public static string Norm(string s)
    {
        var sb = new StringBuilder();
        foreach (var r in CaseFold(s.Normalize(NormalizationForm.FormKC)).EnumerateRunes())
            if (Rune.IsLetterOrDigit(r) || Rune.IsNumber(r)) sb.Append(r.ToString());
        return sb.ToString();
    }

    // .NET has no case folding; lowercase plus the folds that differ from lowercase in common text.
    private static string CaseFold(string s) =>
        s.ToLowerInvariant().Replace("ß", "ss").Replace("ς", "σ").Replace("ſ", "s");

    public static string SearchQuery(string name)
    {
        var q = Symbols().Replace(name.Normalize(NormalizationForm.FormKC), " ");
        return Whitespace().Replace(q, " ").Trim();
    }

    public static bool IsHidden(string path, string name)
    {
        if (name.StartsWith('.')) return true;
        try { return (File.GetAttributes(path) & FileAttributes.Hidden) != 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    // ---------------------------------------------------------------- API

    private static string Str(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) ? s : node?.ToString() ?? "";

    private static string BuildUrl(string url, IEnumerable<KeyValuePair<string, string>>? query)
    {
        if (query is null) return url;
        var qs = string.Join("&", query.Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
        return qs.Length == 0 ? url : url + (url.Contains('?') ? "&" : "?") + qs;
    }

    /// <summary>GET with retries: network errors wait 2 s, "too many requests" waits 3 s. Null if every try failed.</summary>
    public static ApiResponse? ApiGet(string url, IEnumerable<KeyValuePair<string, string>>? query = null, int tries = 4)
    {
        for (var i = 0; i < tries; i++)
        {
            ApiResponse response;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, BuildUrl(url, query));
                request.Headers.Accept.ParseAdd("application/json");
                using var r = Http.Send(request);
                using var reader = new StreamReader(r.Content.ReadAsStream());
                response = new ApiResponse((int)r.StatusCode, reader.ReadToEnd());
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
            {
                Sleep(TimeSpan.FromSeconds(2));
                continue;
            }
            if (response.StatusCode == 429)
            {
                Sleep(TimeSpan.FromSeconds(3));
                continue;
            }
            return response;
        }
        return null;
    }

    private static JsonObject Title(JsonNode attrs) => attrs["title"] as JsonObject ?? new JsonObject();

    public static string PickTitle(JsonNode attrs)
    {
        var t = Title(attrs);
        if (t.ContainsKey("en")) return Str(t["en"]);
        return t.Select(kv => Str(kv.Value)).FirstOrDefault() ?? "(untitled)";
    }

    public static List<string> AllTitles(JsonNode attrs)
    {
        var titles = Title(attrs).Select(kv => Str(kv.Value)).ToList();
        if (attrs["altTitles"] is JsonArray alts)
            foreach (var alt in alts.OfType<JsonObject>())
                titles.AddRange(alt.Select(kv => Str(kv.Value)));
        return titles;
    }

    private static List<KeyValuePair<string, string>> Q(params (string Key, string Value)[] pairs) =>
        pairs.Select(p => KeyValuePair.Create(p.Key, p.Value)).ToList();

    /// <summary>Searches MangaDex for a folder name. Status is matched / uncertain / notfound.</summary>
    public static SearchOutcome SearchManga(string folderName)
    {
        var target = Norm(folderName);
        JsonArray? results = null;
        foreach (var query in new[] { folderName, SearchQuery(folderName) })
        {
            if (query.Length == 0) continue;
            var parameters = Q(("title", query), ("limit", "10"));
            parameters.AddRange(Ratings.Select(r => KeyValuePair.Create("contentRating[]", r)));
            var r = ApiGet($"{Api}/manga", parameters);
            if (r is null) return new SearchOutcome(MatchStatus.NotFound, null, [], "search failed (network)");
            if (r.StatusCode != 200) return new SearchOutcome(MatchStatus.NotFound, null, [], $"search failed (server error {r.StatusCode})");
            results = r.Json()["data"] as JsonArray ?? new JsonArray();
            if (results.Count > 0) break;
            Sleep(TimeSpan.FromSeconds(0.25));
        }

        if (results is null || results.Count == 0) return new SearchOutcome(MatchStatus.NotFound, null, [], "");

        var items = results.OfType<JsonObject>().ToList();
        Candidate Cand(JsonObject m) => new(Str(m["id"]), PickTitle(m["attributes"]!));
        var allCands = items.Select(Cand).ToList();

        var exact = items.Where(m => target.Length > 0
                                     && AllTitles(m["attributes"]!).Select(Norm).Contains(target)).ToList();
        if (exact.Count == 1)
            return new SearchOutcome(MatchStatus.Matched, Cand(exact[0]), allCands, "");
        if (exact.Count > 1)
            return new SearchOutcome(MatchStatus.Uncertain, null, exact.Select(Cand).ToList(), "several exact matches");

        var fuzzy = new List<(double Best, JsonObject M)>();
        foreach (var m in items)
        {
            var best = AllTitles(m["attributes"]!).Select(t => SequenceMatcher.Ratio(target, Norm(t))).DefaultIfEmpty(0).Max();
            if (best >= 0.75) fuzzy.Add((best, m));
        }
        if (fuzzy.Count > 0)
        {
            var ordered = fuzzy.OrderByDescending(x => x.Best).Select(x => Cand(x.M)).ToList();   // stable, like list.sort
            return new SearchOutcome(MatchStatus.Uncertain, null, ordered, "close matches only");
        }

        return new SearchOutcome(MatchStatus.NotFound, null, allCands, "");
    }

    public static string? FetchMangaTitle(string mangaId)
    {
        var r = ApiGet($"{Api}/manga/{mangaId}");
        if (r is null || r.StatusCode != 200) return null;
        return PickTitle(r.Json()["data"]!["attributes"]!);
    }

    // ---------------------------------------------------------------- workers

    /// <summary>
    /// Matches every visible folder under <paramref name="root"/> to a MangaDex series. Folders with a saved match
    /// are filled in instantly; folders that were uncertain / not found last time are reused unless
    /// <paramref name="research"/> is set; only the rest are searched.
    /// </summary>
    public static void ScanWorker(string root, IReadOnlyDictionary<string, SavedMatch> saved,
                                  IReadOnlyDictionary<string, CachedResult> cached, bool research,
                                  Action<MangaDexMessage> sink, CancellationToken cancel)
    {
        List<string> names;
        try
        {
            names = Directory.EnumerateFileSystemEntries(root).Select(Path.GetFileName).OfType<string>()
                             .OrderBy(n => n.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            sink(new ScanError(e.Message));
            return;
        }

        var folders = names.Where(n =>
        {
            var p = Path.Combine(root, n);
            return Directory.Exists(p) && !IsHidden(p, n);
        }).ToList();

        sink(new ScanTotal(folders.Count));

        var savedFolders = folders.Where(saved.ContainsKey).ToList();
        var rest = folders.Where(n => !saved.ContainsKey(n)).ToList();
        var cachedFolders = research ? new List<string>() : rest.Where(cached.ContainsKey).ToList();
        var cachedSet = cachedFolders.ToHashSet();
        var newFolders = rest.Where(n => !cachedSet.Contains(n)).ToList();

        foreach (var name in savedFolders)
        {
            var s = saved[name];
            sink(new ScanRow(name, MatchStatus.Saved, s.Id, s.Title, [], ""));
        }
        foreach (var name in cachedFolders)
        {
            var c = cached[name];
            sink(new ScanRow(name, c.Status, null, "", c.Candidates, c.Note));
        }
        sink(new ScanSaved(savedFolders.Count, cachedFolders.Count, newFolders.Count));

        var i = savedFolders.Count + cachedFolders.Count + 1;
        foreach (var name in newFolders)
        {
            if (cancel.IsCancellationRequested) break;
            sink(new ScanProgress(i++, name));
            var found = SearchManga(name);
            sink(new ScanRow(name, found.Status, found.Picked?.Id, found.Picked?.Title ?? "", found.Candidates, found.Note));
            Sleep(TimeSpan.FromSeconds(0.25));
        }
        sink(new ScanDone());
    }

    /// <summary>
    /// Write a cover without ever overwriting. Returns true if written, false if it already existed.
    /// Retries when Windows reports the folder or file as in use, which happens when antivirus, the search
    /// indexer or Explorer briefly locks a just-created folder or file.
    /// </summary>
    public static bool WriteNewFile(string coversDir, string name, byte[] data)
    {
        var target = Path.Combine(coversDir, name);
        var part = target + ".part";
        Exception? last = null;
        for (var attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                Directory.CreateDirectory(coversDir);
                if (File.Exists(target)) return false;
                File.WriteAllBytes(part, data);
                if (File.Exists(target))
                {
                    File.Delete(part);
                    return false;
                }
                File.Move(part, target);
                return true;
            }
            catch (Exception e) when (SafeZip.IsInUse(e))
            {
                last = e;
                Sleep(TimeSpan.FromSeconds(1 + attempt));
            }
        }
        throw last!;
    }

    /// <summary>Counts which cover languages exist for these manga (covers, and how many manga have them).</summary>
    public static void AvailabilityWorker(IEnumerable<string> mangaIds, Action<MangaDexMessage> sink, CancellationToken cancel)
    {
        var covers = new Dictionary<string, int>();
        var mangas = new Dictionary<string, HashSet<string?>>();
        var error = "";
        var ids = mangaIds.Distinct().ToList();

        for (var start = 0; start < ids.Count; start += 20)
        {
            long offset = 0, total = 1;
            while (offset < total && !cancel.IsCancellationRequested)
            {
                var parameters = Q(("limit", "100"), ("offset", offset.ToString(CultureInfo.InvariantCulture)));
                parameters.AddRange(ids.Skip(start).Take(20).Select(id => KeyValuePair.Create("manga[]", id)));
                var r = ApiGet($"{Api}/cover", parameters);
                if (r is null || r.StatusCode != 200)
                {
                    error = r is null ? "network error" : $"server error {r.StatusCode}";
                    break;
                }
                var res = r.Json();
                offset = (long)res["offset"]! + (long)res["limit"]!;
                total = (long)res["total"]!;
                foreach (var cover in res["data"]!.AsArray())
                {
                    var loc = (cover!["attributes"]!["locale"] is { } l ? Str(l) : "unknown").ToLowerInvariant();
                    covers[loc] = covers.GetValueOrDefault(loc) + 1;
                    var mid = (cover["relationships"] as JsonArray)?.OfType<JsonObject>()
                                  .Where(x => Str(x["type"]) == "manga").Select(x => Str(x["id"])).FirstOrDefault();
                    if (!mangas.TryGetValue(loc, out var set)) mangas[loc] = set = new HashSet<string?>();
                    set.Add(mid);
                }
                Sleep(TimeSpan.FromSeconds(0.25));
            }
            if (error.Length > 0 || cancel.IsCancellationRequested) break;
            sink(new AvailProgress(Math.Min(start + 20, ids.Count), ids.Count));
        }
        sink(new AvailDone(covers.ToDictionary(kv => kv.Key, kv => (kv.Value, mangas[kv.Key].Count)), error));
    }

    private static string ZFill(string s, int width) => s.PadLeft(width, '0');

    /// <summary>Download one series' covers into its Covers folder. <paramref name="locales"/> null/empty means every language.</summary>
    public static DownloadCounts DownloadCovers(string mangaId, string folderPath, IReadOnlyList<string>? locales,
                                                Action<MangaDexMessage> sink, CancellationToken cancel)
    {
        var coversDir = Path.Combine(folderPath, CoversDirName);
        HashSet<string> existing;
        try
        {
            existing = Directory.EnumerateFileSystemEntries(coversDir).Select(Path.GetFileName)
                                .Select(n => n!.ToLowerInvariant()).ToHashSet();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            existing = new HashSet<string>();
        }

        var claimed = new HashSet<string>();
        int ok = 0, skipped = 0, err = 0;
        long offset = 0, total = 1;

        while (offset < total && !cancel.IsCancellationRequested)
        {
            var parameters = Q(("limit", "100"), ("order[volume]", "asc"), ("offset", offset.ToString(CultureInfo.InvariantCulture)));
            parameters.Add(KeyValuePair.Create("manga[]", mangaId));
            if (locales is { Count: > 0 }) parameters.AddRange(locales.Select(l => KeyValuePair.Create("locales[]", l)));

            var r = ApiGet($"{Api}/cover", parameters);
            if (r is null)
            {
                sink(new CoverError("cover list  -  network error"));
                err++;
                break;
            }
            if (r.StatusCode != 200)
            {
                sink(new CoverError($"cover list  -  server error {r.StatusCode}"));
                err++;
                break;
            }
            var res = r.Json();
            offset = (long)res["offset"]! + (long)res["limit"]!;
            total = (long)res["total"]!;

            foreach (var cover in res["data"]!.AsArray())
            {
                if (cancel.IsCancellationRequested) break;
                if (Str(cover!["type"]) != "cover_art") continue;
                var attrs = cover["attributes"]!;
                var loc = (attrs["locale"] is { } l ? Str(l) : "unknown").ToUpperInvariant();
                var fileName = Str(attrs["fileName"]);
                var ext = fileName.Split('.')[^1];
                var volume = attrs["volume"] is { } v ? ZFill(Str(v), 2) : "NA";
                var name = $"Volume {volume} [{loc}].{ext}";
                if (claimed.Contains(name.ToLowerInvariant()))
                    name = $"Volume {volume} [{loc}] ({Str(cover["id"])[..Math.Min(8, Str(cover["id"]).Length)]}).{ext}";
                claimed.Add(name.ToLowerInvariant());

                if (existing.Contains(name.ToLowerInvariant()))
                {
                    skipped++;
                    sink(new CoverSkipped(name));
                    continue;
                }

                sink(new CoverFile(name));
                var url = $"https://mangadex.org/covers/{mangaId}/{fileName}";
                var reason = "";
                var saved = false;
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    byte[] content;
                    int status;
                    try
                    {
                        using var resp = Http.Send(new HttpRequestMessage(HttpMethod.Get, url));
                        using var ms = new MemoryStream();
                        resp.Content.ReadAsStream().CopyTo(ms);
                        content = ms.ToArray();
                        status = (int)resp.StatusCode;
                    }
                    catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
                    {
                        reason = e.Message;
                        Sleep(TimeSpan.FromSeconds(2));
                        continue;
                    }
                    if (status != 200 || content.Length == 0)
                    {
                        reason = $"server error {status}";
                        Sleep(TimeSpan.FromSeconds(2));
                        continue;
                    }
                    try
                    {
                        if (WriteNewFile(coversDir, name, content)) ok++;
                        else skipped++;
                        saved = true;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        reason = $"could not save file: {e.Message}";
                    }
                    break;
                }
                if (!saved)
                {
                    err++;
                    sink(new CoverError($"{name}  -  failed ({reason})"));
                }
                Sleep(TimeSpan.FromSeconds(0.25));
            }
        }
        return new DownloadCounts(ok, skipped, err);
    }

    /// <summary>jobs: (folder name, folder path, manga id); locales: list of codes, null = all.</summary>
    public static void DownloadWorker(IReadOnlyList<(string Name, string Path, string MangaId)> jobs,
                                      IReadOnlyList<string>? locales, Action<MangaDexMessage> sink, CancellationToken cancel)
    {
        sink(new DownloadTotal(jobs.Count));
        for (var i = 0; i < jobs.Count; i++)
        {
            if (cancel.IsCancellationRequested) break;
            var (name, path, mid) = jobs[i];
            sink(new FolderStart(name, i + 1));
            var c = DownloadCovers(mid, path, locales, sink, cancel);
            sink(new FolderDone(name, c.Ok, c.Skipped, c.Errors));
        }
        sink(new DownloadDone(cancel.IsCancellationRequested));
    }
}
