using System.Text.Json.Nodes;
using MangaToolkit.Editor;

namespace MangaToolkit.Tests;

public sealed class ChapterQueueTests
{
    [Fact]
    public void Saved_options_are_clamped_and_default_sensibly()
    {
        var s = EditorSettings.FromConfig(new JsonObject());
        Assert.Equal((8, true, ""), (s.GridColumns, s.SidebarVisible, s.LastDir));

        Assert.Equal(12, EditorSettings.FromConfig(new JsonObject { ["grid_columns"] = 99 }).GridColumns);
        Assert.Equal(1, EditorSettings.FromConfig(new JsonObject { ["grid_columns"] = -4 }).GridColumns);
        Assert.Equal(8, EditorSettings.FromConfig(new JsonObject { ["grid_columns"] = 0 }).GridColumns);          // 0 means "not set"
        Assert.Equal(8, EditorSettings.FromConfig(new JsonObject { ["grid_columns"] = "wide" }).GridColumns);
        Assert.False(EditorSettings.FromConfig(new JsonObject { ["sidebar_visible"] = false }).SidebarVisible);
        Assert.False(EditorSettings.FromConfig(new JsonObject { ["sidebar_visible"] = 0 }).SidebarVisible);       // Python truthiness
        Assert.True(EditorSettings.FromConfig(new JsonObject { ["sidebar_visible"] = true }).SidebarVisible);
        Assert.Equal(@"E:\Manga", EditorSettings.FromConfig(new JsonObject { ["last_dir"] = @"E:\Manga" }).LastDir);

        var json = new EditorSettings { GridColumns = 5, SidebarVisible = false, LastDir = "x" }.ToJson();
        Assert.Equal(new[] { "grid_columns", "sidebar_visible", "last_dir" }, json.Select(kv => kv.Key).ToArray());
    }

    [Fact]
    public void Chapters_are_labelled_by_their_path_below_the_scanned_folder()
    {
        var root = Path.Combine(Path.GetTempPath(), "lib");
        var q = new ChapterQueue();
        q.Load(new[] { Path.Combine(root, "Series A", "Ch 1.cbz"), Path.Combine(root, "Loose.cbz") }, root);

        Assert.Equal(("Ch 1.cbz", "Series A", Path.Combine("Series A", "Ch 1.cbz")), (q.Items[0].Name, q.Items[0].Sub, q.Items[0].Label));
        Assert.Equal(("Loose.cbz", "", "Loose.cbz"), (q.Items[1].Name, q.Items[1].Sub, q.Items[1].Label));

        q.Load(new[] { Path.Combine(root, "Series A", "Ch 1.cbz") }, null);                         // opened as files: just the name
        Assert.Equal(("Ch 1.cbz", "", "Ch 1.cbz"), (q.Items[0].Name, q.Items[0].Sub, q.Items[0].Label));
    }

    [Fact]
    public void Progress_texts_follow_the_statuses()
    {
        var q = new ChapterQueue();
        Assert.Equal(("Nothing loaded", 0), (q.HeaderText(), q.ProgressPermille()));
        Assert.False(q.HasNext);
        Assert.False(q.HasPrevious);
        Assert.Null(q.CurrentPath);

        q.Load(new[] { "/a/1.cbz", "/a/2.cbz", "/a/3.cbz", "/a/4.cbz" }, null);
        q.SetStatus(0, "saved");
        q.SetStatus(1, "skipped");
        q.SetStatus(2, "saved");
        q.SetStatus(99, "saved");                                                                    // out of range: ignored

        Assert.Equal(("2 of 4 saved", 500), (q.HeaderText(), q.ProgressPermille()));
        Assert.Equal("2 saved  \u00b7  2 not saved", q.DoneText());
        q.SetStatus(1, "saved");
        q.SetStatus(3, "saved");
        Assert.Equal("4 saved", q.DoneText());
    }

    [Fact]
    public void Moving_through_the_queue()
    {
        var q = new ChapterQueue();
        q.Load(new[] { "/a/1.cbz", "/a/2.cbz", "/a/3.cbz" }, null);
        Assert.Equal(("/a/1.cbz", false, true), (q.CurrentPath, q.HasPrevious, q.HasNext));
        q.Current = 1;
        Assert.Equal((true, true), (q.HasPrevious, q.HasNext));
        q.Current = 2;
        Assert.Equal((true, false), (q.HasPrevious, q.HasNext));
        q.Current = 3;                                                                               // past the end: all done
        Assert.Null(q.CurrentPath);
    }

    [Fact]
    public void Every_cbz_below_a_folder_is_found_in_natural_order()
    {
        using var dir = new TempDir();
        foreach (var f in new[] { "Series/Ch 10.cbz", "Series/Ch 2.CBZ", "Series/notes.txt", "A/Ch 1.cbz", "Top.cbz", "Series/Deep/Ch 3.cbz" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dir.File(f))!);
            File.WriteAllText(dir.File(f), "x");
        }

        var found = ChapterQueue.FindCbzInFolder(dir.Path).Select(p => Path.GetRelativePath(dir.Path, p).Replace(Path.DirectorySeparatorChar, '/')).ToArray();

        Assert.Equal(new[] { "A/Ch 1.cbz", "Series/Ch 2.CBZ", "Series/Ch 10.cbz", "Series/Deep/Ch 3.cbz", "Top.cbz" }, found);
        Assert.Empty(ChapterQueue.FindCbzInFolder(dir.File("missing")));
    }
}
