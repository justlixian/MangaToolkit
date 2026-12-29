using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MangaToolkit.CbzMeta;

/// <summary>The Metadata screen's saved options.</summary>
public sealed class MetadataSettings
{
    public const int MaxThreads = 16;

    public bool Backup { get; set; }
    public bool UseFolderName { get; set; } = true;
    public int Threads { get; set; }
    public string LastFolder { get; set; } = "";
    public bool Individual { get; set; }

    /// <summary>From config.json; the old standalone settings.json supplies first-time defaults.</summary>
    public static MetadataSettings Load(JsonObject saved, JsonObject? legacy)
    {
        T Opt<T>(string key, string oldKey, T fallback)
        {
            var node = saved.ContainsKey(key) ? saved[key] : legacy?[oldKey];
            return node is JsonValue v && v.TryGetValue<T>(out var value) ? value : fallback;
        }
        return new MetadataSettings
        {
            Backup = Opt("md_backup", "backup", false),
            UseFolderName = Opt("md_folder_name", "folder_name", true),
            Threads = Math.Clamp(Opt("md_threads", "threads", 0), 0, MaxThreads),
            LastFolder = Opt("md_last_folder", "last_folder", ""),
            Individual = saved["md_mode"] is JsonValue m && m.TryGetValue<string>(out var mode) && mode == "individual",
        };
    }

    public JsonObject ToJson() => new()
    {
        ["md_backup"] = Backup, ["md_folder_name"] = UseFolderName, ["md_threads"] = Threads,
        ["md_mode"] = Individual ? "individual" : "batch", ["md_last_folder"] = LastFolder,
    };

    public int Workers => Threads > 0 ? Threads : Constants.MaxWorkerThreads ?? Math.Min(8, Environment.ProcessorCount + 4);
}

/// <summary>The matches found for one file in "different per file" mode.</summary>
public sealed record FileMatches(List<Metadata> Options, string TitleUsed);

/// <summary>
/// Everything the Metadata screen decides (the data half of cbzmeta/page.py): the loaded files, what each file
/// holds now and what will be written, and how fetched or saved series are applied to them.
/// </summary>
public sealed partial class MetadataModel
{
    private readonly Dictionary<string, FileMatches> _matches = new();
    private readonly Dictionary<string, int> _selection = new();

    public MetadataModel(MetadataSettings settings) => Settings = settings;

    public MetadataSettings Settings { get; }
    public IReadOnlyList<string> Fields => Constants.MetadataFields;
    public List<string> Paths { get; } = new();
    public Dictionary<string, Metadata> Values { get; } = new();        // what will be written
    public Dictionary<string, Metadata> Originals { get; } = new();     // what is inside the files
    public int Index { get; private set; }
    public bool Bulk { get; set; }

    /// <summary>The matches shown in the drop-down.</summary>
    public List<Metadata> Options { get; private set; } = new();

    /// <summary>Changes on every load, so late results from an older load can be dropped.</summary>
    public int Generation { get; private set; }

    public string? Current => Index >= 0 && Index < Paths.Count ? Paths[Index] : null;

    public string? TitleFor(string path) => Filenames.TitleFromPath(path, Settings.UseFolderName);

    public static string StraightQuotes(string text) =>
        new(text.Select(c => Constants.ApostropheMap.TryGetValue(c, out var r) ? r : c).ToArray());

    /// <summary>The title box's text as it is searched for.</summary>
    public static string CleanSearchTitle(string text) =>
        WebUtility.HtmlDecode(text.Trim())
            .Replace('\u2018', '\'').Replace('\u2019', '\'').Replace('\u201c', '"').Replace('\u201d', '"');

    // ------------------------------------------------------------ files

    /// <summary>(.cbz files, other files skipped) from files and folders; folders are searched recursively.</summary>
    public static (List<string> Found, List<string> Skipped) CollectCbz(IEnumerable<string> items)
    {
        var found = new List<string>();
        var skipped = new List<string>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
        static bool IsCbz(string p) => p.EndsWith(".cbz", StringComparison.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (File.Exists(item)) (IsCbz(item) ? found : skipped).Add(item);
            else if (Directory.Exists(item)) found.AddRange(Directory.EnumerateFiles(item, "*", options).Where(IsCbz));
        }
        return (found, skipped);
    }

    public static string LoadedText(int found, int skipped) =>
        found == 0 ? "No .cbz files found there."
        : $"Loaded {found} CBZ file(s)." + (skipped > 0 ? $" Skipped {skipped} other file(s)." : "");

