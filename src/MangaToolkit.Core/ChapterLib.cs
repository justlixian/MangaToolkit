using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace MangaToolkit;

// ChapterLib - the chapter logic behind the "Rename & Merge" and "Find Missing" tabs (was chapterlib.py).
// No GUI in here: a run reports progress by calling a sink, and is stopped through a CancellationToken.
// The sink is called on the worker's thread; the UI must marshal to its own thread.
//
// RENAME & MERGE
// - Every .cbz is renamed to "<word> N.cbz" (volume numbers are ignored). The word is "Chapter" by
//   default; "Issue" (comics) or any other word can be chosen, and leading zeros are dropped
//   (Chapter 01 -> Issue 1).
// - Optional: the <Title> inside ComicInfo.xml gets the same treatment ("Chapter 01" -> "Issue 1").
// - Optional: split chapters N.1 to N.<max> are merged into one cbz first (only an unbroken run
//   starting at .1). Images are renamed 001, 002, ... across the parts, image data and ComicInfo.xml
//   are copied untouched.
// - Run a preview first, then apply exactly that. Cancel is safe: a merge in progress is rolled back
//   and the originals stay.
//
// FIND MISSING
// - Every folder that directly contains .cbz files is treated as a series. Reports the chapter numbers
//   missing between the first and the highest. Decimal chapters (4.5) are ignored, "Oneshot" folders
//   are skipped.

/// <summary>What a message from a run is about.</summary>
public enum ReportKind { Folder, Ok, Problem, Skipped, Progress }

/// <summary>One message from a rename/merge run. Progress messages carry Done/Total, the others carry text lines.</summary>
public sealed record ReportMessage(ReportKind Kind, IReadOnlyList<string> Lines, int Done = 0, int Total = 0);

/// <summary>Totals of a rename/merge run.</summary>
public sealed class RunStats
{
    public int MergedGroups { get; set; }
    public int MergedFiles { get; set; }
    public int Renamed { get; set; }
    public int Titles { get; set; }
    public int Skipped { get; set; }
    public int Problems { get; set; }
    public bool Cancelled { get; set; }
}

/// <summary>A chapter number: the whole part, plus the literal decimal digits ("" when there are none, "5" for 4.5).</summary>
public readonly record struct Chapter(BigInteger Whole, string Frac) : IComparable<Chapter>
{
    public int CompareTo(Chapter other)
    {
        var c = Whole.CompareTo(other.Whole);
        return c != 0 ? c : string.CompareOrdinal(Frac, other.Frac);
    }

    /// <summary>"12" or "4.5".</summary>
    public override string ToString() => Frac.Length > 0 ? $"{Whole}.{Frac}" : Whole.ToString();
}

/// <summary>A series with missing chapters.</summary>
public sealed record MissingRow(string Parent, string Series, string MissingText, int Count, string FullPath);

/// <summary>A folder the scan could not make sense of.</summary>
public sealed record ProblemRow(string Folder, string Reason, string FullPath);

/// <summary>The outcome of a missing-chapter scan. Stopped is true when the scan was cancelled part way.</summary>
public sealed record ScanResult(IReadOnlyList<MissingRow> Missing, IReadOnlyList<ProblemRow> Problems, int Series, bool Stopped);

/// <summary>Reporting and cancellation for one run (replaces the module-level queue, counters and events).</summary>
public sealed class RunContext
{
    private readonly Action<ReportMessage>? _sink;

    public RunContext(Action<ReportMessage>? sink = null, CancellationToken cancel = default)
    {
        _sink = sink;
        Cancel = cancel;
    }

    public CancellationToken Cancel { get; }
    public int Done { get; private set; }
    public int Total { get; internal set; }

    /// <summary>Throws <see cref="OperationCanceledException"/> once the run has been cancelled.</summary>
    public void CheckCancel() => Cancel.ThrowIfCancellationRequested();

    public void Emit(ReportKind kind, IReadOnlyList<string> lines) => _sink?.Invoke(new ReportMessage(kind, lines));

    public void Emit(ReportKind kind, string line) => Emit(kind, new[] { line });

    internal void EmitProgress() => _sink?.Invoke(new ReportMessage(ReportKind.Progress, Array.Empty<string>(), Done, Total));

    public void Advance(int n = 1)
    {
        Done += n;
        EmitProgress();
    }
}

