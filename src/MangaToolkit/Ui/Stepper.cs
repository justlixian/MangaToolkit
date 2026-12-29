using System.Windows;
using System.Windows.Controls;

namespace MangaToolkit.Ui;

/// <summary>"label  [ - value + ]" pill. <paramref name="fmt"/> formats the number, e.g. ".{}" or "{}".</summary>
public sealed class Stepper : UserControl
{
    private readonly int _lo, _hi;
    private readonly string _fmt;
    private readonly TextBlock _value;
    private readonly MtIconButton _minus, _plus;
    private int _v;

    public event Action<int>? ValueChanged;

    public Stepper(string label = "", int value = 1, int lo = 1, int hi = 12, string fmt = "{}")
    {
        (_lo, _hi, _fmt, _v) = (lo, hi, fmt, value);

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (label.Length > 0)
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });

        _minus = new MtIconButton("minus", () => Bump(-1), compact: true, size: 18);
        _plus = new MtIconButton("plus", () => Bump(1), compact: true, size: 18);
        _value = new TextBlock
        {
            MinWidth = 40, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            FontWeight = FontWeights.SemiBold,
        };
        var inner = new StackPanel { Orientation = Orientation.Horizontal };
        inner.Children.Add(_minus);
        inner.Children.Add(_value);
        inner.Children.Add(_plus);
        row.Children.Add(new Border
        {
            Style = Widgets.StyleOf("Pill"), Height = 40, Padding = new Thickness(3, 0, 3, 0), Child = inner,
        });
        Content = row;

        IsEnabledChanged += (_, _) => Refresh();
        Refresh();
    }

    public int Value => _v;

    /// <summary>Set the value (kept inside the limits). Raises <see cref="ValueChanged"/> only when asked and it changed.</summary>
    public void Set(int v, bool emit = false)
    {
        v = Math.Max(_lo, Math.Min(_hi, v));
        if (v != _v)
        {
            _v = v;
            if (emit) ValueChanged?.Invoke(v);
        }
        Refresh();
    }

    private void Bump(int d)
    {
        var old = _v;
        Set(_v + d);
        if (_v != old) ValueChanged?.Invoke(_v);
    }

    private void Refresh()
    {
        _value.Text = _fmt.Replace("{}", _v.ToString(System.Globalization.CultureInfo.InvariantCulture));
        _minus.IsEnabled = _v > _lo && IsEnabled;
        _plus.IsEnabled = _v < _hi && IsEnabled;
    }
}
