using System.ComponentModel;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MangaToolkit.CbzMeta;
using MangaToolkit.Editor;
using MangaToolkit.Tabs;
using MangaToolkit.Ui;

namespace MangaToolkit;

// The main window (was app.py): one top line (title, screen drop-down, shared parent folder, settings) and the
// selected screen filling everything below it.
//
//   Rename & Merge  rename .cbz files to "Chapter N.cbz" and merge split chapters
//   Find Missing    report chapter numbers missing from each series
//   Covers          download missing MangaDex covers into each manga's Covers folder
//   Editor          flip through .cbz files, delete / edit / reorder pages, save back
//   Metadata        fetch series info and write ComicInfo.xml into .cbz files
//
// Every screen reads the one shared parent folder. Settings (and the editor's grid size, sidebar state, ...) are
// saved in config.json next to the exe.
public partial class MainWindow : Window
{
    public static readonly string[] PageNames = { "Rename & Merge", "Find Missing", "Covers", "Editor", "Metadata" };
    public const int PageRename = 0, PageMissing = 1, PageCovers = 2, PageEditor = 3, PageMetadata = 4;

    private JsonObject _cfg;
    private readonly List<PageBase> _pages;
    private string _normalGeo = "";
    private bool _closing;
    private bool _cleanedUp;
    private bool _navBusy;                                          // true while the drop-down is being changed by code

    public MainWindow()
    {
        InitializeComponent();
        Title = $"Manga Toolkit {AppVersion.Current}";
        _cfg = Settings.LoadConfig();

        if (Theme.Native) FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        UiMode = Str("uiMode") == "native" ? "native" : "classic";
        SettingsHost.Content = new MtButton("Settings", "text", icon: "gear",
                                            command: () => new AppSettingsDialog(this).ShowDialog());
        BrowseHost.Content = new MtButton("Browse", "outlined", command: Browse);
        AboutHost.Content = new MtButton("About", "text", command: () => new AboutDialog(this).ShowDialog());
        var folder = Str("folder") ?? Str("root") ?? Settings.DefaultRoot;
        Folder.Text = folder.Length > 0 ? folder : Settings.DefaultRoot;
        Folder.TextChanged += (_, _) => FolderChanged?.Invoke();

        Rename = new RenamePage(this, _cfg);
        Missing = new MissingPage(this, _cfg);
        Covers = new CoversPage(this, _cfg);
        Editor = new EditorPage(this, _cfg);
        Metadata = new MetadataPage(this, _cfg);
        _pages = new List<PageBase> { Rename, Missing, Covers, Editor, Metadata };
        foreach (var page in _pages)
        {
            page.Visibility = Visibility.Collapsed;
            PageHost.Children.Add(page);
        }

        foreach (var name in PageNames) Nav.Items.Add(name);
        Nav.SelectionChanged += (_, _) =>
        {
            if (!_navBusy && Nav.SelectedIndex >= 0) ShowPage(Nav.SelectedIndex);
        };
        var tab = _cfg["tab"] is JsonValue v && v.TryGetValue<int>(out var t) && t >= 0 && t < PageNames.Length ? t : 0;
        Nav.SelectedIndex = tab;
        ShowPage(tab);

        RestoreWindow();
        SourceInitialized += (_, _) => Widgets.SetTitleBar(this, Theme.Current == "dark");
    }

    /// <summary>Raised whenever the shared parent folder text changes.</summary>
    public event Action? FolderChanged;

    /// <summary>The chosen UI mode, "classic" or "native". A change takes effect at the next start.</summary>
    public string UiMode { get; private set; }

    /// <summary>Set by <see cref="Restart"/>; the app starts itself again once this window has closed.</summary>
    public bool RestartRequested { get; private set; }

    public RenamePage Rename { get; }
    public MissingPage Missing { get; }
    public CoversPage Covers { get; }
    public EditorPage Editor { get; }
    public MetadataPage Metadata { get; }