public static class ChapterLib
{
    public static readonly IReadOnlySet<string> ImageExts = new HashSet<string>
    {
        ".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp", ".avif", ".jxl", ".tif", ".tiff",
    };

    public const int DefaultMaxPart = 4;            // merge .1 up to .4 by default
    public const int MaxPartLimit = 20;
    public static readonly IReadOnlySet<string> IgnoredFolders = new HashSet<string> { "covers", "comicinfo" };
    public const string DefaultWord = "Chapter";
    public static readonly IReadOnlyList<string> KnownWords = new[] { "Chapter", "Issue" };   // label words recognised in names and titles

    private const string Number = @"(\d+(?:\.\d+)?)";
    private const RegexOptions Opts = RegexOptions.CultureInvariant;

    private static readonly Regex VolumeRe = new(
        @"(?<![A-Za-z])(?:volumes?|vol|v)\.?[\s_.-]*\d+(?:\.\d+)?(?![A-Za-z])",
        Opts | RegexOptions.IgnoreCase);

    private static readonly Regex[] ChapterRes =
    {
        new(@"(?:chapter|ch(?:apter)?|issue)[_.\s-]*" + Number, Opts | RegexOptions.IgnoreCase),
        new(@"[_\s-](\d{2,4}(?:\.\d+)?)(?:[_\s-]|$)", Opts),
        new(Number, Opts),
    };

    private static readonly Regex TitleRe = new("<Title>(.*?)</Title>", Opts | RegexOptions.Singleline | RegexOptions.IgnoreCase);
    private static readonly Regex UnsafeWordChars = new(@"[^\p{L}\p{N}_ .\-]", Opts);

    private static readonly ConcurrentDictionary<string, Regex> StrictCache = new();
    private static readonly ConcurrentDictionary<string, Regex> WordCache = new();

    // ---------------------------------------------------------------- the naming word

    /// <summary>The naming word, reduced to characters that are safe in a file name.</summary>
    public static string CleanWord(string? word)
    {
        var w = UnsafeWordChars.Replace((word ?? "").Trim(), "").Trim(' ', '.');
        return w.Length > 0 ? w : DefaultWord;
    }

    /// <summary>["Chapter", "Issue"] plus the custom word, if it is a different one.</summary>
    public static List<string> WordNames(string word)
    {
        var names = new List<string>(KnownWords);
        if (!names.Any(n => string.Equals(n, word, StringComparison.OrdinalIgnoreCase)))
            names.Add(word);
        return names;
    }

    private static bool IsKnown(string word) =>
        KnownWords.Any(n => n.ToLowerInvariant() == word.ToLowerInvariant());

    private static Regex StrictRe(string word) => StrictCache.GetOrAdd(word, w =>
        new Regex(@"(?:" + string.Join("|", WordNames(w).Select(Regex.Escape)) + @")[\s_\-]*" + Number,
                  Opts | RegexOptions.IgnoreCase));

    private static Regex WordRe(string word) => WordCache.GetOrAdd(word, w =>
        new Regex(Regex.Escape(w) + @"[_.\s-]*" + Number, Opts | RegexOptions.IgnoreCase));

    // ---------------------------------------------------------------- parsing names

    private static Chapter ToChapter(string number)
    {
        var dot = number.IndexOf('.');
        var whole = dot < 0 ? number : number[..dot];
        var frac = dot < 0 ? "" : number[(dot + 1)..];
        if (frac.Trim('0').Length == 0) frac = "";                 // "4.0" is chapter 4
        return new Chapter(Util.ParseDecimal(whole), frac);
    }

    /// <summary>The chapter number in a file name, or null if it has none.</summary>
    public static Chapter? ParseChapter(string filename, string word = DefaultWord)
    {
        var stem = VolumeRe.Replace(Util.SplitExt(filename).Root, " ");
        var regexes = IsKnown(word) ? ChapterRes : ChapterRes.Prepend(WordRe(word));
        foreach (var rx in regexes)
        {
            var m = rx.Match(stem);
            if (m.Success) return ToChapter(m.Groups[1].Value);
        }
        return null;
    }

    /// <summary>Only accepts names with "Chapter", "Issue" (or the chosen word) followed by a number.</summary>
    public static Chapter? ParseChapterStrict(string filename, string word = DefaultWord)
    {
        var m = StrictRe(word).Match(Util.SplitExt(filename).Root);
        return m.Success ? ToChapter(m.Groups[1].Value) : null;
    }

    /// <summary>"4" or "4.5".</summary>
    public static string Label(Chapter ch) => ch.ToString();

