using System.Collections.Concurrent;
using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MangaToolkit.CbzMeta;

// The local Mangabaka dump (series.jsonl): index, fuzzy title match, metadata extraction (was cbzmeta/dump.py).
//
// series.jsonl is a big JSON-lines file you download yourself. Only a slim index of every entry (titles
// plus the byte offset of its line) is kept in memory, and cached in series_index.cache; the full entry
// is read straight from the file when a match is picked.

/// <summary>What the matcher needs to know about one dump entry; the full entry is read from the file by <see cref="Offset"/>.</summary>
public sealed class DumpEntry
{
    public long? Id { get; init; }
    public string State { get; init; } = "";
    public long? MergedWith { get; init; }
    public string? Title { get; init; }
    public string? NativeTitle { get; init; }
    public string? RomanizedTitle { get; init; }
    /// <summary>Every title under secondary_titles, in file order.</summary>
    public IReadOnlyList<string> SecondaryTitles { get; init; } = Array.Empty<string>();
    /// <summary>Byte offset of the entry's line in series.jsonl.</summary>
    public long Offset { get; init; }
}

/// <summary>The download was cancelled by the user.</summary>
public sealed class DownloadCancelled : OperationCanceledException
{
    public DownloadCancelled() : base("The download was cancelled.") { }
}

public static partial class Dump
{
    public const string DumpUrl = "https://api.mangabaka.org/v1/database/series.jsonl.tar.gz";

    private static readonly object LoadLock = new();
    private static List<DumpEntry> _index = new();
    private static bool _loaded;
    private static string _dumpPath = FindDumpPath();

    private static (Dictionary<long, long> MergeMap, HashSet<long> ActiveIds)? _mergeCache;
    private static int _mergeCacheSize;
    private static Dictionary<long, DumpEntry>? _idIndex;
    private static int _idIndexSize = -1;

    internal static HttpClient Http = HttpFactory.Create(TimeSpan.FromSeconds(60));

    // ------------------------------------------------------------------ where things are

    public static string IndexCachePath => Path.Combine(Settings.DataDir, "series_index.cache");

    public static string DumpPath => _dumpPath;

    /// <summary>series.jsonl in the data folder, or next to the exe.</summary>
    public static string FindDumpPath()
    {
        foreach (var folder in new[] { Settings.DataDir, Settings.BaseDir })
        {
            var path = Path.Combine(folder, "series.jsonl");
            if (File.Exists(path)) return path;
        }
        return Path.Combine(Settings.DataDir, "series.jsonl");
    }

    public static bool IsAvailable()
    {
        _dumpPath = FindDumpPath();
        return File.Exists(_dumpPath);
    }

    /// <summary>The loaded index (empty until <see cref="EnsureLoaded"/>).</summary>
    public static IReadOnlyList<DumpEntry> LocalDump => _index;

    /// <summary>Tests only: forget everything and look for the dump again.</summary>
    internal static void ResetState()
    {
        lock (LoadLock) Reset();
        _dumpPath = FindDumpPath();
        Http = HttpFactory.Create(TimeSpan.FromSeconds(60));
    }

    /// <summary>Tests only: use this index instead of loading one.</summary>
    internal static void SetIndexForTests(List<DumpEntry> entries, string? dumpPath = null)
    {
        lock (LoadLock)
        {
            Reset();
            _index = entries;
            _loaded = true;
            if (dumpPath is not null) _dumpPath = dumpPath;
        }
    }

    private static void Reset()
    {
        _loaded = false;
        _index = new List<DumpEntry>();
        _mergeCache = null;
        _idIndex = null;
        ClearMatchCache();
    }

    // ------------------------------------------------------------------ the index and its cache

    private const string CacheMagic = "MTKIDX01";

    private static (long Size, long Mtime) Signature()
    {
        var info = new FileInfo(_dumpPath);
        return (info.Length, new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeSeconds());
    }

    private static void WriteString(BinaryWriter w, string? s)
    {
        w.Write(s is not null);
        if (s is not null) w.Write(s);
    }

    private static string? ReadString(BinaryReader r) => r.ReadBoolean() ? r.ReadString() : null;

