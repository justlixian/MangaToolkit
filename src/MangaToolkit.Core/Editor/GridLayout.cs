namespace MangaToolkit.Editor;

/// <summary>Which part of a page card the pointer is over.</summary>
public enum GridZone { Check, Delete, Edit, Thumb, Card }

/// <summary>What releasing the mouse on a card does.</summary>
public enum ClickAction { None, ToggleSelect, Delete, Edit, SelectRange, Preview }

/// <summary>
/// The geometry of the page grid: card sizes for the window width, where each card sits, which card and which part of it
/// is under a point, where a dragged page would drop, and the scrolling rules. All the maths of editor/grid.py without any
/// painting, so it is tested against the original. Coordinates are "content" coordinates: y counts from the top of the
/// whole grid, not of the visible part.
/// </summary>
public sealed class GridLayout
{
    public const int Pad = 8;
    public const int Gap = 10;
    private const int ScrollStep = 30;

    public int Cols { get; private set; } = 8;
    public int CardWidth { get; private set; }
    public int CardHeight { get; private set; }
    public int ThumbWidth { get; private set; }
    public int ThumbHeight { get; private set; }
    public int Inset { get; private set; } = 8;
    public int RowHeight { get; private set; } = 1;
    public int TotalHeight { get; private set; }
    public bool ShowMeta { get; private set; } = true;
    public bool ShowEdit { get; private set; } = true;

    /// <summary>How far the grid can scroll, and how much a page-down moves.</summary>
    public (int MaxScroll, int PageStep) Recalculate(int viewportWidth, int viewportHeight, int gridColumns, int pageCount)
    {
        var width = Math.Max(viewportWidth, 300);
        Cols = Math.Max(1, gridColumns);
        CardWidth = Math.Max(60, (int)((double)(width - 2 * Pad - (Cols - 1) * Gap) / Cols));
        Inset = CardWidth >= 110 ? 8 : 5;
        ThumbWidth = CardWidth - 2 * Inset;
        ThumbHeight = (int)(ThumbWidth * 1.42);
        ShowMeta = CardWidth >= 150;
        ShowEdit = ThumbWidth >= 130;
        var textHeight = ShowMeta ? 38 : 22;
        CardHeight = Inset + ThumbHeight + 6 + textHeight;
        RowHeight = CardHeight + Gap;
        var rows = (pageCount + Cols - 1) / Cols;
        TotalHeight = Pad * 2 + Math.Max(0, rows * RowHeight - Gap) + 12;
        return (Math.Max(0, TotalHeight - viewportHeight), viewportHeight);
    }

    /// <summary>Top-left corner of card <paramref name="index"/>.</summary>
    public (int X, int Y) Pos(int index) => (Pad + index % Cols * (CardWidth + Gap), Pad + index / Cols * RowHeight);

    /// <summary>The cards that may be visible (one row of slack each side): indexes <c>[First, Last)</c>.</summary>
    public (int First, int Last) VisibleRange(int scrollY, int viewportHeight, int pageCount)
    {
        var r0 = Math.Max(0, Floor(scrollY - Pad, RowHeight) - 1);
        var r1 = Floor(scrollY + viewportHeight - Pad, RowHeight) + 1;
        return (r0 * Cols, Math.Min(pageCount, (r1 + 1) * Cols));
    }

    private static int Floor(int a, int b) => (int)Math.Floor((double)a / b);

    /// <summary>The scroll position that brings card <paramref name="index"/> into view, or null if it already is.</summary>
    public int? ScrollToShow(int index, int scrollY, int viewportHeight)
    {
        if (RowHeight <= 1) return null;
        var (_, y) = Pos(index);
        return y < scrollY || y + CardHeight > scrollY + viewportHeight ? Math.Max(0, y - Pad) : null;
    }

    /// <summary>The card under a content point and the part of it, or null.</summary>
    public (int Index, GridZone Zone)? Hit(double cx, double cy, int pageCount)
    {
        if (RowHeight <= 1) return null;
        var col = (int)Math.Floor((cx - Pad) / (CardWidth + Gap));
        var row = (int)Math.Floor((cy - Pad) / RowHeight);
        if (col < 0 || col >= Cols || row < 0) return null;
        var index = row * Cols + col;
        if (index >= pageCount) return null;

        var (x, y) = Pos(index);
        if (!(x <= cx && cx <= x + CardWidth && y <= cy && cy <= y + CardHeight)) return null;

        double rx = cx - (x + Inset), ry = cy - (y + Inset);
        if (0 <= rx && rx <= ThumbWidth && 0 <= ry && ry <= ThumbHeight)
        {
            const int m = 6, b = 30;
            if (m <= rx && rx <= m + 24 && m <= ry && ry <= m + 24) return (index, GridZone.Check);
            if (m <= ry && ry <= m + b)
            {
                if (ThumbWidth - m - b <= rx && rx <= ThumbWidth - m) return (index, GridZone.Delete);
                if (ShowEdit && ThumbWidth - 2 * m - 2 * b <= rx && rx <= ThumbWidth - 2 * m - b) return (index, GridZone.Edit);
            }
            return (index, GridZone.Thumb);
        }
        return (index, GridZone.Card);
    }