    // ---------------------------------------------------------------- titles

    /// <summary>"Chapter 01" -> "Issue 1": swap the label word and drop leading zeros of its number.
    /// Only a label directly followed by a number is touched ("Chapter With Bob" stays).</summary>
    public static string NormalizeTitle(string text, string word)
    {
        var alt = string.Join("|", WordNames(word).Select(Regex.Escape));
        var pat = new Regex($@"(?<![\p{{L}}\p{{N}}_])(?:{alt})(\s+)0*(\d)", Opts | RegexOptions.IgnoreCase);   // \b, but with Python's idea of a word character
        return pat.Replace(text, m => $"{word}{m.Groups[1].Value}{m.Groups[2].Value}");
    }

    /// <summary>(new bytes, old title, new title) for a ComicInfo.xml, or null if nothing changes.</summary>
    public static (byte[] Data, string Old, string New)? FixTitleBytes(byte[] data, string word)
    {
        var bom = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF;
        var text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(data, bom ? 3 : 0, data.Length - (bom ? 3 : 0));
        var m = TitleRe.Match(text);
        if (!m.Success) return null;

        var g = m.Groups[1];
        var old = g.Value;
        var fresh = NormalizeTitle(old, word);
        if (fresh == old) return null;

        var body = new UTF8Encoding(false).GetBytes(text[..g.Index] + fresh + text[(g.Index + g.Length)..]);
        return (bom ? new byte[] { 0xEF, 0xBB, 0xBF }.Concat(body).ToArray() : body, old, fresh);
    }

    /// <summary>
    /// Fix the &lt;Title&gt; in the cbz's ComicInfo.xml. Returns (old, new) or null when unchanged.
    /// The archive is rewritten to a temp file, verified, then swapped in (originals are safe).
    /// </summary>
    public static (string Old, string New)? FixTitleInCbz(string path, string word, bool dryRun)
    {
        (byte[] Data, string Old, string New) result;
        using (var zin = ZipFile.OpenRead(path))
        {
            var info = FindComicInfo(zin);
            if (info is null) return null;
            var fixedTitle = FixTitleBytes(ZipTools.ReadAll(info), word);
            if (fixedTitle is null) return null;
            result = fixedTitle.Value;
        }
        if (dryRun) return (result.Old, result.New);

        SafeZip.AtomicZip(path, job =>
        {
            using var zin = ZipFile.OpenRead(path);
            var info = FindComicInfo(zin)!;
            using var zout = job.Create();
            foreach (var item in zin.Entries)
            {
                if (item.FullName == info.FullName) ZipTools.CopyEntry(item, zout, result.Data);
                else ZipTools.CopyEntry(item, zout);
            }
        });
        return (result.Old, result.New);
    }

    // ---------------------------------------------------------------- zip and file helpers

    /// <summary>The page images of a cbz in reading order (natural sort), skipping folders and macOS junk.</summary>
    public static List<ZipArchiveEntry> ListImages(ZipArchive zf)
    {
        var images = new List<ZipArchiveEntry>();
        foreach (var info in zf.Entries)
        {
            if (ZipTools.IsDir(info)) continue;
            var parts = info.FullName.Replace('\\', '/').Split('/');
            var baseName = parts[^1];
            if (parts[0] == "__MACOSX" || baseName.StartsWith("._", StringComparison.Ordinal)) continue;
            if (ImageExts.Contains(Util.SplitExt(baseName).Ext.ToLowerInvariant())) images.Add(info);
        }
        return images.OrderBy(i => i.FullName, Util.NaturalComparer).ToList();
    }

