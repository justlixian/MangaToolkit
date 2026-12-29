using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using MangaToolkit.Ui;

namespace MangaToolkit.Editor;

/// <summary>Welcome / loading / done / nested-folders / no-images screens shown instead of the grid (was StatePanel).</summary>
public sealed class StatePanel : Grid
{
    private readonly Image _icon = new() { Width = 40, Height = 40 };
    private readonly TextBlock _head = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 0) };
    private readonly TextBlock _text = new()
    {
        Width = 480, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 6, 0, 0),
    };
    private readonly ProgressBar _progress = new() { IsIndeterminate = true, Width = 260, Margin = new Thickness(0, 22, 0, 0) };
    private readonly StackPanel _buttons = new()
    {
        Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 24, 0, 0),
    };
    private string _iconName = "folder";

    public StatePanel()
    {
        _head.Style = Widgets.StyleOf("Headline");
        var circle = new Grid { Width = 96, Height = 96, HorizontalAlignment = HorizontalAlignment.Center };
        var ellipse = new Ellipse();
        ellipse.SetResourceReference(Shape.FillProperty, "PRIMARY_CONT");
        circle.Children.Add(ellipse);
        circle.Children.Add(_icon);

        var column = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        column.Children.Add(circle);
        column.Children.Add(_head);
        column.Children.Add(_text);
        column.Children.Add(_progress);
        column.Children.Add(_buttons);
        Children.Add(column);
    }

    public void Show(string icon, string head, string text, bool loading, params MtButton[] buttons)
    {
        _iconName = icon;
        RefreshIcon();
        _head.Text = head;
        _text.Text = text;
        _text.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _progress.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        _buttons.Children.Clear();
        for (var i = 0; i < buttons.Length; i++)
        {
            buttons[i].Margin = new Thickness(i > 0 ? 10 : 0, 0, 0, 0);
            _buttons.Children.Add(buttons[i]);
        }
    }

    public void RefreshIcon() => _icon.Source = Icons.Get(_iconName, Theme.Colors["ON_PRIMARY_CONT"], 1.8);
}

