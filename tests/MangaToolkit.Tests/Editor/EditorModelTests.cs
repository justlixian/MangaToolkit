using MangaToolkit.Editor;

namespace MangaToolkit.Tests;

public sealed class EditorModelTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private EditorModel Model(int pages = 5)
    {
        var work = _dir.File("work");
        Directory.CreateDirectory(work);
        var m = new EditorModel { Workspace = new ChapterWorkspace(work) };
        for (var i = 1; i <= pages; i++)
        {
            var path = Path.Combine(work, $"{i}.jpg");
            File.WriteAllText(path, new string('x', i));
            m.Pages.Add(new Page($"{i}.jpg", path));
        }
        return m;
    }

    private static string Names(EditorModel m) => string.Join(",", m.Pages.Select(p => p.Name));

    // ---- selecting

    [Fact]
    public void Selecting_pages_one_by_one_and_as_a_range()
    {
        var m = Model(6);
        m.ToggleSelect(1);
        Assert.Equal((1, 1), (m.SelectedCount, m.Anchor));
        m.SelectRange(4);                                         // from the last clicked page to this one
        Assert.Equal(new[] { false, true, true, true, true, false }, m.Pages.Select(p => p.Selected).ToArray());
        Assert.Equal((4, 4), (m.SelectedCount, m.Anchor));

        m.ToggleSelect(2);                                        // toggling off
        Assert.Equal(3, m.SelectedCount);
        m.SelectAll();
        Assert.Equal(6, m.SelectedCount);
        m.ClearSelection();
        Assert.Equal((0, (int?)null), (m.SelectedCount, m.Anchor));
    }

    [Fact]
    public void A_range_without_an_anchor_selects_just_that_page()
    {
        var m = Model();
        m.SelectRange(2);
        Assert.Equal(new[] { false, false, true, false, false }, m.Pages.Select(p => p.Selected).ToArray());
    }

    [Fact]
    public void Suspects_can_be_selected_all_at_once()
    {
        var m = Model(4);
        Assert.Null(m.SelectSuspects());
        m.Pages[1].Flags = new() { "Blank" };
        m.Pages[3].Flags = new() { "Duplicate", "Spread" };
        m.Pages[2].Flags = new() { "Spread" };                    // a spread is not suspect
        m.Pages[0].Selected = true;

        var found = m.SelectSuspects();

        Assert.Equal((2, 1), found);
        Assert.Equal(new[] { false, true, false, true }, m.Pages.Select(p => p.Selected).ToArray());
        Assert.Equal(1, m.Anchor);
        Assert.Equal(2, m.SelectedCount);
    }

    // ---- delete and undo

    [Fact]
    public void Deleting_moves_pages_to_the_trash_and_undo_puts_them_back_in_place()
    {
        var m = Model(5);
        var victims = new[] { m.Pages[3], m.Pages[1] };
        foreach (var p in victims) p.Selected = true;

        var result = m.DeletePages(victims);

        Assert.Equal((2, 0), (result.Deleted, result.Errors.Count));
        Assert.Equal("1.jpg,3.jpg,5.jpg", Names(m));
        Assert.Equal(0, m.SelectedCount);
        Assert.True(File.Exists(Path.Combine(m.Workspace!.TrashDir, "2.jpg")));
        Assert.False(File.Exists(Path.Combine(m.Workspace.TempDir, "2.jpg")));
        Assert.Single(m.UndoStack);

        var undone = m.Undo()!;

        Assert.Equal("Restored deleted pages", undone.Message);
        Assert.Equal("1.jpg,2.jpg,3.jpg,4.jpg,5.jpg", Names(m));
        Assert.True(File.Exists(Path.Combine(m.Workspace.TempDir, "4.jpg")));
        Assert.Null(m.Undo());                                    // nothing left to undo
    }

    [Fact]
    public void A_page_that_cannot_be_moved_stays_and_is_reported()
    {
        var m = Model(3);
        File.Delete(m.Pages[1].Path);                              // vanished from disk

        var result = m.DeletePages(new[] { m.Pages[0], m.Pages[1] });

        Assert.Equal(1, result.Deleted);
        Assert.Single(result.Errors);
        Assert.StartsWith("Delete failed: ", result.Errors[0]);
        Assert.Equal("2.jpg,3.jpg", Names(m));

        var none = m.DeletePages(new[] { m.Pages[0] });            // 2.jpg is gone from disk too, nothing can be deleted
        Assert.Equal(0, none.Deleted);
        Assert.Single(m.UndoStack);
    }

    [Fact]
    public void Deleting_pages_that_are_not_in_the_list_does_nothing()
    {
        var m = Model(2);
        var stranger = new Page("x.jpg", "/nonexistent/x.jpg");
        Assert.Equal(0, m.DeletePages(new[] { stranger }).Deleted);
        Assert.Empty(m.UndoStack);
    }

    [Fact]
    public void Undo_refreshes_the_restored_file_and_reports_what_it_could_not_restore()
    {
        var m = Model(3);
        var page = m.Pages[1];
        m.DeletePages(new[] { page });
        File.Delete(Path.Combine(m.Workspace!.TrashDir, "2.jpg"));          // lost from the trash

        var undone = m.Undo()!;

        Assert.Single(undone.Errors);
        Assert.StartsWith("Couldn't restore 2.jpg: ", undone.Errors[0]);
        Assert.Equal("1.jpg,3.jpg", Names(m));
    }

    // ---- moving

    [Fact]
    public void Moving_pages_inserts_them_together_at_the_drop_position()
    {
        var m = Model(6);
        Assert.True(m.MovePages(new[] { m.Pages[4], m.Pages[0] }, 3));   // pages 5 and 1 dropped before the 4th page
        Assert.Equal("2.jpg,3.jpg,1.jpg,5.jpg,4.jpg,6.jpg", Names(m));
        Assert.Single(m.UndoStack);

        Assert.True(m.MovePages(new[] { m.Pages[0] }, 6));               // to the very end
        Assert.Equal("3.jpg,1.jpg,5.jpg,4.jpg,6.jpg,2.jpg", Names(m));

        var undone = m.Undo()!;
        Assert.Equal("Undid page move", undone.Message);
        Assert.Equal("2.jpg,3.jpg,1.jpg,5.jpg,4.jpg,6.jpg", Names(m));
        m.Undo();
        Assert.Equal("1.jpg,2.jpg,3.jpg,4.jpg,5.jpg,6.jpg", Names(m));
    }

    [Fact]
    public void A_move_that_changes_nothing_is_ignored()
    {
        var m = Model(4);
        Assert.False(m.MovePages(new[] { m.Pages[1] }, 1));              // dropped right before itself
        Assert.False(m.MovePages(new[] { m.Pages[1] }, 2));              // ... or right after itself
        Assert.False(m.MovePages(new[] { m.Pages[2], m.Pages[3] }, 4));  // already at the end
        Assert.Empty(m.UndoStack);
    }

    // ---- texts

    [Fact]
    public void The_suspect_button_follows_the_analysis()
    {
        var m = Model(3);
        Assert.Equal(("Analyzing\u2026", false), m.Chip(analysisComplete: false));
        Assert.Equal(("No suspects", false), m.Chip(true));
        m.Pages[0].Flags = new() { "Blank" };
        m.Pages[2].Flags = new() { "Small" };
        Assert.Equal(("Select suspects (2)", true), m.Chip(true));
        Assert.Equal(("Select suspects", false), new EditorModel().Chip(true));
    }

    [Fact]
    public void Message_texts()
    {
        Assert.Equal("Deleted 1 page", EditorModel.DeletedMessage(1));
        Assert.Equal("Deleted 3 pages", EditorModel.DeletedMessage(3));
        Assert.Equal("Selected 1 suspect page", EditorModel.SuspectsMessage(1));
        Assert.Equal("Selected 2 suspect pages", EditorModel.SuspectsMessage(2));
        Assert.Equal("Chapter 2 of 9  \u00b7  34 pages", EditorModel.ChapterSubtitle(1, 9, 34));

        var page = new Page("p.jpg", "/nonexistent") { W = 1200, H = 1800, Size = 317_440, Flags = new() { "Spread", "Blank" } };
        Assert.Equal("3 / 20  \u00b7  1200\u00d71800  \u00b7  310 KB  \u00b7  Blank  \u00b7  Spread", EditorModel.PreviewSubtitle(page, 2, 20));
        Assert.Equal("1 / 1  \u00b7  0 B", EditorModel.PreviewSubtitle(new Page("q", "/nonexistent"), 0, 1));
    }
}
