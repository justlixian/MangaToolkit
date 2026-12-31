using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace MangaToolkit.Ui;

/// <summary>Common base of the pill and the round icon button: a button with a corner radius the template can use.</summary>
public class MtButtonBase : Button
{
    public static readonly DependencyProperty CornerRadiusProperty =
        DependencyProperty.Register(nameof(CornerRadius), typeof(CornerRadius), typeof(MtButtonBase),
                                    new PropertyMetadata(new CornerRadius(20)));

    public CornerRadius CornerRadius
    {
        get => (CornerRadius)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }
}

/// <summary>Pill button. Kind: filled | tonal | outlined | text | danger | fab. (The segmented kind is <see cref="SegmentButton"/>.)</summary>
public sealed class MtButton : MtButtonBase, IIconOwner
{
    private static readonly Dictionary<string, string> IconColor = new()
    {
        ["filled"] = "ON_PRIMARY", ["tonal"] = "ON_SECONDARY_CONT", ["outlined"] = "PRIMARY",
        ["text"] = "PRIMARY", ["danger"] = "ON_ERROR_CONT", ["fab"] = "ON_PRIMARY_CONT",
    };

    private readonly Image _image = new() { Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _text = new() { VerticalAlignment = VerticalAlignment.Center };

    public MtButton(string text = "", string kind = "tonal", string? icon = null, Action? command = null, bool compact = false)
    {
        Kind = kind;
        IconName = icon;
        Style = Widgets.StyleOf($"Btn.{kind}");
        if (compact)
        {
            Height = 30;
            Padding = new Thickness(12, 0, 12, 0);
            CornerRadius = new CornerRadius(8);
        }
        if (command is not null) Click += (_, _) => command();

        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        if (icon is not null)
        {
            row.Children.Add(_image);
            Widgets.Register(this);
            IsEnabledChanged += (_, _) => RefreshIcon();
            RefreshIcon();
        }
        row.Children.Add(_text);
        Content = row;
        SetText(text);
    }

    public string Kind { get; }
    public string? IconName { get; private set; }

    public void RefreshIcon()
    {
        if (IconName is null) return;
        var key = IconColor.GetValueOrDefault(Kind, "PRIMARY");
        if (Theme.Native)                                           // match the text of the stock buttons
            key = Kind switch { "filled" or "fab" => "ON_PRIMARY", "danger" => "ERROR", _ => "ON_SURFACE" };
        var color = IsEnabled ? Theme.Colors[key] : Icons.DisabledColor();
        _image.Source = Icons.Get(IconName, color);
    }

    public void SetText(string text, string? icon = null)
    {
        _text.Text = text;
        if (icon is not null && IconName is not null)
        {
            IconName = icon;
            RefreshIcon();
        }
        if (IconName is not null) _image.Margin = new Thickness(0, 0, text.Length > 0 ? 8 : 0, 0);
    }
}

/// <summary>Round icon button. Kind: standard | tonal | filled | danger.</summary>
public sealed class MtIconButton : MtButtonBase, IIconOwner
{
    private static readonly Dictionary<string, string> IconColor = new()
    {
        ["standard"] = "ON_SURFACE_VAR", ["tonal"] = "ON_SECONDARY_CONT", ["filled"] = "ON_PRIMARY", ["danger"] = "ON_ERROR_CONT",
    };

    private readonly Image _image;

    public MtIconButton(string icon, Action? command = null, string kind = "standard", string tooltip = "",
                        bool compact = false, int size = 22)
    {
        IconName = icon;
        Kind = kind;
        Style = Widgets.StyleOf($"Ico.{kind}");
        if (compact)
        {
            Width = Height = 34;
            CornerRadius = new CornerRadius(17);
        }
        _image = new Image { Width = size, Height = size };
        Content = _image;
        if (tooltip.Length > 0) ToolTip = tooltip;
        if (command is not null) Click += (_, _) => command();
        Widgets.Register(this);
        IsEnabledChanged += (_, _) => RefreshIcon();
        RefreshIcon();
    }

    public string Kind { get; }
    public string IconName { get; private set; }

    public void RefreshIcon()
    {
        var key = IconColor.GetValueOrDefault(Kind, "ON_SURFACE_VAR");
        if (Theme.Native && Kind is "tonal" or "danger") key = Kind == "tonal" ? "ON_SURFACE" : "ERROR";
        var color = IsEnabled ? Theme.Colors[key] : Icons.DisabledColor();
        _image.Source = Icons.Get(IconName, color);
    }

    public void SetIcon(string name)
    {
        IconName = name;
        RefreshIcon();
    }
}

/// <summary>A pill that stays pressed (the "segment" kind of the original Button).</summary>
public sealed class SegmentButton : ToggleButton
{
    public static readonly DependencyProperty CornerRadiusProperty =
        DependencyProperty.Register(nameof(CornerRadius), typeof(CornerRadius), typeof(SegmentButton),
                                    new PropertyMetadata(new CornerRadius(19)));

    public SegmentButton(string text = "", bool isChecked = false)
    {
        Style = Widgets.StyleOf("Seg");
        Content = text;
        IsChecked = isChecked;
    }

    public CornerRadius CornerRadius
    {
        get => (CornerRadius)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }
}