    private string? Str(string key) => _cfg[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;

    // ------------------------------------------------------------ pages

    private void ShowPage(int index)
    {
        for (var i = 0; i < _pages.Count; i++)
            _pages[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        if (index == PageEditor) Editor.Focus();                    // editor shortcuts only work while it has focus
    }

    // ------------------------------------------------------------ theme

    public void SetUiMode(string mode)
    {
        UiMode = mode;
        Persist();
    }

    public void Restart()
    {
        RestartRequested = true;
        Close();
    }

    public void ApplyTheme(string name)
    {
        Theme.Set(name);                                            // ThemeResources re-fills the brushes on this
        if (Theme.Native) App.ApplyNativeTheme();
        Widgets.RefreshIcons();
        foreach (var page in _pages) page.OnTheme();
        Widgets.SetTitleBar(this, name == "dark");
        Persist();
    }

    // ------------------------------------------------------------ window state

    private void RestoreWindow()
    {
        var screen = new WindowGeometry.Bounds((int)SystemParameters.VirtualScreenLeft, (int)SystemParameters.VirtualScreenTop,
                                               (int)SystemParameters.VirtualScreenWidth, (int)SystemParameters.VirtualScreenHeight);
        var b = WindowGeometry.Restore(Str("geometry"), screen);
        Left = b.X;
        Top = b.Y;
        Width = b.Width;
        Height = b.Height;
        _normalGeo = WindowGeometry.Format(b);
        if (_cfg["zoomed"] is JsonValue z && z.TryGetValue<bool>(out var zoomed) && zoomed)
            WindowState = WindowState.Maximized;
    }

    private void RememberGeometry()
    {
        if (WindowState == WindowState.Normal)
            _normalGeo = WindowGeometry.Format(new WindowGeometry.Bounds((int)Left, (int)Top, (int)Width, (int)Height));
    }

    // ------------------------------------------------------------ shared folder

    /// <summary>The shared parent folder, without surrounding spaces or quotes.</summary>
    public string FolderValue() => Folder.Text.Trim().Trim('"').Trim('\'');

    /// <summary>Set the shared parent folder (the editor does this when the user picks one).</summary>
    public void SetFolder(string folder) => Folder.Text = folder;

    private void Browse()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Select the parent folder", InitialDirectory = FolderValue() };
        if (dialog.ShowDialog(this) == true) Folder.Text = Path.GetFullPath(dialog.FolderName);
    }

    /// <summary>Show how many series are missing chapters in the drop-down: "Find Missing  (3)".</summary>
    public void SetMissingCount(int count)
    {
        var selected = Nav.SelectedIndex;
        _navBusy = true;                                            // replacing an item would otherwise look like a switch
        try
        {
            Nav.Items[PageMissing] = count > 0 ? $"Find Missing  ({count})" : "Find Missing";
            Nav.SelectedIndex = selected;
        }
        finally
        {
            _navBusy = false;
        }
    }

    // ------------------------------------------------------------ saving / closing

    /// <summary>Write config.json: this window's settings plus each page's.</summary>
    public void Persist()
    {
        RememberGeometry();
        var data = (JsonObject)_cfg.DeepClone();
        data.Remove("root");                                        // old Cover Sync key, replaced by "folder"
        data["folder"] = FolderValue();
        data["tab"] = Nav.SelectedIndex;
        data["theme"] = Theme.Current;
        data["uiMode"] = UiMode;
        data["geometry"] = _normalGeo;
        data["zoomed"] = WindowState == WindowState.Maximized;
        foreach (var page in _pages)
            foreach (var (key, value) in page.PageSettings())
                data[key] = value?.DeepClone();
        _cfg = data;
        Settings.SaveConfig(data);
    }

    public void NotifyError(string message) => Editor.NotifyError(message);

    protected override void OnClosing(CancelEventArgs e)
    {
        if (Rename.Running && !_closing)                            // let the worker roll back a merge first
        {
            _closing = true;
            Rename.Closing = true;
            Rename.Cancel();
            e.Cancel = true;
            return;
        }
        if (!_cleanedUp)
        {
            _cleanedUp = true;
            foreach (var page in _pages) page.Shutdown();
            Persist();
        }
        base.OnClosing(e);
    }

    /// <summary>Called by the Rename page when a cancelled run has finished rolling back, to close for real.</summary>
    public void FinishClose()
    {
        _closing = true;
        Close();
    }
}