    public void Load(IEnumerable<string> paths)
    {
        Generation++;
        var sorted = paths.OrderBy(Filenames.NaturalSortKeyOf).ToList();
        Paths.Clear();
        Paths.AddRange(sorted);
        _matches.Clear();
        _selection.Clear();
        Options = new();
        Values.Clear();
        Originals.Clear();
        foreach (var p in Paths)
        {
            Values[p] = Empty();
            Originals[p] = Empty();
        }
        Index = 0;
    }

    private Metadata Empty()
    {
        var meta = new Metadata();
        foreach (var f in Fields) meta[f] = "";
        return meta;
    }

    public string DisplayName(string path)
    {
        var folder = Util.BaseName(Util.DirName(path));
        var name = Util.BaseName(path);
        var shown = folder.Length > 0 ? $"{folder}/{name}" : name;
        return _matches.ContainsKey(path) ? "\u2713 " + shown : shown;
    }

    /// <summary>The known fields of a file's ComicInfo.xml (empty when it has none). Throws if the file is damaged.</summary>
    public Metadata ReadOriginal(string path)
    {
        var found = new Metadata();
        var data = ComicInfo.ReadComicInfo(path);
        if (data is null) return found;
        using var stream = new MemoryStream(data);
        var root = XDocument.Load(stream).Root!;
        foreach (var field in Fields)
        {
            var text = root.Element(field)?.Value.Trim();
            if (!string.IsNullOrEmpty(text)) found[field] = text;
        }
        return found;
    }

    /// <summary>Returns whether the file on screen changed.</summary>
    public bool SetOriginal(int generation, string path, Metadata found)
    {
        if (generation != Generation || !Originals.TryGetValue(path, out var meta)) return false;
        meta.Update(found);
        return path == Current;
    }

    public void Select(int index)
    {
        if (index >= 0 && index < Paths.Count) Index = index;
    }

    // ------------------------------------------------------------ form <-> data

    /// <summary>Web links are shown one per line.</summary>
    public static string ShowValue(string field, string value) => field == "Web" ? value.Replace(",", "\n") : value;

    private IEnumerable<string> Targets() =>
        Current is null ? Array.Empty<string>() : Bulk ? Paths : new[] { Current };

    /// <summary>The user edited a field: store it for this file, or for every file with Bulk edit on.</summary>
    public void Edit(string field, string value)
    {
        foreach (var path in Targets()) Values[path][field] = value;
    }

    public void CopyField(string field)
    {
        foreach (var path in Targets()) Values[path][field] = Originals[path].Get(field);
    }

    public void ClearField(string field) => Edit(field, "");

    // ------------------------------------------------------------ fetching

    /// <summary>The series found in the dump, manga first. Throws when there is no dump.</summary>
    public static List<Metadata> Search(string title)
    {
        NeedIndex();
        return Logic.SortOptions(Dump.GetMetadataFromDump(title));
    }

    public static void NeedIndex()
    {
        if (Dump.EnsureLoaded() == 0)
            throw new FileNotFoundException("series.jsonl was not found. Put it next to the exe and try again.");
    }

    public void SetBatchOptions(List<Metadata> options) => Options = options;

    public static string BatchFoundText(int count, string title) =>
        count > 1 ? $"Found {count} match(es) for '{title}'. The first is applied; use the list to pick another."
                  : $"Found 1 match for '{title}' and applied it.";

    /// <summary>The question asked before fetching every file's own title.</summary>
    public string TitlePreview()
    {
        var lines = Paths.Take(3).Select(p => $"{Util.BaseName(p)}  \u2192  '{TitleFor(p)}'");
        var text = "Titles will be taken from the file names like this:\n\n" + string.Join("\n", lines);
        if (Paths.Count > 3) text += $"\n... and {Paths.Count - 3} more files";
        return text + "\n\nFetch metadata for ALL files?";
    }

    public sealed record IndividualResult(
        Dictionary<string, FileMatches> Found, List<string> NoTitle, List<string> NoMatch);

    /// <summary>Every file looks up its own title (worker thread). <paramref name="search"/> is the dump lookup.</summary>
    public static IndividualResult SearchEach(IReadOnlyList<(string Path, string? Title)> files,
        Func<string, List<Metadata>> search, Action<int, int, string>? progress = null)
    {
        var cache = new Dictionary<string, List<Metadata>>();
        var result = new IndividualResult(new(), new(), new());
        for (var i = 0; i < files.Count; i++)
        {
            var (path, title) = files[i];
            var name = Util.BaseName(path);
            progress?.Invoke(i, files.Count, $"Searching: {name} ({i + 1}/{files.Count})");
            if (title is null || title.Trim().Length < 2)
            {
                result.NoTitle.Add(name);
                continue;
            }
            try
            {
                if (!cache.TryGetValue(title, out var options)) cache[title] = options = Logic.SortOptions(search(title));
                if (options.Count > 0) result.Found[path] = new FileMatches(options, title);
                else result.NoMatch.Add(name);
            }
            catch (Exception e)
            {
                result.NoMatch.Add($"{name} (error: {e.Message})");
                Log.Error($"Error fetching metadata for {name}: {e.Message}");
            }
        }
        return result;
    }

