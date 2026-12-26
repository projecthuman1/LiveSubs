using CommunityToolkit.Mvvm.ComponentModel;
using LiveSubs.App.Controls;
using LiveSubs.App.Hotkeys;
using LiveSubs.App.Services;
using LiveSubs.Core;
using LiveSubs.Engines.Models;

namespace LiveSubs.App.ViewModels;

public sealed record ColourChoice(string Hex, string Name)
{
    /// <summary>What a screen reader says.</summary>
    public override string ToString() => Name;
}

/// <summary>Every change takes effect at once; there is no OK button.</summary>
public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly Shell _shell;
    [ObservableProperty] private IReadOnlyList<PickerItem> _fonts;
    [ObservableProperty] private string _translateDetails = "Automatic uses the graphics card if it is good enough.";

    public SettingsViewModel(Shell shell)
    {
        _shell = shell;
        _fonts = [new(shell.Settings.FontFamily, shell.Settings.FontFamily)];
        shell.SettingsChanged += Refresh;
        _ = LoadAsync();
    }

    public void Dispose() => _shell.SettingsChanged -= Refresh;

    /// <summary>Fonts that only hold pictures.</summary>
    private static readonly string[] NoLetters = ["Icons", "MDL2", "Wingdings", "Webdings", "Symbol", "Emoji", "Marlett"];

    private void Refresh() => OnPropertyChanged(string.Empty);

    /// <summary>Things that take a moment to find out.</summary>
    private async Task LoadAsync()
    {
        try
        {
            var chosen = S.FontFamily;
            Fonts = await Task.Run(() => (IReadOnlyList<PickerItem>)[.. System.Windows.Media.Fonts.SystemFontFamilies.Select(f => f.Source)
                .Where(f => !NoLetters.Any(n => f.Contains(n, StringComparison.OrdinalIgnoreCase))).Append(chosen)
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Select(f => new PickerItem(f, f))]);
            TranslateDetails = await Task.Run(() => _shell.Parts.HasGpu)
                ? "The graphics card gives the best translation, and this PC has a good one."
                : "No graphics card that is good enough was found, so the processor does it.";
        }
        catch (Exception e) { Log.Error("Could not look up fonts or graphics card", e); }
    }

    private AppSettings S => _shell.Settings;

    // ---------- Subtitles ----------

    public bool IsYouTube { get => S.Look == SubtitleLook.YouTube; set { if (value) Look(S.Look, SubtitleLook.YouTube, s => s.Look = SubtitleLook.YouTube); } }
    public bool IsMovie { get => S.Look == SubtitleLook.Movie; set { if (value) Look(S.Look, SubtitleLook.Movie, s => s.Look = SubtitleLook.Movie); } }
    public double Size { get => S.SizePercent; set => Look(S.SizePercent, Math.Round(value, 2), s => s.SizePercent = Math.Round(value, 2)); }
    public double Width { get => S.WidthPercent; set => Look(S.WidthPercent, Math.Round(value), s => s.WidthPercent = Math.Round(value)); }
    public double Box { get => S.BoxOpacity * 100; set => Look(Math.Round(S.BoxOpacity * 100), Math.Round(value), s => s.BoxOpacity = Math.Round(value) / 100); }
    public string Font { get => S.FontFamily; set { if (value is not null) Look(S.FontFamily, value, s => s.FontFamily = value); } }
    public string TextColour { get => S.TextColor; set { if (value is not null) Look(S.TextColor, value, s => s.TextColor = value); } }
    public string OriginalColour { get => S.OriginalColor; set { if (value is not null) Look(S.OriginalColor, value, s => s.OriginalColor = value); } }
    public bool SpeakerColours { get => S.SpeakerColors; set => Look(S.SpeakerColors, value, s => s.SpeakerColors = value); }
    public bool SmoothText { get => S.SmoothText; set => Look(S.SmoothText, value, s => s.SmoothText = value); }
    public bool HideFromRecordings { get => S.HideFromRecordings; set => Change(S.HideFromRecordings, value, s => s.HideFromRecordings = value); }

    /// <summary>100 % is the size it comes with, which says more than a share of the screen.</summary>
    public string SizeText => $"{Math.Round(S.SizePercent / 4.5 * 100):0} %";
    public string WidthText => $"{S.WidthPercent:0} %";
    public string BoxText => $"{S.BoxOpacity * 100:0} %";

    public IReadOnlyList<ColourChoice> TextColours => Colours(S.TextColor);
    public IReadOnlyList<ColourChoice> OriginalColours => Colours(S.OriginalColor);

    private static readonly ColourChoice[] Usual =
        [new("#FFFFFF", "White"), new("#D0D0D0", "Light grey"), new("#FFE066", "Yellow"), new("#8CE99A", "Green"), new("#7FD6FF", "Light blue"), new("#FFB3C7", "Pink")];

    /// <summary>A colour typed into the settings file stays visible as a choice.</summary>
    private static IReadOnlyList<ColourChoice> Colours(string chosen) =>
        Usual.Any(c => c.Hex.Equals(chosen, StringComparison.OrdinalIgnoreCase)) ? Usual : [.. Usual, new(chosen, "Your own")];

    public IReadOnlyList<PickerItem> Paces { get; } =
    [
        new(nameof(SubtitlePace.Fast), "Fast", "Shows words early. The end of a line may still change"),
        new(nameof(SubtitlePace.Steady), "Steady", "Waits a little longer and changes less"),
    ];
    public string Pace { get => S.Pace.ToString(); set => Change(Pace, value, s => s.Pace = Enum.Parse<SubtitlePace>(value)); }

    public void ResetPlace()
    {
        _shell.Overlay.ResetPosition();
        _shell.Overlay.ShowSample();
    }

    // ---------- Shortcuts ----------

    public string LockKeys { get => S.HotkeyLock; set => Keys(S.HotkeyLock, value, s => s.HotkeyLock = value); }
    public string ShowKeys { get => S.HotkeyShowHide; set => Keys(S.HotkeyShowHide, value, s => s.HotkeyShowHide = value); }
    public string StartKeys { get => S.HotkeyStartStop; set => Keys(S.HotkeyStartStop, value, s => s.HotkeyStartStop = value); }
    public string LockKeysProblem => ProblemOf(HotkeyAction.Lock);
    public string ShowKeysProblem => ProblemOf(HotkeyAction.ShowHide);
    public string StartKeysProblem => ProblemOf(HotkeyAction.StartStop);

    private string ProblemOf(HotkeyAction action) => _shell.StateOf(action) switch
    {
        HotkeyState.Taken => "Already in use. Choose other keys.",
        HotkeyState.NotValid => "These keys do not work. Choose others.",
        _ => "",
    };

    /// <summary>The keys start to work when the box is done recording.</summary>
    public void RecordKeys(bool recording)
    {
        if (recording) _shell.PauseHotkeys();
        else _shell.ApplyHotkeys();
    }

    private void Keys(string old, string value, Action<AppSettings> change)
    {
        if (old != value) _shell.Change(change);
    }

    // ---------- Translation and files ----------

    public IReadOnlyList<PickerItem> TranslateChoices { get; } =
    [
        new(nameof(TranslateChoice.Auto), "Automatic", "The best this PC can do"),
        new(nameof(TranslateChoice.GraphicsCard), "Graphics card", "Best translation"),
        new(nameof(TranslateChoice.Processor), "Processor", "Simpler translation, leaves the graphics card free for games"),
    ];
    public string Translate { get => S.Translate.ToString(); set => Change(Translate, value, s => s.Translate = Enum.Parse<TranslateChoice>(value)); }

    public IReadOnlyList<PickerItem> SpeechChoices { get; } =
    [
        new(nameof(SpeechChoice.Auto), "Automatic", "The best one for the language"),
        new(nameof(SpeechChoice.Parakeet), "European", "Fast and exact, 25 languages. Others still use Worldwide"),
        new(nameof(SpeechChoice.Whisper), "Worldwide", "100 languages, needs more of the PC"),
    ];
    public string Speech { get => S.Speech.ToString(); set => Change(Speech, value, s => s.Speech = Enum.Parse<SpeechChoice>(value)); }

    public string ModelFolder => AppPaths.Models(S);
    /// <summary>What would be downloaded once more after a change to this folder, because it is only in the old one.</summary>
    public long BytesLeftBehind(string folder)
    {
        var (old, other) = (_shell.Parts.Store(ModelFolder), _shell.Parts.Store(folder));
        return new[] { ModelCatalog.ParakeetUltra, ModelCatalog.WhisperTurbo, ModelCatalog.HyMt3 }
            .Where(p => old.IsInstalled(p) && !other.IsInstalled(p) && !SetupFile.IsIn(other, p)).Sum(p => p.Bytes);
    }
    public void SetModelFolder(string folder) => Change(S.ModelFolder, folder, s => s.ModelFolder = folder);

    public bool SaveHistory { get => S.SaveHistory; set => Change(S.SaveHistory, value, s => s.SaveHistory = value); }
    public bool CloseToTray { get => S.CloseToTray; set => Change(S.CloseToTray, value, s => s.CloseToTray = value); }

    public UpdateViewModel Updates => _shell.Updates;
    public bool LookForUpdates { get => S.LookForUpdates; set => Change(S.LookForUpdates, value, s => s.LookForUpdates = value); }

    public string Version => "Version " + typeof(SettingsViewModel).Assembly.GetName().Version?.ToString(3);

    private void Look<T>(T old, T value, Action<AppSettings> change) { if (!Equals(old, value)) _shell.Change(change, showSample: true); }
    private void Change<T>(T old, T value, Action<AppSettings> change) { if (!Equals(old, value) && value is not null) _shell.Change(change); }
}
