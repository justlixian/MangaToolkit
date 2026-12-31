using System.Windows;
using System.Windows.Controls;

namespace MangaToolkit.Ui;

/// <summary>The app settings: light/dark theme, UI mode and About.</summary>
public sealed class AppSettingsDialog : DialogWindow
{
    public AppSettingsDialog(MainWindow owner) : base(owner, "Settings", minWidth: 380, width: 420)
    {
        ResizeMode = ResizeMode.NoResize;

        var body = new StackPanel { Margin = new Thickness(24) };

        body.Children.Add(Heading("Theme", top: 0));
        var dark = Widgets.Switch("Dark mode", Theme.Current == "dark");
        dark.Click += (_, _) =>
        {
            owner.ApplyTheme(dark.IsChecked == true ? "dark" : "light");
            Widgets.SetTitleBar(this, Theme.Current == "dark");
        };
        body.Children.Add(dark);

        body.Children.Add(Heading("UI mode", top: 18));
        var mode = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        mode.Items.Add("Material You");                            // index 0 = "classic"
        mode.Items.Add("WinUI");                           // index 1 = "native"
        mode.SelectedIndex = owner.UiMode == "native" ? 1 : 0;
        body.Children.Add(mode);

        var note = Widgets.Muted("Restart the app to apply the new UI mode.");
        note.Margin = new Thickness(0, 10, 0, 0);
        body.Children.Add(note);

        var restart = new MtButton("Restart now", "tonal") { Margin = new Thickness(0, 0, 8, 0) };
        restart.Click += (_, _) =>
        {
            Close();
            owner.Restart();
        };
        var close = new MtButton("Close", "filled") { IsCancel = true, IsDefault = true };
        close.Click += (_, _) => Close();
        var about = new MtButton("About", "text") { HorizontalAlignment = HorizontalAlignment.Left };
        about.Click += (_, _) => new AboutDialog(this).ShowDialog();
        var right = Widgets.HStack(0, restart, close);
        right.HorizontalAlignment = HorizontalAlignment.Right;
        var buttons = new Grid();
        buttons.Children.Add(about);
        buttons.Children.Add(right);
        buttons.Margin = new Thickness(0, 20, 0, 0);
        body.Children.Add(buttons);

        void ShowPending()
        {
            var pending = (owner.UiMode == "native") != Theme.Native;
            note.Visibility = restart.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        }
        mode.SelectionChanged += (_, _) =>
        {
            owner.SetUiMode(mode.SelectedIndex == 1 ? "native" : "classic");
            ShowPending();
        };
        ShowPending();
        Content = body;
    }

    private static TextBlock Heading(string text, double top)
    {
        var heading = Widgets.Muted(text);
        heading.Margin = new Thickness(0, top, 0, 6);
        return heading;
    }
}
