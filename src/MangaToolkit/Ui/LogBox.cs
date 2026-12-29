using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace MangaToolkit.Ui;

/// <summary>Read-only coloured log. Entries are remembered so a theme switch can re-colour them.</summary>
public sealed class LogBox : RichTextBox
{
    // tag -> palette colour name (the same table as the Qt original)
    private static readonly Dictionary<string, string> Colors = new()
    {
        ["head"] = "PRIMARY", ["ok"] = "GOOD", ["problem"] = "ERROR", ["skipped"] = "ON_SURFACE",
        ["detail"] = "ON_SURFACE_VAR", ["note"] = "ON_SURFACE_VAR",
    };

    private readonly List<(string Text, string Tag)> _entries = new();

    public LogBox()
    {
        IsReadOnly = true;
        Style = Widgets.StyleOf("Log");
        FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono");
        FontSize = 13;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Document = new FlowDocument { PagePadding = new Thickness(0) };
    }

    public IReadOnlyList<(string Text, string Tag)> Entries => _entries;

    public void Add(string text, string tag = "ok")
    {
        _entries.Add((text, tag));
        Insert(text, tag);
        ScrollToEnd();
    }

    private void Insert(string text, string tag)
    {
        // a heading starts a new group, after a blank line
        if (tag == "head" && Document.Blocks.Count > 0)
            Document.Blocks.Add(new Paragraph { Margin = new Thickness(0) });

        var run = new Run(text) { Foreground = ThemeResources.Brush(Theme.Colors[Colors.GetValueOrDefault(tag, "ON_SURFACE")]) };
        if (tag == "head") run.FontWeight = FontWeights.Bold;
        if (tag == "note") run.FontStyle = FontStyles.Italic;
        Document.Blocks.Add(new Paragraph(run) { Margin = new Thickness(0) });
    }

    public void Wipe()
    {
        _entries.Clear();
        Document.Blocks.Clear();
    }

    /// <summary>Re-colour everything for the new theme.</summary>
    public void OnTheme()
    {
        Document.Blocks.Clear();
        foreach (var (text, tag) in _entries) Insert(text, tag);
        ScrollToEnd();
    }
}