    public static ZipArchiveEntry? FindComicInfo(ZipArchive zf) =>
        zf.Entries.FirstOrDefault(i => !ZipTools.IsDir(i)
                                       && ZipTools.BaseName(i.FullName).ToLowerInvariant() == "comicinfo.xml");

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <summary>Whether <paramref name="path"/> is taken by something other than <paramref name="source"/>
    /// (a case-only rename of the same file is not "taken").</summary>
    public static bool Occupied(string path, string? source = null)
    {
        if (!Exists(path)) return false;
        if (source is not null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    private static void RemoveQuiet(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>[2, 5, 6, 7, 12] -> "2, 5-7, 12". The list must not be empty.</summary>
    public static string FormatRanges(IReadOnlyList<BigInteger> numbers)
    {
        var parts = new List<string>();
        var start = numbers[0];
        var prev = start;
        string Span() => start == prev ? start.ToString() : $"{start}-{prev}";

        foreach (var n in numbers.Skip(1))
        {
            if (n == prev + 1) { prev = n; continue; }
            parts.Add(Span());
            start = prev = n;
        }
        parts.Add(Span());
        return string.Join(", ", parts);
    }

    // ---------------------------------------------------------------- merging

    public static bool MergeParts(RunContext ctx, string folder, IReadOnlyList<string> partNames, string outName,
                                  bool dryRun, bool keep, string word = DefaultWord, bool fixTitle = false)
    {
        var paths = partNames.Select(n => Path.Combine(folder, n)).ToList();
        var counts = new List<int>();
        var sizes = new List<long>();
        string? comicinfoSrc = null;

        try
        {
            foreach (var p in paths)
            {
                using var zf = ZipFile.OpenRead(p);
                var imgs = ListImages(zf);
                counts.Add(imgs.Count);
                sizes.Add(imgs.Sum(i => i.Length));
                if (comicinfoSrc is null && FindComicInfo(zf) is not null) comicinfoSrc = p;
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            ctx.Emit(ReportKind.Problem, [$"Could not read parts, nothing changed (-> {outName})", .. partNames, $"Reason: {e.Message}"]);
            return false;
        }

        var total = counts.Sum();
        if (total == 0)
        {
            ctx.Emit(ReportKind.Problem, [$"No images found in the parts, not merged (-> {outName})", .. partNames]);
            return false;
        }

        var head = $"{(dryRun ? "WOULD MERGE" : "MERGED")} {total} images -> {outName}";
        var detail = partNames.Zip(counts, (n, c) => $"{n}  ({c} images)").ToList();
        byte[]? ciBytes = null;
        if (comicinfoSrc is not null)
        {
            detail.Add($"ComicInfo.xml from {Path.GetFileName(comicinfoSrc)}");
            using (var zf = ZipFile.OpenRead(comicinfoSrc))
                ciBytes = ZipTools.ReadAll(FindComicInfo(zf)!);
            if (fixTitle)
            {
                var fixedTitle = FixTitleBytes(ciBytes, word);
                if (fixedTitle is not null)
                {
                    ciBytes = fixedTitle.Value.Data;
                    detail.Add($"title: {fixedTitle.Value.Old}  ->  {fixedTitle.Value.New}");
                }
            }
        }

        if (dryRun)
        {
            ctx.Emit(ReportKind.Ok, [head, .. detail]);
            return true;
        }

        var width = Math.Max(3, total.ToString().Length);
        var outPath = Path.Combine(folder, outName);
        var tmpPath = outPath + ".part";

        try
        {
            using (var zout = new ZipArchive(new FileStream(tmpPath, FileMode.Create, FileAccess.ReadWrite),
                                             ZipArchiveMode.Create, leaveOpen: false))
            {
                var n = 0;
                foreach (var p in paths)
                {
                    using var zf = ZipFile.OpenRead(p);
                    foreach (var info in ListImages(zf))
                    {
                        ctx.CheckCancel();
                        n++;
                        var ext = Util.SplitExt(info.FullName).Ext;
                        var entry = zout.CreateEntry(n.ToString().PadLeft(width, '0') + ext, CompressionLevel.NoCompression);
                        entry.LastWriteTime = info.LastWriteTime;
                        entry.ExternalAttributes = 420 << 16;      // 0o644, like the original
                        using var src = info.Open();
                        using var dst = entry.Open();
                        src.CopyTo(dst, 1024 * 1024);
                    }
                }

                if (comicinfoSrc is not null)
                {
                    using var zf = ZipFile.OpenRead(comicinfoSrc);
                    var ci = FindComicInfo(zf)!;
                    var entry = zout.CreateEntry(ZipTools.BaseName(ci.FullName), CompressionLevel.Optimal);
                    entry.LastWriteTime = ci.LastWriteTime;
                    using var dst = entry.Open();
                    dst.Write(ciBytes!);
                }
            }

            var ok = true;
            try { SafeZip.Verify(tmpPath, null, full: true); }
            catch (SafeWriteException) { ok = false; }
            if (ok)
            {
                using var zv = ZipFile.OpenRead(tmpPath);
                var merged = zv.Entries.Where(i => ImageExts.Contains(Util.SplitExt(i.FullName).Ext.ToLowerInvariant())).ToList();
                ok = merged.Count == total && merged.Sum(i => i.Length) == sizes.Sum();
                if (comicinfoSrc is not null) ok = ok && FindComicInfo(zv) is not null;
            }
            if (!ok) throw new InvalidOperationException("verification failed (image count/size mismatch)");

            SafeZip.Replace(tmpPath, outPath);
        }
        catch (OperationCanceledException)
        {
            RemoveQuiet(tmpPath);
            ctx.Emit(ReportKind.Skipped, [$"Cancelled during merge, originals untouched (-> {outName})", .. partNames]);
            throw;
        }
        catch (Exception e)
        {
            ctx.Emit(ReportKind.Problem, [$"Merge failed, originals left untouched (-> {outName})", .. partNames, $"Reason: {e.Message}"]);
            RemoveQuiet(tmpPath);
            return false;
        }

        if (keep)
        {
            detail.Add("Originals kept");
        }
        else
        {
            foreach (var p in paths)
            {
                try { File.Delete(p); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    ctx.Emit(ReportKind.Problem, [$"Merged OK but could not delete {Path.GetFileName(p)}", $"Reason: {e.Message}"]);
                }
            }
        }
        ctx.Emit(ReportKind.Ok, [head, .. detail]);
        return true;
    }

    // ---------------------------------------------------------------- per folder

    public static void ProcessFolder(RunContext ctx, string root, IReadOnlyList<string> names, bool dryRun, bool merge,
                                     bool keep, int maxPart, RunStats stats, string word = DefaultWord, bool fixTitle = false)
    {
        var found = new OrderedDictionary<Chapter, List<string>>();
        foreach (var name in names)
        {
            var ch = ParseChapter(name, word);
            if (ch is null)
            {
                ctx.Emit(ReportKind.Skipped, $"No chapter number found: {name}");
                stats.Skipped++;
                ctx.Advance(1);
                continue;
            }
            if (!found.TryGetValue(ch.Value, out var list)) found[ch.Value] = list = new List<string>();
            list.Add(name);
        }

        var unique = new Dictionary<Chapter, string>();
        foreach (var (ch, files) in found)
        {
            if (files.Count > 1)
            {
                ctx.Emit(ReportKind.Problem, [$"Several files are chapter {Label(ch)}, all skipped", .. files]);
                stats.Problems += files.Count;
                ctx.Advance(files.Count);
            }
            else
            {
                unique[ch] = files[0];
            }
        }

        var wholes = found.Keys.Where(k => k.Frac == "").Select(k => k.Whole).ToHashSet();
        var consumed = new HashSet<Chapter>();
        var mergeFracs = Enumerable.Range(1, maxPart).Select(i => i.ToString()).ToList();

        // ---- merges
        var mergeWholes = merge ? unique.Keys.Select(k => k.Whole).Distinct().Order().ToList() : new List<BigInteger>();
        foreach (var whole in mergeWholes)
        {
            var chain = new List<Chapter>();
            foreach (var frac in mergeFracs)
            {
                var key = new Chapter(whole, frac);
                if (unique.ContainsKey(key)) chain.Add(key);
                else break;
            }
            if (chain.Count < 2) continue;

            ctx.CheckCancel();
            consumed.UnionWith(chain);
            var partNames = chain.Select(c => unique[c]).ToList();

            var plain = $"{word} {whole}.cbz";
            var outName = !wholes.Contains(whole) && !Exists(Path.Combine(root, plain)) ? plain : $"{word} {whole}-merged.cbz";
            if (Exists(Path.Combine(root, outName)))
            {
                ctx.Emit(ReportKind.Problem, [$"{outName} already exists, chapter {whole} not merged", .. partNames]);
                stats.Problems += partNames.Count;
                ctx.Advance(partNames.Count);
                continue;
            }

            if (MergeParts(ctx, root, partNames, outName, dryRun, keep, word, fixTitle))
            {
                stats.MergedGroups++;
                stats.MergedFiles += partNames.Count;
            }
            else
            {
                stats.Problems++;
            }
            ctx.Advance(partNames.Count);
        }

        // ---- plain renames
        foreach (var ch in unique.Keys.Order())
        {
            if (consumed.Contains(ch)) continue;
            ctx.CheckCancel();
            ctx.Advance(1);
            var name = unique[ch];
            var newName = $"{word} {Label(ch)}.cbz";
            var oldPath = Path.Combine(root, name);
            var newPath = Path.Combine(root, newName);
            var renameNeeded = name != newName;

            if (renameNeeded && Occupied(newPath, oldPath))
            {
                ctx.Emit(ReportKind.Problem, ["Target already exists, not renamed", $"from: {name}", $"to:   {newName}"]);
                stats.Problems++;
                continue;
            }

            (string Old, string New)? title = null;
            if (fixTitle)
            {
                try
                {
                    title = FixTitleInCbz(oldPath, word, dryRun);
                }
                catch (Exception e)
                {
                    ctx.Emit(ReportKind.Problem, [$"Could not update the title in {name}", $"Reason: {e.Message}"]);
                    stats.Problems++;
                    continue;
                }
            }

            if (!renameNeeded && title is null)
            {
                ctx.Emit(ReportKind.Skipped, $"Already correct: {name}");
                stats.Skipped++;
                continue;
            }

            IReadOnlyList<string> extra = title is { } t ? [$"title: {t.Old}  ->  {t.New}"] : [];
            if (title is not null) stats.Titles++;
            if (!renameNeeded)
            {
                ctx.Emit(ReportKind.Ok, [$"{(dryRun ? "WOULD UPDATE TITLE" : "UPDATED TITLE")}  {name}", .. extra]);
                continue;
            }

            if (dryRun)
            {
                ctx.Emit(ReportKind.Ok, [$"WOULD RENAME  {name}  ->  {newName}", .. extra]);
                stats.Renamed++;
            }
            else
            {
                try
                {
                    File.Move(oldPath, newPath);
                    ctx.Emit(ReportKind.Ok, [$"RENAMED  {name}  ->  {newName}", .. extra]);
                    stats.Renamed++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    ctx.Emit(ReportKind.Problem, [$"Could not rename {name}", $"Reason: {e.Message}"]);
                    stats.Problems++;
                }
            }
        }
    }

    /// <summary>Every folder under <paramref name="parent"/> (top-down, names sorted) that directly holds .cbz files.</summary>
    private static List<(string Root, List<string> Cbz)> FindCbzFolders(string parent)
    {
        var folders = new List<(string, List<string>)>();

        void Walk(string dir)
        {
            List<string> dirs, files;
            try
            {
                dirs = Directory.GetDirectories(dir).Select(Path.GetFileName).OfType<string>().ToList();
                files = Directory.GetFiles(dir).Select(Path.GetFileName).OfType<string>().ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return;                                              // os.walk skips what it cannot read
            }

            dirs.Sort(StringComparer.Ordinal);
            var cbz = files.Where(f => f.EndsWith(".cbz", StringComparison.OrdinalIgnoreCase)).ToList();
            cbz.Sort(StringComparer.Ordinal);
            if (cbz.Count > 0) folders.Add((dir, cbz));

            foreach (var d in dirs)
            {
                var sub = Path.Combine(dir, d);
                if (new DirectoryInfo(sub).LinkTarget is not null) continue;   // like os.walk: don't follow links
                Walk(sub);
            }
        }

        if (Directory.Exists(parent)) Walk(parent);
        return folders;
    }

    public static RunStats Run(string parent, bool dryRun, bool merge, bool keep, int maxPart,
                               string word = DefaultWord, bool fixTitle = false,
                               Action<ReportMessage>? sink = null, CancellationToken cancel = default)
    {
        var ctx = new RunContext(sink, cancel);
        var stats = new RunStats();
        var folders = FindCbzFolders(parent);

        ctx.Total = folders.Sum(f => f.Cbz.Count);
        ctx.EmitProgress();

        try
        {
            foreach (var (root, cbz) in folders)
            {
                ctx.CheckCancel();
                ctx.Emit(ReportKind.Folder, Path.GetRelativePath(parent, root));
                ProcessFolder(ctx, root, cbz, dryRun, merge, keep, maxPart, stats, word, fixTitle);
            }
        }
        catch (OperationCanceledException)
        {
            stats.Cancelled = true;
            ctx.Emit(ReportKind.Skipped, "Run cancelled - the remaining files were not processed");
        }
        return stats;
    }

    /// <summary>What the Rename &amp; Merge tab runs on a background thread: cleans the word, runs, and turns an
    /// unexpected error into a message. Returns the totals, or null after an unexpected error.</summary>
    public static RunStats? Worker(string folder, bool dryRun, bool merge, bool keep, int maxPart,
                                   Action<ReportMessage>? sink, CancellationToken cancel,
                                   string word = DefaultWord, bool fixTitle = false)
    {
        try
        {
            return Run(folder, dryRun, merge, keep, maxPart, CleanWord(word), fixTitle, sink, cancel);
        }
        catch (Exception e)
        {
            sink?.Invoke(new ReportMessage(ReportKind.Problem, [$"Unexpected error: {e.Message}"]));
            return null;
        }
    }

    // ---------------------------------------------------------------- missing-chapter scan

    /// <summary>Every folder that directly contains .cbz files is a series. Cancel through <paramref name="stop"/>.</summary>
    public static ScanResult ScanMissing(string root, bool fromLowest, bool lenient, CancellationToken stop,
                                         string word = DefaultWord)
    {
        var missingRows = new List<MissingRow>();
        var problemRows = new List<ProblemRow>();
        var series = 0;
        word = CleanWord(word);
        Chapter? Parse(string n) => lenient ? ParseChapter(n, word) : ParseChapterStrict(n, word);
        var shapes = string.Join(", ", WordNames(word).Select(n => $"'{n} N'"));

        string Rel(string p)
        {
            var r = Path.GetRelativePath(root, p);
            return r == "." ? Path.GetFileName(root) : r;
        }

        void Walk(string folder)
        {
            if (stop.IsCancellationRequested) return;
            if (IgnoredFolders.Contains(Path.GetFileName(folder).ToLowerInvariant()) && folder != root) return;

            List<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(folder).EnumerateFileSystemInfos().ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                var why = e is UnauthorizedAccessException ? "Permission denied"
                        : e is DirectoryNotFoundException ? "No such file or directory" : e.Message;
                problemRows.Add(new ProblemRow(Rel(folder), $"Cannot read folder ({why})", folder));
                return;
            }

            var files = entries.Where(e => !e.Attributes.HasFlag(FileAttributes.Directory)).ToList();
            var subdirs = entries.Where(e => e.Attributes.HasFlag(FileAttributes.Directory)).ToList();
            var cbz = files.Where(e => Util.SplitExt(e.Name).Ext.ToLowerInvariant() == ".cbz").ToList();

            // Oneshot: exactly one file in the folder, named "Oneshot" -> skipped
            if (files.Count == 1 && Util.SplitExt(files[0].Name).Root.Trim().ToLowerInvariant() == "oneshot") return;

            if (cbz.Count > 0)
            {
                series++;
                var found = new HashSet<BigInteger>();
                var unrecognized = new List<string>();
                foreach (var e in cbz)
                {
                    var ch = Parse(e.Name);
                    if (ch is null) { unrecognized.Add(e.Name); continue; }
                    if (ch.Value.Frac.Length > 0) continue;          // decimal chapter (4.5) ignored
                    found.Add(ch.Value.Whole);
                }

                if (found.Count == 0 && unrecognized.Count == 0)
                {
                    // only decimal chapters; nothing to check
                }
                else if (found.Count == 0)
                {
                    problemRows.Add(new ProblemRow(Rel(folder), $"No file name matches {shapes}", folder));
                }
                else
                {
                    var start = fromLowest ? found.Min() : BigInteger.One;
                    var max = found.Max();
                    var missing = new List<BigInteger>();
                    for (var n = start; n <= max; n++)
                        if (!found.Contains(n)) missing.Add(n);

                    if (missing.Count > 0)
                    {
                        var parent = folder == root ? "" : Rel(Path.GetDirectoryName(folder)!);
                        missingRows.Add(new MissingRow(parent, Path.GetFileName(folder), FormatRanges(missing), missing.Count, folder));
                    }
                    if (unrecognized.Count > 0)
                    {
                        var sample = string.Join(", ", unrecognized.Take(3)) + (unrecognized.Count > 3 ? "..." : "");
                        problemRows.Add(new ProblemRow(Rel(folder), $"{unrecognized.Count} file(s) not recognized: {sample}", folder));
                    }
                }
            }
            else if (subdirs.Count == 0)
            {
                problemRows.Add(new ProblemRow(Rel(folder), files.Count == 0 ? "Empty folder" : "No .cbz files", folder));
            }

            foreach (var d in subdirs.OrderBy(e => e.Name.ToLowerInvariant(), StringComparer.Ordinal))
                Walk(d.FullName);
        }

        Walk(root);
        return new ScanResult(missingRows, problemRows, series, stop.IsCancellationRequested);
    }
}
