using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using MangaToolkit.Ui;

namespace MangaToolkit.Tabs;

/// <summary>Find Missing screen (was tabs/missing.py): scan every series folder and list the chapter numbers that are missing.</summary>
public sealed class MissingPage : PageBase
{
    private readonly ToggleButton _lowest, _lenient;
    private readonly MtButton _scanButton, _copyButton;
    private readonly ProgressBar _spinner = new() { IsIndeterminate = true, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
    private readonly ListView _missingList, _problemList;
    private readonly TabItem _missingTab, _problemTab;
    private readonly TabControl _tabs = new();
    private readonly TextBlock _status = Widgets.Muted("Press Scan to check every series folder. Double-click a row to open its folder.");
    private CancellationTokenSource? _cts;
    private IReadOnlyList<MissingRow> _rows = Array.Empty<MissingRow>();

    public MissingPage(MainWindow owner, JsonObject cfg) : base(owner, cfg)
    {
        var saved = MissingSettings.FromConfig(cfg);
        _lowest = Widgets.Switch("Start from the lowest chapter found (instead of chapter 1)", saved.Lowest);
        _lenient = Widgets.Switch("Recognise other name styles (Ch 5, 005, Vol 2 Ch 5)", saved.Lenient);
        _lenient.Margin = new Thickness(0, 6, 0, 0);
        var note = Widgets.Muted("Off by default: files must be named 'Chapter N' or 'Issue N' (or the word chosen on " +
                                 "Rename & Merge), which is what that screen produces.");
        note.Margin = new Thickness(54, 6, 0, 0);
        var opts = new Card();
        opts.Lay.Children.Add(_lowest);
        opts.Lay.Children.Add(_lenient);
        opts.Lay.Children.Add(note);

        _scanButton = new MtButton("Scan", "filled", command: () => StartScan());
        _copyButton = new MtButton("Copy results", "outlined", command: CopyResults) { IsEnabled = false };
        var bar = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        for (var i = 0; i < 3; i++) bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        _copyButton.Margin = new Thickness(10, 0, 0, 0);
        _spinner.Margin = new Thickness(24, 0, 0, 0);
        Grid.SetColumn(_scanButton, 0);
        Grid.SetColumn(_copyButton, 1);
        Grid.SetColumn(_spinner, 2);
        bar.Children.Add(_scanButton);
        bar.Children.Add(_copyButton);
        bar.Children.Add(_spinner);

        _missingList = Widgets.Table(
            Widgets.TextColumn("Parent folder", 220, nameof(MissingRow.Parent)),
            Widgets.TextColumn("Series", 300, nameof(MissingRow.Series)),
            Widgets.TextColumn("Missing chapters", 320, nameof(MissingRow.MissingText)),
            Widgets.TextColumn("Count", 70, nameof(MissingRow.Count), HorizontalAlignment.Right));
        _problemList = Widgets.Table(
            Widgets.TextColumn("Folder", 380, nameof(ProblemRow.Folder)),
            Widgets.TextColumn("Problem", 520, nameof(ProblemRow.Reason)));
        foreach (var list in new[] { _missingList, _problemList }) list.MouseDoubleClick += OpenRow;
        _missingTab = new TabItem { Header = MissingText.MissingTitle(0), Content = _missingList };
        _problemTab = new TabItem { Header = MissingText.ProblemsTitle(0), Content = _problemList };
        _tabs.Items.Add(_missingTab);
        _tabs.Items.Add(_problemTab);
        _tabs.Margin = new Thickness(0, 14, 0, 0);
        _status.Margin = new Thickness(0, 10, 0, 0);

        var root = new Grid { Margin = new Thickness(28, 20, 28, 16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(opts, 0);
        Grid.SetRow(bar, 1);
        Grid.SetRow(_tabs, 2);
        Grid.SetRow(_status, 3);
        root.Children.Add(opts);
        root.Children.Add(bar);
        root.Children.Add(_tabs);
        root.Children.Add(_status);
        Content = root;
    }

    /// <summary>Whether a scan is running.</summary>
    public bool Scanning { get; private set; }

    public override JsonObject PageSettings() =>
        new MissingSettings { Lowest = _lowest.IsChecked == true, Lenient = _lenient.IsChecked == true }.ToJson();

    public override void Shutdown() => _cts?.Cancel();

    private void OpenRow(object sender, MouseButtonEventArgs e)
    {
        var list = (ListView)sender;
        var item = ItemsControl.ContainerFromElement(list, (DependencyObject)e.OriginalSource) as ListViewItem;
        var path = item?.DataContext switch { MissingRow m => m.FullPath, ProblemRow p => p.FullPath, _ => null };
        if (!string.IsNullOrEmpty(path)) Util.OpenPath(path);
    }

    private void CopyResults()
    {
        var lines = MissingText.CopyLines(_rows);
        if (lines.Count == 0) return;
        Clipboard.SetText(string.Join("\n", lines));
        _status.Text = $"Copied {lines.Count} line(s) to the clipboard.";
    }

    /// <summary>Scan <paramref name="folder"/> (default: the shared parent folder). <paramref name="quiet"/> skips saving the config.</summary>
    public void StartScan(string? folder = null, bool quiet = false)
    {
        if (Scanning) return;
        var root = !string.IsNullOrEmpty(folder) ? folder : Owner.FolderValue();
        if (!Directory.Exists(root))
        {
            _status.Text = $"Not a valid folder: {root}";
            return;
        }
        if (!quiet) Owner.Persist();

        _missingList.ItemsSource = null;
        _problemList.ItemsSource = null;
        _copyButton.IsEnabled = false;
        Scanning = true;
        _scanButton.IsEnabled = false;
        _status.Text = "Scanning...";
        _spinner.Visibility = Visibility.Visible;

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        bool lowest = _lowest.IsChecked == true, lenient = _lenient.IsChecked == true;
        var word = Owner.Rename.LabelWord();
        Task.Run(() => ChapterLib.ScanMissing(root, lowest, lenient, token, word))
            .ContinueWith(t => Dispatcher.InvokeAsync(() => ShowResult(t)), TaskScheduler.Default);
    }

    private void ShowResult(Task<ScanResult> task)
    {
        _spinner.Visibility = Visibility.Collapsed;
        Scanning = false;
        _scanButton.IsEnabled = true;
        if (task.IsFaulted)
        {
            Settings.LogError(task.Exception?.ToString() ?? "scan failed");
            _status.Text = "The scan failed. Details were saved to error.log.";
            return;
        }

        var result = task.Result;
        _rows = result.Missing;
        _missingList.ItemsSource = result.Missing;
        _problemList.ItemsSource = result.Problems;
        _missingTab.Header = MissingText.MissingTitle(result.Missing.Count);
        _problemTab.Header = MissingText.ProblemsTitle(result.Problems.Count);
        _tabs.SelectedIndex = MissingText.TabToShow(result);
        _status.Text = MissingText.Summary(result);
        Owner.SetMissingCount(result.Missing.Count);
        _copyButton.IsEnabled = result.Missing.Count > 0;
    }
}
