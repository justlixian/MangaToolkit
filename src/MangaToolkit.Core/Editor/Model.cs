using System.Globalization;

namespace MangaToolkit.Editor;

/// <summary>What the editor knows about one page of a .cbz, and how suspect pages are flagged (was editor/model.py).</summary>
public sealed class Page
{
    private static int _next;

    public Page(string name, string path)
    {
        Uid = Interlocked.Increment(ref _next);
        Name = name;
        Path = path;
        RefreshStat();
    }

    /// <summary>Unique for the life of the app; survives reordering.</summary>
    public int Uid { get; }
    public string Name { get; set; }
    public string Path { get; set; }
    /// <summary>Last write time (seconds since 1970); part of the thumbnail cache key.</summary>
    public double MTime { get; set; }
    public long Size { get; set; }
    public int? W { get; set; }
    public int? H { get; set; }
    /// <summary>Grey-level standard deviation of a 32x32 reduction; low means blank.</summary>
    public double? Std { get; set; }
    /// <summary>64-bit difference hash, for spotting duplicates.</summary>
    public ulong? Hash { get; set; }
    public bool Analyzed { get; set; }
    public List<string> Flags { get; set; } = new();
    public bool Selected { get; set; }

    private static double Seconds(DateTime utc) => new DateTimeOffset(utc).ToUnixTimeMilliseconds() / 1000.0;

    /// <summary>The file's last write time in the same form as <see cref="MTime"/>, or null if it can't be read.</summary>
    public static double? ReadMTime(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? Seconds(info.LastWriteTimeUtc) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void RefreshStat()
    {
        try
        {
            var info = new FileInfo(Path);
            if (!info.Exists) return;
            MTime = Seconds(info.LastWriteTimeUtc);
            Size = info.Length;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // keep the old values
        }
    }
}

public static class PageRules
{
    public static readonly IReadOnlyList<string> FlagOrder = new[] { "Duplicate", "Blank", "Small", "Odd size", "Spread" };
    public static readonly IReadOnlySet<string> SuspectFlags = new HashSet<string> { "Duplicate", "Blank", "Small", "Odd size" };

    public static readonly IReadOnlyList<string> ImageExtensions =
        new[] { ".png", ".jpg", ".jpeg", ".jfif", ".gif", ".bmp", ".tiff", ".tif", ".webp", ".avif" };

    /// <summary>"512 B", "37 KB", "1.5 MB" (rounding half to even, like Python's format).</summary>
    public static string FmtSize(long n)
    {
        if (n < 1024) return $"{n} B";
        if (n < 1024 * 1024)
            return $"{Math.Round(n / 1024.0, MidpointRounding.ToEven).ToString("F0", CultureInfo.InvariantCulture)} KB";
        var mb = Math.Round(n / 1048576.0 * 10, MidpointRounding.ToEven) / 10;
        return $"{mb.ToString("F1", CultureInfo.InvariantCulture)} MB";
    }

    public static bool IsSuspect(Page page) => page.Flags.Any(SuspectFlags.Contains);

    private static double Median(IEnumerable<double> values)
    {
        var v = values.Order().ToList();
        var mid = v.Count / 2;
        return v.Count % 2 == 1 ? v[mid] : (v[mid - 1] + v[mid]) / 2;
    }

    /// <summary>Flag blank, tiny, odd-sized, spread and duplicate pages (only analysed pages can be flagged).</summary>
    public static void RecomputeFlags(IReadOnlyList<Page> pages)
    {
        var done = pages.Where(p => p.Analyzed && p.W is > 0).ToList();
        foreach (var p in pages) p.Flags = new List<string>();
        if (done.Count == 0) return;

        var medSize = Median(done.Select(p => (double)p.Size));
        var portrait = done.Where(p => p.W <= p.H * 1.05).Select(p => (double)p.W!.Value).ToList();
        var medW = Median(portrait.Count > 0 ? portrait : done.Select(p => (double)p.W!.Value));
        var seen = new List<ulong>();

        foreach (var p in pages)
        {
            if (!(p.Analyzed && p.W is > 0)) continue;
            var flags = new List<string>();
            var blank = p.Std is < 6;
            if (blank) flags.Add("Blank");
            if (p.W > p.H * 1.05) flags.Add("Spread");
            else if (medW != 0 && Math.Abs(p.W!.Value - medW) / medW > 0.25) flags.Add("Odd size");
            if (done.Count >= 6 && medSize != 0 && p.Size < 0.2 * medSize && !blank) flags.Add("Small");
            if (p.Hash is { } hash && !blank)
            {
                if (seen.Any(h => System.Numerics.BitOperations.PopCount(hash ^ h) <= 2)) flags.Add("Duplicate");
                seen.Add(hash);
            }
            p.Flags = flags;
        }
    }
}
