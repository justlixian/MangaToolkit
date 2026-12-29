using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MangaToolkit.Ui;

namespace MangaToolkit.CbzMeta;

/// <summary>
/// The Metadata screen (was cbzmeta/page.py): fetch series info from the local Mangabaka dump, edit it per file and
/// write it into each .cbz's ComicInfo.xml. File list on the left; search, form and actions on the right.
/// What happens to the data is in <see cref="MetadataModel"/>; slow work runs on worker threads.
/// </summary>
public sealed class MetadataPage : PageBase
{
    private readonly MetadataModel _model;
    private readonly Dictionary<string, FieldRow> _rows = new();
    private readonly List<UIElement> _lockable = new();

    private readonly ListBox _files = new() { Visibility = Visibility.Collapsed, BorderThickness = new Thickness(0) };
    private readonly TextBlock _dropHint;
    private Card _left = null!;
    private readonly HintBox _title = new("Series title to search for");
    private readonly ComboBox _combo = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _indexLabel = Widgets.Muted();
    private readonly ProgressBar _indexBar = new() { Maximum = 1000, Visibility = Visibility.Collapsed };
    private readonly System.Windows.Controls.Primitives.ToggleButton _bulk = Widgets.Switch("Bulk edit");
    private readonly StackPanel _busyBox = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBlock _busyLabel = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ProgressBar _bar = new() { Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _status = Widgets.Muted();
    private MtButton _cancelButton = null!;

    private CancellationTokenSource _cancel = new();
    private bool _busy, _indexing, _indexStarted, _skipConfirm, _fillingList, _fillingCombo;
    private int _selectionToken;

    public MetadataPage(MainWindow owner, JsonObject cfg) : base(owner, cfg)
    {
        var legacy = global::MangaToolkit.Settings.LoadJson(Path.Combine(global::MangaToolkit.Settings.DataDir, "settings.json")) as JsonObject;
        _model = new MetadataModel(MetadataSettings.Load(cfg, legacy));
        ComicInfo.BackupBeforeWrite = _model.Settings.Backup;

        _dropHint = Widgets.Muted("Drag and drop .cbz files or folders here,\nor use Open folder / Open files.");
        _dropHint.TextAlignment = TextAlignment.Center;
        _dropHint.VerticalAlignment = VerticalAlignment.Center;
        Build();

        AllowDrop = true;
        PreviewDragOver += OnDragOver;
        PreviewDragLeave += (_, _) => Highlight(false);
        PreviewDrop += OnDrop;
        IsVisibleChanged += (_, _) => { if (IsVisible) WarmUpIndex(); };
    }

    private MetadataSettings Options => _model.Settings;

    // ------------------------------------------------------------ building the UI

    private T Lock<T>(T element) where T : UIElement
    {
        _lockable.Add(element);
        return element;
    }

    private MtButton Button(string text, string kind, Action command, string? icon = null, bool lockable = true)
    {
        var button = new MtButton(text, kind, icon, command);
        return lockable ? Lock(button) : button;
    }

    private static T Place<T>(Grid grid, T element, int row, int column = 0) where T : UIElement
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
        return element;
    }

    private static Grid Rows(params GridLength[] heights)
    {
        var grid = new Grid();
        foreach (var h in heights) grid.RowDefinitions.Add(new RowDefinition { Height = h });
        return grid;
    }

    private static DockPanel Spread(UIElement[] left, UIElement[] right)
    {
        var panel = new DockPanel { LastChildFill = false };
        var l = Widgets.HStack(10, left);
        var r = Widgets.HStack(8, right);
        DockPanel.SetDock(l, Dock.Left);
        DockPanel.SetDock(r, Dock.Right);
        panel.Children.Add(l);
        panel.Children.Add(r);
        return panel;
    }

