using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MangaToolkit.Ui;

namespace MangaToolkit.Editor;

/// <summary>What the page grid needs from the editor screen that owns it.</summary>
public interface IPageGridHost
{
    IReadOnlyList<Page> Pages { get; }
    int GridColumns { get; }
    int SelectedCount { get; }

    /// <summary>Changes whenever the page list is reloaded; thumbnails still being made for an older list are dropped.</summary>
    int Generation { get; }

    void SetColumns(int columns);
    void ToggleSelect(int index);
    void SelectRange(int index);
    void DeletePages(IReadOnlyList<Page> pages);
    void EditPage(Page page);
    void OpenPreview(int index);
    void MovePages(IReadOnlyList<Page> moved, int dropIndex);
}

/// <summary>
/// The thumbnail grid of the editor (was editor/grid.py): a scroll bar and a surface that paints only the cards in view,
/// with hover buttons, selection, flag pills and drag-to-reorder. The geometry, hit-testing and click rules are in
/// <see cref="GridLayout"/> (tested); this class draws and forwards the mouse. Thumbnails are made on background threads
/// and kept in a size-limited cache.
/// </summary>
public sealed class PageGrid : Grid
{
    private sealed record Press(int Index, GridZone Zone, Point Start, ModifierKeys Modifiers);

