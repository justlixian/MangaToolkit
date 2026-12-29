using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MangaToolkit.Ui;

namespace MangaToolkit.Editor;

/// <summary>
/// The editor screen (was editor/tab.py): open a folder or files, then per chapter delete, reorder and check pages and
/// save back. The rules (pages, selection, undo, the chapter queue, unpacking, saving) are in Core: <see cref="EditorModel"/>,
/// <see cref="ChapterQueue"/> and <see cref="ChapterWorkspace"/>. This class builds the screen and runs the background work.
/// </summary>
public sealed class EditorPage : PageBase, IPageGridHost
{
    private static readonly TaskScheduler AnalysisScheduler =
        new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, 2).ConcurrentScheduler;

    private readonly EditorModel _model = new();
    private readonly ChapterQueue _queue = new();
    private readonly DispatcherTimer _filePoll = new() { Interval = TimeSpan.FromMilliseconds(1500) };

    private volatile int _generation;                    // bumped whenever the open chapter changes: stale results are dropped
    private int _loadToken;
    private int _analysisTotal, _analysisDone;
    private bool _analysisComplete;
    private string _state = "welcome";
    private int _gridColumns;
    private bool _sidebarVisible;
    private string _lastDir;

    // app bar
    private readonly ElidedLabel _title = new("CBZ Editor") { FontSize = 18 };
    private readonly TextBlock _subtitle = Widgets.Muted();
    private readonly MtIconButton _previousChapter, _nextChapter, _help;
    private readonly Grid _normalBar = new();
    private readonly Border _selectionBar;
    private readonly TextBlock _selectionLabel = new() { FontSize = 18, VerticalAlignment = VerticalAlignment.Center };
    // sidebar
    private readonly Border _sidebar;
    private readonly TextBlock _chapterSummary = Widgets.Muted("Nothing loaded");
    private readonly ProgressBar _chapterProgress = new() { Maximum = 1000 };
    private readonly ChapterList _chapterList = new();
    // main panel
    private readonly Stepper _columns;
    private readonly MtButton _suspects, _close, _save;
    private readonly TextBlock _pageCount = Widgets.Muted();
    private readonly MtIconButton _refresh, _undo;
    private readonly PageGrid _grid;
    private readonly StatePanel _statePanel = new();
    private readonly FrameworkElement _bottom;
    // overlays
    private readonly PreviewOverlay _preview;
    private readonly HelpMenu _helpMenu = new() { Margin = new Thickness(0, 64, 8, 0) };
    private readonly Snackbar _snack = new();

    public EditorPage(MainWindow owner, JsonObject cfg) : base(owner, cfg)
    {
        var saved = EditorSettings.FromConfig(cfg);
        _gridColumns = saved.GridColumns;
        _sidebarVisible = saved.SidebarVisible;
        _lastDir = saved.LastDir;
        Focusable = true;
        FocusVisualStyle = null;

        ChapterWorkspace.CleanupOldTemp();

        // ---- app bar
        var menu = new MtIconButton("menu", ToggleSidebar, tooltip: "Chapter list (L)");
        _previousChapter = new MtIconButton("chev_l", PreviousChapter, tooltip: "Previous chapter (\u2190)");
        _nextChapter = new MtIconButton("chev_r", NextChapter, tooltip: "Next chapter (\u2192)");
        var openFolder = new MtButton("Open folder", "filled", "folder", OpenFolder);
        var openFiles = new MtButton("Open files", "tonal", "files", OpenFiles);
        _help = new MtIconButton("help", ToggleHelp, tooltip: "Shortcuts");

        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        titles.Children.Add(_title);
        titles.Children.Add(_subtitle);
        Columns(_normalBar, GridLength.Auto, Star, GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto);
        openFolder.Margin = new Thickness(8, 0, 0, 0);
        openFiles.Margin = new Thickness(8, 0, 8, 0);
        Put(_normalBar, menu, column: 0);
        Put(_normalBar, titles, column: 1);
        Put(_normalBar, _previousChapter, column: 2);
        Put(_normalBar, _nextChapter, column: 3);
        Put(_normalBar, openFolder, column: 4);
        Put(_normalBar, openFiles, column: 5);
        Put(_normalBar, _help, column: 6);

        var selection = new Grid { Margin = new Thickness(8, 0, 8, 0) };
        Columns(selection, GridLength.Auto, GridLength.Auto, Star, GridLength.Auto, GridLength.Auto);
        var clear = new MtIconButton("close", ClearSelection, tooltip: "Clear selection (Esc)");
        var selectAll = new MtButton("Select all", "tonal", "check_circle", SelectAll);
        var delete = new MtButton("Delete", "danger", "trash", DeleteSelected);
        _selectionLabel.Margin = new Thickness(12, 0, 0, 0);
        delete.Margin = new Thickness(10, 0, 4, 0);
        Put(selection, clear, column: 0);
        Put(selection, _selectionLabel, column: 1);
        Put(selection, selectAll, column: 3);
        Put(selection, delete, column: 4);
        _selectionBar = new Border
        {
            Style = Widgets.StyleOf("SelBar"), Height = 56, VerticalAlignment = VerticalAlignment.Center, Child = selection,
            Visibility = Visibility.Collapsed,
        };
        var appBar = new Grid { Height = 64 };
        appBar.Children.Add(_normalBar);
        appBar.Children.Add(_selectionBar);

        // ---- chapter sidebar
        var side = new Grid { Margin = new Thickness(16, 16, 10, 12) };
        Rows(side, GridLength.Auto, GridLength.Auto, GridLength.Auto, Star);
        var chaptersTitle = new TextBlock { Text = "Chapters", Style = Widgets.StyleOf("Title") };
        _chapterSummary.Margin = new Thickness(0, 8, 0, 0);
        _chapterProgress.Margin = new Thickness(0, 8, 0, 0);
        _chapterList.Margin = new Thickness(0, 8, 0, 0);
        Put(side, chaptersTitle, row: 0);
        Put(side, _chapterSummary, row: 1);
        Put(side, _chapterProgress, row: 2);
        Put(side, _chapterList, row: 3);
        _sidebar = new Border
        {
            Style = Widgets.StyleOf("Panel"), Width = 300, Margin = new Thickness(0, 0, 12, 0), Child = side,
            Visibility = _sidebarVisible ? Visibility.Visible : Visibility.Collapsed,
        };
        _chapterList.ChapterClicked += i =>
        {
            if (i != _queue.Current) GoTo(i);
        };

        // ---- main panel
        _columns = new Stepper("Columns", _gridColumns, 1, 12);
        _columns.ValueChanged += SetColumns;
        _suspects = new MtButton("Select suspects", "outlined", "flag", SelectSuspects, compact: true);
        _refresh = new MtIconButton("refresh", RefreshThumbnails, tooltip: "Refresh thumbnails (R)");
        _undo = new MtIconButton("undo", Undo, tooltip: "Undo (Ctrl+Z)") { IsEnabled = false };
        _close = new MtButton("Close", "outlined", "close", CloseAndNext);

        var tools = new Grid();
        Columns(tools, GridLength.Auto, GridLength.Auto, GridLength.Auto, Star, GridLength.Auto, GridLength.Auto, GridLength.Auto);
        _suspects.Margin = new Thickness(14, 0, 0, 0);
        _refresh.Margin = new Thickness(8, 0, 0, 0);
        _pageCount.VerticalAlignment = VerticalAlignment.Center;
        _pageCount.Margin = new Thickness(0, 0, 8, 0);
        _close.Margin = new Thickness(8, 0, 0, 0);
        Put(tools, _columns, column: 0);
        Put(tools, _suspects, column: 1);
        Put(tools, _refresh, column: 2);
        Put(tools, _pageCount, column: 4);
        Put(tools, _undo, column: 5);
        Put(tools, _close, column: 6);

        _grid = new PageGrid(this);
        var content = new Grid { Margin = new Thickness(0, 6, 0, 6) };
        content.Children.Add(_grid);
        content.Children.Add(_statePanel);

        _save = new MtButton("Save and next", "fab", "check", SaveAndNext) { ToolTip = "Save and open next (Ctrl+S)" };
        _save.HorizontalAlignment = HorizontalAlignment.Right;
        _save.Margin = new Thickness(0, 4, 0, 4);
        _bottom = _save;

        var main = new Grid { Margin = new Thickness(14, 10, 14, 6) };
        Rows(main, GridLength.Auto, Star, GridLength.Auto);
        Put(main, tools, row: 0);
        Put(main, content, row: 1);
        Put(main, _bottom, row: 2);
        var mainPanel = new Border { Style = Widgets.StyleOf("Panel"), Child = main };

        var body = new Grid();
        Columns(body, GridLength.Auto, Star);
        Put(body, _sidebar, column: 0);
        Put(body, mainPanel, column: 1);

        var layout = new Grid { Margin = new Thickness(16, 10, 16, 14) };
        Rows(layout, GridLength.Auto, Star);
        Put(layout, appBar, row: 0);
        body.Margin = new Thickness(0, 10, 0, 0);
        Put(layout, body, row: 1);

        // ---- overlays, on top of everything
        _preview = new PreviewOverlay(this, () => _grid.Focus());
        var root = new Grid();
        root.Children.Add(layout);
        root.Children.Add(_preview);
        root.Children.Add(_helpMenu);
        root.Children.Add(_snack);
        Content = root;

        Owner.PreviewMouseDown += CloseHelpOnOutsideClick;
        _filePoll.Tick += (_, _) => PollFiles();
        _filePoll.Start();

        ShowWelcome();
    }

    // ---------------------------------------------------------------- small layout helpers

    private static readonly GridLength Star = new(1, GridUnitType.Star);

    private static void Columns(Grid grid, params GridLength[] widths)
    {
        foreach (var w in widths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
    }

    private static void Rows(Grid grid, params GridLength[] heights)
    {
        foreach (var h in heights) grid.RowDefinitions.Add(new RowDefinition { Height = h });
    }

    private static void Put(Grid grid, UIElement element, int row = 0, int column = 0)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    // ---------------------------------------------------------------- app integration

    public override JsonObject PageSettings() =>
        new EditorSettings { GridColumns = _gridColumns, SidebarVisible = _sidebarVisible, LastDir = _lastDir }.ToJson();

    public override void OnTheme()
    {
        _grid.OnTheme();
        _chapterList.Refresh();
        _statePanel.RefreshIcon();
        _preview.Refresh();
    }

    public override void Shutdown()
    {
        _generation++;
        _filePoll.Stop();
        _snack.Close();
        _model.Workspace?.Remove();
        _model.Workspace = null;
    }

    /// <summary>Show an error message to the user.</summary>
    public void NotifyError(string message) => _snack.Show(message, error: true, durationMs: 6000);

    // ---------------------------------------------------------------- chrome

    private void ToggleSidebar()
    {
        _sidebarVisible = !_sidebarVisible;
        _sidebar.Visibility = _sidebarVisible ? Visibility.Visible : Visibility.Collapsed;
        Owner.Persist();
    }

    private void ToggleHelp() => _helpMenu.Toggle();

    private void CloseHelpOnOutsideClick(object sender, MouseButtonEventArgs e)
    {
        if (!_helpMenu.IsOpen) return;
        for (var d = e.OriginalSource as DependencyObject; d is not null;
             d = d is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (ReferenceEquals(d, _helpMenu) || ReferenceEquals(d, _help)) return;
        }
        _helpMenu.Close();
    }

    private void SetTitle(string title, string sub = "")
    {
        _title.SetFullText(title);
        _subtitle.Text = sub;
    }

    private void UpdateNavigation()
    {
        _previousChapter.IsEnabled = _queue.HasPrevious;
        _nextChapter.IsEnabled = _queue.HasNext;
    }

    private void UpdateChapterHeader()
    {
        _chapterSummary.Text = _queue.HeaderText();
        _chapterProgress.Value = _queue.ProgressPermille();
    }

    private void UpdateHeader()
    {
        if (_model.Pages.Count == 0) return;
        var label = _queue.Current < _queue.Count ? _queue.Items[_queue.Current].Label : "";
        SetTitle(label, EditorModel.ChapterSubtitle(_queue.Current, _queue.Count, _model.Pages.Count));
        _pageCount.Text = $"{_model.Pages.Count} pages";
    }

    private void UpdateChip()
    {
        var (text, enabled) = _state == "pages" ? _model.Chip(_analysisComplete) : ("Select suspects", false);
        _suspects.SetText(text);
        _suspects.IsEnabled = enabled;
    }

    // ---------------------------------------------------------------- keyboard

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var plain = Keyboard.Modifiers == ModifierKeys.None;
        Action? action = e.Key switch
        {
            Key.O when ctrl && shift => OpenFiles,
            Key.O when ctrl => OpenFolder,
            Key.S when ctrl => SaveAndNext,
            Key.V when plain => SaveAndNext,
            Key.W when ctrl => CloseAndNext,
            Key.Z when ctrl => Undo,
            Key.A when ctrl => () =>
            {
                if (_state == "nested") FixStructure();
                else SelectAll();
            },
            Key.R when plain => RefreshThumbnails,
            Key.L when plain => ToggleSidebar,
            Key.F when plain => SelectSuspects,
            Key.E when plain => () =>
            {
                if (_preview.IsOpen) _preview.EditCurrent();
            },
            Key.Left when plain => () =>
            {
                if (_preview.IsOpen) _preview.Navigate(-1);
                else PreviousChapter();
            },
            Key.Right when plain => () =>
            {
                if (_preview.IsOpen) _preview.Navigate(1);
                else NextChapter();
            },
            Key.Delete when plain => () =>
            {
                if (_preview.IsOpen) _preview.DeleteCurrent();
                else DeleteSelected();
            },
            Key.Escape => Escape,
            Key.F1 => ToggleHelp,
            _ => null,
        };
        if (action is null)
        {
            base.OnPreviewKeyDown(e);
            return;
        }
        e.Handled = true;
        action();
    }

    private void Escape()
    {
        if (_preview.IsOpen) _preview.Hide();
        else if (_helpMenu.IsOpen) _helpMenu.Close();
        else if (_model.SelectedCount > 0) ClearSelection();
    }

    // ---------------------------------------------------------------- opening

    private void OpenFolder()
    {
        var folder = Owner.FolderValue();
        if (folder.Length == 0 || !Directory.Exists(folder))
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "Select folder containing CBZ files",
                InitialDirectory = Directory.Exists(_lastDir) ? _lastDir : "",
            };
            if (dialog.ShowDialog(Owner) != true) return;
            folder = dialog.FolderName;
            Owner.SetFolder(Path.GetFullPath(folder));
        }
        _lastDir = folder;
        var files = ChapterQueue.FindCbzInFolder(folder);
        if (files.Count == 0)
        {
            MessageBox.Show(Owner, "No CBZ files found in the selected folder.", "Info", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        LoadChapters(files, folder);
    }

    private void OpenFiles()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select CBZ files",
            Multiselect = true,
            Filter = "CBZ files (*.cbz)|*.cbz|Zip files (*.zip)|*.zip",
            InitialDirectory = Directory.Exists(_lastDir) ? _lastDir : "",
        };
        if (dialog.ShowDialog(Owner) != true || dialog.FileNames.Length == 0) return;
        _lastDir = Path.GetDirectoryName(dialog.FileNames[0]) ?? "";
        LoadChapters(dialog.FileNames.ToList(), null);
    }

    private void LoadChapters(IReadOnlyList<string> files, string? scanRoot)
    {
        _queue.Load(files, scanRoot);
        _chapterList.SetItems(_queue.Items);
        UpdateChapterHeader();
        GoTo(0);
        Owner.Persist();
    }

    // ---------------------------------------------------------------- screen states

    private void ShowState(string kind, string detail = "")
    {
        _state = kind;
        var icon = "folder";
        var head = "";
        var text = "";
        var loading = kind == "loading";
        var buttons = Array.Empty<MtButton>();
        MtButton[] OpenButtons() => new[]
        {
            new MtButton("Open folder", "filled", "folder", OpenFolder),
            new MtButton("Open files", "tonal", "files", OpenFiles),
        };
        switch (kind)
        {
            case "welcome":
                head = "Open a CBZ to start";
                text = "Choose a folder to load every CBZ inside it, or pick individual CBZ / ZIP files.";
                buttons = OpenButtons();
                break;
            case "loading":
                (icon, head, text) = ("files", "Opening chapter", detail);
                break;
            case "done":
                (icon, head, text) = ("check_circle", "All chapters processed", detail);
                buttons = OpenButtons();
                break;
            case "nested":
                head = "Pages are inside subfolders";
                text = "Images were only found in subfolders. Move them to the archive root to edit them (Ctrl+A).";
                buttons = new[]
                {
                    new MtButton("Fix folder structure", "filled", "check", FixStructure),
                    new MtButton("Close", "outlined", "close", CloseAndNext),
                };
                break;
            case "noimages":
                (icon, head, text) = ("image", "No recognized images", detail);
                buttons = new[] { new MtButton("Close", "tonal", "close", CloseAndNext) };
                break;
        }
        _statePanel.Show(icon, head, text, loading, buttons);
        _statePanel.Visibility = Visibility.Visible;
        _grid.Visibility = Visibility.Collapsed;
    }

    private void ShowPagesView()
    {
        _state = "pages";
        _statePanel.Visibility = Visibility.Collapsed;
        _grid.Visibility = Visibility.Visible;
    }

    private void ShowSaveButton(bool show) => _bottom.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

    private void ShowWelcome()
    {
        ShowSaveButton(false);
        ShowState("welcome");
        SetTitle("CBZ Editor", "Open a folder or files to begin");
        _pageCount.Text = "";
        UpdateChip();
        UpdateNavigation();
        UpdateChapterHeader();
    }

    private void ShowDone()
    {
        ShowSaveButton(false);
        var text = _queue.DoneText();
        ShowState("done", text);
        SetTitle("All chapters processed", text);
        _pageCount.Text = "";
        _chapterList.SetCurrent(-1);
        UpdateChip();
        UpdateNavigation();
        _previousChapter.IsEnabled = _queue.Count > 0;
    }

    // ---------------------------------------------------------------- moving through chapters

    /// <summary>Drop the open chapter: stop its background work and delete its unpack folder.</summary>
    private void TearDownChapter()
    {
        _generation++;
        _analysisComplete = false;
        _analysisTotal = _analysisDone = 0;
        _preview.Hide();
        _preview.Reset();
        _model.Workspace?.Remove();
        _model.Workspace = null;
        _model.Reset();
        SyncSelectionBar();
        _undo.IsEnabled = false;
        _grid.ResetThumbnails();
        _grid.Relayout();
        _grid.ScrollToTop();
    }

    private void GoTo(int index)
    {
        TearDownChapter();
        if (_queue.Count == 0)
        {
            ShowWelcome();
            return;
        }
        index = Math.Max(0, index);
        if (index >= _queue.Count)
        {
            _queue.Current = _queue.Count;
            ShowDone();
            return;
        }

        _queue.Current = index;
        var item = _queue.Items[index];
        _chapterList.SetCurrent(index);
        UpdateNavigation();
        ShowSaveButton(false);
        SetTitle(item.Label, $"Chapter {index + 1} of {_queue.Count}");
        _pageCount.Text = "";
        ShowState("loading", item.Name);
        UpdateChip();

        var token = ++_loadToken;
        var path = item.Path;
        var tempDir = ChapterWorkspace.NewTempDir(path);
        Task.Run(() =>
        {
            string? error = null;
            try { ChapterWorkspace.Extract(path, tempDir); }
            catch (Exception ex) { error = ex.Message; }
            Dispatcher.InvokeAsync(() => ChapterReady(token, path, tempDir, error));
        });
    }

    private void ChapterReady(int token, string path, string tempDir, string? error)
    {
        var workspace = new ChapterWorkspace(tempDir);
        if (token != _loadToken)                          // another chapter was opened meanwhile
        {
            workspace.Remove();
            return;
        }
        if (error is not null)
        {
            workspace.Remove();
            SetStatus(_queue.Current, "error");
            _snack.Show($"Couldn't open {Path.GetFileName(path)}: {error}", error: true, durationMs: 6000);
            GoTo(_queue.Current + 1);
            return;
        }
        _model.Workspace = workspace;
        BuildPages();
    }

    private void BuildPages()
    {
        var workspace = _model.Workspace!;
        ShowSaveButton(false);
        var pages = workspace.BuildPages();
        if (pages.Count == 0)
        {
            if (workspace.HasNestedImages()) ShowState("nested");
            else ShowState("noimages", workspace.NoImagesText());
            UpdateChip();
            return;
        }
        _model.Pages.Clear();
        _model.Pages.AddRange(pages);
        ShowPagesView();
        _grid.ResetThumbnails();
        _grid.Relayout();
        _grid.ScrollToTop();
        UpdateHeader();
        ShowSaveButton(true);
        StartAnalysis(pages);
        _grid.Focus();
    }

    private void FixStructure()
    {
        if (_model.Workspace is null) return;
        try
        {
            _model.Workspace.Flatten();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(Owner, $"Failed to flatten structure: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        _generation++;
        BuildPages();
    }

    private void SetStatus(int index, string status)
    {
        _queue.SetStatus(index, status);
        _chapterList.Refresh();
        UpdateChapterHeader();
    }

    private void PreviousChapter()
    {
        if (_queue.HasPrevious) GoTo(_queue.Current - 1);
    }

    private void NextChapter()
    {
        if (_queue.HasNext) GoTo(_queue.Current + 1);
        else if (_queue.Count > 0 && _queue.Current == _queue.Count - 1) GoTo(_queue.Count);
    }

    private void CloseAndNext()
    {
        if (_queue.Count == 0 || _queue.Current >= _queue.Count) return;
        if (_queue.Items[_queue.Current].Status != "saved") SetStatus(_queue.Current, "skipped");
        GoTo(_queue.Current + 1);
    }

    private void SaveAndNext()
    {
        var path = _queue.CurrentPath;
        if (path is null || _model.Pages.Count == 0 || _state != "pages" || _model.Workspace is null) return;
        var pageCount = _model.Pages.Count;
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            _model.Workspace.WriteCbz(path, _model.Pages);
        }
        catch (Exception ex)
        {
            _snack.Show($"Save failed: {ex.Message}", error: true, durationMs: 7000);
            return;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
        SetStatus(_queue.Current, "saved");
        GoTo(_queue.Current + 1);
        _snack.Show($"Saved  \u00b7  {pageCount} pages");
    }

    // ---------------------------------------------------------------- analysis and file watching

    private void StartAnalysis(IReadOnlyList<Page> pages)
    {
        _analysisTotal = pages.Count;
        _analysisDone = 0;
        _analysisComplete = false;
        UpdateChip();
        foreach (var page in pages) SubmitAnalysis(page);
    }

    private void SubmitAnalysis(Page page)
    {
        var generation = _generation;
        var uid = page.Uid;
        var path = page.Path;
        Task.Factory.StartNew(() => generation == _generation ? ImageLoader.Analyze(path) : null,
                              CancellationToken.None, TaskCreationOptions.None, AnalysisScheduler)
            .ContinueWith(t => Dispatcher.InvokeAsync(() => ApplyAnalysis(generation, uid, t.IsCompletedSuccessfully ? t.Result : null)),
                          TaskScheduler.Default);
    }

    private void ApplyAnalysis(int generation, int uid, ImageStats? stats)
    {
        if (generation != _generation) return;
        var page = _model.Pages.FirstOrDefault(p => p.Uid == uid);
        if (page is not null)
        {
            if (stats is not null)
            {
                page.W = stats.Width;
                page.H = stats.Height;
                page.Std = stats.Std;
                page.Hash = stats.Hash;
            }
            page.Analyzed = true;
        }
        _analysisDone++;
        if (_analysisComplete)                              // one file changed after the first pass
        {
            PageRules.RecomputeFlags(_model.Pages);
            _grid.RefreshVisible();
            UpdateChip();
        }
        else if (_analysisDone >= _analysisTotal)
        {
            _analysisComplete = true;
            PageRules.RecomputeFlags(_model.Pages);
            _grid.RefreshVisible();
            UpdateChip();
        }
    }

    /// <summary>Notice pages that another program (an image editor) has changed.</summary>
    private void PollFiles()
    {
        foreach (var page in _model.Pages.ToList())
        {
            if (Page.ReadMTime(page.Path) is not { } modified || modified == page.MTime) continue;
            page.RefreshStat();
            page.Analyzed = false;
            SubmitAnalysis(page);
            _grid.RefreshVisible();
            _preview.Refresh();
        }
    }

    // ---------------------------------------------------------------- selection

    private void SyncSelectionBar()
    {
        _model.SyncSelection();
        var any = _model.SelectedCount > 0;
        if (any) _selectionLabel.Text = $"{_model.SelectedCount} selected";
        _selectionBar.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        _normalBar.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SelectionChanged()
    {
        SyncSelectionBar();
        _grid.RefreshVisible();
    }

    private void SelectAll()
    {
        if (_state != "pages" || _model.Pages.Count == 0) return;
        _model.SelectAll();
        SelectionChanged();
    }

    private void ClearSelection()
    {
        _model.ClearSelection();
        SelectionChanged();
    }

    private void SelectSuspects()
    {
        if (_state != "pages" || !_analysisComplete) return;
        if (_model.SelectSuspects() is not { } found)
        {
            _snack.Show("No suspect pages found");
            return;
        }
        SelectionChanged();
        _grid.ScrollToIndex(found.First);
        _snack.Show(EditorModel.SuspectsMessage(found.Count), "Delete", DeleteSelected);
    }

    private void DeleteSelected()
    {
        var selected = _model.Pages.Where(p => p.Selected).ToList();
        if (selected.Count > 0) DeletePages(selected);
    }

    // ---------------------------------------------------------------- changing pages

    /// <summary>Refresh everything that depends on the page list.</summary>
    private void AfterPagesChanged()
    {
        SyncSelectionBar();
        _grid.Relayout();
        _undo.IsEnabled = _model.UndoStack.Count > 0;
        UpdateHeader();
        UpdateChip();
        _preview.Refresh();
    }

    private void Undo()
    {
        if (_model.Undo() is not { } result)
        {
            _snack.Show("Nothing to undo");
            return;
        }
        AfterPagesChanged();
        _snack.Show(result.Errors.Count > 0 ? result.Errors[^1] : result.Message, error: result.Errors.Count > 0);
    }

    private void RefreshThumbnails()
    {
        foreach (var page in _model.Pages) page.RefreshStat();
        _grid.ResetThumbnails();
        _preview.Reset();
        _preview.Refresh();
    }

    // ---------------------------------------------------------------- what the grid and preview ask for

    IReadOnlyList<Page> IPageGridHost.Pages => _model.Pages;
    int IPageGridHost.GridColumns => _gridColumns;
    int IPageGridHost.SelectedCount => _model.SelectedCount;
    int IPageGridHost.Generation => _generation;

    public void SetColumns(int columns)
    {
        columns = EditorSettings.ClampColumns(columns);
        _columns.Set(columns);
        if (columns == _gridColumns) return;
        _gridColumns = columns;
        _grid.Relayout();
    }

    void IPageGridHost.ToggleSelect(int index)
    {
        _model.ToggleSelect(index);
        SelectionChanged();
    }

    void IPageGridHost.SelectRange(int index)
    {
        _model.SelectRange(index);
        SelectionChanged();
    }

    public void DeletePages(IReadOnlyList<Page> pages)
    {
        var result = _model.DeletePages(pages);
        if (result.Deleted > 0)
        {
            AfterPagesChanged();
            _snack.Show(EditorModel.DeletedMessage(result.Deleted), "Undo", Undo);
        }
        if (result.Errors.Count > 0) _snack.Show(result.Errors[^1], error: true);
    }

    void IPageGridHost.EditPage(Page page)
    {
        if (!Util.TryOpenPath(page.Path)) _snack.Show("Couldn't open image", error: true);
    }

    void IPageGridHost.OpenPreview(int index) => _preview.ShowPage(index);

    void IPageGridHost.MovePages(IReadOnlyList<Page> moved, int dropIndex)
    {
        if (_model.MovePages(moved, dropIndex)) AfterPagesChanged();
    }
}