    private static List<DumpEntry>? LoadIndexFromCache()
    {
        try
        {
            using var r = new BinaryReader(File.OpenRead(IndexCachePath), Encoding.UTF8);
            if (r.ReadString() != CacheMagic) return null;
            var (size, mtime) = Signature();
            if (r.ReadInt64() != size || r.ReadInt64() != mtime) return null;

            var count = r.ReadInt32();
            var index = new List<DumpEntry>(count);
            for (var i = 0; i < count; i++)
            {
                var id = r.ReadBoolean() ? r.ReadInt64() : (long?)null;
                var state = r.ReadString();
                var merged = r.ReadBoolean() ? r.ReadInt64() : (long?)null;
                var title = ReadString(r);
                var native = ReadString(r);
                var romanized = ReadString(r);
                var secondary = new string[r.ReadInt32()];
                for (var s = 0; s < secondary.Length; s++) secondary[s] = r.ReadString();
                index.Add(new DumpEntry
                {
                    Id = id, State = state, MergedWith = merged, Title = title, NativeTitle = native,
                    RomanizedTitle = romanized, SecondaryTitles = secondary, Offset = r.ReadInt64(),
                });
            }
            return index;
        }
        catch (Exception)
        {
            return null;                                         // missing, old format, truncated: rebuild
        }
    }

    private static void SaveIndexToCache(List<DumpEntry> index)
    {
        try
        {
            var tmp = IndexCachePath + ".tmp";
            using (var w = new BinaryWriter(File.Create(tmp), Encoding.UTF8))
            {
                w.Write(CacheMagic);
                var (size, mtime) = Signature();
                w.Write(size);
                w.Write(mtime);
                w.Write(index.Count);
                foreach (var e in index)
                {
                    w.Write(e.Id.HasValue);
                    if (e.Id.HasValue) w.Write(e.Id.Value);
                    w.Write(e.State);
                    w.Write(e.MergedWith.HasValue);
                    if (e.MergedWith.HasValue) w.Write(e.MergedWith.Value);
                    WriteString(w, e.Title);
                    WriteString(w, e.NativeTitle);
                    WriteString(w, e.RomanizedTitle);
                    w.Write(e.SecondaryTitles.Count);
                    foreach (var t in e.SecondaryTitles) w.Write(t);
                    w.Write(e.Offset);
                }
            }
            File.Move(tmp, IndexCachePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Could not write index cache: {e.Message}");
        }
    }

    /// <summary>Lines of a stream as raw bytes, each with its line ending, split on \n only (so offsets are exact).</summary>
    private static IEnumerable<byte[]> ReadRawLines(Stream stream)
    {
        var buffer = new byte[1 << 20];
        var line = new MemoryStream();
        int n;
        while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            var start = 0;
            while (start < n)
            {
                var i = Array.IndexOf(buffer, (byte)'\n', start, n - start);
                if (i < 0)
                {
                    line.Write(buffer, start, n - start);
                    break;
                }
                line.Write(buffer, start, i + 1 - start);
                yield return line.ToArray();
                line.SetLength(0);
                start = i + 1;
            }
        }
        if (line.Length > 0) yield return line.ToArray();
    }

    private static bool IsBlank(byte[] line) => line.All(b => b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or 0x0B or 0x0C);

