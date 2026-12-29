using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using MangaToolkit.Ui;

namespace MangaToolkit.CbzMeta;

// The small windows of the Metadata screen (was cbzmeta/dialogs.py).

internal static class DialogParts
{
    public static DockPanel Body() => new() { Margin = new Thickness(24, 20, 24, 20), LastChildFill = true };

    public static T Dock<T>(DockPanel panel, T element, Dock side, double top = 0, double bottom = 0) where T : FrameworkElement
    {
        element.Margin = new Thickness(0, top, 0, bottom);
        DockPanel.SetDock(element, side);
        panel.Children.Add(element);
        return element;
    }

    public static StackPanel Buttons(params UIElement[] items)
    {
        var row = Widgets.HStack(8, items);
        row.HorizontalAlignment = HorizontalAlignment.Right;
        return row;
    }

    public static TextBox MultiLine(string text, bool readOnly = false) => new()
    {
        Style = Widgets.StyleOf("FormBox"), Text = text, IsReadOnly = readOnly,
    };
}

/// <summary>Read-only text in a scrollable window (match results, error lists).</summary>
internal sealed class TextDialog : DialogWindow
{
    public TextDialog(Window owner, string title, string text, string heading = "") : base(owner, title, 400, 760, 520)
    {
        var body = DialogParts.Body();
        if (heading.Length > 0) DialogParts.Dock(body, new TextBlock { Text = heading }, Dock.Top, bottom: 8);
        var close = new MtButton("Close", "filled") { IsDefault = true, IsCancel = true };
        DialogParts.Dock(body, DialogParts.Buttons(close), Dock.Bottom, top: 14);
        body.Children.Add(DialogParts.MultiLine(text, readOnly: true));
        Content = body;
    }
}

/// <summary>Alternative names for a series, one per line. <see cref="Result"/> is null if cancelled.</summary>
internal sealed class AliasEditorDialog : DialogWindow
{
    private readonly TextBox _box;

    public AliasEditorDialog(Window owner, string series, IEnumerable<string> aliases)
        : base(owner, $"Edit aliases - {series}", 520, 520, 440)
    {
        var body = DialogParts.Body();
        DialogParts.Dock(body, Widgets.Muted("Series"), Dock.Top);
        DialogParts.Dock(body, new TextBlock { Text = series, TextWrapping = TextWrapping.Wrap }, Dock.Top, top: 6);
        DialogParts.Dock(body, Widgets.Muted("Aliases, one per line. They are used when matching files to this series automatically."),
                         Dock.Top, top: 12, bottom: 8);
        var cancel = new MtButton("Cancel", "text") { IsCancel = true };
        var save = new MtButton("Save", "filled", command: Save);
        DialogParts.Dock(body, DialogParts.Buttons(cancel, save), Dock.Bottom, top: 14);
        _box = DialogParts.MultiLine(string.Join("\n", aliases));
        body.Children.Add(_box);
        Content = body;
        Loaded += (_, _) => _box.Focus();
    }

    public List<string>? Result { get; private set; }

    private void Save()
    {
        Result = _box.Text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        DialogResult = true;
    }
}

/// <summary>Ask for one line of text.</summary>
internal sealed class InputDialog : DialogWindow
{
    private readonly HintBox _box;

    public InputDialog(Window owner, string title, string question, string text) : base(owner, title, 460, 460)
    {
        var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        panel.Children.Add(Widgets.Muted(question));
        _box = new HintBox("", text) { Margin = new Thickness(0, 8, 0, 16) };
        panel.Children.Add(_box);
        var cancel = new MtButton("Cancel", "text") { IsCancel = true };
        var ok = new MtButton("OK", "filled", command: () => DialogResult = true) { IsDefault = true };
        panel.Children.Add(DialogParts.Buttons(cancel, ok));
        Content = panel;
        Loaded += (_, _) => { _box.Box.Focus(); _box.Box.SelectAll(); };
    }

    public string Value => _box.Text.Trim();
}

/// <summary>A question with named answers. <see cref="Choice"/> is the index of the pressed one, or -1.</summary>
internal sealed class ChoiceDialog : DialogWindow
{
    public ChoiceDialog(Window owner, string title, string question, int defaultIndex, params string[] answers)
        : base(owner, title, 520, 520)
    {
        var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        panel.Children.Add(new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 18) });
        var buttons = new List<UIElement> { new MtButton("Cancel", "text") { IsCancel = true } };
        for (var i = 0; i < answers.Length; i++)
        {
            var index = i;
            buttons.Add(new MtButton(answers[i], i == defaultIndex ? "filled" : "tonal",
                                     command: () => { Choice = index; DialogResult = true; }) { IsDefault = i == defaultIndex });
        }
        panel.Children.Add(DialogParts.Buttons(buttons.ToArray()));
        Content = panel;
    }

    public int Choice { get; private set; } = -1;
}

/// <summary>Write options. The values are meaningful only when ShowDialog returned true.</summary>
internal sealed class SettingsDialog : DialogWindow
{
    private readonly System.Windows.Controls.Primitives.ToggleButton _backup, _folder;
    private readonly Stepper _threads;

