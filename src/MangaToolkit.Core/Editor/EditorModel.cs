namespace MangaToolkit.Editor;

/// <summary>Something Undo can reverse.</summary>
public abstract record UndoOp;

/// <summary>Pages that were deleted, with the position each had.</summary>
public sealed record DeleteOp(IReadOnlyList<(int Index, Page Page)> Pages) : UndoOp;

/// <summary>The page order before a move.</summary>
public sealed record OrderOp(IReadOnlyList<Page> Before) : UndoOp;

public sealed record DeleteResult(int Deleted, IReadOnlyList<string> Errors);

public sealed record UndoResult(string Message, IReadOnlyList<string> Errors);

/// <summary>
/// The pages of the open chapter with their selection and undo history (the non-UI half of the editor screen of
/// editor/tab.py): selecting, deleting to the trash, undoing, moving, and the texts that describe all of it.
/// </summary>
public sealed class EditorModel
{
    public List<Page> Pages { get; } = new();
    public List<UndoOp> UndoStack { get; } = new();
    public ChapterWorkspace? Workspace { get; set; }
    public int SelectedCount { get; private set; }
    public int? Anchor { get; private set; }

    /// <summary>Forget everything about the open chapter (before another one is opened).</summary>
    public void Reset()
    {
        Pages.Clear();
        UndoStack.Clear();
        SelectedCount = 0;
        Anchor = null;
    }

    public void SyncSelection() => SelectedCount = Pages.Count(p => p.Selected);

    // ---- selection

    public void ToggleSelect(int index)
    {
        Pages[index].Selected = !Pages[index].Selected;
        Anchor = index;
        SyncSelection();
    }

    /// <summary>Select every page from the last clicked one to <paramref name="index"/>.</summary>
    public void SelectRange(int index)
    {
        var a = Anchor ?? index;
        for (var i = Math.Min(a, index); i <= Math.Max(a, index); i++) Pages[i].Selected = true;
        Anchor = index;
        SyncSelection();
    }

    public void SelectAll()
    {
        foreach (var p in Pages) p.Selected = true;
        SyncSelection();
    }

    public void ClearSelection()
    {
        foreach (var p in Pages) p.Selected = false;
        Anchor = null;
        SyncSelection();
    }

    /// <summary>Select exactly the suspect pages. Returns how many and the first one, or null if there are none (nothing changes).</summary>
    public (int Count, int First)? SelectSuspects()
    {
        var suspects = Pages.Select((p, i) => (p, i)).Where(t => PageRules.IsSuspect(t.p)).Select(t => t.i).ToList();
        if (suspects.Count == 0) return null;
        foreach (var p in Pages) p.Selected = false;
        foreach (var i in suspects) Pages[i].Selected = true;
        Anchor = suspects[0];
        SyncSelection();
        return (suspects.Count, suspects[0]);
    }

    // ---- delete / undo / move

    /// <summary>Move pages to the trash and take them out of the list. Pages that could not be moved are reported and kept.</summary>
    public DeleteResult DeletePages(IEnumerable<Page> pages)
    {
        if (Workspace is null) return new DeleteResult(0, Array.Empty<string>());
        var index = Pages.Select((p, i) => (p.Uid, i)).ToDictionary(t => t.Uid, t => t.i);
        var entries = pages.Where(p => index.ContainsKey(p.Uid)).Select(p => (Index: index[p.Uid], Page: p)).OrderBy(t => t.Index).ToList();
        var done = new List<(int Index, Page Page)>();
        var errors = new List<string>();
        foreach (var (idx, page) in entries)
        {
            try
            {
                Workspace.MoveToTrash(page);
                done.Add((idx, page));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                errors.Add($"Delete failed: {e.Message}");
            }
        }
        if (done.Count == 0) return new DeleteResult(0, errors);

        var gone = done.Select(t => t.Page.Uid).ToHashSet();
        foreach (var (_, page) in done) page.Selected = false;
        Pages.RemoveAll(p => gone.Contains(p.Uid));
        UndoStack.Add(new DeleteOp(done));
        Anchor = null;
        PagesChanged();
        return new DeleteResult(done.Count, errors);
    }