    private static string? StringOrNull(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long? LongOrNull(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;

    private static DumpEntry ToEntry(JsonElement raw, long offset)
    {
        var secondary = new List<string>();
        if (raw.TryGetProperty("secondary_titles", out var st) && st.ValueKind == JsonValueKind.Object)
        {
            foreach (var lang in st.EnumerateObject())
            {
                if (lang.Value.ValueKind != JsonValueKind.Array) continue;
                foreach (var t in lang.Value.EnumerateArray())
                    if (t.ValueKind == JsonValueKind.Object && StringOrNull(t, "title") is { Length: > 0 } title)
                        secondary.Add(title);
            }
        }
        return new DumpEntry
        {
            Id = LongOrNull(raw, "id"),
            State = StringOrNull(raw, "state") ?? "",
            MergedWith = LongOrNull(raw, "merged_with"),
            Title = StringOrNull(raw, "title"),
            NativeTitle = StringOrNull(raw, "native_title"),
            RomanizedTitle = StringOrNull(raw, "romanized_title"),
            SecondaryTitles = secondary,
            Offset = offset,
        };
    }

    private static List<DumpEntry> BuildIndex(Action<long, long, string>? progress)
    {
        var index = new List<DumpEntry>();
        var total = new FileInfo(_dumpPath).Length;
        using var f = new FileStream(_dumpPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20);
        long offset = 0;
        var number = 0;
        foreach (var line in ReadRawLines(f))
        {
            if (progress is not null && number++ % 2000 == 0) progress(offset, total, "Indexing series");
            if (IsBlank(line))
            {
                offset += line.Length;
                continue;
            }
            using var doc = JsonDocument.Parse(line);
            // store ONLY what the fuzzy matcher needs + the file offset
            index.Add(ToEntry(doc.RootElement, offset));
            offset += line.Length;
        }
        return index;
    }

    /// <summary>
    /// Load the index once (slow the first time the dump changes). Returns how many series it holds, 0 when
    /// series.jsonl is missing or unreadable. Safe to call from any thread.
    /// </summary>
    public static int EnsureLoaded(Action<long, long, string>? progress = null)
    {
        lock (LoadLock)
        {
            if (_loaded) return _index.Count;
            if (!IsAvailable()) return 0;

            var cached = LoadIndexFromCache();
            if (cached is not null)
            {
                _index = cached;
                Log.Info($"Loaded {_index.Count} series from index cache.");
            }
            else
            {
                Log.Info("Building lightweight memory index from dump (first run or dump changed)...");
                try
                {
                    _index = BuildIndex(progress);
                }
                catch (Exception e)
                {
                    Log.Error($"Failed to load local dump: {e.Message}");
                    return 0;
                }
                Log.Info($"Loaded {_index.Count} series into lightweight index.");
                SaveIndexToCache(_index);
            }
            _idIndex = null;
            _mergeCache = null;
            ClearMatchCache();
            _loaded = true;
            return _index.Count;
        }
    }

    // ------------------------------------------------------------------ downloading the dump

    /// <summary>
    /// Download the newest dump, swap it in and re-index. The old file stays until the new one is complete.
    /// <paramref name="progress"/>(current, total, text). Returns the series count.
    /// </summary>
    public static int DownloadDump(Action<long, long, string> progress, CancellationToken cancel)
    {
        var target = Path.Combine(Settings.DataDir, "series.jsonl");
        string archive = target + ".tar.gz.part", partial = target + ".part";

        void Copy(Stream src, Stream dst, long total, string text)
        {
            var buffer = new byte[1 << 20];
            int n;
            while (true)
            {
                if (cancel.IsCancellationRequested) throw new DownloadCancelled();
                if ((n = src.Read(buffer, 0, buffer.Length)) <= 0) return;
                dst.Write(buffer, 0, n);
                var done = dst.Position;
                progress(done * 1000 / Math.Max(total, 1), 1000,
                         string.Create(CultureInfo.InvariantCulture, $"{text} {done / 1e6:N0} / {total / 1e6:N0} MB"));
            }
        }

        try
        {
            using (var response = Http.Send(new HttpRequestMessage(HttpMethod.Get, DumpUrl), HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength ?? 0;
                using (var src = response.Content.ReadAsStream())
                using (var dst = File.Create(archive))
                    Copy(src, dst, total, "Downloading");
                if (total > 0 && new FileInfo(archive).Length != total)
                    throw new InvalidDataException("The download was cut short.");
            }

            // a truncated download fails here (the gzip trailer and the tar sizes are checked)
            using (var gz = new GZipStream(File.OpenRead(archive), CompressionMode.Decompress))
            using (var tar = new TarReader(gz))
            {
                var found = false;
                while (tar.GetNextEntry() is { } member)
                {
                    if (member.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)
                        || !member.Name.EndsWith(".jsonl", StringComparison.Ordinal)) continue;
                    using (var src = member.DataStream!)
                    using (var dst = File.Create(partial))
                    {
                        Copy(src, dst, member.Length, "Unpacking");
                        if (dst.Length != member.Length) throw new InvalidDataException("The download was cut short.");
                    }
                    found = true;
                    break;
                }
                if (!found) throw new InvalidDataException("The download has no .jsonl file in it.");
            }

            if (cancel.IsCancellationRequested) throw new DownloadCancelled();
            lock (LoadLock)
            {
                File.Move(partial, target, overwrite: true);
                _dumpPath = target;
                Reset();
            }
        }
        finally
        {
            foreach (var path in new[] { archive, partial })
            {
                try { if (File.Exists(path)) File.Delete(path); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        return EnsureLoaded(progress);
    }

    // ------------------------------------------------------------------ title matching

    private static readonly ConcurrentDictionary<string, string> RomajiCache = new();
    private static readonly Regex KeepChars = new(@"[^\p{L}\p{N}_\s'.!?:;]", RegexOptions.CultureInvariant);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.CultureInvariant);

    /// <summary>Lower-case, straighten apostrophes, drop accents, turn dashes into spaces and keep only letters,
    /// digits and a little punctuation. Cached.</summary>
    public static string NormalizeRomajiCached(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return RomajiCache.GetOrAdd(text, t =>
        {
            var sb = new StringBuilder(t.ToLowerInvariant());
            for (var i = 0; i < sb.Length; i++)
                if (Constants.ApostropheMap.TryGetValue(sb[i], out var plain)) sb[i] = plain;
            // Marks left after decomposing are removed by the character filter below, as in the original.
            var s = sb.ToString().Normalize(NormalizationForm.FormKD)
                      .Replace("–", " ").Replace("—", " ").Replace("-", " ");
            s = KeepChars.Replace(s, "");
            return Spaces.Replace(s, " ").Trim();
        });
    }

    public static bool IsValidSourceId(string? sourceId, string sourceName)
    {
        if (sourceId is null || sourceId.Trim() is "" or "null" or "None" or "0") return false;

        // Numeric IDs for most sources
        if (sourceName is "my_anime_list" or "anilist" or "kitsu" or "shikimori" or "anime_news_network")
        {
            var id = sourceId.Trim('"').Replace("-", "").Replace("_", "");
            return id.Length > 0 && id.All(c => char.IsLetter(c) || char.IsNumber(c));
        }

        // Anime-planet, Mangaupdates use slugs
        if (sourceName is "manga_updates" or "anime_planet")
            return SlugPattern().IsMatch(sourceId.Trim('"'));

        return true;
    }

    [GeneratedRegex(@"^[a-zA-Z0-9-]+$")]
    private static partial Regex SlugPattern();

    /// <summary>Map of merged entries to the entry they were merged into, and the ids of the active entries.</summary>
    public static (Dictionary<long, long> MergeMap, HashSet<long> ActiveIds) BuildMergeMap(IEnumerable<DumpEntry> entries)
    {
        var mergeMap = new Dictionary<long, long>();
        var activeIds = new HashSet<long>();
        foreach (var entry in entries)
        {
            if (entry.Id is not { } id) continue;
            var state = entry.State.ToLowerInvariant();
            if (state == "merged" && entry.MergedWith is { } target && target != 0) mergeMap[id] = target;
            else if (state == "active") activeIds.Add(id);
        }
        return (mergeMap, activeIds);
    }

    /// <summary>Follow a merged entry to the entry it ended up in.</summary>
    public static long? ResolveMergedEntry(long? entryId, Dictionary<long, long> mergeMap)
    {
        var original = entryId;
        var visited = new HashSet<long>();
        while (entryId is { } current && mergeMap.TryGetValue(current, out var next) && !visited.Contains(current))
        {
            visited.Add(current);
            entryId = next;
            if (visited.Count > 10)
            {
                Log.Warning($"Merge chain too long for ID {original}, stopping at {entryId}");
                break;
            }
        }
        return entryId;
    }

    private static (Dictionary<long, long> MergeMap, HashSet<long> ActiveIds) GetCachedMergeMap()
    {
        var dump = _index;
        if (dump.Count == 0) return (new Dictionary<long, long>(), new HashSet<long>());
        if (_mergeCache is null || _mergeCacheSize != dump.Count)
        {
            Log.Info("Building merge map cache...");
            _mergeCache = BuildMergeMap(dump);
            _mergeCacheSize = dump.Count;
            Log.Info($"Merge map built: {_mergeCache.Value.MergeMap.Count} merges, {_mergeCache.Value.ActiveIds.Count} active entries");
        }
        return _mergeCache.Value;
    }

    private static Dictionary<long, DumpEntry> GetIdIndex()
    {
        var dump = _index;
        if (_idIndex is null || _idIndexSize != dump.Count)
        {
            var map = new Dictionary<long, DumpEntry>();
            foreach (var e in dump)
                if (e.Id is { } id) map[id] = e;
            _idIndex = map;
            _idIndexSize = dump.Count;
        }
        return _idIndex;
    }

    // The last 1000 searches, so typing or re-running the same title doesn't scan the whole dump again.
    private const int MatchCacheSize = 1000;
    private static readonly Dictionary<string, List<DumpEntry>> MatchCache = new();
    private static readonly Queue<string> MatchCacheOrder = new();

    private static void ClearMatchCache()
    {
        lock (MatchCache)
        {
            MatchCache.Clear();
            MatchCacheOrder.Clear();
        }
    }

    /// <summary>The (up to 30) entries whose titles best match, best first. Merged entries resolve to their target.</summary>
    public static List<DumpEntry> FindBestMatchCachedMergeAware(string title)
    {
        lock (MatchCache)
        {
            if (MatchCache.TryGetValue(title, out var hit)) return new List<DumpEntry>(hit);
        }
        var result = FindMatches(title);
        lock (MatchCache)
        {
            if (MatchCache.TryAdd(title, result))
            {
                MatchCacheOrder.Enqueue(title);
                if (MatchCacheOrder.Count > MatchCacheSize) MatchCache.Remove(MatchCacheOrder.Dequeue());
            }
        }
        return new List<DumpEntry>(result);
    }

    private static List<DumpEntry> FindMatches(string title)
    {
        var dump = _index;
        if (dump.Count == 0) return new List<DumpEntry>();

        var searchTerm = title.Trim();
        if (searchTerm.Length == 0) return new List<DumpEntry>();

        var (mergeMap, _) = GetCachedMergeMap();
        var searchNorm = NormalizeRomajiCached(searchTerm);
        var searchWords = Spaces.Split(searchNorm).Where(w => w.Length > 0).ToHashSet();
        var searchLen = searchNorm.Length;

        var matches = new List<(DumpEntry Entry, int Score)>();
        var processedFinalIds = new HashSet<long?>();            // avoid duplicates

        foreach (var entry in dump)
        {
            // Completely skip merged entries early
            if (entry.State.ToLowerInvariant() == "merged") continue;

            var finalId = ResolveMergedEntry(entry.Id, mergeMap);
            if (processedFinalIds.Contains(finalId)) continue;

            DumpEntry actual;
            if (finalId != entry.Id)
            {
                if (finalId is not { } fid || !GetIdIndex().TryGetValue(fid, out var target)) continue;
                actual = target;
            }
            else
            {
                actual = entry;
            }

            var texts = new List<string>();
            foreach (var val in new[] { actual.Title, actual.NativeTitle, actual.RomanizedTitle })
                if (!string.IsNullOrEmpty(val)) texts.Add(val);
            texts.AddRange(actual.SecondaryTitles);

            var bestScore = 0;
            foreach (var text in texts)
            {
                var textNorm = NormalizeRomajiCached(text);

                if (textNorm == searchNorm)                                        // exact match
                {
                    bestScore = 100;
                    break;
                }
                if (textNorm.Contains(searchNorm, StringComparison.Ordinal))      // substring
                {
                    var ratio = (double)searchLen / textNorm.Length;
                    if (ratio > 0.4)
                        bestScore = Math.Max(bestScore, Math.Min(95, (int)(65 + ratio * 30)));
                }
                else if (searchNorm.Contains(textNorm, StringComparison.Ordinal) && textNorm.Length >= 4)   // reverse substring
                {
                    var ratio = (double)textNorm.Length / searchLen;
                    if (ratio > 0.4)
                        bestScore = Math.Max(bestScore, Math.Min(85, (int)(50 + ratio * 35)));
                }
                else
                {
                    // Word overlap: the strict `overlap >= min(2, number of search words)` rule keeps
                    // single-word matches from producing false positives
                    var textWords = Spaces.Split(textNorm).Where(w => w.Length > 0).ToHashSet();
                    var overlap = searchWords.Count(textWords.Contains);
                    if (overlap > 0 && overlap >= Math.Min(2, searchWords.Count))
                    {
                        var overlapRatio = searchWords.Count > 0 ? (double)overlap / searchWords.Count : 0;
                        var textCoverage = textWords.Count > 0 ? (double)overlap / textWords.Count : 0;
                        if (overlapRatio >= 0.5)
                            bestScore = Math.Max(bestScore, (int)(45 + overlapRatio * 30));
                        else if (textCoverage >= 0.6 && overlapRatio >= 0.3)
                            bestScore = Math.Max(bestScore, (int)(40 + textCoverage * 25));
                    }

                    // Character-level fuzzy matching for short terms
                    if (bestScore < 50 && searchNorm.Length <= 6)
                    {
                        var searchChars = searchNorm.Replace(" ", "").EnumerateRunes().ToHashSet();
                        var textChars = textNorm.Replace(" ", "").EnumerateRunes().ToHashSet();
                        var charOverlap = searchChars.Count(textChars.Contains);
                        if (charOverlap >= Math.Max(3, searchChars.Count * 0.8))
                            bestScore = Math.Max(bestScore, (int)(30 + (double)charOverlap / searchChars.Count * 20));
                    }
                }
            }

            if (bestScore >= 65)
            {
                matches.Add((actual, bestScore));
                processedFinalIds.Add(finalId);
                if (bestScore == 100 && matches.Count >= 30) break;      // fast exit for exact matches
            }
        }

        return matches.OrderByDescending(m => m.Score).Take(30).Select(m => m.Entry).ToList();   // one stable sort at the end
    }

    // ------------------------------------------------------------------ reading full entries

    private static JsonObject ReadEntryAt(FileStream f, long offset)
    {
        f.Seek(offset, SeekOrigin.Begin);
        var line = new MemoryStream();
        int b;
        while ((b = f.ReadByte()) >= 0)
        {
            line.WriteByte((byte)b);
            if (b == '\n') break;
        }
        return (JsonObject)JsonNode.Parse(line.ToArray())!;
    }

    /// <summary>Full metadata for the best matches of a title, best first. Empty if nothing matches.</summary>
    public static List<Metadata> GetMetadataFromDump(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return new List<Metadata>();

        Log.Info($"Fetching metadata for: {title}");
        var matches = FindBestMatchCachedMergeAware(title);
        if (matches.Count > 0)
        {
            try
            {
                var results = new List<Metadata>();
                // Open the file once to grab the full JSON for the top matches
                using var f = new FileStream(_dumpPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                foreach (var match in matches)
                    results.Add(ExtractMetadata(ReadEntryAt(f, match.Offset)));
                Log.Info($"Found {results.Count} local matches");
                return results;
            }
            catch (Exception e)
            {
                Log.Error($"Error processing local matches: {e.Message}");
            }
        }
        Log.Info($"No metadata found locally for: {title}");
        return new List<Metadata>();
    }

    /// <summary>Metadata of the entry with this Mangabaka id (following merges), or null.</summary>
    public static Metadata? GetMetadataFromDumpById(string entryId)
    {
        if (_index.Count == 0) return null;
        if (!long.TryParse(entryId.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        {
            Log.Error($"Error fetching by ID: invalid literal for an id: '{entryId}'");
            return null;
        }
        return GetMetadataFromDumpById(id);
    }

    public static Metadata? GetMetadataFromDumpById(long entryId)
    {
        if (_index.Count == 0) return null;
        try
        {
            var (mergeMap, _) = GetCachedMergeMap();
            var finalId = ResolveMergedEntry(entryId, mergeMap);
            if (finalId is { } fid && GetIdIndex().TryGetValue(fid, out var entry))
            {
                using var f = new FileStream(_dumpPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                return ExtractMetadata(ReadEntryAt(f, entry.Offset));      // jump straight to the entry's line
            }
        }
        catch (Exception e)
        {
            Log.Error($"Error fetching by ID: {e.Message}");
        }
        return null;
    }

    // ------------------------------------------------------------------ turning one dump entry into ComicInfo-style fields

    /// <summary>Python's str() of a JSON value: strings as they are, numbers as written, booleans as True/False.</summary>
    private static string PyStr(JsonNode? node) => node switch
    {
        null => "None",
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v when v.TryGetValue<bool>(out var b) => b ? "True" : "False",
        JsonValue v => v.ToJsonString(),
        _ => node.ToJsonString(),
    };

    private static string SafeGet(JsonObject obj, string key, string def = "") =>
        obj[key] is { } node ? PyStr(node) : def;

    private static List<string> SafeList(JsonNode? val) => val switch
    {
        JsonArray a => a.Select(PyStr).ToList(),
        JsonValue v when v.TryGetValue<string>(out var s) => new List<string> { s },
        _ => new List<string>(),
    };

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static bool IsTrue(JsonNode? node) =>
        node is JsonValue v && ((v.TryGetValue<bool>(out var b) && b) || (v.TryGetValue<double>(out var d) && d == 1));

    private static readonly string[] SourceNames =
        { "manga_updates", "my_anime_list", "anilist", "anime_planet", "kitsu", "shikimori", "anime_news_network" };

    /// <summary>Turn one dump entry into ComicInfo-style fields (plus the helper keys type, content_rating, entry_id,
    /// _total_chapters, _final_volume). Pass <paramref name="filename"/> to also fill Number and a fallback Series.</summary>
    public static Metadata ExtractMetadata(JsonObject entry, string? filename = null)
    {
        var extractedLinks = new List<string>();

        // 1. The Mangabaka link of the entry itself
        if (Util.IsTruthy(entry["id"]))
            extractedLinks.Add($"https://mangabaka.org/{PyStr(entry["id"]).Trim()}");

        // 2. links_v2 (local dump format: a list of link objects)
        if (entry["links_v2"] is JsonArray linksV2)
        {
            foreach (var item in linksV2.OfType<JsonObject>())
            {
                var type = item["type"] is { } t ? Text(t) : "";
                var lang = item["language"] is { } l ? Text(l) : "unknown";
                var url = Text(item["url"]);
                if (type is not null && lang is not null && Constants.AllowedWeblinkTypes.Contains(type)
                    && Constants.AllowedWeblinkLanguages.Contains(lang) && !string.IsNullOrEmpty(url))
                    extractedLinks.Add(url);
            }
        }

        // 3. links built from the source ids (AniList, MangaUpdates, ...)
        if (entry["source"] is JsonObject source)
        {
            foreach (var name in SourceNames)
            {
                if (source[name] is not JsonObject data) continue;
                var id = data["id"] is { } idNode ? PyStr(idNode) : null;
                if (IsValidSourceId(id, name))
                    extractedLinks.Add(Constants.SourceUrlPatterns[name] + id!.Trim().Trim('"'));
            }
        }
        var webLinks = CleanLinks(string.Join("; ", extractedLinks));

        // Publisher: a single one is the Publisher; with several, the preferred type is and all go in Imprint
        var pubText = "";
        var imprintText = "";
        if (entry["publishers"] is JsonArray publishers)
        {
            var infos = new List<(string Name, string Type)>();
            foreach (var p in publishers.OfType<JsonObject>())
            {
                if (!Util.IsTruthy(p["name"]) || !Util.IsTruthy(p["type"])) continue;
                var name = PyStr(p["name"]).Trim();
                var ptype = PyStr(p["type"]).Trim();
                if (name.Length > 0) infos.Add((name, ptype));
            }
            if (infos.Count == 1)
            {
                pubText = infos[0].Name;
            }
            else if (infos.Count > 1)
            {
                var preferred = infos.Where(i => Constants.PreferredPublisherTypes.Contains(i.Type.ToLowerInvariant())).ToList();
                pubText = (preferred.Count > 0 ? preferred[0] : infos[0]).Name;
                imprintText = string.Join(", ", infos.Select(i => $"{i.Name} ({i.Type})"));
            }
        }

        // Titles (Mangabaka API v2)
        var titles = (entry["titles"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
        var seriesTitle = PickSeriesTitle(titles);
        var localized = GetLocalizedTitles(titles);
        if (seriesTitle.Length == 0) seriesTitle = SafeGet(entry, "title");   // legacy title field

        // Year / Month / Day from published.start_date
        string startYear = "", startMonth = "", startDay = "";
        if (entry["published"] is JsonObject published && Text(published["start_date"]) is { Length: > 0 } startDate)
        {
            var parts = startDate.Split('-');
            if (parts[0].Length > 0) startYear = parts[0];
            if (parts.Length >= 2 && parts[1].Length > 0 && TryInt(parts[1], out var month)) startMonth = month;
            if (parts.Length >= 3 && parts[2].Length > 0 && TryInt(parts[2], out var day)) startDay = day;
        }

        var contentRating = SafeGet(entry, "content_rating");
        var ageRating = "";
        if (contentRating.Length > 0)
            ageRating = Constants.AgeRatingMapping.TryGetValue(contentRating.ToLowerInvariant(), out var mapped) ? mapped : contentRating;

        // Chapter number and title from the file name, if one is given
        var chapterNumber = "";
        var filenameTitle = "";
        if (filename is not null)
        {
            var baseName = Util.BaseName(filename);
            var noExt = Util.SplitExt(baseName).Root;
            var chapterMatch = Constants.ChapterPattern.Match(noExt);
            var episodeMatch = Constants.EpisodePattern.Match(noExt);
            var issueMatch = Constants.IssuePattern.Match(noExt);
            if (chapterMatch.Success) chapterNumber = chapterMatch.Groups[1].Value;
            else if (issueMatch.Success) chapterNumber = issueMatch.Groups[1].Value;
            else if (episodeMatch.Success) chapterNumber = episodeMatch.Groups[1].Value;

            filenameTitle = Constants.ExtensionPattern.Replace(baseName, "");
            filenameTitle = Constants.ChapterPattern.Replace(filenameTitle, "");
            filenameTitle = Constants.IssuePattern.Replace(filenameTitle, "");
            filenameTitle = Constants.VolumePattern.Replace(filenameTitle, "");
            filenameTitle = Constants.BracketContentPattern.Replace(filenameTitle, "");
            filenameTitle = Constants.ParenContentPattern.Replace(filenameTitle, "");
            filenameTitle = Constants.WhitespacePattern.Replace(filenameTitle, " ").Trim();
        }

        var finished = SafeGet(entry, "status").ToLowerInvariant() is "completed" or "canceled" or "cancelled";
        var finalVolume = SafeGet(entry, "final_volume");
        var totalChapters = SafeGet(entry, "total_chapters");

        return new Metadata
        {
            ["Title"] = "",
            ["Series"] = seriesTitle.Length > 0 ? seriesTitle : filenameTitle,
            ["Number"] = chapterNumber,
            ["Volume"] = "",
            ["Summary"] = CleanHtmlDescription(SafeGet(entry, "description")),
            ["Writer"] = string.Join(", ", SafeList(entry["authors"])),
            ["CoverArtist"] = string.Join(", ", SafeList(entry["artists"])),
            ["Publisher"] = pubText,
            ["Imprint"] = imprintText,
            ["GTIN"] = "",
            ["Genre"] = string.Join(", ", SafeList(entry["genres"])),
            ["Tags"] = string.Join(", ", SafeList(entry["tags"])),
            ["Year"] = startYear,
            ["Month"] = startMonth,
            ["Day"] = startDay,
            ["LanguageISO"] = SafeGet(entry, "lang", "en"),
            ["Web"] = webLinks,
            ["Count"] = finished ? (finalVolume.Length > 0 ? finalVolume : totalChapters) : "",
            ["_total_chapters"] = finished ? totalChapters : "",
            ["_final_volume"] = finished ? finalVolume : "",
            ["PageCount"] = "",
            ["Teams"] = "",
            ["Locations"] = "",
            ["LocalizedSeries"] = localized,
            ["Format"] = "",
            ["AgeRating"] = ageRating,
            ["type"] = SafeGet(entry, "type"),
            ["content_rating"] = contentRating,
            ["entry_id"] = SafeGet(entry, "id"),
        };
    }

    private static bool TryInt(string text, out string result)
    {
        var ok = int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n);
        result = n.ToString(CultureInfo.InvariantCulture);
        return ok;
    }

    private static string PickSeriesTitle(List<JsonObject> titles)
    {
        foreach (var rule in Constants.SeriesTitlePriority)
        {
            foreach (var t in titles)
            {
                if (Text(t["language"]) != rule.Lang || IsTrue(t["is_primary"]) != rule.IsPrimary) continue;
                if (rule.Trait is null || HasTrait(t["traits"], rule.Trait))
                    return Text(t["title"]) ?? "";
            }
        }
        return "";
    }

    private static bool HasTrait(JsonNode? traits, string trait) => traits switch
    {
        JsonArray a => a.Any(x => Text(x) == trait),
        JsonValue v when v.TryGetValue<string>(out var s) => s.Contains(trait, StringComparison.Ordinal),
        _ => false,
    };

    /// <summary>Every title in an allowed language, once each, joined with ", ".</summary>
    private static string GetLocalizedTitles(List<JsonObject> titles)
    {
        var seen = new HashSet<string>();
        var result = new List<string>();
        foreach (var t in titles)
        {
            var lang = Text(t["language"]) ?? "";
            var value = (Text(t["title"]) ?? "").Trim();
            if (Constants.AllowedLocalizedLanguages.Contains(lang) && value.Length > 0 && seen.Add(value))
                result.Add(value);
        }
        return string.Join(", ", result);
    }

    /// <summary>Clean and filter web links using the blacklist; duplicates go too. Returns them joined with ", ".</summary>
    public static string CleanLinks(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";

        var cleaned = new List<string>();
        var seen = new HashSet<string>();
        foreach (var part in raw.Split(';', ',').Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            var link = part;
            var lower = link.ToLowerInvariant().TrimEnd('/');
            if (!lower.StartsWith("http://", StringComparison.Ordinal) && !lower.StartsWith("https://", StringComparison.Ordinal))
            {
                link = "https://" + link;
                lower = "https://" + lower;
            }
            if (Constants.WebLinkBlacklist.Any(bad => lower.Contains(bad, StringComparison.Ordinal))) continue;
            if (seen.Add(lower)) cleaned.Add(link);
        }
        return string.Join(", ", cleaned);
    }

    /// <summary>Strip HTML from a description so it is safe in XML: line breaks become newlines, other tags go.</summary>
    public static string CleanHtmlDescription(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";

        var cleaned = text;
        foreach (var (tag, replacement) in new[]
                 {
                     ("<br>", "\n"), ("<br/>", "\n"), ("<br />", "\n"), ("</br>", "\n"), ("<p>", "\n"), ("</p>", "\n"),
                 })
            cleaned = cleaned.Replace(tag, replacement);

        cleaned = Constants.HtmlTagPattern.Replace(cleaned, "");           // <i>, <b>, <span>, ...
        cleaned = Constants.NewlineCleanupPattern.Replace(cleaned, "\n\n");
        return cleaned.Trim();
    }
}
