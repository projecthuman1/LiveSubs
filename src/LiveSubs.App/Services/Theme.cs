using System.Windows;

namespace LiveSubs.App.Services;

/// <summary>The Windows 11 look. Set per window, never on Application: there it would also restyle the subtitles.</summary>
public static class Theme
{
    /// <summary>Follows Windows. LIVESUBS_THEME (Light or Dark) overrides it, for looking at both while developing.</summary>
    public static ThemeMode Mode { get; } = Environment.GetEnvironmentVariable("LIVESUBS_THEME") switch
    {
        "Light" => ThemeMode.Light,
        "Dark" => ThemeMode.Dark,
        _ => ThemeMode.System,
    };
}