    private void Build()
    {
        var star = new GridLength(1, GridUnitType.Star);
        var root = Rows(GridLength.Auto, star);
        root.Margin = new Thickness(28, 18, 28, 14);

        // ---- toolbar
        var database = Button("Series database  \u25BE", "tonal", () => { });
        var menu = new ContextMenu { PlacementTarget = database, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (text, action) in new (string, Action)[]
                 {
                     ("Save series + aliases", () => SaveCurrentSeries(true)),
                     ("Save series (quick)", () => SaveCurrentSeries(false)),
                     ("Load series...", LoadSeries),
                     ("Match this file", MatchCurrent),
                     ("Match all files", MatchAll),
                 })
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        database.Click += (_, _) => menu.IsOpen = true;

        var import = Button("Import XML", "outlined", ImportComicInfo);
        import.ToolTip = "Apply one ComicInfo.xml to every loaded file";
        var bar = Spread(
            new UIElement[] { Button("Open folder", "filled", BrowseFolder, "folder"), Button("Open files", "tonal", BrowseFiles, "files") },
            new UIElement[] { database, import, Button("Undo last write", "outlined", UndoLastWrite, "undo"), Button("Settings", "text", OpenSettings) });
        bar.Margin = new Thickness(0, 0, 0, 12);
        Place(root, bar, 0);

        // ---- split: files | find + form
        var split = Place(root, new Grid(), 1);
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260), MinWidth = 200 });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = star, MinWidth = 420 });

        var holder = new Grid();
        holder.Children.Add(_dropHint);
        holder.Children.Add(Lock(_files));
        _files.SelectionChanged += (_, _) => OnFileSelected();
        _left = new Card("Card", new Grid(), new Thickness(8));
        _left.Lay.Children.Add(holder);
        Place(split, _left, 0, 0);
        Place(split, new GridSplitter { Width = 10, HorizontalAlignment = HorizontalAlignment.Stretch, Background = System.Windows.Media.Brushes.Transparent }, 0, 1);

        var right = Place(split, Rows(GridLength.Auto, GridLength.Auto, star, GridLength.Auto, GridLength.Auto, GridLength.Auto), 0, 2);

        // ---- search card
        var find = new Card("Card");
        var searchRow = new DockPanel();
        var fetch = Button("Fetch metadata", "filled", FetchSmart);
        var refetch = Button("Re-fetch", "outlined", RefetchCurrent);
        foreach (var b in new[] { fetch, refetch })
        {
            b.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(b, Dock.Right);
            searchRow.Children.Add(b);
        }
        searchRow.Children.Add(Lock(_title));
        _title.Box.KeyDown += (_, e) => { if (e.Key == Key.Enter) FetchSmart(); };
        find.Lay.Children.Add(searchRow);

        var batch = Lock(new SegmentButton("Same metadata for all files", !Options.Individual));
        var each = Lock(new SegmentButton("Different per file", Options.Individual));
        var group = new SegmentGroup(batch, each);
        group.Changed += () => Options.Individual = group.Selected == each;
        var modes = Widgets.HStack(8, batch, each);
        modes.Margin = new Thickness(0, 8, 0, 0);
        find.Lay.Children.Add(modes);

        _combo.ToolTip = "Matches appear here after fetching";
        _combo.SelectionChanged += (_, _) => { if (!_fillingCombo) ApplyOption(_combo.SelectedIndex); };
        find.Lay.Children.Add(Lock(_combo));
        _indexLabel.Margin = new Thickness(0, 6, 0, 0);
        find.Lay.Children.Add(_indexLabel);
        find.Lay.Children.Add(_indexBar);
        Place(right, find, 0);

        // ---- form tools
        _bulk.ToolTip = "When on, editing a field changes it in every loaded file";
        Widgets.OnToggled(Lock(_bulk), () => _model.Bulk = _bulk.IsChecked == true);
        var tools = Spread(new UIElement[] { _bulk }, new UIElement[]
        {
            Button("Copy all originals", "outlined", () => { foreach (var f in _model.Fields) CopyField(f); }),
            Button("Clear all", "outlined", () => { foreach (var f in _model.Fields) ClearField(f); }),
        });
        tools.Margin = new Thickness(0, 10, 0, 10);
        Place(right, tools, 1);

        // ---- the form
        var form = new Grid { Margin = new Thickness(0, 0, 8, 0) };
        foreach (var width in new[] { new GridLength(130), star, GridLength.Auto, star, GridLength.Auto })
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        foreach (var (column, text) in new[] { (0, "Field"), (1, "Original"), (3, "New value") })
        {
            var head = Widgets.Muted(text);
            head.FontWeight = FontWeights.SemiBold;
            head.Margin = new Thickness(column == 0 ? 0 : 8, 0, 0, 8);
            Place(form, head, 0, column);
        }
        for (var i = 0; i < _model.Fields.Count; i++)
        {
            var field = _model.Fields[i];
            _rows[field] = new FieldRow(field, form, i + 1, CopyField, ClearField, OnFieldChanged);
        }
        Place(right, new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, 2);

        // ---- busy bar, status and actions
        var busyRow = new DockPanel();
        _cancelButton = new MtButton("Cancel", "outlined", command: () => _cancel.Cancel(), compact: true);
        DockPanel.SetDock(_cancelButton, Dock.Right);
        busyRow.Children.Add(_cancelButton);
        busyRow.Children.Add(_busyLabel);
        _busyBox.Children.Add(busyRow);
        _busyBox.Children.Add(_bar);
        Place(right, _busyBox, 3);

        _status.Margin = new Thickness(0, 10, 0, 8);
        Place(right, _status, 4);

        var web = Button("Refresh from ID", "outlined", RefreshFromWebIds);
        web.ToolTip = "Re-read the series from the dump using the Mangabaka link in Web";
        var doAll = Button("Do all", "tonal", DoAll);
        doAll.ToolTip = "Fill volume, chapter, title and page count, then save the series";
        var actions = Widgets.HStack(8, web, doAll, Button("Insert into CBZs", "filled", InsertMetadata));
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        Place(right, actions, 5);

        Content = root;
    }

    // ------------------------------------------------------------ page API

    public override JsonObject PageSettings() => Options.ToJson();

    public override void Shutdown() => _cancel.Cancel();

    // ------------------------------------------------------------ workers, busy state, messages

    /// <summary>Run work on a worker, then done on this thread. A failure is logged and shown.</summary>
    private async void Run<T>(string failTitle, Func<T> work, Action<T> done)
    {
        T result;
        try
        {
            result = await Task.Run(work);
        }
        catch (Exception e)
        {
            Log.Error($"{failTitle}: {e}");
            SetBusy(false);
            Error(failTitle, e.Message);
            return;
        }
        SetBusy(false);
        done(result);
    }

    /// <summary>For work that runs while the page stays usable (no busy state to clear).</summary>
    private async void RunQuietly<T>(Func<T> work, Action<T> done)
    {
        try
        {
            done(await Task.Run(work));
        }
        catch (Exception e)
        {
            Log.Error(e.ToString());
        }
    }

    private void SetBusy(bool active, string text = "", bool cancellable = false)
    {
        _busy = active;
        foreach (var element in _lockable) element.IsEnabled = !active;
        _busyBox.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        _cancelButton.Visibility = active && cancellable ? Visibility.Visible : Visibility.Collapsed;
        if (!active) return;
        _cancel = new CancellationTokenSource();
        _busyLabel.Text = text;
        _bar.IsIndeterminate = true;
    }

    private void Progress(long current, long total, string text) => Dispatcher.BeginInvoke(() =>
    {
        if (!_busy) return;
        _bar.IsIndeterminate = false;
        _bar.Maximum = Math.Max(total, 1);
        _bar.Value = current;
        _busyLabel.Text = text;
    });

    private void Say(string text) => _status.Text = text;

    private void Info(string title, string text) => MessageBox.Show(Owner, text, title, MessageBoxButton.OK, MessageBoxImage.Information);
    private void Warn(string title, string text) => MessageBox.Show(Owner, text, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    private void Error(string title, string text) => MessageBox.Show(Owner, text, title, MessageBoxButton.OK, MessageBoxImage.Error);
    private bool Ask(string title, string text) =>
        MessageBox.Show(Owner, text, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    // ------------------------------------------------------------ the dump index

    private void WarmUpIndex()
    {
        if (_indexStarted) return;
        _indexStarted = true;
        _indexing = true;
        _indexLabel.Text = "Loading series index...";
        RunQuietly(() =>
        {
            try
            {
                return (Count: Dump.EnsureLoaded((cur, total, text) => IndexProgress(cur, total, text)), Error: (string?)null);
            }
            catch (Exception e)
            {
                Log.Error(e.ToString());
                return (Count: 0, Error: e.Message);
            }
        }, r => IndexDone(r.Count, r.Error));
    }

    private void IndexProgress(long current, long total, string text) => Dispatcher.BeginInvoke(() =>
    {
        if (!_indexing) return;
        _indexLabel.Text = $"{text}...";
        _indexBar.Value = current * 1000.0 / Math.Max(total, 1);
        _indexBar.Visibility = Visibility.Visible;
    });

    private void IndexDone(int count, string? error)
    {
        _indexing = false;
        _indexBar.Visibility = Visibility.Collapsed;
        _indexLabel.Text = error is not null ? $"Could not read series.jsonl: {error}"
            : count > 0 ? $"Series index ready: {count:N0} series."
            : "series.jsonl was not found, so Fetch can't search. Download it in Settings (saved series still work).";
    }

    private async void UpdateDump()
    {
        SetBusy(true, "Connecting to MangaBaka...", cancellable: true);
        var token = _cancel.Token;
        try
        {
            var count = await Task.Run(() => Dump.DownloadDump(Progress, token));
            SetBusy(false);
            IndexDone(count, null);
            Say("Dump updated.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            SetBusy(false);
            Say("Download cancelled.");
        }
        catch (Exception e)
        {
            Log.Error($"Dump update failed: {e}");
            SetBusy(false);
            Say($"Could not update the dump: {e.Message}");
        }
    }

    // ------------------------------------------------------------ opening files

    private string StartFolder() =>
        new[] { Options.LastFolder, Owner.FolderValue() }.FirstOrDefault(d => d.Length > 0 && Directory.Exists(d)) ?? "";

    private void BrowseFiles()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select CBZ files", Filter = "CBZ files (*.cbz)|*.cbz", Multiselect = true, InitialDirectory = StartFolder(),
        };
        if (dialog.ShowDialog(Owner) == true) LoadItems(dialog.FileNames);
    }

    private void BrowseFolder()
    {
        var folder = Owner.FolderValue();                          // the shared parent folder; ask only if it isn't set
        if (folder.Length == 0 || !Directory.Exists(folder))
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Select a folder containing CBZs", InitialDirectory = StartFolder() };
            if (dialog.ShowDialog(Owner) != true) return;
            folder = Path.GetFullPath(dialog.FolderName);
            Owner.SetFolder(folder);
        }
        Options.LastFolder = folder;
        LoadItems(new[] { folder });
    }

    private void LoadItems(IReadOnlyList<string> items)
    {
        Say("Looking for .cbz files...");
        SetBusy(true, "Looking for .cbz files...");
        Run("Could not read that location", () => MetadataModel.CollectCbz(items), found =>
        {
            if (found.Found.Count > 0) ShowFiles(found.Found);
            Say(MetadataModel.LoadedText(found.Found.Count, found.Skipped.Count));
        });
    }

    private void Highlight(bool on)
    {
        if (on)
        {
            _left.SetResourceReference(Border.BorderBrushProperty, "PRIMARY");
            _left.BorderThickness = new Thickness(2);
        }
        else
        {
            _left.ClearValue(Border.BorderBrushProperty);
            _left.ClearValue(Border.BorderThicknessProperty);
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;   // dragged text still works in the boxes
        e.Effects = _busy ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
        Highlight(!_busy);
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        Highlight(false);
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        e.Handled = true;
        if (!_busy && paths.Length > 0) LoadItems(paths);
    }

    // ------------------------------------------------------------ file list

    private void ShowFiles(IEnumerable<string> paths)
    {
        _model.Load(paths);
        _selectionToken++;                                          // a match still being looked up is for the old files
        FillCombo();
        FillFileList();
        _dropHint.Visibility = Visibility.Collapsed;
        _files.Visibility = Visibility.Visible;

        ShowTitleOfCurrent();
        ShowCurrent();

        var generation = _model.Generation;
        var files = _model.Paths.ToList();
        Task.Run(() =>                                              // read each file's ComicInfo.xml in the background
        {
            foreach (var path in files)
            {
                if (generation != _model.Generation) return;
                try
                {
                    var found = _model.ReadOriginal(path);
                    if (found.Count > 0)
                        Dispatcher.BeginInvoke(() => { if (_model.SetOriginal(generation, path, found)) ShowCurrent(); });
                }
                catch (Exception e)
                {
                    Log.Warning($"Failed to read ComicInfo.xml from {path}: {e.Message}");
                }
            }
        });
    }

    private void FillFileList()
    {
        _fillingList = true;
        _files.Items.Clear();
        foreach (var path in _model.Paths) _files.Items.Add(_model.DisplayName(path));
        _files.SelectedIndex = _model.Current is null ? -1 : _model.Index;
        _fillingList = false;
    }

    private void OnFileSelected()
    {
        if (_fillingList || _files.SelectedIndex < 0) return;
        _model.Select(_files.SelectedIndex);
        ShowCurrent();
        ShowOptionsForCurrent();
        if (Options.Individual) ShowTitleOfCurrent();
    }

    private void ShowTitleOfCurrent()
    {
        if (_model.Current is null) return;
        var title = _model.TitleFor(_model.Current);
        if (!string.IsNullOrEmpty(title)) _title.Text = MetadataModel.StraightQuotes(title);
    }

    // ------------------------------------------------------------ form <-> data

    private void ShowCurrent()
    {
        if (_model.Current is not { } path) return;
        foreach (var (field, row) in _rows)
            row.Show(MetadataModel.ShowValue(field, _model.Originals[path].Get(field)),
                     MetadataModel.ShowValue(field, _model.Values[path].Get(field)));
    }

    private void OnFieldChanged(string field)
    {
        if (_model.Current is not null) _model.Edit(field, _rows[field].Value);
    }

    private void CopyField(string field)
    {
        if (_model.Current is not { } path) return;
        _model.CopyField(field);
        _rows[field].SetAfter(MetadataModel.ShowValue(field, _model.Originals[path].Get(field)));
    }

    private void ClearField(string field)
    {
        if (_model.Current is null) return;
        _model.ClearField(field);
        _rows[field].SetAfter("");
    }

    // ------------------------------------------------------------ fetching

    private void FillCombo(int selected = 0)
    {
        _fillingCombo = true;
        _combo.Items.Clear();
        foreach (var option in _model.Options) _combo.Items.Add(Logic.OptionLabel(option));
        if (_model.Options.Count > 0) _combo.SelectedIndex = Math.Min(selected, _model.Options.Count - 1);
        _fillingCombo = false;
    }

    private void ShowOptionsForCurrent()
    {
        if (_model.ShowOptionsForCurrent() is { } selected) FillCombo(selected);
    }

    private void ApplyOption(int index)
    {
        if (index < 0 || index >= _model.Options.Count) return;
        var token = ++_selectionToken;
        var selected = _model.Options[index];
        RunQuietly(() => MetadataModel.WithCredits(selected), meta =>
        {
            if (token != _selectionToken) return;
            _model.ApplyOption(index, meta);
            ShowCurrent();
        });
    }

    private void FetchSmart()
    {
        if (_busy) return;
        if (Options.Individual) FetchIndividual();
        else FetchBatch();
    }

    private void FetchBatch()
    {
        var title = MetadataModel.CleanSearchTitle(_title.Text);
        if (title.Length == 0) { Say("Enter a series title first."); return; }
        if (_model.Current is null) { Say("Load some CBZ files first."); return; }
        SetBusy(true, $"Searching for '{title}'...");
        Run("Fetch failed", () => MetadataModel.Search(title), options =>
        {
            if (options.Count == 0) { Info("No matches", $"No metadata found for: {title}"); return; }
            _model.SetBatchOptions(options);
            FillCombo();
            ApplyOption(0);
            Say(MetadataModel.BatchFoundText(options.Count, title));
        });
    }

    private void FetchIndividual()
    {
        if (_model.Current is null) { Error("Fetch", "No CBZ files loaded."); return; }
        if (!Ask("Confirm title extraction", _model.TitlePreview())) return;
        var files = _model.Paths.Select(p => (p, _model.TitleFor(p))).ToList();
        SetBusy(true, "Fetching...");
        Run("Fetch failed", () =>
        {
            MetadataModel.NeedIndex();
            return MetadataModel.SearchEach(files, Dump.GetMetadataFromDump, (i, n, text) => Progress(i, n, text));
        }, result =>
        {
            var lines = _model.ApplyIndividual(result);
            FillFileList();
            ShowCurrent();
            ShowOptionsForCurrent();
            if (result.NoTitle.Count > 0 || result.NoMatch.Count > 0 || result.Found.Count == 0)
                Info(result.Found.Count > 0 ? "Fetch complete" : "No results", string.Join("\n", lines));
            Say(lines.FirstOrDefault(l => l.Length > 0)?.Trim() ?? "");
        });
    }

    /// <summary>Re-fetch for the selected file (and every file that shares its title).</summary>
    private void RefetchCurrent()
    {
        if (_busy || _model.Current is not { } path) return;
        var baseTitle = _model.TitleFor(path);
        var title = _title.Text.Trim();
        if (title.Length == 0) title = baseTitle ?? "";
        if (title.Length == 0) { Say("Enter a series title first."); return; }
        if (!Ask("Re-fetch metadata",
                 $"Re-fetch metadata for\n{Util.BaseName(path)}\n\nTitle: '{title}'?\n\nThis updates ALL files sharing this title.")) return;
        SetBusy(true, $"Searching for '{title}'...");
        Run("Re-fetch failed", () => MetadataModel.Search(title), options =>
        {
            if (options.Count == 0) { Info("No matches", $"No metadata found for: {title}"); return; }
            var count = _model.ApplyRefetch(path, baseTitle, title, options);
            ShowOptionsForCurrent();
            FillFileList();
            ShowCurrent();
            Say($"Updated metadata for {count} file(s) matching '{title}'.");
        });
    }

    private void RefreshFromWebIds()
    {
        if (_busy || _model.Current is null) return;
        var byId = _model.GroupByWebId();
        if (byId.Count == 0) { Info("Refresh", "No Mangabaka links (.org or .dev) found in the loaded files."); return; }
        SetBusy(true, "Refreshing from the dump...");
        var ids = byId.Keys.ToList();
        Run("Refresh failed", () =>
        {
            MetadataModel.NeedIndex();
            return ids.ToDictionary(id => id, id => Dump.GetMetadataFromDumpById(id));
        }, fetched =>
        {
            var (updated, failed) = _model.ApplyRefresh(byId, fetched);
            ShowCurrent();
            ShowOptionsForCurrent();
            if (failed.Count > 0) Warn("Refresh partly done", $"Updated {updated} file(s).\n\nNo dump entry for ID: {string.Join(", ", failed)}");
            else Say($"Refreshed {updated} file(s) across {byId.Count} series from their Web IDs.");
        });
    }

    // ------------------------------------------------------------ series database

    private void SaveCurrentSeries(bool promptAliases)
    {
        if (_model.Current is null) { Error("Save series", "No CBZ files loaded."); return; }
        var batchName = _model.BatchSeriesName();
        if (!Options.Individual && batchName.Length == 0)
        {
            var input = new InputDialog(Owner, "Series name", "Enter the series name:", _title.Text.Trim());
            if (input.ShowDialog() != true || input.Value.Length == 0) return;
            batchName = input.Value;
        }
        var toSave = _model.SeriesToSave(batchName);
        if (toSave.Count == 0) { Warn("Save series", "No valid series names found to save."); return; }

        int saved = 0, failed = 0;
        var db = SeriesDatabase.Shared;
        foreach (var (name, meta) in toSave)
        {
            try
            {
                if (!db.SaveSeriesMetadata(name, Logic.SeriesTemplate(meta))) { failed++; continue; }
                saved++;
                if (!promptAliases) continue;
                var dialog = new AliasEditorDialog(Owner, name, db.LoadSeriesAliases(name));
                if (dialog.ShowDialog() == true && dialog.Result is not null && !db.SaveSeriesAliases(name, dialog.Result))
                    Error("Save series", $"Could not update the aliases for '{name}'.");
            }
            catch (Exception e)
            {
                Log.Error($"Error saving series '{name}': {e.Message}");
                failed++;
            }
        }
        if (saved > 0)
            Say(toSave.Count == 1 ? $"Saved '{toSave[0].Name}' to the series database." : $"Saved {saved} series to the database.");
        if (failed > 0) Warn("Save series", $"Failed to save {failed} series. See cbz_metadata.log.");
    }

    private void LoadSeries()
    {
        var db = SeriesDatabase.Shared;
        var dialog = new SeriesManagerDialog(Owner, db);
        if (dialog.ShowDialog() != true) return;
        if (dialog.MatchMode)
        {
            if (dialog.ToAll) MatchAll();
            else MatchCurrent();
            return;
        }
        var name = dialog.Selected;
        var meta = name is null ? null : db.LoadSeriesMetadata(name);
        if (meta is null) { Error("Load series", $"Could not load the metadata for '{name}'."); return; }
        if (_model.Current is not { } current) { Warn("Load series", "Load some CBZ files first, then apply the series."); return; }
        _model.ApplySaved(meta, dialog.ToAll);
        ShowCurrent();
        Say($"Loaded '{name}' into {(dialog.ToAll ? $"all {_model.Paths.Count} files" : $"'{Util.BaseName(current)}'")}.");
    }

    private void MatchCurrent()
    {
        if (_model.Current is not { } path) { Warn("Match", "No file selected."); return; }
        StartMatch(new[] { path }, single: true);
    }

    private void MatchAll()
    {
        if (_model.Current is null) { Warn("Match", "No CBZ files loaded."); return; }
        StartMatch(_model.Paths, single: false);
    }

    private void StartMatch(IEnumerable<string> paths, bool single)
    {
        if (_busy) return;
        var db = SeriesDatabase.Shared;
        if (db.GetAllSeriesWithAliases().Count == 0) { Warn("Match", "There are no saved series yet."); return; }
        var files = paths.Select(p => (p, _model.TitleFor(p))).ToList();
        SetBusy(true, "Matching against saved series...");
        Run("Match failed", () => MetadataModel.Match(db, files), rows =>
        {
            var (lines, matched) = _model.ApplyMatches(rows);
            ShowCurrent();
            if (single) Info(matched > 0 ? "Match found" : "No match", lines[0]);
            else new TextDialog(Owner, "Match results", string.Join("\n", lines), $"{matched}/{rows.Count} files matched").ShowDialog();
            Say($"Matched {matched}/{rows.Count} file(s).");
        });
    }

    // ------------------------------------------------------------ filling fields

    /// <summary>Volume, chapter and title from the file names, then count pages, then save the series.</summary>
    private void DoAll()
    {
        if (_busy || _model.Current is null) return;
        var (volumes, chapters, titles) = _model.FillFromNames();
        ShowCurrent();
        Say($"Filled volume ({volumes}), chapter ({chapters}) and title ({titles}); counting pages...");
        CountPages(() => SaveCurrentSeries(false));
    }

    private void CountPages(Action then)
    {
        var paths = _model.Paths.ToList();
        SetBusy(true, "Counting pages...");
        Run("Page count failed", () =>
        {
            var counts = new Dictionary<string, string>();
            var failed = new List<string>();
            for (var i = 0; i < paths.Count; i++)
            {
                var name = Util.BaseName(paths[i]);
                Progress(i, paths.Count, $"Counting pages: {name} ({i + 1}/{paths.Count})");
                var n = ComicInfo.CountPagesInCbz(paths[i]);            // 0 when the file can't be read
                if (n > 0) counts[paths[i]] = n.ToString();
                else failed.Add(name);
            }
            return (counts, failed);
        }, r =>
        {
            _model.SetPageCounts(r.counts);
            ShowCurrent();
            if (r.failed.Count > 0)
                Info("Page count", $"Counted {r.counts.Count}/{paths.Count} files.\n\nNo pages could be counted in {r.failed.Count}:\n"
                     + string.Join("\n", r.failed.Take(5)) + (r.failed.Count > 5 ? $"\n... and {r.failed.Count - 5} more" : ""));
            Say($"Counted pages for {r.counts.Count} file(s).");
            then();
        });
    }

    // ------------------------------------------------------------ writing ComicInfo.xml

    private void InsertMetadata()
    {
        if (_busy || _model.Current is null) return;
        if (!_skipConfirm)
        {
            if (!Ask("Insert metadata", $"Write ComicInfo.xml into {_model.Paths.Count} CBZ file(s)?\n\n'Undo last write' restores "
                     + "the previous ComicInfo.xml afterwards.\nYes also skips this question for the rest of this session.")) return;
            _skipConfirm = true;
        }
        var prepared = _model.PrepareWrite();
        var workers = Options.Workers;
        ComicInfo.ClearUndoLog();
        SetBusy(true, "Starting...", cancellable: true);
        var token = _cancel.Token;
        Run("Insert failed", () => MetadataModel.WriteAll(prepared, workers, token, (i, n, text) => Progress(i, n, text)), r =>
        {
            if (r.Cancelled) Info("Cancelled", $"Cancelled. {r.Ok} file(s) were written before that.");
            else if (r.Errors.Count > 5)
                new TextDialog(Owner, "Insert results", string.Join("\n", r.Errors), $"{r.Ok}/{r.Total} written, {r.Errors.Count} errors").ShowDialog();
            else if (r.Errors.Count > 0) Warn("Partly done", $"{r.Ok}/{r.Total} written.\n\nErrors:\n{string.Join("\n", r.Errors)}");
            Say(r.Errors.Count == 0 ? $"Wrote ComicInfo.xml into {r.Ok}/{r.Total} file(s)."
                                    : $"Wrote {r.Ok}/{r.Total} file(s), {r.Errors.Count} with errors.");
        });
    }

    // ------------------------------------------------------------ import / undo

    private void ImportComicInfo()
    {
        if (_model.Current is null) { Error("Import", "Load some CBZ files first."); return; }
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a ComicInfo.xml", Filter = "XML files (*.xml)|*.xml", InitialDirectory = StartFolder(),
        };
        if (picker.ShowDialog(Owner) != true) return;

        string xml;
        try
        {
            // checked before the question, so a wrong file is reported right away
            using (var check = File.OpenRead(picker.FileName)) MetadataModel.ImportXml(check, false);
            var choice = new ChoiceDialog(Owner, "Import",
                $"Apply it to {_model.Paths.Count} file(s).\n\nAlso copy Title, Number and Volume?\n"
                + "Copying gives every file the same ones; keeping leaves each file's own.",
                1, "Copy them too", "Keep each file's own");
            if (choice.ShowDialog() != true) return;
            using var source = File.OpenRead(picker.FileName);
            xml = MetadataModel.ImportXml(source, copyFileFields: choice.Choice == 0);
        }
        catch (Exception e)
        {
            Error("Import", e.Message);
            return;
        }
        ComicInfo.ClearUndoLog();
        RunBatch("Import ComicInfo", _model.Paths.ToList(), path => ComicInfo.InsertComicInfoIntoCbz(path, xml));
    }

    private void UndoLastWrite()
    {
        var log = MetadataModel.LoadUndoLog();
        if (log.Count == 0) { Info("Undo", "Nothing to undo."); return; }
        if (!Ask("Undo", $"Restore the previous ComicInfo.xml in {log.Count} file(s)?")) return;
        RunBatch("Undo", log.Keys.ToList(), path => MetadataModel.Restore(path, log[path]));
    }

    private void RunBatch(string label, List<string> paths, Action<string> action)
    {
        SetBusy(true, $"{label}...");
        Run(label, () => MetadataModel.RunEach(label, paths, action, (i, n, text) => Progress(i, n, text)), errors =>
        {
            if (_model.Paths.Count > 0) ShowFiles(_model.Paths.ToList());      // re-read what is now inside the files
            var done = paths.Count - errors.Count;
            var text = $"{done}/{paths.Count} file(s) done.";
            if (errors.Count > 0) text += "\n\n" + string.Join("\n", errors.Take(8));
            Info(label, text);
            Say($"{label}: {done}/{paths.Count} file(s).");
        });
    }

    // ------------------------------------------------------------ settings

    private void OpenSettings()
    {
        var dialog = new SettingsDialog(Owner, Options, canUpdate: !_indexing);
        if (dialog.ShowDialog() != true) return;
        Options.Backup = dialog.Backup;
        Options.Threads = dialog.Threads;
        ComicInfo.BackupBeforeWrite = Options.Backup;
        if (dialog.UseFolderName != Options.UseFolderName)
        {
            Options.UseFolderName = dialog.UseFolderName;
            FolderModeChanged();
        }
        Owner.Persist();
        if (dialog.UpdateDump) UpdateDump();
    }

    /// <summary>Series titles come from folder names now (or file names): refresh what is on screen.</summary>
    private void FolderModeChanged()
    {
        if (_model.Current is null) return;
        _model.ForgetMatches();
        FillFileList();
        ShowTitleOfCurrent();
        ShowCurrent();
    }
}
