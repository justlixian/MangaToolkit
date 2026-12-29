using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MangaToolkit.Ui;

namespace MangaToolkit.Tabs;

/// <summary>
/// Rename &amp; Merge screen (was tabs/rename.py): options, Start / Cancel, a progress bar, and three result lists
/// (OK, Problems, Skipped). A preview can be applied exactly as it was run. The rules live in ChapterLib and RenameModel.
/// </summary>
public sealed class RenamePage : PageBase
{
    private sealed record Finished(RunStats? Stats);

    private readonly ToggleButton _dry, _autoCheck, _fixTitle, _merge, _keep;
    private readonly SegmentButton _wordChapter, _wordIssue, _wordOther;
    private readonly SegmentGroup _words;
    private readonly HintBox _wordEdit;
    private readonly Stepper _stepper;
    private readonly MtButton _start, _cancel, _apply;
    private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 1, Value = 0, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _progress = Widgets.Muted();
    private readonly TextBlock _status = Widgets.Muted("Choose a folder and press Start.");
    private readonly TabControl _tabs = new();
    private readonly Dictionary<string, LogBox> _boxes = new();
    private readonly Dictionary<string, TabItem> _tabItems = new();
    private readonly RenameResults _results = new();
    private readonly MessagePump<object> _pump;

    private CancellationTokenSource? _cts;
    private RenameParams _runParams = new("", true, false, ChapterLib.DefaultMaxPart, ChapterLib.DefaultWord, false);
    private RenameParams? _previewParams;                         // the settings of the last finished preview
    private bool _runDry;
    private RunStats? _summary;
    private bool _finished;

    public RenamePage(MainWindow owner, JsonObject cfg) : base(owner, cfg)
    {
        var saved = RenameSettings.FromConfig(cfg);
        _pump = new MessagePump<object>(OnMessage, AfterTick);

        _dry = Widgets.Switch("Preview only (change nothing)", saved.Dry);
        _autoCheck = Widgets.Switch("Check for missing chapters after a run", saved.AutoCheck);
        _fixTitle = Widgets.Switch("Also update the Title inside ComicInfo.xml (Chapter 01 -> Issue 1)", saved.FixTitle);
        _merge = Widgets.Switch("Merge split chapters (N.1, N.2, ...)", saved.Merge);
        _keep = Widgets.Switch("Keep original parts after merging", saved.Keep);
        _stepper = new Stepper("Merge parts .1 up to", saved.MaxPart, 2, ChapterLib.MaxPartLimit, ".{}");

        _wordChapter = new SegmentButton("Chapter N");
        _wordIssue = new SegmentButton("Issue N");
        _wordOther = new SegmentButton("Other");
        _words = new SegmentGroup(_wordChapter, _wordIssue, _wordOther);
        _wordEdit = new HintBox("word, e.g. Episode", maxLength: 24) { Width = 190 };
        if (saved.LabelWord == "Chapter") _words.Select(_wordChapter);
        else if (saved.LabelWord == "Issue") _words.Select(_wordIssue);
        else
        {
            _words.Select(_wordOther);
            _wordEdit.Text = saved.LabelWord;
        }

        // ---- options card
        var opts = new Card();
        var nameLabel = Widgets.Muted("Name files as");
        nameLabel.VerticalAlignment = VerticalAlignment.Center;
        var note = Widgets.Muted("A chapter like 5.5 only merges if it falls inside this range.");
        note.Margin = new Thickness(54, 6, 0, 0);
        var sub = Widgets.HStack(28, _stepper, _keep);
        sub.Margin = new Thickness(54, 6, 0, 0);
        var nameRow = Widgets.HStack(10, nameLabel, _wordChapter, _wordIssue, _wordOther, _wordEdit);
        nameRow.Margin = new Thickness(0, 10, 0, 0);
        _fixTitle.Margin = new Thickness(0, 10, 0, 0);
        _merge.Margin = new Thickness(0, 6, 0, 0);
        opts.Lay.Children.Add(Widgets.HStack(32, _dry, _autoCheck));
        opts.Lay.Children.Add(nameRow);
        opts.Lay.Children.Add(_fixTitle);
        opts.Lay.Children.Add(_merge);
        opts.Lay.Children.Add(sub);
        opts.Lay.Children.Add(note);

        // ---- actions + progress
        _start = new MtButton("Start", "filled", command: Start);
        _cancel = new MtButton("Cancel", "tonal", command: Cancel) { IsEnabled = false };
        _apply = new MtButton("Apply this preview", "filled", command: ApplyPreview) { Visibility = Visibility.Collapsed };
        var bar = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        for (var i = 0; i < 5; i++) bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions[3].Width = new GridLength(1, GridUnitType.Star);
        Place(bar, _start, 0);
        Place(bar, _cancel, 1, 10);
        Place(bar, _apply, 2, 10);
        Place(bar, _bar, 3, 24);
        Place(bar, _progress, 4, 12);

        // ---- results
        foreach (var (kind, title) in RenameResults.Tabs)
        {
            var box = new LogBox();
            _boxes[kind] = box;
            var item = new TabItem { Header = title, Content = box };
            _tabItems[kind] = item;
            _tabs.Items.Add(item);
        }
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

        // changing any setting invalidates a finished preview
        Owner.FolderChanged += HideApply;
        foreach (var sw in new[] { _dry, _merge, _keep, _fixTitle }) Widgets.OnToggled(sw, HideApply);
        _words.Changed += () =>
        {
            HideApply();
            SyncOptions();
        };
        _wordEdit.TextChanged += HideApply;
        _stepper.ValueChanged += _ => HideApply();
        Widgets.OnToggled(_merge, SyncOptions);
        SyncOptions();
        ResetResults();
    }

