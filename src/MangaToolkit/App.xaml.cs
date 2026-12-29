using System.Text.Json.Nodes;
using System.Windows;
using MangaToolkit.Ui;

namespace MangaToolkit;

/// <summary>Entry point (was main.py): load the config, pick the theme, open the main window.</summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var cfg = Settings.LoadConfig();
        var saved = cfg["theme"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        Theme.Set(saved is not null && Theme.Themes.ContainsKey(saved) ? saved : Theme.SystemTheme());
        ThemeResources.Apply();

        // Anything unexpected is written to error.log and the app keeps running, like the original excepthook.
        DispatcherUnhandledException += (_, args) =>
        {
            Settings.LogError(args.Exception.ToString());
            (MainWindow as global::MangaToolkit.MainWindow)?.NotifyError("Something went wrong. Details were saved to error.log");
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Settings.LogError(args.ExceptionObject.ToString() ?? "");
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Settings.LogError(args.Exception.ToString());
            args.SetObserved();
        };

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }
}
