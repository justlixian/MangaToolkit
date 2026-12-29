using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Interop;

namespace MangaToolkit.Ui;

/// <summary>Something showing an icon that has to be redrawn when the theme or its enabled state changes.</summary>
public interface IIconOwner
{
    void RefreshIcon();
}

/// <summary>
/// The Material-style controls shared by every screen (was ui/widgets.py). Their look comes from the styles in
/// Themes/Styles.xaml; only the icons are drawn here. Names differ from the Python ones where a WPF type already
/// has that name: Button -> <see cref="MtButton"/>, IconButton -> <see cref="MtIconButton"/>, Switch -> the "Switch"
/// style on a ToggleButton.
/// </summary>
public static class Widgets
{
    private static readonly List<WeakReference<IIconOwner>> WithIcons = new();

    public static void Register(IIconOwner owner)
    {
        lock (WithIcons) WithIcons.Add(new WeakReference<IIconOwner>(owner));
    }

    /// <summary>Redraw every icon (after a theme switch).</summary>
    public static void RefreshIcons()
    {
        List<IIconOwner> alive;
        lock (WithIcons)
        {
            WithIcons.RemoveAll(w => !w.TryGetTarget(out _));
            alive = WithIcons.Select(w => w.TryGetTarget(out var o) ? o : null).OfType<IIconOwner>().ToList();
        }
        foreach (var owner in alive) owner.RefreshIcon();
    }

    public static Style StyleOf(string key) => (Style)Application.Current.FindResource(key);

    /// <summary>A small grey explanatory text (wraps).</summary>
    public static TextBlock Muted(string text = "") =>
        new() { Text = text, Style = StyleOf("Muted"), TextWrapping = TextWrapping.Wrap };

    /// <summary>A 1 px divider line.</summary>
    public static Border HLine() => new() { Style = StyleOf("Divider") };

    /// <summary>A toggle switch with its label.</summary>
    public static ToggleButton Switch(string text, bool isChecked = false) =>
        new() { Content = text, IsChecked = isChecked, Style = StyleOf("Switch"), HorizontalAlignment = HorizontalAlignment.Left };

    /// <summary>Call <paramref name="action"/> whenever the switch is turned on or off by the user or by code.</summary>
    public static void OnToggled(ToggleButton toggle, Action action)
    {
        toggle.Checked += (_, _) => action();
        toggle.Unchecked += (_, _) => action();
    }

    /// <summary>Elements side by side; every element after the first gets <paramref name="spacing"/> to its left.</summary>
    public static StackPanel HStack(double spacing, params UIElement[] items)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        for (var i = 0; i < items.Length; i++)
        {
            if (i > 0 && items[i] is FrameworkElement fe) fe.Margin = new Thickness(spacing, 0, 0, 0);
            panel.Children.Add(items[i]);
        }
        return panel;
    }

    /// <summary>A table column showing a property of the row.</summary>
    public static GridViewColumn TextColumn(string header, double width, string path, HorizontalAlignment align = HorizontalAlignment.Left)
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(path));
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        text.SetValue(FrameworkElement.HorizontalAlignmentProperty, align);
        text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        return new GridViewColumn { Header = header, Width = width, CellTemplate = new DataTemplate { VisualTree = text } };
    }

    /// <summary>A table column of tick boxes bound to the row's Checked; hidden for rows where <paramref name="visiblePath"/> is false.</summary>
    public static GridViewColumn CheckColumn(string header, double width, string checkedPath = "Checked", string? visiblePath = null)
    {
        var box = new FrameworkElementFactory(typeof(CheckBox));
        box.SetBinding(ToggleButton.IsCheckedProperty, new Binding(checkedPath) { Mode = BindingMode.TwoWay });
        if (visiblePath is not null)
            box.SetBinding(UIElement.VisibilityProperty, new Binding(visiblePath) { Converter = new BooleanToVisibilityConverter() });
        box.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        return new GridViewColumn { Header = header, Width = width, CellTemplate = new DataTemplate { VisualTree = box } };
    }

    /// <summary>A table (ListView with resizable columns) like the Qt tree widgets of the original.</summary>
    public static ListView Table(params GridViewColumn[] columns)
    {
        var grid = new GridView { AllowsColumnReorder = false };
        foreach (var c in columns) grid.Columns.Add(c);
        return new ListView { View = grid, SelectionMode = SelectionMode.Single };
    }

    /// <summary>A dark title bar on Windows 10/11 (best effort). Call once the window has a handle.</summary>
    public static void SetTitleBar(Window window, bool dark)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            var value = dark ? 1 : 0;
            foreach (var attribute in new[] { 20, 19 })
                if (DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int)) == 0) break;
        }
        catch (Exception)
        {
            // not available: the title bar just stays as it is
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}

/// <summary>A rounded surface. Add its content to <see cref="Lay"/>. (The Python card() also set a spacing;
/// WPF panels have none, so children carry their own margins.)</summary>
public sealed class Card : Border
{
    /// <param name="styleKey">Card | Panel | Outlined | HelpCard | SelBar | Pill ...</param>
    public Card(string styleKey = "Card", Panel? layout = null, Thickness? padding = null)
    {
        Style = Widgets.StyleOf(styleKey);
        Lay = layout ?? new StackPanel();
        Padding = padding ?? new Thickness(20, 14, 20, 14);
        Child = Lay;
    }

    public Panel Lay { get; }
}

/// <summary>Single-line text that shortens itself with an ellipsis instead of widening the window.</summary>
public sealed class ElidedLabel : TextBlock
{
    public ElidedLabel(string text = "")
    {
        Text = text;
        TextTrimming = TextTrimming.CharacterEllipsis;
        TextWrapping = TextWrapping.NoWrap;
        MinWidth = 40;
        VerticalAlignment = VerticalAlignment.Center;
    }

    public void SetFullText(string text)
    {
        Text = text;
        ToolTip = null;
    }
}