/// <summary>The full-size page preview that covers the editor (was Preview).</summary>
public sealed class PreviewOverlay : Grid
{
    private static readonly TaskScheduler Scheduler =
        new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, 3).ConcurrentScheduler;

    private readonly IPageGridHost _host;
    private readonly Action _closed;
    private readonly Surface _surface;
    private readonly TextBlock _title = new() { FontSize = 16, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _sub = new() { FontSize = 12 };
    private readonly MtIconButton _previous, _next;
    private readonly ThumbCache<BitmapSource> _cache = new(maxBytes: 8);        // at most 8 pages (each counts as 1)
    private readonly HashSet<ThumbKey> _pending = new();
    private ThumbKey _key;
    private Rect _box = Rect.Empty;
    private int _index;

    public PreviewOverlay(IPageGridHost host, Action closed)
    {
        _host = host;
        _closed = closed;
        _surface = new Surface(this);
        _title.Foreground = ThemeResources.Brush("#EDEDED");
        _sub.Foreground = ThemeResources.Brush("#C4C4C4");

        var close = new MtIconButton("close", Hide, "tonal", "Close (Esc)")
        {
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12),
        };
        _title.HorizontalAlignment = _sub.HorizontalAlignment = HorizontalAlignment.Left;
        _title.VerticalAlignment = _sub.VerticalAlignment = VerticalAlignment.Top;
        _title.Margin = new Thickness(68, 12, 72, 0);
        _sub.Margin = new Thickness(68, 38, 72, 0);
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _previous = new MtIconButton("chev_l", () => Navigate(-1), "tonal", "Previous page (\u2190)", size: 26)
        {
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24, 0, 0, 0),
        };
        _next = new MtIconButton("chev_r", () => Navigate(1), "tonal", "Next page (\u2192)", size: 26)
        {
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 24, 0),
        };
        var actions = Widgets.HStack(12, new MtButton("Edit", "tonal", "edit", EditCurrent), new MtButton("Delete", "danger", "trash", DeleteCurrent));
        actions.HorizontalAlignment = HorizontalAlignment.Center;
        actions.VerticalAlignment = VerticalAlignment.Bottom;
        actions.Margin = new Thickness(0, 0, 0, 20);

        Children.Add(_surface);
        Children.Add(close);
        Children.Add(_title);
        Children.Add(_sub);
        Children.Add(_previous);
        Children.Add(_next);
        Children.Add(actions);
        Visibility = Visibility.Collapsed;
        _surface.SizeChanged += (_, _) =>
        {
            if (IsOpen) Render();
        };
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    public void ShowPage(int index)
    {
        _index = index;
        Visibility = Visibility.Visible;
        UpdateLayout();
        Render();
    }

    public void Hide()
    {
        if (!IsOpen) return;
        Visibility = Visibility.Collapsed;
        _closed();
    }

    /// <summary>Forget cached images (when another chapter is opened).</summary>
    public void Reset()
    {
        _cache.Clear();
        _pending.Clear();
    }

    public void Navigate(int direction)
    {
        var n = _host.Pages.Count;
        if (n == 0) return;
        var target = Math.Max(0, Math.Min(n - 1, _index + direction));
        if (target == _index) return;
        _index = target;
        Render();
    }

    public void EditCurrent()
    {
        if (_index >= 0 && _index < _host.Pages.Count) _host.EditPage(_host.Pages[_index]);
    }

    public void DeleteCurrent()
    {
        if (_index < 0 || _index >= _host.Pages.Count) return;
        var old = _index;
        _host.DeletePages(new[] { _host.Pages[_index] });
        AfterChange(old);
    }

    /// <summary>The page list changed: stay at the same position (or close if nothing is left).</summary>
    public void AfterChange(int oldIndex)
    {
        if (!IsOpen) return;
        if (_host.Pages.Count == 0)
        {
            Hide();
            return;
        }
        _index = Math.Max(0, Math.Min(oldIndex, _host.Pages.Count - 1));
        Render();
    }

    public void Refresh()
    {
        if (IsOpen) Render();
    }

    private (double Width, double Height) Area() =>
        (Math.Max(120, _surface.ActualWidth - 208), Math.Max(120, _surface.ActualHeight - 72 - 84));

    private double Dpr => VisualTreeHelper.GetDpi(this).DpiScaleX;

    private ThumbKey Request(Page page, double areaWidth, double areaHeight)
    {
        var dpr = Dpr;
        var key = new ThumbKey(page.Uid, page.MTime, (int)(areaWidth * dpr), (int)(areaHeight * dpr));
        if (_cache.TryGet(key, out _) || !_pending.Add(key)) return key;

        var generation = _host.Generation;
        var path = page.Path;
        Task.Factory.StartNew(() => generation == _host.Generation ? ImageLoader.LoadFitted(path, key.Width, key.Height) : null,
                              CancellationToken.None, TaskCreationOptions.None, Scheduler)
            .ContinueWith(t => Dispatcher.InvokeAsync(() => OnImage(key, t.IsCompletedSuccessfully ? t.Result : null)), TaskScheduler.Default);
        return key;
    }

    private void OnImage(ThumbKey key, BitmapSource? image)
    {
        _pending.Remove(key);
        if (image is not null) _cache.Add(key, image, 1);
        if (IsOpen) _surface.InvalidateVisual();
    }

    private void Render()
    {
        var pages = _host.Pages;
        if (pages.Count == 0)
        {
            Hide();
            return;
        }
        _index = Math.Max(0, Math.Min(_index, pages.Count - 1));
        var page = pages[_index];
        var (aw, ah) = Area();
        _title.Text = page.Name;
        _sub.Text = EditorModel.PreviewSubtitle(page, _index, pages.Count);
        _previous.IsEnabled = _index > 0;
        _next.IsEnabled = _index < pages.Count - 1;
        _key = Request(page, aw, ah);
        foreach (var neighbour in new[] { _index + 1, _index - 1 })
            if (neighbour >= 0 && neighbour < pages.Count) Request(pages[neighbour], aw, ah);
        _surface.InvalidateVisual();
    }

    private void Paint(DrawingContext dc)
    {
        double width = _surface.ActualWidth, height = _surface.ActualHeight;
        dc.DrawRectangle(ThemeResources.Brush("#0B0B0B"), null, new Rect(0, 0, width, height));
        var (_, areaHeight) = Area();
        double cx = width / 2, cy = 72 + areaHeight / 2;
        _box = Rect.Empty;
        if (!_cache.TryGet(_key, out var image) || image is null)
        {
            var loading = new FormattedText("Loading\u2026", System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 14, ThemeResources.Brush("#C4C4C4"), VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(loading, new Point(cx - loading.Width / 2, cy - loading.Height / 2));
            return;
        }
        var dpr = Dpr;
        double w = image.PixelWidth / dpr, h = image.PixelHeight / dpr;
        var rect = new Rect(cx - w / 2, cy - h / 2, w, h);
        dc.PushClip(new RectangleGeometry(rect, 12, 12));
        dc.DrawImage(image, rect);
        dc.Pop();
        _box = rect;
    }

    private sealed class Surface : FrameworkElement
    {
        private readonly PreviewOverlay _owner;

        public Surface(PreviewOverlay owner)
        {
            _owner = owner;
            ClipToBounds = true;
        }

        protected override void OnRender(DrawingContext drawingContext) => _owner.Paint(drawingContext);

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            if (!_owner._box.Contains(e.GetPosition(this))) _owner.Hide();       // a click beside the picture closes it
            e.Handled = true;
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            _owner.Navigate(e.Delta < 0 ? 1 : -1);
            e.Handled = true;
        }
    }
}

