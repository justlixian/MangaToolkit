using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace MangaToolkit.CbzMeta;

/// <summary>Reading and writing ComicInfo.xml inside .cbz files, the undo log, AniList credits (was cbzmeta/comicinfo.py).</summary>
public static partial class ComicInfo
{
    // ---- state

    /// <summary>Where "Undo last write" reads from.</summary>
    public static string UndoPath => Path.Combine(Settings.DataDir, "undo_last.json");

    /// <summary>Set from the Settings dialog: copy each .cbz to .cbz.bak before it is written.</summary>
    public static bool BackupBeforeWrite { get; set; } = Constants.BackupBeforeWrite;

    private static readonly Dictionary<string, string?> UndoLog = new();
    private static readonly object UndoLock = new();

    /// <summary>Forget the undo log (done before each batch of writes).</summary>
    public static void ClearUndoLog()
    {
        lock (UndoLock) UndoLog.Clear();
    }

    /// <summary>The ComicInfo.xml (latin-1 text) each file had before the last writes; null = it had none.</summary>
    public static IReadOnlyDictionary<string, string?> UndoSnapshot()
    {
        lock (UndoLock) return new Dictionary<string, string?>(UndoLog);
    }

    // ---- creating the XML

    private static string EscapeText(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    /// <summary>
    /// ComicInfo.xml text for the metadata, in the exact shape the original produced (ElementTree style:
    /// empty tags as "&lt;Format /&gt;"). Empty values are skipped, and so are the literal words none /
    /// null / [] / {}; "(none)" writes an empty tag, which later removes that tag from the file.
    /// </summary>
    public static string CreateComicInfoXml(IEnumerable<KeyValuePair<string, string?>> metadata)
    {
        var invalidLiterals = new HashSet<string> { "none", "null", "[]", "{}" };
        var sb = new StringBuilder();
        var any = false;
        foreach (var (key, value) in metadata)
        {
            if (value is null) continue;
            var text = value.Trim();
            if (text == "(none)")
            {
                sb.Append('<').Append(key).Append(" />");
                any = true;
            }
            else if (text.Length > 0 && !invalidLiterals.Contains(text.ToLowerInvariant()))
            {
                sb.Append('<').Append(key).Append('>').Append(EscapeText(text)).Append("</").Append(key).Append('>');
                any = true;
            }
        }
        const string open = "<ComicInfo xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\"";
        var xml = any ? $"{open}>{sb}</ComicInfo>" : $"{open} />";
        return $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n{xml}";
    }

    public static string CreateComicInfoXml(Metadata metadata) =>
        CreateComicInfoXml(metadata.Select(kv => new KeyValuePair<string, string?>(kv.Key, kv.Value)));

    // ---- reading and merging

    public static byte[]? ReadComicInfo(string cbzPath)
    {
        using var zip = ZipFile.OpenRead(cbzPath);
        var entry = zip.Entries.FirstOrDefault(e => e.FullName == "ComicInfo.xml");
        return entry is null ? null : ZipTools.ReadAll(entry);
    }

    /// <summary>Overlay the new tags on the existing ComicInfo so tags that aren't listed survive.
    /// (Whitespace between the old tags is not kept; the content is.)</summary>
    public static string MergeComicInfo(byte[]? old, string newXml)
    {
        if (old is null)
            return newXml.Replace("<Format />", "").Replace("<AgeRating />", "");

        XElement root;
        try
        {
            using var ms = new MemoryStream(old);
            root = XDocument.Load(ms).Root!;
        }
        catch (XmlException)
        {
            return newXml;
        }

        foreach (var child in XDocument.Parse(newXml).Root!.Elements())
        {
            root.Elements(child.Name).Remove();
            if (child.Value.Length > 0) root.Add(new XElement(child));
        }
        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + root.ToString(SaveOptions.DisableFormatting);
    }

    // ---- undo

    private static void RememberForUndo(string cbzPath, byte[]? old)
    {
        lock (UndoLock)
        {
            UndoLog[Path.GetFullPath(cbzPath)] = old is null ? null : Encoding.Latin1.GetString(old);
            var json = new JsonObject();
            foreach (var (path, text) in UndoLog) json[path] = text;
            Settings.SaveJson(UndoPath, json);
        }
    }

    // ---- writing

    /// <summary>Replace (or with null data, remove) ComicInfo.xml. The original is only swapped out after the
    /// new archive has been written and checked.</summary>
    public static void WriteComicInfo(string cbzPath, byte[]? data)
    {
        SafeZip.AtomicZip(cbzPath, job =>
        {
            using var src = ZipFile.OpenRead(cbzPath);
            using var dst = job.Create();
            foreach (var item in src.Entries.Where(e => e.FullName != "ComicInfo.xml"))
            {
                ZipTools.CopyEntry(item, dst);
                job.Expect.Add(item.FullName);
            }
            if (data is not null)
            {
                using var s = dst.CreateEntry("ComicInfo.xml", CompressionLevel.Optimal).Open();
                s.Write(data);
                job.Expect.Add("ComicInfo.xml");
            }
        }, full: true);
    }

    /// <summary>
    /// Insert ComicInfo.xml into a CBZ safely: the new archive is built beside the original, checked, then
    /// swapped in. A failure at any point leaves the original untouched.
    /// </summary>
    public static void InsertComicInfoIntoCbz(string cbzPath, string xmlData)
    {
        try
        {
            var old = ReadComicInfo(cbzPath);
            var payload = Encoding.UTF8.GetBytes(MergeComicInfo(old, xmlData));
            List<string> names;
            using (var original = ZipFile.OpenRead(cbzPath))
                names = original.Entries.Select(e => e.FullName).ToList();
            var hasComicInfo = names.Contains("ComicInfo.xml");
            if (BackupBeforeWrite) SafeZip.Backup(cbzPath);

            SafeZip.AtomicZip(cbzPath, job =>
            {
                if (!hasComicInfo)
                {
                    // Fast path: raw file copy, then append one entry. No image is decompressed or recompressed.
                    File.Copy(cbzPath, job.Path, overwrite: true);
                    using (var zip = ZipFile.Open(job.Path, ZipArchiveMode.Update))
                    {
                        using var s = zip.CreateEntry("ComicInfo.xml", CompressionLevel.Optimal).Open();
                        s.Write(payload);
                    }
                    job.Expect.AddRange(names);
                    job.Expect.Add("ComicInfo.xml");
                }
                else
                {
                    // An existing ComicInfo.xml has to be replaced, which needs a full rewrite
                    using var src = ZipFile.OpenRead(cbzPath);
                    using var dst = job.Create();
                    foreach (var item in src.Entries.Where(e => e.FullName != "ComicInfo.xml"))
                    {
                        ZipTools.CopyEntry(item, dst);
                        job.Expect.Add(item.FullName);
                    }
                    using (var s = dst.CreateEntry("ComicInfo.xml", CompressionLevel.Optimal).Open())
                        s.Write(payload);
                    job.Expect.Add("ComicInfo.xml");
                }

                // read the new ComicInfo.xml back before anything is swapped in
                using var check = ZipFile.OpenRead(job.Path);
                var written = check.Entries.First(e => e.FullName == "ComicInfo.xml");
                using var stream = written.Open();
                XDocument.Load(stream);
            }, full: hasComicInfo);

            RememberForUndo(cbzPath, old);                        // only once the write really happened
            Log.Info($"Successfully inserted metadata into {cbzPath}");
        }
        catch (Exception e)
        {
            Log.Error($"Failed to insert metadata into {cbzPath}: {e.Message}");
            throw;
        }
    }

    public static int CountPagesInCbz(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            return zip.Entries.Count(e => !e.FullName.StartsWith("__MACOSX/", StringComparison.Ordinal)
                                          && Constants.ImageExtensions.Contains(Util.SplitExt(e.FullName).Ext.ToLowerInvariant()));
        }
        catch (Exception e)
        {
            Log.Error($"Error counting pages in {path}: {e.Message}");
            return 0;
        }
    }

