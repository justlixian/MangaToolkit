using System.Collections.Concurrent;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace MangaToolkit.Ui;

/// <summary>"#rrggbb" (or null) to a brush, for row tints bound to the theme-aware colours of the models.</summary>
public sealed class HexBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string hex ? ThemeResources.Brush(hex) : Brushes.Transparent;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Collects messages from a worker thread and hands them to the UI thread in batches, ten times a second
/// (the timer + queue of the original screens). <paramref name="afterTick"/> runs after every tick, so a screen can
/// refresh its progress bar once per batch instead of once per message.
/// </summary>
public sealed class MessagePump<T>
{
    private readonly ConcurrentQueue<T> _queue = new();
    private readonly DispatcherTimer _timer;
    private readonly Action<T> _handle;
    private readonly Action? _afterTick;

    public MessagePump(Action<T> handle, Action? afterTick = null, int intervalMs = 100)
    {
        _handle = handle;
        _afterTick = afterTick;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(intervalMs) };
        _timer.Tick += (_, _) => Drain();
    }

    /// <summary>Safe to call from any thread.</summary>
    public void Post(T message) => _queue.Enqueue(message);

    public void Start() => _timer.Start();

    public void Stop() => _timer.Stop();

    public void Drain()
    {
        while (_queue.TryDequeue(out var message)) _handle(message);
        _afterTick?.Invoke();
    }
}

/// <summary>Segmented buttons of which exactly one is pressed (Qt's exclusive QButtonGroup).</summary>
public sealed class SegmentGroup
{
    private readonly SegmentButton[] _buttons;
    private bool _busy;

    public SegmentGroup(params SegmentButton[] buttons)
    {
        _buttons = buttons;
        foreach (var b in buttons)
        {
            b.Checked += (_, _) => OnChecked(b);
            b.Unchecked += (_, _) =>
            {
                if (!_busy && !buttons.Any(x => x.IsChecked == true)) b.IsChecked = true;   // one must always stay pressed
            };
        }
    }

    /// <summary>Raised after the pressed button changed.</summary>
    public event Action? Changed;

    public SegmentButton? Selected => _buttons.FirstOrDefault(b => b.IsChecked == true);

    public void Select(SegmentButton button) => button.IsChecked = true;

    private void OnChecked(SegmentButton checkedButton)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            foreach (var b in _buttons)
                if (b != checkedButton) b.IsChecked = false;
        }
        finally
        {
            _busy = false;
        }
        Changed?.Invoke();
    }
}

/// <summary>A text box that shows a grey hint while it is empty.</summary>
public sealed class HintBox : Grid
{
    public HintBox(string hint, string text = "", int maxLength = 0)
    {
        Box = new TextBox { Text = text };
        if (maxLength > 0) Box.MaxLength = maxLength;
        var hintText = new TextBlock
        {
            Text = hint, IsHitTestVisible = false, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        hintText.SetResourceReference(TextBlock.ForegroundProperty, "OUTLINE");
        Children.Add(Box);
        Children.Add(hintText);
        Box.TextChanged += (_, _) =>
        {
            hintText.Visibility = Box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            TextChanged?.Invoke();
        };
        hintText.Visibility = Box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public TextBox Box { get; }

    public string Text
    {
        get => Box.Text;
        set => Box.Text = value;
    }

    public event Action? TextChanged;
}

/// <summary>A themed dialog window owned by the main window.</summary>
public class DialogWindow : Window
{
    public DialogWindow(Window owner, string title, double minWidth, double width = double.NaN, double height = double.NaN)
    {
        Owner = owner;
        Title = title;
        MinWidth = minWidth;
        if (!double.IsNaN(width)) Width = width;
        if (!double.IsNaN(height)) Height = height;
        else SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = owner.FontFamily;
        FontSize = owner.FontSize;
        UseLayoutRounding = true;
        SetResourceReference(BackgroundProperty, "SURFACE");
        SetResourceReference(ForegroundProperty, "ON_SURFACE");
        SourceInitialized += (_, _) => Widgets.SetTitleBar(this, Theme.Current == "dark");
    }
}