    private static readonly TaskScheduler ThumbScheduler =
        new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, Math.Max(2, Environment.ProcessorCount - 1)).ConcurrentScheduler;

    private readonly IPageGridHost _host;
    private readonly GridLayout _layout = new();
    private readonly ScrollBar _bar = new() { Orientation = Orientation.Vertical, SmallChange = 30 };
    private readonly Surface _surface;
    private readonly ThumbCache<BitmapSource> _cache = new();
    private readonly HashSet<ThumbKey> _pending = new();
    private readonly HashSet<ThumbKey> _failed = new();
    private readonly DispatcherTimer _autoscroll = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private volatile HashSet<ThumbKey> _wanted = new();

    private int _scroll;
    private int? _hoverUid;
    private Press? _press;
    private bool _dragging;
    private List<Page> _dragPages = new();
    private HashSet<int> _dragUids = new();
    private int? _dropIndex;
    private BitmapSource? _ghost;
    private Point _last;                                            // pointer position in content coordinates

    public PageGrid(IPageGridHost host)
    {
        _host = host;
        _surface = new Surface(this);
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        SetColumn(_bar, 1);
        Children.Add(_surface);
        Children.Add(_bar);

        _bar.ValueChanged += (_, _) =>
        {
            _scroll = (int)_bar.Value;
            _surface.InvalidateVisual();
        };
        _surface.SizeChanged += (_, _) => Relayout();
        _autoscroll.Tick += (_, _) => AutoScroll();
        Focusable = true;
    }

    // ------------------------------------------------------------------ layout and scrolling

    private double Dpr
    {
        get
        {
            try { return VisualTreeHelper.GetDpi(_surface).DpiScaleX; }
            catch (Exception) { return 1.0; }
        }
    }

    /// <summary>Recompute card sizes (after a resize, a column change or a change in the page list).</summary>
    public void Relayout()
    {
        var (maxScroll, pageStep) = _layout.Recalculate((int)_surface.ActualWidth, (int)_surface.ActualHeight, _host.GridColumns, _host.Pages.Count);
        _bar.Maximum = maxScroll;
        _bar.ViewportSize = pageStep;
        _bar.LargeChange = Math.Max(pageStep, 1);
        _bar.IsEnabled = maxScroll > 0;
        _scroll = Math.Max(0, Math.Min(_scroll, maxScroll));
        _bar.Value = _scroll;
        _surface.InvalidateVisual();
    }

    /// <summary>Repaint (after selection, flags or file contents changed).</summary>
    public void RefreshVisible() => _surface.InvalidateVisual();

    /// <summary>Forget thumbnails and failures (after the page list was reloaded).</summary>
    public void ResetThumbnails()
    {
        _cache.Clear();
        _failed.Clear();
        _pending.Clear();
        _hoverUid = null;
        _surface.InvalidateVisual();
    }

    public void OnTheme() => _surface.InvalidateVisual();

    public void ScrollToTop() => _bar.Value = 0;

    public void ScrollToIndex(int index)
    {
        if (_layout.ScrollToShow(index, _scroll, (int)_surface.ActualHeight) is { } target) _bar.Value = Math.Min(target, _bar.Maximum);
    }

    private void ScrollBy(double delta) => _bar.Value = Math.Max(0, Math.Min(_bar.Maximum, _bar.Value + delta));

    // ------------------------------------------------------------------ thumbnails

    private ThumbKey KeyFor(Page page) => new(page.Uid, page.MTime, _layout.ThumbWidth, _layout.ThumbHeight);

    private BitmapSource? Thumbnail(Page page)
    {
        var key = KeyFor(page);
        if (_cache.TryGet(key, out var bitmap)) return bitmap;
        if (_failed.Contains(key) || !_pending.Add(key)) return null;

        var generation = _host.Generation;
        string path = page.Path;
        double dpr = Dpr;
        Task.Factory.StartNew(() =>
        {
            if (generation != _host.Generation || !_wanted.Contains(key)) return (Skipped: true, Image: (BitmapSource?)null);
            return (Skipped: false, Image: ImageLoader.MakeThumbnail(path, key.Width, key.Height, dpr));
        }, CancellationToken.None, TaskCreationOptions.None, ThumbScheduler)
            .ContinueWith(t => Dispatcher.InvokeAsync(() => OnThumbnail(key, generation, t.IsCompletedSuccessfully ? t.Result : (false, null))),
                          TaskScheduler.Default);
        return null;
    }

    private void OnThumbnail(ThumbKey key, int generation, (bool Skipped, BitmapSource? Image) result)
    {
        _pending.Remove(key);
        if (generation != _host.Generation) return;
        if (result.Skipped)
        {
            if (_wanted.Contains(key)) _surface.InvalidateVisual();             // it became visible again: ask once more
            return;
        }
        if (result.Image is null)
        {
            _failed.Add(key);
        }
        else
        {
            _cache.Add(key, result.Image, (long)result.Image.PixelWidth * result.Image.PixelHeight * 4);
        }
        if (_wanted.Contains(key)) _surface.InvalidateVisual();
    }

    // ------------------------------------------------------------------ painting

    private static SolidColorBrush B(string colorName) => ThemeResources.Brush(Theme.Colors[colorName]);

    private FormattedText Text(string text, double size, bool bold, Brush brush) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(TextElement.GetFontFamily(_surface), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
            size, brush, VisualTreeHelper.GetDpi(_surface).PixelsPerDip);

    private void DrawCentered(DrawingContext dc, FormattedText text, Rect rect) =>
        dc.DrawText(text, new Point(rect.X + (rect.Width - text.Width) / 2, rect.Y + (rect.Height - text.Height) / 2));

    private void Paint(DrawingContext dc)
    {
        var size = new Size(_surface.ActualWidth, _surface.ActualHeight);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(size));          // so the empty parts take mouse input too
        var pages = _host.Pages;
        if (pages.Count == 0 || _layout.CardWidth <= 0) return;

        var (lo, hi) = _layout.VisibleRange(_scroll, (int)size.Height, pages.Count);
        var wanted = new HashSet<ThumbKey>();
        for (var i = lo; i < hi; i++) wanted.Add(KeyFor(pages[i]));
        _wanted = wanted;

        dc.PushTransform(new TranslateTransform(0, -_scroll));
        for (var i = lo; i < hi; i++) PaintCard(dc, pages[i], i);
        dc.Pop();
        if (_dragging) PaintDrag(dc);
    }

    private void PaintCard(DrawingContext dc, Page page, int index)
    {
        var (x, y) = _layout.Pos(index);
        var selectMode = _host.SelectedCount > 0;
        var hover = _hoverUid == page.Uid && !_dragging;
        var dragged = _dragUids.Contains(page.Uid);

        Brush fill;
        Pen? outline = null;
        double ow = 0;
        if (page.Selected)
        {
            fill = B("SECONDARY_CONT");
            outline = new Pen(B("PRIMARY"), 2);
            ow = 2;
        }
        else if (dragged) fill = B("SURFACE_LOW");
        else if (hover) fill = ThemeResources.Brush(Theme.Blend(Theme.Colors["SURFACE_HIGH"], Theme.Colors["ON_SURFACE"], .07));
        else fill = B("SURFACE_HIGH");
        dc.DrawRoundedRectangle(fill, outline, new Rect(x + ow / 2, y + ow / 2, _layout.CardWidth - ow, _layout.CardHeight - ow), 16, 16);
        if (dragged) return;

        double tx = x + _layout.Inset, ty = y + _layout.Inset, tw = _layout.ThumbWidth, th = _layout.ThumbHeight;
        var thumbRect = new Rect(tx, ty, tw, th);
        dc.PushClip(new RectangleGeometry(thumbRect, 10, 10));
        dc.DrawRectangle(B("SURFACE_HIGHEST"), null, thumbRect);
        var bitmap = Thumbnail(page);
        if (bitmap is not null)
        {
            double w = bitmap.Width, h = bitmap.Height;                          // device-independent size (pixels / dpr)
            dc.DrawImage(bitmap, new Rect(tx + (tw - w) / 2, ty + (th - h) / 2, w, h));
        }
        else if (_failed.Contains(KeyFor(page)))
        {
            DrawCentered(dc, Text("Can't preview", 12, false, B("ON_SURFACE_VAR")), thumbRect);
        }
        dc.Pop();

        const double m = 6;
        if (hover || selectMode || page.Selected) PaintBadge(dc, new Rect(tx + m, ty + m, 24, 24), page.Selected);
        if (hover)
        {
            const double bs = 30;
            PaintScrimButton(dc, new Rect(tx + tw - m - bs, ty + m, bs, bs), "trash");
            if (_layout.ShowEdit) PaintScrimButton(dc, new Rect(tx + tw - 2 * m - 2 * bs, ty + m, bs, bs), "edit");
        }

        // flag pills along the bottom of the thumbnail
        double fx = tx + m;
        const double fh = 20;
        var fy = ty + th - m - fh;
        var shown = page.Flags.OrderBy(f => PageRules.FlagOrder.ToList().IndexOf(f)).Take(tw < 150 ? 2 : 3);
        foreach (var flag in shown)
        {
            var (bg, fg) = Theme.FlagStyle[flag];
            var label = Text(flag, 11, true, ThemeResources.Brush(fg));
            var pw = label.WidthIncludingTrailingWhitespace + 14;
            if (fx + pw > tx + tw - m) break;
            var pill = new Rect(fx, fy, pw, fh);
            dc.DrawRoundedRectangle(ThemeResources.Brush("#F5" + bg[1..]), null, pill, fh / 2, fh / 2);
            DrawCentered(dc, label, pill);
            fx += pw + 4;
        }

        // name and details under the thumbnail
        var textWidth = _layout.CardWidth - 2 * _layout.Inset;
        var name = GridLayout.ElideName(t => Text(t, 14, false, Brushes.Black).WidthIncludingTrailingWhitespace, page.Name, textWidth);
        var nameText = Text(name, 14, false, B("ON_SURFACE"));
        dc.DrawText(nameText, new Point(tx, ty + th + 4 + (20 - nameText.Height) / 2));
        if (_layout.ShowMeta)
        {
            var meta = page.W is > 0 ? $"{page.W}\u00d7{page.H} \u00b7 {PageRules.FmtSize(page.Size)}" : PageRules.FmtSize(page.Size);
            var metaText = Text(meta, 12, false, B("ON_SURFACE_VAR"));
            dc.DrawText(metaText, new Point(tx, ty + th + 24 + (16 - metaText.Height) / 2));
        }
    }

    private static void PaintBadge(DrawingContext dc, Rect rect, bool selected)
    {
        if (selected)
        {
            dc.DrawRoundedRectangle(B("PRIMARY"), null, rect, 12, 12);
            dc.DrawImage(Icons.Get("check", Theme.Colors["ON_PRIMARY"], 2.6), new Rect(rect.X + 5, rect.Y + 5, rect.Width - 10, rect.Height - 10));
        }
        else
        {
            var inner = new Rect(rect.X + 1, rect.Y + 1, rect.Width - 2, rect.Height - 2);
            dc.DrawRoundedRectangle(ThemeResources.Brush("#6E000000"), new Pen(Brushes.White, 2), inner, 11, 11);
        }
    }

    private static void PaintScrimButton(DrawingContext dc, Rect rect, string icon)
    {
        dc.DrawRoundedRectangle(ThemeResources.Brush("#96000000"), null, rect, rect.Width / 2, rect.Width / 2);
        dc.DrawImage(Icons.Get(icon, "#FFFFFF", 2.0), new Rect(rect.X + 7, rect.Y + 7, rect.Width - 14, rect.Height - 14));
    }

    private void PaintDrag(DrawingContext dc)
    {
        // the drop marker: a vertical bar between two cards
        var n = _host.Pages.Count;
        var (bx, by) = _layout.DropMarker(_dropIndex ?? 0, n);
        dc.DrawRoundedRectangle(B("PRIMARY"), null, new Rect(bx - 2, by - _scroll, 4, _layout.CardHeight), 2, 2);

        // the page under the pointer
        double tw = _layout.ThumbWidth, th = _layout.ThumbHeight;
        var ghost = new Rect(_last.X - tw / 2, _last.Y - _scroll - th / 2, tw, th);
        dc.PushOpacity(.85);
        dc.PushClip(new RectangleGeometry(ghost, 10, 10));
        dc.DrawRectangle(B("SURFACE_HIGHEST"), null, ghost);
        if (_ghost is not null)
        {
            double w = _ghost.Width, h = _ghost.Height;
            dc.DrawImage(_ghost, new Rect(ghost.X + (tw - w) / 2, ghost.Y + (th - h) / 2, w, h));
        }
        dc.Pop();
        dc.Pop();

        if (_dragPages.Count > 1)
        {
            var badge = new Rect(ghost.Right - 20, ghost.Top - 8, 28, 28);
            dc.DrawRoundedRectangle(B("PRIMARY"), null, badge, 14, 14);
            DrawCentered(dc, Text(_dragPages.Count.ToString(CultureInfo.InvariantCulture), 14, false, B("ON_PRIMARY")), badge);
        }
    }

    // ------------------------------------------------------------------ mouse

    private Point Content(MouseEventArgs e)
    {
        var p = e.GetPosition(_surface);
        return new Point(p.X, p.Y + _scroll);
    }

    private void OnMove(MouseEventArgs e)
    {
        var c = Content(e);
        if (_press is not null)
        {
            DragMove(e, c);
            return;
        }
        var hit = _layout.Hit(c.X, c.Y, _host.Pages.Count);
        int? uid = hit is { } h ? _host.Pages[h.Index].Uid : null;
        if (uid != _hoverUid)
        {
            _hoverUid = uid;
            _surface.InvalidateVisual();
        }
        _surface.Cursor = uid is not null ? Cursors.Hand : Cursors.Arrow;
    }

    private void OnLeave()
    {
        if (_press is not null || _dragging) return;
        if (_hoverUid is not null)
        {
            _hoverUid = null;
            _surface.InvalidateVisual();
        }
    }

    private void OnDown(MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        Focus();
        var c = Content(e);
        var hit = _layout.Hit(c.X, c.Y, _host.Pages.Count);
        _press = hit is { } h ? new Press(h.Index, h.Zone, e.GetPosition(_surface), Keyboard.Modifiers) : null;
        if (_press is not null) _surface.CaptureMouse();
    }

    private void DragMove(MouseEventArgs e, Point content)
    {
        var press = _press!;
        if (!_dragging)
        {
            var now = e.GetPosition(_surface);
            if (!GridLayout.ShouldBeginDrag(press.Zone, now.X - press.Start.X, now.Y - press.Start.Y)) return;
            BeginDrag(press.Index);
        }
        _last = content;
        UpdateDrag();
    }

    private void OnUp(MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        var press = _press;
        _press = null;
        _surface.ReleaseMouseCapture();
        if (_dragging)
        {
            EndDrag();
            return;
        }
        if (press is null) return;

        var c = Content(e);
        var hit = _layout.Hit(c.X, c.Y, _host.Pages.Count);
        if (hit is not { } h || h.Index != press.Index || h.Zone != press.Zone) return;          // released somewhere else: not a click

        var pages = _host.Pages;
        var ctrl = press.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = press.Modifiers.HasFlag(ModifierKeys.Shift);
        switch (GridLayout.ClickActionFor(press.Zone, ctrl, shift, _host.SelectedCount))
        {
            case ClickAction.ToggleSelect: _host.ToggleSelect(h.Index); break;
            case ClickAction.Delete: _host.DeletePages(new[] { pages[h.Index] }); break;
            case ClickAction.Edit: _host.EditPage(pages[h.Index]); break;
            case ClickAction.SelectRange: _host.SelectRange(h.Index); break;
            case ClickAction.Preview: _host.OpenPreview(h.Index); break;
        }
    }

    private void OnWheel(MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            _host.SetColumns(_host.GridColumns + (e.Delta > 0 ? -1 : 1));          // Ctrl + wheel: bigger or smaller thumbnails
        else
            ScrollBy(-e.Delta / 120.0 * 60);
        e.Handled = true;
    }

    // ------------------------------------------------------------------ drag to reorder

    private void BeginDrag(int index)
    {
        var pages = _host.Pages;
        _dragPages = GridLayout.DragPages(pages, pages[index], _host.SelectedCount);
        _dragUids = _dragPages.Select(p => p.Uid).ToHashSet();
        _dragging = true;
        _hoverUid = null;
        _cache.TryGet(KeyFor(pages[index]), out _ghost);
        _surface.Cursor = Cursors.SizeAll;
        _autoscroll.Start();
    }

    private void UpdateDrag()
    {
        _dropIndex = _layout.DropIndex(_last.X, _last.Y, _host.Pages.Count);
        _surface.InvalidateVisual();
    }

    private void AutoScroll()
    {
        if (!_dragging)
        {
            _autoscroll.Stop();
            return;
        }
        var delta = GridLayout.AutoscrollDelta(_last.Y - _scroll, (int)_surface.ActualHeight);
        if (delta == 0) return;
        _bar.Value = Math.Max(0, Math.Min(_bar.Maximum, _bar.Value + delta));
        _last = new Point(_last.X, _last.Y + delta);
        UpdateDrag();
    }

    private void EndDrag()
    {
        _autoscroll.Stop();
        var drop = _dropIndex;
        var moving = _dragPages;
        _dragging = false;
        _surface.Cursor = Cursors.Arrow;
        _dragPages = new List<Page>();
        _dragUids = new HashSet<int>();
        _dropIndex = null;
        _ghost = null;
        if (drop is { } k) _host.MovePages(moving, k);
        _surface.InvalidateVisual();
    }

    // ------------------------------------------------------------------ the painted surface

    private sealed class Surface : FrameworkElement
    {
        private readonly PageGrid _owner;

        public Surface(PageGrid owner)
        {
            _owner = owner;
            ClipToBounds = true;
            Focusable = false;
        }

        protected override void OnRender(DrawingContext drawingContext) => _owner.Paint(drawingContext);
        protected override void OnMouseMove(MouseEventArgs e) => _owner.OnMove(e);
        protected override void OnMouseLeave(MouseEventArgs e) => _owner.OnLeave();
        protected override void OnMouseDown(MouseButtonEventArgs e) => _owner.OnDown(e);
        protected override void OnMouseUp(MouseButtonEventArgs e) => _owner.OnUp(e);
        protected override void OnMouseWheel(MouseWheelEventArgs e) => _owner.OnWheel(e);
    }
}
