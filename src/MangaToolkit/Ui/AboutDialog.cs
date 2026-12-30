using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace MangaToolkit.Ui;

/// <summary>The About box: version, repository and credits.</summary>
public sealed class AboutDialog : DialogWindow
{
    public AboutDialog(Window owner) : base(owner, "About", minWidth: 480, width: 520)
    {
        ResizeMode = ResizeMode.NoResize;

        var body = new StackPanel { Margin = new Thickness(24) };
        body.Children.Add(Text($"Manga Toolkit {AppVersion.Current}", "Title"));
        body.Children.Add(Line(Link("Source on GitHub", Credits.Repository)));
        AddSection(body, "Based on", Credits.BasedOn);
        AddSection(body, "Data and services", Credits.Services);

        var close = new MtButton("Close", "filled")
        {
            IsCancel = true,
            IsDefault = true,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 20, 0, 0),
        };
        close.Click += (_, _) => Close();
        body.Children.Add(close);
        Content = body;
    }

    private static void AddSection(Panel body, string heading, IReadOnlyList<Credits.Credit> credits)
    {
        var title = Text(heading, "Muted");
        title.Margin = new Thickness(0, 18, 0, 0);
        body.Children.Add(title);
        foreach (var credit in credits)
        {
            body.Children.Add(Line(Link(credit.Name, credit.Url)));
            var note = Text(credit.Note, "Muted");
            note.TextWrapping = TextWrapping.Wrap;
            body.Children.Add(note);
        }
    }

    private static TextBlock Text(string text, string style) => new() { Text = text, Style = Widgets.StyleOf(style) };

    private static TextBlock Line(Inline content) => new(content) { Margin = new Thickness(0, 8, 0, 0) };

    private static Hyperlink Link(string text, string url)
    {
        var link = new Hyperlink(new Run(text)) { ToolTip = url };
        link.SetResourceReference(TextElement.ForegroundProperty, "PRIMARY");
        link.Click += (_, _) => Open(url);
        return link;
    }

    private static void Open(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Win32Exception e)                                     // no browser is set up to open it
        {
            MessageBox.Show($"Could not open {url}\n{e.Message}", "About", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
