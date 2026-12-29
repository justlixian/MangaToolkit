using System.Text.Json.Nodes;
using System.Windows.Controls;

namespace MangaToolkit;

/// <summary>
/// One screen of the main window: a Rename, Find Missing, Covers, Editor or Metadata page. It gets the main
/// window (for the shared folder and counts) and the loaded config, saves its own settings through
/// <see cref="PageSettings"/>, and cleans up in <see cref="Shutdown"/>.
/// </summary>
public abstract class PageBase : UserControl
{
    protected PageBase(MainWindow owner, JsonObject cfg)
    {
        Owner = owner;
        Cfg = cfg;
    }

    protected MainWindow Owner { get; }
    protected JsonObject Cfg { get; }

    /// <summary>This page's entries for config.json.</summary>
    public virtual JsonObject PageSettings() => new();

    /// <summary>The theme changed: redraw anything painted by hand.</summary>
    public virtual void OnTheme() { }

    /// <summary>The window is closing: stop workers.</summary>
    public virtual void Shutdown() { }
}
