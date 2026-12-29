using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MangaToolkit.Ui;

namespace MangaToolkit.CbzMeta;

/// <summary>One form row: label | original (read-only) | copy-> | new value | clear.</summary>
internal sealed class FieldRow
{
    private const int MaxLines = 14;

    private readonly TextBox _before;
    private readonly TextBox? _box;
    private readonly ComboBox? _combo;
    private bool _setting;

    public FieldRow(string field, Grid grid, int row, Action<string> copy, Action<string> clear, Action<string> changed)
    {
        var tip = Constants.FieldTooltips.GetValueOrDefault(field, $"Metadata field: {field}");
        var minLines = field switch { "Summary" => 5, "Web" => 4, _ => 1 };

        var label = new TextBlock { Text = field, ToolTip = tip, Margin = new Thickness(0, 9, 8, 0), VerticalAlignment = VerticalAlignment.Top };
        _before = Box(minLines);
        _before.IsReadOnly = true;
        _before.ToolTip = $"{field} currently inside the file (read-only)";

        Control after;
        var options = field switch { "AgeRating" => Constants.AgeRatingOptions, "Format" => Constants.FormatOptions, _ => null };
        if (options is not null)
        {
            _combo = new ComboBox { Style = Widgets.StyleOf("EditCombo"), Height = 38, VerticalAlignment = VerticalAlignment.Top };
            foreach (var o in options) _combo.Items.Add(o);
            // the property (not the inner box's event) so that code and user changes arrive right away
            DependencyPropertyDescriptor.FromProperty(ComboBox.TextProperty, typeof(ComboBox))
                .AddValueChanged(_combo, (_, _) => { if (!_setting) changed(field); });
            _combo.PreviewMouseWheel += (s, e) =>
            {
                if (!((ComboBox)s).IsDropDownOpen) PassWheelUp((FrameworkElement)s, e);   // scroll the form, don't change the value
            };
            after = _combo;
        }
        else
        {
            _box = Box(minLines);
            _box.TextChanged += (_, _) => { if (!_setting) changed(field); };
            after = _box;
        }
        after.ToolTip = tip;

        var copyButton = new MtIconButton("arrow_r", () => copy(field), tooltip: $"Copy the original {field} into the new value", compact: true, size: 16);
        var clearButton = new MtIconButton("close", () => clear(field), tooltip: $"Clear {field}", compact: true, size: 16);

        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var parts = new FrameworkElement[] { label, _before, copyButton, after, clearButton };
        for (var col = 0; col < parts.Length; col++)
        {
            var part = parts[col];
            if (part is MtIconButton) part.VerticalAlignment = VerticalAlignment.Top;
            var m = part.Margin;
            part.Margin = new Thickness(col == 0 ? 0 : 8, m.Top, m.Right, 8);
            Grid.SetRow(part, row);
            Grid.SetColumn(part, col);
            grid.Children.Add(part);
        }
    }

    private static TextBox Box(int minLines)
    {
        var box = new TextBox { Style = Widgets.StyleOf("FormBox"), MinLines = minLines, MaxLines = MaxLines, AllowDrop = false };
        box.PreviewMouseWheel += (s, e) =>
        {
            var b = (TextBox)s;
            if (b.ExtentHeight <= b.ViewportHeight + 1) PassWheelUp(b, e);
        };
        return box;
    }

    private static void PassWheelUp(FrameworkElement from, MouseWheelEventArgs e)
    {
        e.Handled = true;
        (from.Parent as UIElement)?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
        });
    }

    public string Value => _combo is not null ? _combo.Text : _box!.Text.Replace("\r\n", "\n").Trim();

    /// <summary>Show both values without reporting a change.</summary>
    public void Show(string before, string after)
    {
        _before.Text = before;
        SetAfter(after);
    }

    public void SetAfter(string value)
    {
        _setting = true;
        try
        {
            if (_combo is not null) _combo.Text = value;
            else _box!.Text = value;
        }
        finally
        {
            _setting = false;
        }
    }
}
