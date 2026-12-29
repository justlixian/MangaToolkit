using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using MangaToolkit.Ui;

namespace MangaToolkit.Tabs;

/// <summary>"Fix match": pick one of the candidates or paste a MangaDex link / ID (was FixDialog in tabs/covers.py).</summary>
public sealed class FixDialog : DialogWindow
{
    private readonly CoversPage _page;
    private readonly CoverRow _row;
    private readonly ListBox _list = new() { MinHeight = 180 };
    private readonly HintBox _link = new("");
    private readonly MtButton _apply;

    public FixDialog(Window owner, CoversPage page, CoverRow row) : base(owner, "Fix match", 600)
    {
        _page = page;
        _row = row;

        var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        panel.Children.Add(Widgets.Muted("Folder"));
        panel.Children.Add(new TextBlock { Text = row.Name, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });

        var pick = Widgets.Muted("Pick a candidate");
        pick.Margin = new Thickness(0, 14, 0, 6);
        panel.Children.Add(pick);
        if (row.Candidates.Count > 0)
        {
            foreach (var c in row.Candidates) _list.Items.Add($"{c.Title}   [{c.Id[..Math.Min(8, c.Id.Length)]}]");
            _list.SelectedIndex = 0;
        }
        else
        {
            _list.Items.Add("(no candidates)");
            _list.IsEnabled = false;
        }
        panel.Children.Add(_list);

        var paste = Widgets.Muted("...or paste a MangaDex link / ID (takes priority)");
        paste.Margin = new Thickness(0, 12, 0, 6);
        panel.Children.Add(paste);
        panel.Children.Add(_link);

        _apply = new MtButton("Apply", "filled", command: Apply) { IsDefault = true };
        var cancel = new MtButton("Cancel", "text") { IsCancel = true };
        var buttons = Widgets.HStack(8, cancel, _apply);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Margin = new Thickness(0, 18, 0, 0);
        panel.Children.Add(buttons);
        Content = panel;
        Loaded += (_, _) => _link.Box.Focus();
    }

    private async void Apply()
    {
        var m = Regex.Match(_link.Text, MangaDex.UuidPattern);
        string id, title;
        if (m.Success)
        {
            id = m.Value;
            _apply.IsEnabled = false;
            Cursor = System.Windows.Input.Cursors.Wait;
            string? fetched;
            try
            {
                fetched = await Task.Run(() => MangaDex.FetchMangaTitle(id));
            }
            finally
            {
                Cursor = null;
                _apply.IsEnabled = true;
            }
            if (fetched is null)
            {
                MessageBox.Show(this, "MangaDex has no manga with that ID (or the request failed).", "Not found",
                                MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            title = fetched;
        }
        else if (_row.Candidates.Count > 0 && _list.SelectedIndex >= 0)
        {
            (id, title) = _row.Candidates[_list.SelectedIndex];
        }
        else
        {
            MessageBox.Show(this, "Pick a candidate or paste a link / ID.", "Nothing chosen", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _page.MatchChosen(_row, id, title);
        DialogResult = true;
    }
}

/// <summary>Tick cover languages; can also check which ones the matched manga actually have (was LanguageDialog).</summary>
public sealed class LanguageDialog : DialogWindow
{
    private readonly IReadOnlyList<string> _mangaIds;
    private readonly ObservableCollection<LanguageRow> _rows;
    private readonly ListView _list;
    private readonly TextBlock _info = Widgets.Muted();
    private readonly MtButton _check;
    private readonly CancellationTokenSource _cts = new();
    private readonly MessagePump<MangaDexMessage> _pump;

    public LanguageDialog(Window owner, IReadOnlyCollection<string> selected, IReadOnlyList<string> mangaIds)
        : base(owner, "Cover languages", 560, 640, 600)
    {
        _mangaIds = mangaIds;
        _rows = new ObservableCollection<LanguageRow>(LanguageChoices.Build(selected));
        _pump = new MessagePump<MangaDexMessage>(OnMessage);
        _pump.Start();

        _list = Widgets.Table(
            Widgets.CheckColumn("Use", 60),
            Widgets.TextColumn("Code", 80, nameof(LanguageRow.Code)),
            Widgets.TextColumn("Language", 210, nameof(LanguageRow.Language)),
            Widgets.TextColumn("Available", 160, nameof(LanguageRow.Available)));
        _list.ItemsSource = _rows;

        _check = new MtButton("Check availability", "tonal", command: Check);
        if (mangaIds.Count == 0)
        {
            _check.IsEnabled = false;
            _info.Text = "To check availability, scan folders first and tick some manga.";
        }
        else
        {
            _info.Text = $"Availability is checked for the {mangaIds.Count} ticked manga.";
        }

        var apply = new MtButton("Apply", "filled", command: () => DialogResult = true) { IsDefault = true };
        var cancel = new MtButton("Cancel", "text") { IsCancel = true };
        var right = Widgets.HStack(8, cancel, apply);
        var buttons = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(right, 1);
        buttons.Children.Add(_check);
        buttons.Children.Add(right);

        var help = Widgets.Muted("Tick the languages to download. A manga only has covers in some of them; press Check availability to see which.");
        _info.Margin = new Thickness(0, 8, 0, 0);
        var root = new Grid { Margin = new Thickness(24, 20, 24, 20) };
        for (var i = 0; i < 4; i++) root.RowDefinitions.Add(new RowDefinition { Height = i == 1 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        _list.Margin = new Thickness(0, 8, 0, 0);
        var rows = new UIElement[] { help, _list, _info, buttons };
        for (var i = 0; i < rows.Length; i++)
        {
            Grid.SetRow(rows[i], i);
            root.Children.Add(rows[i]);
        }
        Content = root;
    }

    /// <summary>The codes that are ticked, in list order.</summary>
    public IReadOnlyList<string> Selected => LanguageChoices.Selected(_rows);

    protected override void OnClosed(EventArgs e)
    {
        _cts.Cancel();
        _pump.Stop();
        base.OnClosed(e);
    }

    private void Check()
    {
        _check.IsEnabled = false;
        _info.Text = "Checking MangaDex...";
        Task.Run(() => MangaDex.AvailabilityWorker(_mangaIds, message => _pump.Post(message), _cts.Token));
    }

    private void OnMessage(MangaDexMessage message)
    {
        switch (message)
        {
            case AvailProgress p:
                _info.Text = $"Checking MangaDex...  {p.Done} / {p.Total} manga";
                break;
            case AvailDone done:
                _check.IsEnabled = true;
                if (done.Error.Length > 0)
                {
                    _info.Text = $"Check failed ({done.Error}). Try again.";
                    return;
                }
                var (sorted, found) = LanguageChoices.ApplyCounts(_rows.ToList(), done.Counts);
                _rows.Clear();
                foreach (var row in sorted) _rows.Add(row);
                _info.Text = $"{found} language(s) available across {_mangaIds.Count} manga.";
                break;
        }
    }
}