    public SettingsDialog(Window owner, MetadataSettings settings, bool canUpdate) : base(owner, "Metadata settings", 460, 460)
    {
        var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        _backup = Widgets.Switch("Keep a .bak copy of each file before writing", settings.Backup);
        _folder = Widgets.Switch("Use the folder name as the series title", settings.UseFolderName);
        _folder.Margin = new Thickness(0, 8, 0, 0);
        _threads = new Stepper("Write threads (0 = automatic)", settings.Threads, 0, MetadataSettings.MaxThreads)
        {
            Margin = new Thickness(0, 14, 0, 14), HorizontalAlignment = HorizontalAlignment.Left,
        };
        var update = new MtButton("Download / update dump", "outlined", command: () => { UpdateDump = true; DialogResult = true; })
        {
            IsEnabled = canUpdate, HorizontalAlignment = HorizontalAlignment.Left,
        };
        var cancel = new MtButton("Cancel", "text") { IsCancel = true };
        var save = new MtButton("Save", "filled", command: () => DialogResult = true) { IsDefault = true };
        var buttons = DialogParts.Buttons(cancel, save);
        buttons.Margin = new Thickness(0, 22, 0, 0);
        foreach (var item in new UIElement[] { _backup, _folder, _threads, update, buttons }) panel.Children.Add(item);
        Content = panel;
    }

    public bool Backup => _backup.IsChecked == true;
    public bool UseFolderName => _folder.IsChecked == true;
    public int Threads => _threads.Value;
    public bool UpdateDump { get; private set; }
}

/// <summary>
/// Saved series. After ShowDialog returns true: <see cref="MatchMode"/> says whether "Match" was chosen instead of
/// a series, <see cref="Selected"/> is the series to load, and <see cref="ToAll"/> whether it is for every file.
/// </summary>
internal sealed class SeriesManagerDialog : DialogWindow
{
    private sealed record Row(string Name, string Aliases, string Updated);

    private readonly SeriesDatabase _db;
    private readonly HintBox _search = new("Search saved series by name or alias");
    private readonly ListView _list;

    public SeriesManagerDialog(Window owner, SeriesDatabase db) : base(owner, "Series database", 760, 980, 640)
    {
        _db = db;
        var body = DialogParts.Body();
        DialogParts.Dock(body, _search, Dock.Top, bottom: 8);

        var row = new WrapPanel();
        foreach (var (text, kind, action) in new (string, string, Action)[]
                 {
                     ("Load to all files", "filled", () => Load(true)),
                     ("Load to selected file", "tonal", () => Load(false)),
                     ("Match file", "tonal", () => Match(false)),
                     ("Match all", "tonal", () => Match(true)),
                     ("Edit aliases", "outlined", EditAliases),
                     ("Delete", "danger", Delete),
                 })
            row.Children.Add(new MtButton(text, kind, command: action) { Margin = new Thickness(0, 0, 8, 0) });
        row.Children.Add(new MtButton("Close", "text") { IsCancel = true });
        DialogParts.Dock(body, row, Dock.Bottom, top: 8);
        DialogParts.Dock(body, Widgets.Muted("Double-click a series to load it into every file."), Dock.Bottom, top: 8);

        _list = Widgets.Table(Widgets.TextColumn("Series name", 320, "Name"), Widgets.TextColumn("Aliases", 380, "Aliases"),
                              Widgets.TextColumn("Last updated", 160, "Updated"));
        _list.MouseDoubleClick += (_, e) =>
        {
            if (ItemsControl.ContainerFromElement(_list, (DependencyObject)e.OriginalSource) is ListViewItem) Load(true);
        };
        body.Children.Add(_list);
        Content = body;

        _search.TextChanged += Fill;
        Fill();
    }

    public string? Selected { get; private set; }
    public bool ToAll { get; private set; } = true;
    public bool MatchMode { get; private set; }

    private static string FormatDate(string value) =>
        DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d)
            ? d.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : value;

    private void Fill()
    {
        var term = _search.Text.Trim();
        var series = term.Length > 0 ? _db.SearchSeriesWithAliases(term) : _db.GetAllSeriesWithAliases();
        _list.ItemsSource = series.Select(s => new Row(s.Name, string.Join(", ", s.Aliases), FormatDate(s.UpdatedAt))).ToList();
    }

    private void Refresh()
    {
        if (_search.Text.Length > 0) _search.Text = "";          // refills through TextChanged
        else Fill();
    }

    private string? Current(string action)
    {
        if (_list.SelectedItem is Row row) return row.Name;
        MessageBox.Show(this, $"Select a series to {action}.", "No selection", MessageBoxButton.OK, MessageBoxImage.Warning);
        return null;
    }

    private void Load(bool toAll)
    {
        if (Current("load") is not { } name) return;
        (Selected, ToAll, MatchMode) = (name, toAll, false);
        DialogResult = true;
    }

    private void Match(bool all)
    {
        (Selected, ToAll, MatchMode) = (null, all, true);
        DialogResult = true;
    }

    private void EditAliases()
    {
        if (Current("edit aliases for") is not { } name) return;
        var dialog = new AliasEditorDialog(this, name, _db.LoadSeriesAliases(name));
        if (dialog.ShowDialog() != true || dialog.Result is null) return;
        if (_db.SaveSeriesAliases(name, dialog.Result)) Refresh();
        else MessageBox.Show(this, $"Could not update the aliases for '{name}'.", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private void Delete()
    {
        if (Current("delete") is not { } name) return;
        if (MessageBox.Show(this, $"Delete '{name}' and its aliases from the database?", "Delete series",
                            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        if (_db.DeleteSeries(name)) Refresh();
        else MessageBox.Show(this, $"Could not delete '{name}'.", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