    /// <summary>Reverse the last delete or move. Null when there is nothing to undo.</summary>
    public UndoResult? Undo()
    {
        if (UndoStack.Count == 0) return null;
        var op = UndoStack[^1];
        UndoStack.RemoveAt(UndoStack.Count - 1);
        var errors = new List<string>();
        string message;
        if (op is DeleteOp delete)
        {
            foreach (var (idx, page) in delete.Pages)
            {
                try
                {
                    Workspace!.RestoreFromTrash(page);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    errors.Add($"Couldn't restore {page.Name}: {e.Message}");
                    continue;
                }
                page.RefreshStat();
                page.Selected = false;
                Pages.Insert(Math.Min(idx, Pages.Count), page);
            }
            message = "Restored deleted pages";
        }
        else
        {
            var before = ((OrderOp)op).Before;
            Pages.Clear();
            Pages.AddRange(before);
            message = "Undid page move";
        }
        PagesChanged();
        return new UndoResult(message, errors);
    }

    /// <summary>Move pages so that they sit together at drop position <paramref name="k"/>. False if the order would not change.</summary>
    public bool MovePages(IReadOnlyList<Page> moving, int k)
    {
        var moved = moving.Select(p => p.Uid).ToHashSet();
        var before = Pages.Take(k).Where(p => !moved.Contains(p.Uid));
        var after = Pages.Skip(k).Where(p => !moved.Contains(p.Uid));
        var reordered = before.Concat(Pages.Where(p => moved.Contains(p.Uid))).Concat(after).ToList();
        if (reordered.Select(p => p.Uid).SequenceEqual(Pages.Select(p => p.Uid))) return false;
        UndoStack.Add(new OrderOp(Pages.ToList()));
        Pages.Clear();
        Pages.AddRange(reordered);
        PagesChanged();
        return true;
    }

    /// <summary>Call after the page list changed in any way: refreshes the selection count and the flags.</summary>
    public void PagesChanged()
    {
        SyncSelection();
        PageRules.RecomputeFlags(Pages);
    }

    public int SuspectCount => Pages.Count(PageRules.IsSuspect);

    // ---- texts

    /// <summary>The "Select suspects" button: its text and whether it can be pressed.</summary>
    public (string Text, bool Enabled) Chip(bool analysisComplete)
    {
        if (Pages.Count == 0) return ("Select suspects", false);
        if (!analysisComplete) return ("Analyzing\u2026", false);
        var n = SuspectCount;
        return n > 0 ? ($"Select suspects ({n})", true) : ("No suspects", false);
    }

    private static string Plural(int n) => n == 1 ? "" : "s";

    public static string DeletedMessage(int n) => $"Deleted {n} page{Plural(n)}";
    public static string SuspectsMessage(int n) => $"Selected {n} suspect page{Plural(n)}";

    /// <summary>"Chapter 2 of 9  ·  34 pages".</summary>
    public static string ChapterSubtitle(int index, int chapters, int pageCount) =>
        $"Chapter {index + 1} of {chapters}  \u00b7  {pageCount} pages";

    /// <summary>The line under a page in the full-size preview: "3 / 20  ·  1200×1800  ·  310 KB  ·  Blank".</summary>
    public static string PreviewSubtitle(Page page, int index, int total)
    {
        var bits = new List<string> { $"{index + 1} / {total}" };
        if (page.W is > 0) bits.Add($"{page.W}\u00d7{page.H}");
        bits.Add(PageRules.FmtSize(page.Size));
        bits.AddRange(page.Flags.OrderBy(f => PageRules.FlagOrder.ToList().IndexOf(f)));
        return string.Join("  \u00b7  ", bits);
    }
}
