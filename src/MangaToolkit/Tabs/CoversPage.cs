using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using MangaToolkit.Ui;

namespace MangaToolkit.Tabs;

/// <summary>
/// Covers screen (was tabs/covers.py): scan the folders under the shared parent folder, match each to a MangaDex
/// series, review and fix the matches, then download the missing covers. The data rules are in <see cref="CoversModel"/>.
/// </summary>
public sealed class CoversPage : PageBase
{
    private readonly CoversModel _model = new();
    private readonly MessagePump<MangaDexMessage> _pump;
    private readonly ObservableResultRows _results = new();

    private readonly SegmentButton _langJa, _langAll, _langCustom;
    private readonly SegmentGroup _langs;
    private readonly HintBox _customEdit;
    private readonly MtButton _langButton, _scanButton, _downloadButton, _cancelButton, _tickAll, _untickAll;
    private readonly ToggleButton _research;
    private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 1, Value = 0, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _detail = Widgets.Muted();
    private readonly TextBlock _summary = new() { Text = "Nothing scanned yet.", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = Widgets.Muted("Idle. Press Scan folders to begin.");
    private readonly TabControl _tabs = new();
    private readonly TabItem _errTab;
    private readonly ListView _list, _resultList;
    private readonly LogBox _errLog = new();

    private CancellationTokenSource? _cts;
    private bool _busy;
    private int _errCount, _totalOk, _totalSkipped, _scanTotal, _dlTotal, _dlDone;
    private string _curFolder = "";

    public CoversPage(MainWindow owner, JsonObject cfg) : base(owner, cfg)
    {
        var saved = CoversSettings.FromConfig(cfg);
        _pump = new MessagePump<MangaDexMessage>(Handle);
        _pump.Start();

        // ---- options card
        _langJa = new SegmentButton("Japanese only (ja)");
        _langAll = new SegmentButton("All languages");
        _langCustom = new SegmentButton("Custom");
        _langs = new SegmentGroup(_langJa, _langAll, _langCustom);
        _customEdit = new HintBox("Language codes, e.g. ja, en, zh-hk", saved.LangCustom) { MinWidth = 220, Visibility = Visibility.Collapsed };
        _langButton = new MtButton("Supported languages...", "text", command: PickLanguages);
        _langs.Select(saved.Lang == "all" ? _langAll : saved.Lang == "custom" ? _langCustom : _langJa);
        _customEdit.Visibility = _langCustom.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        _langs.Changed += () => _customEdit.Visibility = _langCustom.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        var langLabel = Widgets.Muted("Cover language");
        langLabel.VerticalAlignment = VerticalAlignment.Center;
        _research = Widgets.Switch("Re-search folders that weren't matched");
        _research.Margin = new Thickness(0, 10, 0, 0);
        var help = Widgets.Muted("Uses the shared parent folder above as the manga root. Covers go into a 'Covers' folder " +
                                 "inside each manga; existing files are never overwritten.");
        help.Margin = new Thickness(0, 6, 0, 0);
        var opts = new Card();
        opts.Lay.Children.Add(Widgets.HStack(10, langLabel, _langJa, _langAll, _langCustom, _customEdit, _langButton));
        opts.Lay.Children.Add(_research);
        opts.Lay.Children.Add(help);

        // ---- actions + progress
        _scanButton = new MtButton("Scan folders", "filled", command: StartScan);
        _downloadButton = new MtButton("Download covers", "filled", command: StartDownload) { IsEnabled = false };
        _cancelButton = new MtButton("Cancel", "tonal", command: CancelRun) { IsEnabled = false };
        var bar = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        for (var i = 0; i < 4; i++) bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions[3].Width = new GridLength(1, GridUnitType.Star);
        _downloadButton.Margin = new Thickness(10, 0, 0, 0);
        _cancelButton.Margin = new Thickness(10, 0, 0, 0);
        _bar.Margin = new Thickness(24, 0, 0, 0);
        foreach (var (element, column) in new (FrameworkElement, int)[] { (_scanButton, 0), (_downloadButton, 1), (_cancelButton, 2), (_bar, 3) })
        {
            Grid.SetColumn(element, column);
            bar.Children.Add(element);
        }
        _detail.Margin = new Thickness(0, 8, 0, 0);

        // ---- the preview list
        _tickAll = new MtButton("Tick all ready", "text", compact: true, command: () => SetAll(true));
        _untickAll = new MtButton("Untick all", "text", compact: true, command: () => SetAll(false));
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_untickAll, 2);
        Grid.SetColumn(_tickAll, 1);
        _untickAll.Margin = new Thickness(6, 0, 0, 0);
        top.Children.Add(_summary);
        top.Children.Add(_tickAll);
        top.Children.Add(_untickAll);

        var hint = Widgets.Muted("Tick the box to include a folder. Right-click a folder to fix or forget its match (double-click also fixes).");
        hint.Margin = new Thickness(0, 6, 0, 8);
        _list = Widgets.Table(
            Widgets.CheckColumn("Use", 70, nameof(CoverRow.Checked), nameof(CoverRow.HasId)),
            Widgets.TextColumn("Folder", 300, nameof(CoverRow.Name)),
            Widgets.TextColumn("Status", 150, nameof(CoverRow.StatusLabel)),
            Widgets.TextColumn("MangaDex match", 360, nameof(CoverRow.MatchText)));
        _list.ItemsSource = _model.Rows;
        _list.ItemContainerStyle = TintedItemStyle();
        _list.MouseDoubleClick += OnDoubleClick;
        _list.PreviewMouseRightButtonUp += OnContext;

        var preview = new Grid { Margin = new Thickness(0, 0, 0, 0) };
        preview.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        preview.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        preview.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(top, 0);
        Grid.SetRow(hint, 1);
        Grid.SetRow(_list, 2);
        preview.Children.Add(top);
        preview.Children.Add(hint);
        preview.Children.Add(_list);

        _resultList = Widgets.Table(
            Widgets.TextColumn("Folder", 420, nameof(CoverResultRow.Folder)),
            Widgets.TextColumn("Downloaded", 110, nameof(CoverResultRow.Downloaded)),
            Widgets.TextColumn("Skipped", 110, nameof(CoverResultRow.Skipped)),
            Widgets.TextColumn("Failed", 110, nameof(CoverResultRow.Failed)));
        _resultList.ItemsSource = _results;
        _resultList.ItemContainerStyle = TintedItemStyle();

        _errTab = new TabItem { Header = "Errored  0", Content = _errLog };
        _tabs.Items.Add(new TabItem { Header = "Preview", Content = preview });
        _tabs.Items.Add(new TabItem { Header = "Results", Content = _resultList });
        _tabs.Items.Add(_errTab);
        _tabs.Margin = new Thickness(0, 6, 0, 0);
        _status.Margin = new Thickness(0, 10, 0, 0);

        var root = new Grid { Margin = new Thickness(28, 20, 28, 16) };
        for (var i = 0; i < 5; i++) root.RowDefinitions.Add(new RowDefinition { Height = i == 3 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        var rows = new UIElement[] { opts, bar, _detail, _tabs, _status };
        for (var i = 0; i < rows.Length; i++)
        {
            Grid.SetRow(rows[i], i);
            root.Children.Add(rows[i]);
        }
        Content = root;
    }

    /// <summary>A row style that paints the row with the model's tint (amber / red washes).</summary>
    private static Style TintedItemStyle()
    {
        var style = new Style(typeof(ListViewItem), (Style)Application.Current.FindResource(typeof(ListViewItem)));
        style.Setters.Add(new Setter(Control.BackgroundProperty, new Binding("TintHex") { Converter = new HexBrushConverter() }));
        return style;
    }

    // ---------------------------------------------------------------- theme / settings / closing

    public override void OnTheme()
    {
        _errLog.OnTheme();
        _model.RefreshAll();
        _results.RefreshAll();
    }

    public override JsonObject PageSettings() => new CoversSettings { Lang = LangMode(), LangCustom = _customEdit.Text }.ToJson();

    public override void Shutdown()
    {
        _cts?.Cancel();
        _pump.Stop();
    }

    private string LangMode() => _langAll.IsChecked == true ? "all" : _langCustom.IsChecked == true ? "custom" : "ja";

    private void PickLanguages()
    {
        var dialog = new LanguageDialog(Owner, MangaDex.ParseLocales(_customEdit.Text).Codes, _model.TickedMangaIds());
        if (dialog.ShowDialog() != true) return;
        _customEdit.Text = string.Join(", ", dialog.Selected);
        _langs.Select(_langCustom);
        Owner.Persist();
    }

    // ---------------------------------------------------------------- helpers

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _scanButton.IsEnabled = !busy;
        _cancelButton.IsEnabled = busy;
        _research.IsEnabled = !busy;
        foreach (var b in new[] { _langJa, _langAll, _langCustom }) b.IsEnabled = !busy;
        _customEdit.IsEnabled = !busy;
        _langButton.IsEnabled = !busy;
        _tickAll.IsEnabled = !busy;
        _untickAll.IsEnabled = !busy;
        _list.IsEnabled = !busy;
        if (busy) _downloadButton.IsEnabled = false;
        else RefreshDownloadButton();
    }

    private void RefreshDownloadButton() => _downloadButton.IsEnabled = _model.CanDownload && !_busy;

    private void UpdateSummary() => _summary.Text = _model.Summary();

    private void Progress(int value, int maximum)
    {
        _bar.Maximum = Math.Max(maximum, 1);
        _bar.Value = value;
    }

    private void RowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CoverRow.Checked)) return;      // a tick changed (by hand or from a menu)
        UpdateSummary();
        RefreshDownloadButton();
    }

    // ---------------------------------------------------------------- preview interactions

    private static bool IsInside<T>(DependencyObject? element) where T : DependencyObject
    {
        for (var d = element; d is not null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is T) return true;
        return false;
    }

    private CoverRow? RowAt(object originalSource) =>
        (ItemsControl.ContainerFromElement(_list, (DependencyObject)originalSource) as ListViewItem)?.DataContext as CoverRow;

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_busy || IsInside<CheckBox>(e.OriginalSource as DependencyObject)) return;
        if (RowAt(e.OriginalSource) is { } row) ShowFixDialog(row);
    }

    private void ShowFixDialog(CoverRow row) => new FixDialog(Owner, this, row).ShowDialog();

    private void OnContext(object sender, MouseButtonEventArgs e)
    {
        if (_busy || RowAt(e.OriginalSource) is not { } row) return;
        _list.SelectedItem = row;

        var menu = new ContextMenu { PlacementTarget = _list };
        var fix = new MenuItem { Header = "Fix match..." };
        fix.Click += (_, _) => ShowFixDialog(row);
        var forget = new MenuItem { Header = "Forget saved match", IsEnabled = _model.Matches.ContainsKey(row.Name) };
        forget.Click += (_, _) =>
        {
            _model.Forget(row.Name);
            UpdateSummary();
            RefreshDownloadButton();
        };
        var tick = new MenuItem { Header = "Tick / untick for download", IsEnabled = row.HasId };
        tick.Click += (_, _) => _model.Toggle(row.Name);
        menu.Items.Add(fix);
        menu.Items.Add(forget);
        menu.Items.Add(new Separator());
        menu.Items.Add(tick);
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void SetAll(bool value)
    {
        if (_busy) return;
        _model.SetAll(value);
        UpdateSummary();
        RefreshDownloadButton();
    }

    /// <summary>Called by the Fix dialog once a match was chosen.</summary>
    internal void MatchChosen(CoverRow row, string id, string title)
    {
        _model.SetMatch(row.Name, id, title);
        UpdateSummary();
        RefreshDownloadButton();
    }

    // ---------------------------------------------------------------- scan

    private void StartScan()
    {
        var root = Owner.FolderValue();
        if (!Directory.Exists(root))
        {
            MessageBox.Show(Owner, $"This folder doesn't exist:\n{root}", "Folder not found", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        Owner.Persist();
        foreach (var row in _model.Rows) row.PropertyChanged -= RowChanged;
        _model.Clear();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        SetBusy(true);
        _tabs.SelectedIndex = 0;
        _curFolder = "";
        _detail.Text = "";
        _status.Text = "Scanning folders...";
        Progress(0, 1);
        _summary.Text = "Scanning...";

        var saved = new Dictionary<string, SavedMatch>(_model.Matches);
        var cached = new Dictionary<string, CachedResult>(_model.Unresolved);
        var research = _research.IsChecked == true;
        Task.Run(() => MangaDex.ScanWorker(root, saved, cached, research, message => _pump.Post(message), token));
    }

    // ---------------------------------------------------------------- download

    private void CancelRun()
    {
        _cts?.Cancel();
        _status.Text = "Cancelling after the current file...";
    }

    private void StartDownload()
    {
        var root = Owner.FolderValue();
        var jobs = _model.Jobs(root);
        if (jobs.Count == 0) return;

        var locales = CoversSettings.ResolveLocales(LangMode(), _customEdit.Text, out var error);
        if (error is not null)
        {
            MessageBox.Show(Owner, error, "Check the language codes", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Owner.Persist();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _results.Clear();
        _errLog.Wipe();
        _errCount = 0;
        _errTab.Header = "Errored  0";
        _totalOk = _totalSkipped = _dlDone = 0;
        SetBusy(true);
        _tabs.SelectedIndex = 1;
        _status.Text = "Starting...";
        Task.Run(() => MangaDex.DownloadWorker(jobs, locales, message => _pump.Post(message), token));
    }

    // ---------------------------------------------------------------- messages from the workers

    private void Handle(MangaDexMessage message)
    {
        switch (message)
        {
            case ScanTotal total:
                _scanTotal = Math.Max(total.Folders, 1);
                Progress(0, _scanTotal);
                break;

            case ScanSaved s:
                Progress(s.Saved + s.Cached, _scanTotal);
                UpdateSummary();
                var text = $"Loaded {s.Saved} saved matches";
                if (s.Cached > 0) text += $" and {s.Cached} unresolved folders from the last scan";
                text += s.New > 0 ? $". Searching {s.New} new folder(s)..." : ". Nothing new to search.";
                _status.Text = text;
                break;

            case ScanProgress p:
                Progress(p.Index, _scanTotal);
                _detail.Text = $"Searching MangaDex: {p.Name}";
                _status.Text = $"Searching new folders...  {p.Index} / {_scanTotal}";
                break;

            case ScanRow row:
                _model.AddScanRow(row).PropertyChanged += RowChanged;
                break;

            case ScanError error:
                MessageBox.Show(Owner, error.Text, "Scan failed", MessageBoxButton.OK, MessageBoxImage.Error);
                _status.Text = "Scan failed.";
                SetBusy(false);
                break;

            case ScanDone:
                _model.CompleteScan();
                UpdateSummary();
                _detail.Text = "";
                _status.Text = "Scan finished. Review the Preview list, then press Download covers.";
                Progress(0, 1);
                SetBusy(false);
                break;

            case DownloadTotal total:
                _dlTotal = Math.Max(total.Folders, 1);
                Progress(0, _dlTotal);
                break;

            case FolderStart f:
                _curFolder = f.Name;
                _detail.Text = f.Name;
                _status.Text = $"Downloading covers...  folder {f.Index} / {_dlTotal}";
                break;

            case CoverFile file:
                _detail.Text = $"{_curFolder}   \u00b7   {file.Name}";
                break;

            case CoverSkipped skipped:
                _detail.Text = $"{_curFolder}   \u00b7   {skipped.Name} (already exists)";
                break;

            case CoverError err:
                _errLog.Add($"{_curFolder}: {err.Text}", "problem");
                _errCount++;
                _errTab.Header = $"Errored  {_errCount}";
                break;

            case FolderDone done:
                _totalOk += done.Ok;
                _totalSkipped += done.Skipped;
                var result = new CoverResultRow(done.Name, done.Ok, done.Skipped, done.Errors);
                _results.Add(result);
                _resultList.ScrollIntoView(result);
                _dlDone++;
                Progress(_dlDone, _dlTotal);
                break;

            case DownloadDone d:
                _detail.Text = "";
                _status.Text = $"{(d.Cancelled ? "Cancelled" : "Finished")}:  {_totalOk} downloaded  \u00b7  " +
                               $"{_totalSkipped} skipped  \u00b7  {_errCount} errors";
                SetBusy(false);
                break;
        }
    }
}

/// <summary>The Results list: a plain observable list that can re-colour its rows after a theme switch.</summary>
internal sealed class ObservableResultRows : System.Collections.ObjectModel.ObservableCollection<CoverResultRow>
{
    public void RefreshAll()
    {
        var all = this.ToList();
        Clear();
        foreach (var row in all) Add(row);
    }
}