    // ---- AniList credits

    [GeneratedRegex(@"\Aediting \(.*\)")]
    private static partial Regex EditingRole();

    [GeneratedRegex(@"anilist\.co/manga/(\d+)")]
    private static partial Regex AnilistLink();

    private static readonly ConcurrentDictionary<long, IReadOnlyDictionary<string, string>> CreditCache = new();
    internal static HttpClient Http = HttpFactory.Create(TimeSpan.FromSeconds(6));

    internal static void ResetHooks()
    {
        Http = HttpFactory.Create(TimeSpan.FromSeconds(6));
        CreditCache.Clear();
    }

    /// <summary>The ComicInfo field an AniList staff role feeds (Editor, Letterer, Translator), or null.</summary>
    public static string? AnilistCreditField(string role)
    {
        role = role.ToLowerInvariant().Trim();
        if (role is "editor" or "editorial" || EditingRole().IsMatch(role)) return "Editor";
        if (role == "lettering (english)" || role.StartsWith("touch-up art & lettering", StringComparison.Ordinal)) return "Letterer";
        if (role == "translation" || role.StartsWith("translator (english", StringComparison.Ordinal)) return "Translator";
        return null;
    }

    /// <summary>Letterer, Editor and Translator only, using the AniList link in Web. Empty if there is no link or the lookup fails.</summary>
    public static IReadOnlyDictionary<string, string> FetchAnilistCredits(string? web)
    {
        var empty = new Dictionary<string, string>();
        var match = AnilistLink().Match(web ?? "");
        if (!match.Success) return empty;
        var mediaId = long.Parse(match.Groups[1].Value);
        if (CreditCache.TryGetValue(mediaId, out var cached)) return cached;

        const string query = "query($id:Int){Media(id:$id,type:MANGA){staff(perPage:25){edges{role node{name{full}}}}}}";
        JsonArray? edges;
        try
        {
            using var content = JsonContent.Create(new JsonObject { ["query"] = query, ["variables"] = new JsonObject { ["id"] = mediaId } });
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://graphql.anilist.co") { Content = content };
            using var response = Http.Send(request);
            response.EnsureSuccessStatusCode();
            using var reader = new StreamReader(response.Content.ReadAsStream());
            edges = JsonNode.Parse(reader.ReadToEnd())?["data"]?["Media"]?["staff"]?["edges"] as JsonArray;
            if (edges is null) throw new KeyNotFoundException("no staff edges in the response");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or JsonException or KeyNotFoundException)
        {
            Log.Warning($"AniList credits lookup failed for {mediaId}: {e.Message}");
            return empty;
        }

        var found = new Dictionary<string, List<string>>();
        foreach (var edge in edges.OfType<JsonObject>())
        {
            var role = edge["role"] is JsonValue r && r.TryGetValue<string>(out var rs) ? rs : "";
            var field = AnilistCreditField(role);
            var name = edge["node"]?["name"]?["full"] is JsonValue n && n.TryGetValue<string>(out var ns) ? ns : null;
            if (field is null || string.IsNullOrEmpty(name)) continue;
            if (!found.TryGetValue(field, out var names)) found[field] = names = new List<string>();
            if (!names.Contains(name)) names.Add(name);
        }
        var credits = found.Where(kv => kv.Value.Count > 0).ToDictionary(kv => kv.Key, kv => string.Join(", ", kv.Value));
        CreditCache[mediaId] = credits;
        return credits;
    }
}
