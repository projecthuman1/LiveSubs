namespace LiveSubs.Core;

/// <summary>LIVESUBS_DATA and LIVESUBS_MODELS override the folders (used for development and tests).</summary>
public static class AppPaths
{
    public static string Data { get; } = Environment.GetEnvironmentVariable("LIVESUBS_DATA")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiveSubs");
    public static string SettingsFile => Path.Combine(Data, "settings.json");
    public static string HistoryFile => Path.Combine(Data, "history.db");
    public static string LogFile => Path.Combine(Data, "log.txt");
    public static string Updates => Path.Combine(Data, "updates");
    public static string Models(AppSettings s) => Environment.GetEnvironmentVariable("LIVESUBS_MODELS")
        ?? s.ModelFolder ?? Path.Combine(Data, "models");
}
