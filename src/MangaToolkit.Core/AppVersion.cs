using System.Reflection;

namespace MangaToolkit;

/// <summary>The app version (was version.py). The number itself lives in Directory.Build.props.</summary>
public static class AppVersion
{
    public static string Current { get; } = Read();

    private static string Read()
    {
        var asm = typeof(AppVersion).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                   ?? asm.GetName().Version?.ToString(3)
                   ?? "0.0.0";
        var plus = info.IndexOf('+');                       // drop any "+commit" build metadata
        return plus >= 0 ? info[..plus] : info;
    }
}
