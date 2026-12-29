using System.IO.Compression;
using System.Runtime.InteropServices;

namespace MangaToolkit;

/// <summary>The original file was left untouched; the message says why.</summary>
public sealed class SafeWriteException : IOException
{
    public SafeWriteException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>One verified write in progress. Build the new archive at <see cref="Path"/>.</summary>
public sealed class Job
{
    internal Job(string path) => Path = path;

    /// <summary>Where to build the new archive (an empty hidden temp file next to the original).</summary>
    public string Path { get; }

    /// <summary>Entry names the finished archive must hold exactly (empty: don't check).</summary>
    public List<string> Expect { get; } = new();

    /// <summary>Open <see cref="Path"/> as a new, empty zip. Dispose it before the block ends.</summary>
    public ZipArchive Create() =>
        new(new FileStream(Path, FileMode.Create, FileAccess.ReadWrite), ZipArchiveMode.Create, leaveOpen: false);
}

/// <summary>
/// Write a .cbz without touching the original until the new file has been checked (was safezip.py).
/// <code>
/// SafeZip.AtomicZip(path, job =>
/// {
///     using var z = job.Create();
///     /* add entries */
///     job.Expect.Add(name);            // optional: entries the new archive must contain
/// });
/// </code>
/// The new archive is built in a hidden temp file in the same folder. When the callback returns it is
/// checked (opens, has exactly the entries in <see cref="Job.Expect"/>, and with full=true every CRC
/// passes), then swapped over the original in one step. If anything goes wrong the temp file is
/// deleted and the original is exactly as it was.
/// </summary>
public static class SafeZip
{
    public const int ReplaceAttempts = 6;
    public const long SpaceMargin = 1024 * 1024;

    /// <summary>Wait between tries when another program has the file open.</summary>
    internal static TimeSpan ReplaceDelay = TimeSpan.FromSeconds(0.5);

    /// <summary>Free bytes in a folder, or null if that can't be told. Swappable for tests.</summary>
    internal static Func<string, long?> FreeSpace = DefaultFreeSpace;

    /// <summary>Move tmp over final, replacing it. Swappable for tests.</summary>
    internal static Action<string, string> MoveOver = (tmp, final) => File.Move(tmp, final, overwrite: true);

    internal static void ResetHooks()
    {
        ReplaceDelay = TimeSpan.FromSeconds(0.5);
        FreeSpace = DefaultFreeSpace;
        MoveOver = (tmp, final) => File.Move(tmp, final, overwrite: true);
    }

    public static void CheckSpace(string folder, long needed)
    {
        long? free;
        try { free = FreeSpace(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        if (free is null) return;                                 // can't tell, let the write try

        if (free < needed + SpaceMargin)
            throw new SafeWriteException(
                $"Not enough free disk space in {folder} " +
                $"(need about {needed / (1024 * 1024) + 1} MB, {free / (1024 * 1024)} MB free).");
    }

    /// <summary>Throw <see cref="SafeWriteException"/> unless <paramref name="path"/> is a readable zip
    /// with the expected entries (and, with <paramref name="full"/>, intact data).</summary>
    public static void Verify(string path, IReadOnlyCollection<string>? expect = null, bool full = false)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var names = zip.Entries.Select(e => e.FullName).ToList();
            if (expect is { Count: > 0 } && !SameEntries(names, expect))
                throw new SafeWriteException($"New archive has {names.Count} entries, expected {expect.Count}.");
            if (full)
            {
                var bad = FirstBadEntry(zip);
                if (bad is not null)
                    throw new SafeWriteException($"New archive failed its CRC check at {bad}.");
            }
        }
        catch (InvalidDataException e)
        {
            throw new SafeWriteException($"New archive is unreadable: {e.Message}", e);
        }
    }

    /// <summary>os.replace, retrying while another program (a reader, a sync client) holds the file open.</summary>
    public static void Replace(string tmp, string final)
    {
        Exception? last = null;
        for (var attempt = 0; attempt < ReplaceAttempts; attempt++)
        {
            try
            {
                MoveOver(tmp, final);
                return;
            }
            catch (Exception e) when (IsInUse(e))
            {
                last = e;
                if (attempt < ReplaceAttempts - 1) Thread.Sleep(ReplaceDelay);
            }
        }
        throw new SafeWriteException(
            $"{Path.GetFileName(final)} is in use by another program and could not be replaced. " +
            "Close it and try again.", last);
    }

