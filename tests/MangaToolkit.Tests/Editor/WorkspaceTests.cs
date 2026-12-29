using System.IO.Compression;
using System.Text;
using MangaToolkit.Editor;

namespace MangaToolkit.Tests;

[Collection("StaticState")]
public sealed class WorkspaceTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly string _savedBase = ChapterWorkspace.BaseTempDir;

    public WorkspaceTests()
    {
        SafeZip.ResetHooks();
        ChapterWorkspace.BaseTempDir = _dir.File("unpack");
    }

    public void Dispose()
    {
        ChapterWorkspace.BaseTempDir = _savedBase;
        SafeZip.ResetHooks();
        _dir.Dispose();
    }

    private ChapterWorkspace Open(string cbz)
    {
        var ws = new ChapterWorkspace(ChapterWorkspace.NewTempDir(cbz));
        ChapterWorkspace.Extract(cbz, ws.TempDir);
        return ws;
    }

    // ---- unpacking and structure

    [Fact]
    public void A_chapter_is_unpacked_and_its_pages_are_in_natural_order()
    {
        var cbz = Cbz.Make(_dir.File("ch.cbz"), new[] { "10.jpg", "2.jpg", "1.png", "notes.txt" });
        var ws = Open(cbz);

        Assert.Equal(new[] { "1.png", "2.jpg", "10.jpg" }, ws.BuildPages().Select(p => p.Name).ToArray());
        Assert.Equal(3, ws.RootImages().Count);                                     // notes.txt is not a page
        Assert.False(ws.NeedsFix());
        Assert.All(ws.BuildPages(), p => Assert.Equal(Path.Combine(ws.TempDir, p.Name), p.Path));
        Assert.True(ws.BuildPages().All(p => p.Size > 0));
    }

    [Fact]
    public void The_unpack_folder_name_is_safe_and_unique()
    {
        var a = ChapterWorkspace.NewTempDir(@"E:\M\Ch: 1 <draft>?.cbz");
        Assert.DoesNotContain(":", Path.GetFileName(a));
        Assert.DoesNotContain("<", Path.GetFileName(a));
        Assert.StartsWith("Ch_ 1 _draft__.cbz_", Path.GetFileName(a));

        var longName = ChapterWorkspace.NewTempDir(@"E:\M\" + new string('x', 200) + ".cbz");
        Assert.True(Path.GetFileName(longName).Length < 90);

        Directory.CreateDirectory(a);
        Assert.NotEqual(a, ChapterWorkspace.NewTempDir(@"E:\M\Ch: 1 <draft>?.cbz"));   // same name in the same millisecond
    }

    [Fact]
    public void A_damaged_archive_cannot_be_unpacked()
    {
        File.WriteAllText(_dir.File("bad.cbz"), "not a zip");
        Assert.ThrowsAny<Exception>(() => ChapterWorkspace.Extract(_dir.File("bad.cbz"), _dir.File("x")));
    }

    [Fact]
    public void Pages_that_sit_in_a_subfolder_are_found_and_flattened()
    {
        var cbz = Cbz.Make(_dir.File("nested.cbz"), new[] { "Chapter 1/1.jpg", "Chapter 1/2.jpg", "Chapter 1/Thumbs/9.jpg" },
                           new Dictionary<string, string> { ["Chapter 1/info.xml"] = "<x/>", ["readme.txt"] = "hi" });
        var ws = Open(cbz);

        Assert.True(ws.NeedsFix());
        Assert.True(ws.HasNestedImages());
        Assert.Empty(ws.RootImages());

        ws.Flatten();

        Assert.False(ws.NeedsFix());
        Assert.Equal(new[] { "1.jpg", "2.jpg", "9.jpg" }, ws.RootImages().Order().ToArray());
        Assert.False(Directory.Exists(Path.Combine(ws.TempDir, "Chapter 1")));      // empty folders are removed
        Assert.True(File.Exists(Path.Combine(ws.TempDir, "readme.txt")));           // other files stay
        Assert.Empty(Directory.GetFiles(ws.TempDir, "*.xml", SearchOption.AllDirectories));
    }

    [Fact]
    public void Flattening_renames_pages_with_the_same_name()
    {
        var cbz = Cbz.Make(_dir.File("dups.cbz"), new[] { "a/1.jpg", "b/1.jpg", "c/1.jpg" });
        var ws = Open(cbz);

        ws.Flatten();

        Assert.Equal(new[] { "1.jpg", "1_1.jpg", "1_2.jpg" }, ws.RootImages().Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void An_archive_without_pages_says_what_it_holds()
    {
        var ws = Open(Cbz.Make(_dir.File("odd.cbz"), new[] { "a.JXL", "b.jxl", "README" }));
        Assert.Contains("File types present instead: (no extension), .jxl", ws.NoImagesText());

        var empty = new ChapterWorkspace(_dir.File("empty"));
        Directory.CreateDirectory(empty.TempDir);
        Assert.Equal("The archive appears to be empty.", empty.NoImagesText());
    }

    // ---- trash

    [Fact]
    public void A_page_can_go_to_the_trash_and_come_back()
    {
        var ws = Open(Cbz.Make(_dir.File("ch.cbz"), new[] { "1.jpg", "2.jpg" }));
        var page = ws.BuildPages()[0];
        var content = File.ReadAllBytes(page.Path);

        ws.MoveToTrash(page);
        Assert.False(File.Exists(page.Path));
        Assert.True(File.Exists(Path.Combine(ws.TrashDir, "1.jpg")));

        ws.RestoreFromTrash(page);
        Assert.Equal(content, File.ReadAllBytes(page.Path));

        ws.Remove();
        Assert.False(Directory.Exists(ws.TempDir));
        Assert.False(Directory.Exists(ws.TrashDir));
    }

    // ---- saving (the editor test from test_safezip.py)

    [Fact]
    public void Saving_replaces_the_chapter_with_the_pages_and_the_other_files()
    {
        var cbz = Cbz.Make(_dir.File("ch.cbz"), new[] { "old1.jpg" });
        var work = _dir.File("work");
        Directory.CreateDirectory(Path.Combine(work, "extra"));
        File.WriteAllBytes(Path.Combine(work, "001.jpg"), Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("001.jpg", 100))));
        File.WriteAllBytes(Path.Combine(work, "002.jpg"), Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("002.jpg", 100))));
        File.WriteAllText(Path.Combine(work, "ComicInfo.xml"), "<ComicInfo/>");
        File.WriteAllText(Path.Combine(work, "extra", "note.txt"), "n");
        var ws = new ChapterWorkspace(work);

        ws.WriteCbz(cbz, ws.BuildPages());

        Assert.Equal(new[] { "001.jpg", "002.jpg", "ComicInfo.xml", "extra/note.txt" }, Cbz.Names(cbz).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(string.Concat(Enumerable.Repeat("002.jpg", 100)), Encoding.UTF8.GetString(Cbz.Read(cbz, "002.jpg")));
        Assert.Empty(_dir.Leftovers());
    }

    [Fact]
    public void A_failed_save_never_touches_the_chapter()
    {
        var cbz = Cbz.Make(_dir.File("ch.cbz"), new[] { "old1.jpg" });
        var work = _dir.File("work");
        Directory.CreateDirectory(work);
        foreach (var n in new[] { "001.jpg", "002.jpg" }) File.WriteAllBytes(Path.Combine(work, n), Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(n, 100))));
        var ws = new ChapterWorkspace(work);
        var pages = ws.BuildPages();
        ws.WriteCbz(cbz, pages);
        Assert.Equal(new[] { "001.jpg", "002.jpg" }, Cbz.Names(cbz));

        var before = File.ReadAllBytes(cbz);
        File.Delete(Path.Combine(work, "002.jpg"));                                   // a page vanishes mid-save
        Assert.ThrowsAny<IOException>(() => ws.WriteCbz(cbz, pages));

        Assert.Equal(before, File.ReadAllBytes(cbz));
        Assert.Empty(_dir.Leftovers());
    }

    [Fact]
    public void A_changed_order_renames_the_pages_in_the_archive()
    {
        var cbz = Cbz.Make(_dir.File("ch.cbz"), new[] { "a.jpg", "b.png", "c.jpg" });
        var ws = Open(cbz);
        var pages = ws.BuildPages();
        pages.Reverse();                                                              // now c, b, a: no longer in natural order

        ws.WriteCbz(cbz, pages);

        Assert.Equal(new[] { "001.jpg", "002.png", "003.jpg" }, Cbz.Names(cbz));
        Assert.Equal(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("c.jpg", 200))), Cbz.Read(cbz, "001.jpg"));
        Assert.Equal(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("a.jpg", 200))), Cbz.Read(cbz, "003.jpg"));
    }

    [Fact]
    public void An_unchanged_order_keeps_the_original_names()
    {
        var cbz = Cbz.Make(_dir.File("ch.cbz"), new[] { "p1.jpg", "p2.jpg", "p10.jpg" });
        var ws = Open(cbz);
        ws.WriteCbz(cbz, ws.BuildPages());
        Assert.Equal(new[] { "p1.jpg", "p2.jpg", "p10.jpg" }, Cbz.Names(cbz));
    }

    [Fact]
    public void Old_unpack_folders_are_cleaned_up_but_recent_ones_are_not()
    {
        var oldDir = Path.Combine(ChapterWorkspace.BaseTempDir, "old");
        var newDir = Path.Combine(ChapterWorkspace.BaseTempDir, "new");
        Directory.CreateDirectory(oldDir);
        Directory.CreateDirectory(newDir);
        Directory.SetLastWriteTimeUtc(oldDir, DateTime.UtcNow.AddDays(-3));

        ChapterWorkspace.CleanupOldTemp();

        Assert.False(Directory.Exists(oldDir));
        Assert.True(Directory.Exists(newDir));
    }
}
