using System.Globalization;

namespace LiveSubs.App.ViewModels;

/// <summary>Numbers and dates in English like the rest of the app, whatever language Windows uses.</summary>
public static class Words
{
    public static CultureInfo English { get; } = CultureInfo.GetCultureInfo("en-GB");

    /// <summary>"1.3 GB", "25 MB". Counted in thousands, as download pages do.</summary>
    public static string Size(long bytes) => bytes >= 1_000_000_000
        ? (bytes / 1e9).ToString("0.0", English) + " GB"
        : Math.Max(1, Math.Round(bytes / 1e6)).ToString("0", English) + " MB";

    public static string TimeLeft(double seconds) => seconds switch
    {
        < 60 => "less than a minute left",
        < 90 => "about 1 minute left",
        < 5400 => $"about {Math.Round(seconds / 60):0} minutes left",
        _ => $"about {Math.Round(seconds / 3600):0} hours left",
    };
}