    /// <summary>
    /// Build a new archive via <paramref name="write"/>; on a clean return verify it and swap it over
    /// <paramref name="final"/>.
    /// </summary>
    /// <param name="needed">Bytes the new archive will roughly take (default: the size of the file being replaced).</param>
    /// <param name="full">Also run a CRC check over every entry (slower; use it whenever data was re-written).</param>
    public static void AtomicZip(string final, Action<Job> write, long? needed = null, bool full = true)
    {
        final = Path.GetFullPath(final);
        var folder = Path.GetDirectoryName(final)!;
        needed ??= File.Exists(final) ? new FileInfo(final).Length : 0;
        CheckSpace(folder, needed.Value);

        var tmp = CreateTempFile(folder, "." + Path.GetFileName(final) + ".");
        var job = new Job(tmp);
        try
        {
            write(job);
            Verify(tmp, job.Expect.Count > 0 ? job.Expect : null, full);
            if (File.Exists(final))
            {
                try { File.SetAttributes(tmp, File.GetAttributes(final)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            Replace(tmp, final);
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
    }

    /// <summary>Copy <paramref name="path"/> to path + suffix so a half-finished copy never replaces an older backup.</summary>
    public static void Backup(string path, string suffix = ".bak")
    {
        path = Path.GetFullPath(path);
        CheckSpace(Path.GetDirectoryName(path)!, new FileInfo(path).Length);
        var tmp = path + suffix + ".tmp";
        try
        {
            File.Copy(path, tmp, overwrite: true);
            Replace(tmp, path + suffix);
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
    }

    // ---- internals

    private static string CreateTempFile(string folder, string prefix)
    {
        while (true)
        {
            var path = Path.Combine(folder, prefix + Path.GetRandomFileName().Replace(".", "") + ".tmp");
            try
            {
                new FileStream(path, FileMode.CreateNew, FileAccess.Write).Dispose();
                return path;
            }
            catch (IOException) when (File.Exists(path)) { /* name taken, try another */ }
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static bool SameEntries(IEnumerable<string> a, IEnumerable<string> b)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var n in a) counts[n] = counts.GetValueOrDefault(n) + 1;
        foreach (var n in b) counts[n] = counts.GetValueOrDefault(n) - 1;
        return counts.Values.All(c => c == 0);
    }

    /// <summary>Name of the first entry whose data does not match its stored CRC and size, or null (zipfile.testzip).</summary>
    private static string? FirstBadEntry(ZipArchive zip)
    {
        var buffer = new byte[81920];
        foreach (var entry in zip.Entries)
        {
            try
            {
                using var s = entry.Open();
                var crc = Crc32.Seed;
                long total = 0;
                int n;
                while ((n = s.Read(buffer, 0, buffer.Length)) > 0)
                {
                    crc = Crc32.Update(crc, buffer.AsSpan(0, n));
                    total += n;
                }
                if (Crc32.Finish(crc) != entry.Crc32 || total != entry.Length)
                    return entry.FullName;
            }
            catch (Exception e) when (e is InvalidDataException or IOException)
            {
                return entry.FullName;
            }
        }
        return null;
    }

    /// <summary>A sharing violation (32/33) or a denied replace: both mean "someone else has it open".</summary>
    internal static bool IsInUse(Exception e) =>
        e is UnauthorizedAccessException || (e is IOException io && (io.HResult & 0xFFFF) is 32 or 33);

    private static long? DefaultFreeSpace(string folder)
    {
        if (OperatingSystem.IsWindows())
            return GetDiskFreeSpaceEx(folder, out var free, out _, out _) ? (long)free : null;   // also works for \\server\share
        try { return new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace; }
        catch (ArgumentException) { return null; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(string directory, out ulong freeToCaller, out ulong total, out ulong totalFree);
}

/// <summary>CRC-32 (the zip flavour). .NET's ZipArchive does not check it when reading.</summary>
internal static class Crc32
{
    public const uint Seed = 0xFFFFFFFF;

    private static readonly uint[] Table = Build();

    private static uint[] Build()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    }

    public static uint Update(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    public static uint Finish(uint crc) => crc ^ 0xFFFFFFFF;
}