/// <summary>The keyboard shortcut card under the help button (was HelpMenu).</summary>
public sealed class HelpMenu : Border
{
    private static readonly (string Keys, string What)[] Shortcuts =
    {
        ("Ctrl+O", "Open folder"),
        ("Ctrl+Shift+O", "Open files"),
        ("Ctrl+S  /  V", "Save and next"),
        ("Ctrl+W", "Close and next"),
        ("\u2190  \u2192", "Previous / next chapter"),
        ("Ctrl+Z", "Undo"),
        ("Ctrl+A", "Select all (or fix folder structure)"),
        ("Delete", "Delete selected pages"),
        ("F", "Select suspect pages"),
        ("R", "Refresh thumbnails"),
        ("L", "Show / hide chapter list"),
        ("Ctrl+Scroll", "Change grid columns"),
        ("Esc", "Close preview / clear selection"),
        ("E", "Edit page (in preview)"),
    };

    public HelpMenu()
    {
        Style = Widgets.StyleOf("HelpCard");
        Padding = new Thickness(18, 16, 18, 16);
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Top;
        Visibility = Visibility.Collapsed;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (var i = 0; i < Shortcuts.Length; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var chip = new Border
            {
                Style = Widgets.StyleOf("Chip"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, i > 0 ? 8 : 0, 14, 0),
                Child = new TextBlock { Text = Shortcuts[i].Keys, Style = Widgets.StyleOf("ChipText") },
            };
            var what = new TextBlock { Text = Shortcuts[i].What, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, i > 0 ? 8 : 0, 0, 0) };
            Grid.SetRow(chip, i);
            Grid.SetRow(what, i);
            Grid.SetColumn(what, 1);
            grid.Children.Add(chip);
            grid.Children.Add(what);
        }
        Child = grid;
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    public void Toggle() => Visibility = IsOpen ? Visibility.Collapsed : Visibility.Visible;

    public void Close() => Visibility = Visibility.Collapsed;
}

/// <summary>A short message at the bottom of the screen with an optional action button (was Snackbar).</summary>
public sealed class Snackbar : Border
{
    private readonly TextBlock _label = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _action = new() { Margin = new Thickness(8, 0, 0, 0) };
    private readonly DispatcherTimer _timer = new();
    private Action? _callback;

    public Snackbar()
    {
        _action.Style = Widgets.StyleOf("SnackAction");
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_label);
        row.Children.Add(_action);
        Child = row;
        Padding = new Thickness(18, 8, 8, 8);
        MinHeight = 48;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Bottom;
        Margin = new Thickness(0, 0, 0, 28);
        Visibility = Visibility.Collapsed;

        _action.Click += (_, _) =>
        {
            var callback = _callback;
            _callback = null;
            Close();
            callback?.Invoke();
        };
        _timer.Tick += (_, _) => Close();
    }

    public void Show(string text, string? action = null, Action? callback = null, bool error = false, int durationMs = 4000)
    {
        Style = Widgets.StyleOf(error ? "SnackError" : "Snack");
        _label.Style = Widgets.StyleOf(error ? "SnackErrorText" : "SnackText");
        _label.Text = text;
        _action.Content = action ?? "";
        _action.Visibility = action is null ? Visibility.Collapsed : Visibility.Visible;
        _callback = callback;
        Visibility = Visibility.Visible;
        _timer.Stop();
        _timer.Interval = TimeSpan.FromMilliseconds(durationMs + (action is null ? 0 : 3000));
        _timer.Start();
    }

    public void Close()
    {
        _timer.Stop();
        Visibility = Visibility.Collapsed;
    }
}
