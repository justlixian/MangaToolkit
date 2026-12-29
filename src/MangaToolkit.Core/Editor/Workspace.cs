using System.IO.Compression;
using System.Text.RegularExpressions;

namespace MangaToolkit.Editor;

/// <summary>
/// The extracted copy of the chapter being edited: where it lives, what is in it, fixing nested folders, moving pages to
/// the trash and back, and writing the result back as a .cbz safely (was the file handling of editor/tab.py).
/// </summary>
public sealed class ChapterWorkspace
{
    /// <summary>Where chapters are unpacked. Settable for tests.</summary>
    public static string BaseTempDir { get; set; } = Path.Combine(Path.GetTempPath(), "CBZ_Editor_Temp");

    public ChapterWorkspace(string tempDir) => TempDir = tempDir;

    public string TempDir { get; }

    /// <summary>Deleted pages wait here so Undo can bring them back.</summary>
    public string TrashDir => TempDir + "_trash";

    /// <summary>A fresh unpack folder for a chapter: its safe name plus the time.</summary>
    public static string NewTempDir(string cbzPath)
    {
        var safe = Regex.Replace(Util.BaseName(cbzPath), @"[^\p{L}\p{N}_.\- ]", "_");
        if (safe.Length > 60) safe = safe[..60];
        var stamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var dir = Path.Combine(BaseTempDir, $"{safe}_{stamp}");
        for (var n = 1; Directory.Exists(dir); n++) dir = Path.Combine(BaseTempDir, $"{safe}_{stamp}_{n}");
        return dir;
    }

    /// <summary>Unpack a .cbz. Throws if the archive is damaged.</summary>
    public static void Extract(string cbzPath, string tempDir)
    {
        Directory.CreateDirectory(tempDir);
        ZipFile.ExtractToDirectory(cbzPath, tempDir, overwriteFiles: true);
    }

    /// <summary>Delete unpack folders older than a day (left behind by a crash).</summary>
    public static void CleanupOldTemp(TimeSpan? maxAge = null)
    {
        try
        {
            if (!Directory.Exists(BaseTempDir)) return;
            var cutoff = DateTime.UtcNow - (maxAge ?? TimeSpan.FromHours(24));
            foreach (var entry in Directory.GetFileSystemEntries(BaseTempDir))
            {
                if ((Directory.Exists(entry) ? Directory.GetLastWriteTimeUtc(entry) : File.GetLastWriteTimeUtc(entry)) < cutoff)
                    TryDelete(entry);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // best effort
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            else File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // ignore, like shutil.rmtree(ignore_errors=True)
        }
    }

    /// <summary>Delete the unpack folder and the trash.</summary>
    public void Remove()
    {
        TryDelete(TempDir);
        TryDelete(TrashDir);
    }

    private static bool IsImage(string fileName) =>
        PageRules.ImageExtensions.Any(e => fileName.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> AllFiles(string dir)
    {
        try { return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    /// <summary>Image file names directly in the chapter folder.</summary>
    public List<string> RootImages() =>
        Directory.Exists(TempDir)
            ? Directory.GetFiles(TempDir).Select(Path.GetFileName).OfType<string>().Where(IsImage).ToList()
            : new List<string>();

    public bool HasNestedImages() =>
        Directory.Exists(TempDir) && AllFiles(TempDir).Any(f => Path.GetDirectoryName(f) != TempDir && IsImage(f));

    /// <summary>Pages exist but only in subfolders.</summary>
    public bool NeedsFix() => Directory.Exists(TempDir) && RootImages().Count == 0 && HasNestedImages();

    /// <summary>What to tell the user when no page was found.</summary>
    public string NoImagesText()
    {
        var kinds = AllFiles(TempDir).Select(f => Path.GetExtension(f).ToLowerInvariant())
                                     .Select(e => e.Length > 0 ? e : "(no extension)").Distinct().Order(StringComparer.Ordinal).ToList();
        return kinds.Count > 0
            ? $"File types present instead: {string.Join(", ", kinds)}\n\nIf these are comic pages, this file type is not supported yet."
            : "The archive appears to be empty.";
    }

    /// <summary>The pages, in natural order of their names.</summary>
    public List<Page> BuildPages() =>
        RootImages().OrderBy(n => n, Util.NaturalComparer).Select(n => new Page(n, Path.Combine(TempDir, n))).ToList();

    /// <summary>Move images from subfolders to the chapter root, drop stray XML files and empty folders.</summary>
    public void Flatten()
    {
        var td = TempDir;
        foreach (var f in AllFiles(td).Where(f => Path.GetDirectoryName(f) != td && f.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
            TryDelete(f);

        foreach (var src in AllFiles(td).Where(f => Path.GetDirectoryName(f) != td).ToList())
        {
            if (!File.Exists(src)) continue;
            var name = Path.GetFileName(src);
            var dest = Path.Combine(td, name);
            for (var n = 1; File.Exists(dest); n++)
                dest = Path.Combine(td, $"{Path.GetFileNameWithoutExtension(name)}_{n}{Path.GetExtension(name)}");
            File.Move(src, dest);
        }
        foreach (var f in Directory.GetFiles(td).Where(f => f.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))) TryDelete(f);

        foreach (var dir in Directory.GetDirectories(td, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    // ------------------------------------------------------------ trash

    public void MoveToTrash(Page page)
    {
        Directory.CreateDirectory(TrashDir);
        File.Move(page.Path, Path.Combine(TrashDir, page.Name), overwrite: true);
    }

    public void RestoreFromTrash(Page page) =>
        File.Move(Path.Combine(TrashDir, page.Name), page.Path, overwrite: true);

    // ------------------------------------------------------------ saving

    /// <summary>
    /// Write the pages (and every other file of the chapter) to <paramref name="dest"/>. If the order was changed the
    /// pages are renamed 001, 002, ... The new archive is built beside the original and swapped in only after it has been
    /// checked, so a failed save (full disk, file open elsewhere, a page that vanished) leaves the chapter as it was.
    /// </summary>
    public void WriteCbz(string dest, IReadOnlyList<Page> pages)
    {
        var names = pages.Select(p => p.Name).ToList();
        var dirty = !names.SequenceEqual(names.OrderBy(n => n, Util.NaturalComparer));
        var width = Math.Max(3, pages.Count.ToString().Length);
        var pageNames = names.ToHashSet();
        var needed = AllFiles(TempDir).Sum(f => new FileInfo(f).Length);

        SafeZip.AtomicZip(dest, job =>
        {
            using var zip = job.Create();
            for (var i = 0; i < pages.Count; i++)
            {
                var p = pages[i];
                var arc = dirty ? (i + 1).ToString().PadLeft(width, '0') + Path.GetExtension(p.Name) : p.Name;
                zip.CreateEntryFromFile(p.Path, arc, CompressionLevel.Optimal);
                job.Expect.Add(arc);
            }
            foreach (var full in AllFiles(TempDir))
            {
                var rel = Path.GetRelativePath(TempDir, full);
                if (Path.GetDirectoryName(full) == TempDir && pageNames.Contains(rel)) continue;     // pages are already in
                var arc = rel.Replace(Path.DirectorySeparatorChar, '/');
                zip.CreateEntryFromFile(full, arc, CompressionLevel.Optimal);
                job.Expect.Add(arc);
            }
        }, needed: needed, full: true);
    }
}
