using System.IO.Compression;
using System.Text;

namespace MangaToolkit.Tests;

/// <summary>Builds and reads small .cbz files for tests.</summary>
internal static class Cbz
{
    private static readonly string[] DefaultPages = { "001.jpg", "002.jpg" };

    /// <summary>A .cbz whose page entries hold their own name repeated 200 times; <paramref name="extra"/> adds named entries.</summary>
    public static string Make(string path, IEnumerable<string>? names = null, IDictionary<string, string>? extra = null)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var n in names ?? DefaultPages)
            Add(zip, n, Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(n, 200))));
        foreach (var (n, data) in extra ?? new Dictionary<string, string>())
            Add(zip, n, Encoding.UTF8.GetBytes(data));
        return path;
    }

    public static void Add(ZipArchive zip, string name, byte[] data)
    {
        if (name.EndsWith('/')) { zip.CreateEntry(name); return; }          // a folder entry
        using var s = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        s.Write(data);
    }

    public static List<string> Names(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return zip.Entries.Select(e => e.FullName).ToList();
    }

    public static byte[] Read(string path, string entry)
    {
        using var zip = ZipFile.OpenRead(path);
        using var s = zip.GetEntry(entry)!.Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }
}
