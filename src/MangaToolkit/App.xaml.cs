using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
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
        var native = cfg["uiMode"] is JsonValue m && m.TryGetValue<string>(out var mode) && mode == "native";
        if (native) Theme.UseNative(Hex(SystemColors.AccentColorDark1), Hex(SystemColors.AccentColorLight2));
        Theme.Set(saved is not null && Theme.Themes.ContainsKey(saved) ? saved : Theme.SystemTheme());
        ThemeResources.Apply();
        if (native) ApplyNativeTheme();                             // before Native.xaml, which builds on it
        var look = native ? "Themes/Native.xaml" : "Themes/Classic.xaml";
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(look, UriKind.Relative) });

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
        window.Closed += (_, _) =>
        {
            if (window.RestartRequested && Environment.ProcessPath is { } exe) Process.Start(exe);
        };
        window.Show();
    }

    /// <summary>Put the stock Fluent controls in light or dark, to match <see cref="Theme.Current"/>.</summary>
    public static void ApplyNativeTheme() =>
        Current.ThemeMode = Theme.Current == "dark" ? ThemeMode.Dark : ThemeMode.Light;

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
}
