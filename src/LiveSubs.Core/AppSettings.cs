namespace LiveSubs.Core;

public enum SubtitleLook { YouTube, Movie }
public enum SubtitlePace { Fast, Steady }
public enum SpeechChoice { Auto, Parakeet, Whisper }
public enum TranslateChoice { Auto, GraphicsCard, Processor }

/// <summary>Saved as JSON. Unknown or broken values fall back to these defaults.</summary>
public sealed class AppSettings
{
    // Languages: two-letter codes. "auto" is allowed for From only.
    public string From { get; set; } = "de";
    public string To { get; set; } = "en";

    // Sound
    public AudioSourceKind SourceKind { get; set; } = AudioSourceKind.AllSound;
    public string? SourceTarget { get; set; }

    // Subtitles
    public bool ShowOriginal { get; set; } = true;
    public bool Locked { get; set; }
    public bool OverlayVisible { get; set; } = true;
    public SubtitleLook Look { get; set; } = SubtitleLook.YouTube;
    public SubtitlePace Pace { get; set; } = SubtitlePace.Fast;
    public double SizePercent { get; set; } = 4.5;      // translation text height, % of monitor height (2.5-9)
    public double WidthPercent { get; set; } = 68;      // max text width, % of monitor width (30-95)
    public double BoxOpacity { get; set; } = 0.75;      // YouTube look
    public string FontFamily { get; set; } = "Segoe UI";
    public string TextColor { get; set; } = "#FFFFFF";
    public string OriginalColor { get; set; } = "#D0D0D0";
    public bool SpeakerColors { get; set; } = true;     // everybody who speaks gets a colour, the first one TextColor
    public bool SmoothText { get; set; } = true;        // words fade and lines glide instead of jumping
    public bool HideFromRecordings { get; set; }

    // Position: monitor name plus fractions of that monitor, so it survives resolution changes.
    public string? OverlayMonitor { get; set; }
    public double OverlayCenterX { get; set; } = 0.5;
    public double OverlayBottom { get; set; } = 0.92;

    // Hotkeys, e.g. "Ctrl+Shift+F9". Empty = off.
    public string HotkeyLock { get; set; } = "Ctrl+Shift+F9";
    public string HotkeyShowHide { get; set; } = "Ctrl+Shift+F10";
    public string HotkeyStartStop { get; set; } = "Ctrl+Shift+F11";

    // Engines
    public SpeechChoice Speech { get; set; } = SpeechChoice.Auto;
    public TranslateChoice Translate { get; set; } = TranslateChoice.Auto;
    public string? ModelFolder { get; set; }            // null = default folder

    // History and app
    public bool SaveHistory { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool LookForUpdates { get; set; } = true;
    public bool SetupDone { get; set; }
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }

    public AudioSourceSpec Source => new(SourceKind, SourceTarget);
}
