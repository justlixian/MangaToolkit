using System.IO.Compression;

namespace MangaToolkit;

/// <summary>Small zip helpers shared by the chapter, editor and metadata code (Python's zipfile does these itself).</summary>
public static class ZipTools
{
    /// <summary>zipfile's ZipInfo.is_dir().</summary>
    public static bool IsDir(ZipArchiveEntry entry) => entry.FullName.EndsWith('/');

    /// <summary>The last part of an entry name, whichever slash it uses.</summary>
    public static string BaseName(string entryName) => entryName.Replace('\\', '/').Split('/')[^1];

    public static byte[] ReadAll(ZipArchiveEntry entry)
    {
        using var s = entry.Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// Copy one entry into another archive, keeping its date, attributes and comment.
    /// Stored entries stay stored (page images are usually stored); the rest are deflated.
    /// Pass <paramref name="data"/> to write different content under the same metadata.
    /// </summary>
    public static ZipArchiveEntry CopyEntry(ZipArchiveEntry src, ZipArchive dst, byte[]? data = null, string? name = null)
    {
        var stored = src.Length > 0 && src.CompressedLength == src.Length;
        var entry = dst.CreateEntry(name ?? src.FullName,
                                    stored ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
        entry.LastWriteTime = src.LastWriteTime;
        entry.ExternalAttributes = src.ExternalAttributes;
        if (src.Comment.Length > 0) entry.Comment = src.Comment;

        using var to = entry.Open();
        if (data is not null)
        {
            to.Write(data);
        }
        else
        {
            using var from = src.Open();
            from.CopyTo(to, 1024 * 1024);
        }
        return entry;
    }
}
