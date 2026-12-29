using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using MangaToolkit.Ui;

namespace MangaToolkit.Editor;

/// <summary>The chapter queue in the sidebar (was ChapterList of editor/panels.py): a hand-painted list with a status icon per chapter.</summary>
public sealed class ChapterList : Grid
{
    private const double RowHeight = 56;

    private readonly Surface _surface;
    private readonly ScrollBar _bar = new() { Orientation = Orientation.Vertical, SmallChange = 28 };
    private IReadOnlyList<ChapterItem> _items = Array.Empty<ChapterItem>();
    private int _current = -1;
    private int _hover = -1;

    public ChapterList()
    {
        _surface = new Surface(this);
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        SetColumn(_bar, 1);
        Children.Add(_surface);
        Children.Add(_bar);
        _bar.ValueChanged += (_, _) => _surface.InvalidateVisual();
        _surface.SizeChanged += (_, _) => Range();
    }

    /// <summary>The user clicked a chapter.</summary>
    public event Action<int>? ChapterClicked;

    public void SetItems(IReadOnlyList<ChapterItem> items)
    {
        _items = items;
        _current = -1;
        Range();
        _bar.Value = 0;
        _surface.InvalidateVisual();
    }

    public void SetCurrent(int index)
    {
        _current = index;
        ScrollTo(index);
        _surface.InvalidateVisual();
    }

    /// <summary>A status changed (or the theme).</summary>
    public void Refresh() => _surface.InvalidateVisual();

    private void Range()
    {
        var height = _surface.ActualHeight;
        _bar.Maximum = Math.Max(0, _items.Count * RowHeight - height);
        _bar.ViewportSize = height;
        _bar.LargeChange = Math.Max(height, 1);
        _bar.Visibility = _bar.Maximum > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ScrollTo(int index)
    {
        if (index < 0 || index >= _items.Count) return;
        var y = index * RowHeight;
        if (y < _bar.Value || y + RowHeight > _bar.Value + _surface.ActualHeight) _bar.Value = Math.Max(0, y - RowHeight);
    }

    private int RowAt(MouseEventArgs e)
    {
        var i = (int)Math.Floor((e.GetPosition(_surface).Y + _bar.Value) / RowHeight);
        return i >= 0 && i < _items.Count ? i : -1;
    }

    private static SolidColorBrush B(string name) => ThemeResources.Brush(Theme.Colors[name]);

    private FormattedText Text(string text, double size, Brush brush, double maxWidth)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(TextElement.GetFontFamily(_surface), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            size, brush, VisualTreeHelper.GetDpi(_surface).PixelsPerDip)
        {
            MaxTextWidth = Math.Max(maxWidth, 1),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        return ft;
    }

    private void Paint(DrawingContext dc)
    {
        double width = _surface.ActualWidth, height = _surface.ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));
        var scroll = _bar.Value;
        var first = Math.Max(0, (int)(scroll / RowHeight));
        var last = Math.Min(_items.Count, (int)((scroll + height) / RowHeight) + 1);
        for (var i = first; i < last; i++)
        {
            var item = _items[i];
            var y = i * RowHeight - scroll;
            var pill = RowHeight - 6;
            var current = i == _current;
            if (current || i == _hover)
            {
                var color = current ? Theme.Colors["SECONDARY_CONT"] : Theme.Blend(Theme.Colors["SURFACE_C"], Theme.Colors["ON_SURFACE"], .08);
                dc.DrawRoundedRectangle(ThemeResources.Brush(color), null, new Rect(4, y + 3, Math.Max(0, width - 8), pill), pill / 2, pill / 2);
            }

            var (icon, iconColor) =
                current ? ("edit", "ON_SECONDARY_CONT") :
                item.Status == "saved" ? ("check_circle", "GOOD") :
                item.Status == "skipped" ? ("close", "OUTLINE") :
                item.Status == "error" ? ("alert", "ERROR") : ("circle", "OUTLINE");
            var cy = y + RowHeight / 2;
            dc.DrawImage(Icons.Get(icon, Theme.Colors[iconColor]), new Rect(16, cy - 10, 20, 20));

            const double textX = 48;
            var maxWidth = width - textX - 12;
            var foreground = B(current ? "ON_SECONDARY_CONT" : "ON_SURFACE");
            if (item.Sub.Length > 0)
            {
                var name = Text(item.Name, 14, foreground, maxWidth);
                dc.DrawText(name, new Point(textX, cy - 20 + (20 - name.Height) / 2));
                var sub = Text(item.Sub, 12, B("ON_SURFACE_VAR"), maxWidth);
                dc.DrawText(sub, new Point(textX, cy + (18 - sub.Height) / 2));
            }
            else
            {
                var name = Text(item.Name, 14, foreground, maxWidth);
                dc.DrawText(name, new Point(textX, cy - name.Height / 2));
            }
        }
    }

    private sealed class Surface : FrameworkElement
    {
        private readonly ChapterList _owner;

        public Surface(ChapterList owner)
        {
            _owner = owner;
            ClipToBounds = true;
        }

        protected override void OnRender(DrawingContext drawingContext) => _owner.Paint(drawingContext);

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var i = _owner.RowAt(e);
            if (i != _owner._hover)
            {
                _owner._hover = i;
                InvalidateVisual();
            }
            Cursor = i >= 0 ? Cursors.Hand : Cursors.Arrow;
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            _owner._hover = -1;
            InvalidateVisual();
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            var i = _owner.RowAt(e);
            if (e.ChangedButton == MouseButton.Left && i >= 0) _owner.ChapterClicked?.Invoke(i);
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            _owner._bar.Value = Math.Max(0, Math.Min(_owner._bar.Maximum, _owner._bar.Value - e.Delta / 120.0 * 84));
            e.Handled = true;
        }
    }
}