    /// <summary>Apply the first match of every file. Returns the report; its first line is the status text.</summary>
    public List<string> ApplyIndividual(IndividualResult result)
    {
        _matches.Clear();
        foreach (var (path, match) in result.Found) Apply(path, match);

        var lines = new List<string>();
        if (result.Found.Count > 0) lines.Add($"Fetched metadata for {result.Found.Count}/{Paths.Count} files.");
        foreach (var (label, names) in new[] { ("Could not read a title from", result.NoTitle), ("No metadata found for", result.NoMatch) })
        {
            if (names.Count == 0) continue;
            lines.Add($"\n{label} {names.Count} file(s):");
            lines.AddRange(names.Take(5).Select(n => $"  - {n}"));
            if (names.Count > 5) lines.Add($"  ... and {names.Count - 5} more");
        }
        if (result.Found.Count == 0)
            lines.AddRange(new[] { "", "Tips: make sure the file names contain the series title, drop extra tags like [Group], or use 'Same metadata for all files' for one series." });
        return lines;
    }

    private void Apply(string path, FileMatches match)
    {
        if (!Values.ContainsKey(path)) return;
        _matches[path] = match;
        _selection[path] = 0;
        Values[path] = Logic.Combine(Values[path], match.Options[0], path, Fields);
    }

    /// <summary>Re-fetch: apply to the file and every file that shares its title. Returns how many.</summary>
    public int ApplyRefetch(string path, string? baseTitle, string title, List<Metadata> options)
    {
        var files = new List<string> { path };
        files.AddRange(Paths.Where(other => other != path
            && (TitleFor(other) == baseTitle || (_matches.TryGetValue(other, out var m) && m.TitleUsed == title))));
        foreach (var file in files) Apply(file, new FileMatches(options, title));
        return files.Count;
    }

    /// <summary>In per-file mode the drop-down shows the file's own matches. Returns the entry to select, or null
    /// to leave the drop-down as it is.</summary>
    public int? ShowOptionsForCurrent()
    {
        if (!Settings.Individual || Current is null || !_matches.TryGetValue(Current, out var match)) return null;
        Options = match.Options;
        return _selection.GetValueOrDefault(Current);
    }

    /// <summary>The picked match with its links tidied and the AniList credits added (worker thread).</summary>
    public static Metadata WithCredits(Metadata selected)
    {
        var meta = new Metadata(selected);
        if (meta.ContainsKey("Web"))
        {
            meta["Web"] = Dump.CleanLinks(meta["Web"]);
            meta.Update(ComicInfo.FetchAnilistCredits(meta["Web"]));
        }
        return meta;
    }

    public void ApplyOption(int index, Metadata selected)
    {
        if (Current is null) return;
        var targets = new List<string>();
        if (!Settings.Individual) targets.AddRange(Paths);
        else
        {
            targets.Add(Current);
            if (_matches.TryGetValue(Current, out var match))
                targets.AddRange(_matches.Where(m => m.Key != Current && m.Value.TitleUsed == match.TitleUsed).Select(m => m.Key));
        }
        foreach (var path in targets)
        {
            _selection[path] = index;
            Values[path] = Logic.Combine(Values[path], selected, path, Fields, fillVolume: true);
        }
    }

    public void ForgetMatches() => _matches.Clear();

    // ------------------------------------------------------------ refresh from the Mangabaka ID

