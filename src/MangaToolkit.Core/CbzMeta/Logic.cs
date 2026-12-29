namespace MangaToolkit.CbzMeta;

/// <summary>The rules for combining fetched / saved series metadata with what a file already has (was cbzmeta/logic.py).</summary>
public static class Logic
{
    private static readonly HashSet<string> MangaFormats = new() { "MANGA", "ONE_SHOT", "OEL", "MANHWA", "MANHUA", "DOUJINSHI" };
    private static readonly HashSet<string> NovelFormats = new() { "NOVEL", "LIGHT_NOVEL" };

    /// <summary>Manga before other formats before novels. The sort is stable, so the best title match stays
    /// first inside each group. Sorts the list in place and returns it.</summary>
    public static List<Metadata> SortOptions(List<Metadata> options)
    {
        static int Priority(Metadata meta)
        {
            var fmt = meta.Get("type").ToUpperInvariant();
            return MangaFormats.Contains(fmt) ? 0 : NovelFormats.Contains(fmt) ? 2 : 1;
        }
        var sorted = options.OrderBy(Priority).ToList();          // OrderBy is stable
        options.Clear();
        options.AddRange(sorted);
        return options;
    }

    private static string FirstNonEmpty(params string[] values) => values.FirstOrDefault(v => v.Length > 0) ?? "";

    /// <summary>Text for one match in the drop-down: 'Title (Manga) [2019] [Safe]'.</summary>
    public static string OptionLabel(Metadata meta)
    {
        var name = FirstNonEmpty(meta.Get("Series"), meta.Get("Title"));
        var parts = new List<string> { name.Length > 0 ? name : "Unknown" };
        if (meta.Get("type").Length > 0) parts.Add($"({Util.PyTitle(meta.Get("type"))})");
        if (meta.Get("Year").Length > 0) parts.Add($"[{meta.Get("Year")}]");
        if (meta.Get("content_rating").Length > 0) parts.Add($"[{Util.PyTitle(meta.Get("content_rating"))}]");
        return string.Join(" ", parts);
    }

    /// <summary>
    /// Pick Count from the volume / chapter totals, then drop those helper keys. Webcomics (manhwa, manhua,
    /// OEL in a folder named like one) count chapters; everything else counts volumes. Either one falls
    /// back to the other when missing.
    /// </summary>
    public static void ApplyCount(Metadata meta, string path)
    {
        var vol = meta.Get("_final_volume");
        var chap = meta.Get("_total_chapters");
        var lowerPath = path.ToLowerInvariant();
        var webcomic = meta.Get("type").ToUpperInvariant() is "MANHWA" or "MANHUA" or "OEL"
                       && Constants.WebcomicCountKeywords.Any(k => lowerPath.Contains(k.ToLowerInvariant()));
        meta["Count"] = webcomic ? FirstNonEmpty(chap, vol) : FirstNonEmpty(vol, chap);
        meta.Remove("_total_chapters");
        meta.Remove("_final_volume");
    }

    /// <summary>The new metadata on top of the current, but the file's own Title / Number / Volume / PageCount stay.</summary>
    public static Metadata Combine(Metadata current, Metadata fresh, string path, IEnumerable<string> fields, bool fillVolume = false)
    {
        var keep = Constants.FileFields.Where(f => current.Get(f).Length > 0).ToDictionary(f => f, f => current.Get(f));
        var meta = new Metadata();
        foreach (var f in fields) meta[f] = "";
        meta.Update(current);
        meta.Update(fresh);
        meta.Update(keep);
        ApplyCount(meta, path);
        if (fillVolume && meta.Get("Volume").Length == 0)
        {
            var vol = Filenames.ExtractVolumeFromFilename(Util.BaseName(path));
            if (!string.IsNullOrEmpty(vol)) meta["Volume"] = vol;
        }
        return meta;
    }

    /// <summary>What gets saved for a series: its metadata without the per-file fields.</summary>
    public static Metadata SeriesTemplate(Metadata meta)
    {
        var copy = new Metadata(meta);
        foreach (var field in Constants.FileFields)
            if (copy.ContainsKey(field)) copy[field] = "";
        return copy;
    }

    /// <summary>Saved series metadata for a file: its own Volume / Number / PageCount are kept, and a missing
    /// Volume is read from the file name.</summary>
    public static Metadata ApplySeries(Metadata existing, Metadata seriesMeta, string filename)
    {
        var meta = new Metadata(seriesMeta);
        foreach (var k in new[] { "Volume", "Number", "PageCount" }) meta[k] = existing.Get(k);
        if (meta["Volume"].Length == 0)
        {
            var vol = Filenames.ExtractVolumeFromFilename(filename);
            if (!string.IsNullOrEmpty(vol)) meta["Volume"] = vol;
        }
        return meta;
    }
}