    /// <summary>Where a dragged page would be inserted for a pointer at this content point (0 to <paramref name="pageCount"/>).</summary>
    public int DropIndex(double cx, double cy, int pageCount)
    {
        var row = (int)Math.Floor((cy - Pad) / RowHeight);
        row = Math.Max(0, Math.Min(row, Floor(pageCount - 1, Cols)));
        var c = cx < Pad + CardWidth / 2.0
            ? 0
            : Math.Min(Cols, (int)Math.Floor((cx - Pad - CardWidth / 2.0) / (CardWidth + Gap)) + 1);
        return Math.Min(row * Cols + c, pageCount);
    }

    /// <summary>Where the drop marker is drawn for a drop index: the x of its centre line and the y of its card row (content coordinates).</summary>
    public (int X, int Y) DropMarker(int dropIndex, int pageCount)
    {
        if (dropIndex < pageCount)
        {
            var (x, y) = Pos(dropIndex);
            return (x - Gap / 2, y);
        }
        var (lx, ly) = Pos(pageCount - 1);
        return (lx + CardWidth + Gap / 2, ly);
    }

    /// <summary>While dragging near the top or bottom edge the grid scrolls: -30, 0 or +30 (pointer y is relative to the viewport).</summary>
    public static int AutoscrollDelta(double pointerY, int viewportHeight) =>
        pointerY < 40 ? -ScrollStep : pointerY > viewportHeight - 40 ? ScrollStep : 0;

    // ---- clicking and dragging

    /// <summary>What a click that was pressed and released on the same card part does.</summary>
    public static ClickAction ClickActionFor(GridZone zone, bool ctrl, bool shift, int selectedCount) => zone switch
    {
        GridZone.Check => ClickAction.ToggleSelect,
        GridZone.Delete => ClickAction.Delete,
        GridZone.Edit => ClickAction.Edit,
        _ when ctrl => ClickAction.ToggleSelect,
        _ when shift => ClickAction.SelectRange,
        _ when selectedCount > 0 => ClickAction.ToggleSelect,
        _ => ClickAction.Preview,
    };

    /// <summary>Whether a press on <paramref name="zone"/> that has moved this far becomes a drag.</summary>
    public static bool ShouldBeginDrag(GridZone zone, double dx, double dy) =>
        zone is not (GridZone.Check or GridZone.Delete or GridZone.Edit) && Math.Abs(dx) + Math.Abs(dy) >= 8;

    /// <summary>The pages a drag moves: all selected pages if the dragged one is among several selected, else just it.</summary>
    public static List<Page> DragPages(IReadOnlyList<Page> pages, Page dragged, int selectedCount) =>
        dragged.Selected && selectedCount > 1 ? pages.Where(p => p.Selected).ToList() : new List<Page> { dragged };

    /// <summary>The card name shortened with an ellipsis but keeping its extension. <paramref name="measure"/> gives a text width.</summary>
    public static string ElideName(Func<string, double> measure, string name, double maxWidth)
    {
        if (measure(name) <= maxWidth) return name;
        var dot = name.LastIndexOf('.');
        var (stem, ext) = dot > 0 ? (name[..dot], name[dot..]) : (name, "");
        int lo = 0, hi = stem.Length;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (measure(stem[..mid] + "…" + ext) <= maxWidth) lo = mid;
            else hi = mid - 1;
        }
        return stem[..lo] + "…" + ext;
    }
}

/// <summary>Identifies a cached thumbnail: the page, its file time and the size it was made for.</summary>
public readonly record struct ThumbKey(int Uid, double MTime, int Width, int Height);

/// <summary>A size-limited least-recently-used cache (the thumbnail cache of the grid: 160 MB of pixels). Use it from one thread.</summary>
public sealed class ThumbCache<T> where T : class
{
    private readonly long _maxBytes;
    private readonly Dictionary<ThumbKey, (LinkedListNode<ThumbKey> Node, T Value, long Bytes)> _items = new();
    private readonly LinkedList<ThumbKey> _order = new();           // oldest first

    public ThumbCache(long maxBytes = 160L * 1024 * 1024) => _maxBytes = maxBytes;

    public long Bytes { get; private set; }
    public int Count => _items.Count;

    public bool TryGet(ThumbKey key, out T? value)
    {
        if (!_items.TryGetValue(key, out var entry))
        {
            value = null;
            return false;
        }
        _order.Remove(entry.Node);
        _order.AddLast(entry.Node);
        value = entry.Value;
        return true;
    }

    public void Add(ThumbKey key, T value, long bytes)
    {
        if (_items.Remove(key, out var old))
        {
            _order.Remove(old.Node);
            Bytes -= old.Bytes;
        }
        _items[key] = (_order.AddLast(key), value, bytes);
        Bytes += bytes;
        while (Bytes > _maxBytes && _items.Count > 1)
        {
            var oldest = _order.First!.Value;
            _order.RemoveFirst();
            Bytes -= _items[oldest].Bytes;
            _items.Remove(oldest);
        }
    }

    public void Clear()
    {
        _items.Clear();
        _order.Clear();
        Bytes = 0;
    }
}