    [GeneratedRegex(@"mangabaka\.(?:org|dev)/(?:manga/)?(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex MangabakaLink();

    /// <summary>Files grouped by the Mangabaka ID in their Web field.</summary>
    public Dictionary<string, List<string>> GroupByWebId()
    {
        var byId = new Dictionary<string, List<string>>();
        foreach (var path in Paths)
        {
            var web = Values[path].Get("Web");
            if (web.Length == 0) web = Originals[path].Get("Web");
            var m = MangabakaLink().Match(web);
            if (!m.Success) continue;
            if (!byId.TryGetValue(m.Groups[1].Value, out var files)) byId[m.Groups[1].Value] = files = new();
            files.Add(path);
        }
        return byId;
    }

    public (int Updated, List<string> Failed) ApplyRefresh(Dictionary<string, List<string>> byId,
        IReadOnlyDictionary<string, Metadata?> fetched)
    {
        var updated = 0;
        var failed = new List<string>();
        foreach (var (id, paths) in byId)
        {
            if (!fetched.TryGetValue(id, out var meta) || meta is null)
            {
                failed.Add(id);
                continue;
            }
            foreach (var path in paths.Where(Values.ContainsKey))
            {
                Values[path] = Logic.Combine(Values[path], meta, path, Fields);
                if (_matches.TryGetValue(path, out var match) && match.Options.Count > 0) match.Options[0] = meta;
                updated++;
            }
        }
        return (updated, failed);
    }

    // ------------------------------------------------------------ series database

    /// <summary>The name to save under in "same for all" mode; empty means the user has to type it.</summary>
    public string BatchSeriesName() => Current is null ? "" : Values[Current].Get("Series").Trim();

    /// <summary>What "Save series" stores. <paramref name="batchName"/> is used in "same for all" mode.</summary>
    public List<(string Name, Metadata Meta)> SeriesToSave(string batchName)
    {
        var list = new List<(string, Metadata)>();
        if (Current is null) return list;
        if (!Settings.Individual)
        {
            if (batchName.Trim().Length > 0) list.Add((batchName.Trim(), Values[Current]));
            return list;
        }
        var seen = new HashSet<string>();
        foreach (var path in Paths)
        {
            var name = Values[path].Get("Series").Trim();
            if (name.Length == 0) name = TitleFor(path) ?? "";
            if (name.Length > 0 && seen.Add(name)) list.Add((name, Values[path]));
        }
        return list;
    }

    public void ApplySaved(Metadata series, bool toAll)
    {
        var targets = toAll ? Paths.ToList() : Current is null ? new List<string>() : new List<string> { Current };
        foreach (var path in targets)
            Values[path] = Logic.ApplySeries(Values[path], series, Util.BaseName(path));
    }

    public sealed record MatchRow(string Path, string? Title, string? Best, Metadata? Meta);

    /// <summary>Match files against the saved series (worker thread).</summary>
    public static List<MatchRow> Match(SeriesDatabase db, IReadOnlyList<(string Path, string? Title)> files)
    {
        var variants = Matching.BuildVariants(db, db.GetAllSeriesWithAliases());
        var metas = new Dictionary<string, Metadata?>();
        var rows = new List<MatchRow>();
        foreach (var (path, title) in files)
        {
            var best = string.IsNullOrEmpty(title) ? null : Matching.FindBestMatch(title, variants);
            Metadata? meta = null;
            if (best is not null && !metas.TryGetValue(best, out meta)) metas[best] = meta = db.LoadSeriesMetadata(best);
            rows.Add(new MatchRow(path, title, best, meta));
        }
        return rows;
    }

    public (List<string> Lines, int Matched) ApplyMatches(IEnumerable<MatchRow> rows)
    {
        var lines = new List<string>();
        var matched = 0;
        foreach (var row in rows)
        {
            var name = Util.BaseName(row.Path);
            if (string.IsNullOrEmpty(row.Title)) lines.Add($"{name} - could not read a title");
            else if (row.Best is null) lines.Add($"{name} - no match found (title: '{row.Title}')");
            else if (row.Meta is null || !Values.ContainsKey(row.Path)) lines.Add($"{name} - could not load '{row.Best}'");
            else
            {
                Values[row.Path] = Logic.ApplySeries(Values[row.Path], row.Meta, name);
                lines.Add($"{name}  \u2192  {row.Best}");
                matched++;
            }
        }
        return (lines, matched);
    }

    // ------------------------------------------------------------ filling from file names

    public (int Volumes, int Chapters, int Titles) FillFromNames()
    {
        int volumes = 0, chapters = 0, titles = 0;
        foreach (var path in Paths)
        {
            var name = Util.BaseName(path);
            if (Filenames.ExtractVolumeFromFilename(name) is { } v) { Values[path]["Volume"] = v; volumes++; }
            if (Filenames.ExtractChapterFromFilename(name) is { } c) { Values[path]["Number"] = c; chapters++; }
            var t = Filenames.TitleFromFilenameFallback(path);
            if (t.Length > 0) { Values[path]["Title"] = t; titles++; }
        }
        return (volumes, chapters, titles);
    }

    public void SetPageCounts(IReadOnlyDictionary<string, string> counts)
    {
        foreach (var (path, n) in counts)
            if (Values.TryGetValue(path, out var meta)) meta["PageCount"] = n;
    }

    // ------------------------------------------------------------ writing

    /// <summary>A copy of what each file gets: empty fields dropped, Web lines joined with ", ".</summary>
    public List<(string Path, Metadata Meta)> PrepareWrite()
    {
        var list = new List<(string, Metadata)>();
        foreach (var path in Paths)
        {
            var meta = new Metadata();
            foreach (var field in Fields)
            {
                var value = Values[path].Get(field);
                if (value.Length == 0) continue;
                if (field == "Web" && value.Contains('\n'))
                    value = string.Join(", ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                                                   .Select(u => u.TrimEnd(',')).Where(u => u.Length > 0));
                meta[field] = value;
            }
            list.Add((path, meta));
        }
        return list;
    }

    /// <summary>Count pages if needed and write one file. Returns null, or what went wrong.</summary>
    public static string? WriteOne(string path, Metadata meta)
    {
        try
        {
            var copy = new Metadata(meta);
            if (copy.Get("PageCount").Length == 0) copy["PageCount"] = ComicInfo.CountPagesInCbz(path).ToString();
            ComicInfo.InsertComicInfoIntoCbz(path, ComicInfo.CreateComicInfoXml(copy));
            return null;
        }
        catch (Exception e)
        {
            return e.Message;
        }
    }

    public sealed record WriteResult(int Ok, int Total, List<string> Errors, bool Cancelled);

    /// <summary>Write every file on several threads. Cancelling stops new files; ones already started finish.</summary>
    public static WriteResult WriteAll(IReadOnlyList<(string Path, Metadata Meta)> files, int workers,
        CancellationToken cancel, Action<int, int, string>? progress = null)
    {
        int ok = 0, done = 0;
        var errors = new List<string>();
        var gate = new object();
        // one file at a time is handed out, so a cancel does not leave a buffered batch behind
        var source = System.Collections.Concurrent.Partitioner.Create(files, System.Collections.Concurrent.EnumerablePartitionerOptions.NoBuffering);
        Parallel.ForEach(source, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, workers) }, (file, state) =>
        {
            if (cancel.IsCancellationRequested) { state.Stop(); return; }
            var error = WriteOne(file.Path, file.Meta);
            var name = Util.BaseName(file.Path);
            lock (gate)
            {
                if (error is null) ok++;
                else errors.Add($"{name}: {error}");
                done++;
                var shortName = name.Length <= 50 ? name : name[..47] + "...";
                progress?.Invoke(done, files.Count, $"Writing: {shortName} ({done}/{files.Count}, {workers} threads)");
            }
        });
        return new WriteResult(ok, files.Count, errors, cancel.IsCancellationRequested && done < files.Count);
    }

    // ------------------------------------------------------------ import / undo

    /// <summary>A ComicInfo.xml ready to be applied to every file. Throws if it is not one.</summary>
    public static string ImportXml(Stream source, bool copyFileFields)
    {
        var root = XDocument.Load(source).Root!;
        if (root.Name != "ComicInfo") throw new InvalidDataException("That is not a ComicInfo.xml file.");
        var skip = new HashSet<string> { "Pages", "PageCount" };
        if (!copyFileFields) skip.UnionWith(new[] { "Title", "Number", "Volume" });
        foreach (var child in root.Elements().ToList())
        {
            var text = child.Nodes().OfType<XText>().FirstOrDefault()?.Value ?? "";
            if (skip.Contains(child.Name.LocalName) || text.Trim().Length == 0) child.Remove();
        }
        return root.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>The saved undo log: path to the old ComicInfo.xml (latin-1 text), null where there was none.</summary>
    public static Dictionary<string, string?> LoadUndoLog()
    {
        var log = new Dictionary<string, string?>();
        if (global::MangaToolkit.Settings.LoadJson(ComicInfo.UndoPath) is not JsonObject data) return log;
        foreach (var (path, node) in data)
            log[path] = node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        return log;
    }

    public static void Restore(string path, string? old) =>
        ComicInfo.WriteComicInfo(path, old is null ? null : System.Text.Encoding.Latin1.GetBytes(old));

    /// <summary>Run an action over files, collecting "name: error" lines.</summary>
    public static List<string> RunEach(string label, IReadOnlyList<string> paths, Action<string> action,
        Action<int, int, string>? progress = null)
    {
        var errors = new List<string>();
        for (var i = 0; i < paths.Count; i++)
        {
            var name = Util.BaseName(paths[i]);
            progress?.Invoke(i + 1, paths.Count, $"{label}: {name} ({i + 1}/{paths.Count})");
            try
            {
                action(paths[i]);
            }
            catch (Exception e)
            {
                Log.Error($"{label} failed for {paths[i]}: {e.Message}");
                errors.Add($"{name}: {e.Message}");
            }
        }
        return errors;
    }
}