    private static void Place(Grid grid, FrameworkElement element, int column, double left = 0)
    {
        element.Margin = new Thickness(left, 0, 0, 0);
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    // ---------------------------------------------------------------- settings and state

    /// <summary>The word files are named with: Chapter, Issue or the custom one.</summary>
    public string LabelWord() =>
        _wordChapter.IsChecked == true ? "Chapter" : _wordIssue.IsChecked == true ? "Issue" : ChapterLib.CleanWord(_wordEdit.Text);

    private RenameParams CurrentParams() => new(Owner.FolderValue(), _merge.IsChecked == true, _keep.IsChecked == true,
                                                RenameSettings.ClampPart(_stepper.Value), LabelWord(), _fixTitle.IsChecked == true);

    public override JsonObject PageSettings()
    {
        var p = CurrentParams();
        return new RenameSettings
        {
            Dry = _dry.IsChecked == true, Merge = p.Merge, Keep = p.Keep, MaxPart = p.MaxPart,
            AutoCheck = _autoCheck.IsChecked == true, LabelWord = p.Word, FixTitle = p.FixTitle,
        }.ToJson();
    }

    /// <summary>Keep-originals and the merge range only matter while merging is on.</summary>
    private void SyncOptions()
    {
        var on = _merge.IsChecked == true;
        _keep.IsEnabled = on;
        _stepper.IsEnabled = on;
        _wordEdit.IsEnabled = _wordOther.IsChecked == true;
    }

    private void HideApply()
    {
        _previewParams = null;
        _apply.Visibility = Visibility.Collapsed;
    }

    public override void OnTheme()
    {
        foreach (var box in _boxes.Values) box.OnTheme();
    }

    public override void Shutdown()
    {
        _cts?.Cancel();
        _pump.Stop();
    }

    private void ResetResults()
    {
        _results.Reset();
        _bar.Maximum = 1;
        _bar.Value = 0;
        _progress.Text = "";
        foreach (var box in _boxes.Values) box.Wipe();
        RefreshTitles();
    }

    private void RefreshTitles()
    {
        foreach (var (kind, _) in RenameResults.Tabs) _tabItems[kind].Header = _results.TabTitle(kind);
    }

    // ---------------------------------------------------------------- actions

    /// <summary>Whether a rename/merge run is in progress.</summary>
    public bool Running { get; private set; }

    /// <summary>Set by the main window while it waits for a cancelled run to finish before closing.</summary>
    public bool Closing { get; set; }

    private void Start()
    {
        var p = CurrentParams();
        if (p.Folder.Length == 0 || !Directory.Exists(p.Folder))
        {
            _status.Text = "Folder not found - choose a valid folder.";
            return;
        }
        Owner.Persist();
        Begin(p, _dry.IsChecked == true);
    }

    private void ApplyPreview()
    {
        if (_previewParams is null) return;
        var p = _previewParams;
        if (!Directory.Exists(p.Folder))
        {
            _status.Text = "Folder not found - choose a valid folder.";
            return;
        }
        Begin(p, false);
    }

    private void Begin(RenameParams p, bool dry)
    {
        HideApply();
        ResetResults();
        _runDry = dry;
        _runParams = p;
        _summary = null;
        _finished = false;
        if (dry) _boxes["ok"].Add("PREVIEW ONLY - nothing was changed.", "note");

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        Running = true;
        _start.IsEnabled = false;
        _cancel.IsEnabled = true;
        _cancel.SetText("Cancel");
        _status.Text = "Working...";
        _pump.Start();
        Task.Run(() =>
        {
            var stats = ChapterLib.Worker(p.Folder, dry, p.Merge, p.Keep, p.MaxPart, message => _pump.Post(message), token, p.Word, p.FixTitle);
            _pump.Post(new Finished(stats));
        });
    }

    /// <summary>Stop the run; a merge in progress is rolled back first.</summary>
    public void Cancel()
    {
        if (!Running) return;
        _cts?.Cancel();
        _cancel.IsEnabled = false;
        _cancel.SetText("Cancelling...");
        _status.Text = "Cancelling... finishing the current step.";
    }

    // ---------------------------------------------------------------- messages from the worker

    private void OnMessage(object message)
    {
        switch (message)
        {
            case ReportMessage report:
                foreach (var line in _results.Apply(report)) _boxes[line.Kind].Add(line.Text, line.Tag);
                break;
            case Finished done:
                _summary = done.Stats;
                _finished = true;
                break;
        }
    }

    private void AfterTick()
    {
        RefreshTitles();
        _bar.Maximum = Math.Max(_results.Total, 1);
        _bar.Value = _results.Done;
        _progress.Text = _results.ProgressText();

        if (!_finished)
        {
            if (_cts is { IsCancellationRequested: false }) _status.Text = "Working...";
            return;
        }

        _pump.Stop();
        _finished = false;
        Running = false;
        _start.IsEnabled = true;
        _cancel.IsEnabled = false;
        _cancel.SetText("Cancel");
        var cancelled = _summary?.Cancelled ?? false;
        if (!cancelled)
        {
            _bar.Maximum = Math.Max(_results.Total, 1);
            _bar.Value = _bar.Maximum;
        }
        _status.Text = RenameText.Summary(_summary, _runDry, _runParams, _results.Total);
        _tabs.SelectedIndex = _results.TabToShow();                 // jump to Problems if there are any

        if (Closing)
        {
            Owner.FinishClose();
            return;
        }
        if (RenameText.CanApplyPreview(_summary, _runDry))
        {
            _previewParams = _runParams;
            _apply.Visibility = Visibility.Visible;
        }
        if (!_runDry && !cancelled && _autoCheck.IsChecked == true)
            Owner.Missing.StartScan(_runParams.Folder, quiet: true);
    }
}
