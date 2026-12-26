using System.Globalization;
using System.Windows.Media;
using LiveSubs.Core;

namespace LiveSubs.App.Overlay;

/// <summary>How the subtitles look, in WPF units. All distances grow with the text size.</summary>
public sealed record SubtitleStyle(
    SubtitleLook Look, double FontSize, string FontFamily, Color TextColor, Color OriginalColor, double BoxOpacity,
    bool ShowOriginal, string From, string To, bool SpeakerColors = true)
{
    public const double OriginalScale = 0.72;
    public const int TranslationLines = 2, EarlierLines = 2;

    // Letters in these scripts stack marks above or below the line and would touch the edge of the box.
    private static readonly HashSet<string> TallScripts =
        ["th", "lo", "km", "my", "bo", "hi", "mr", "ne", "bn", "as", "ta", "te", "kn", "ml", "gu", "pa", "si", "ar", "fa", "ur", "ps", "sd"];

    public double PadX => FontSize * (Look == SubtitleLook.YouTube ? 0.32 : 0.15);

    public double SizeOf(bool original) => original ? FontSize * OriginalScale : FontSize;

    public Color ColorOf(bool original, int speaker) => !SpeakerColors ? (original ? OriginalColor : TextColor)
        : original ? new SpeakerColours(TextColor, OriginalColor).OfOriginal(speaker) : new SpeakerColours(TextColor, OriginalColor).OfTranslation(speaker);

    /// <summary>Fixed per language, so a line never changes height while it grows.</summary>
    public double LineHeight(bool original) =>
        SizeOf(original) * ((Look == SubtitleLook.YouTube ? 1.36 : 1.24) + (IsTall(original) ? 0.3 : 0));

    /// <summary>From the top of the line to the foot of the letters.</summary>
    public double Baseline(bool original) =>
        SizeOf(original) * ((Look == SubtitleLook.YouTube ? 1.0 : 0.96) + (IsTall(original) ? 0.14 : 0));

    /// <summary>The live sentence. Earlier ones go above it, in their own room.</summary>
    public double MaxHeight => LineHeight(false) * TranslationLines + (ShowOriginal ? LineHeight(true) : 0);
    public double EarlierGap => FontSize * 0.22;
    public double EarlierHeight => LineHeight(false) * EarlierLines + EarlierGap;

    private bool IsTall(bool original) => TallScripts.Contains(original ? From : To);

    /// <summary>Picks the right letter shapes where languages share characters (Chinese and Japanese).</summary>
    public CultureInfo Culture(bool original)
    {
        try { return CultureInfo.GetCultureInfo(original ? From : To); }
        catch (CultureNotFoundException) { return CultureInfo.InvariantCulture; }   // "auto"
    }

    public static SubtitleStyle Create(AppSettings s, double fontSize) => new(
        s.Look, fontSize, s.FontFamily, ColoursOf(s).Translation, ColoursOf(s).Original,
        Math.Clamp(s.BoxOpacity, 0, 1), s.ShowOriginal, s.From, s.To, s.SpeakerColors);

    public static SpeakerColours ColoursOf(AppSettings s) => new(Parse(s.TextColor, Colors.White), Parse(s.OriginalColor, Color.FromRgb(0xD0, 0xD0, 0xD0)));

    private static Color Parse(string? text, Color fallback)
    {
        try { return text is null ? fallback : (Color)ColorConverter.ConvertFromString(text); }
        catch (FormatException) { return fallback; }
    }
}
