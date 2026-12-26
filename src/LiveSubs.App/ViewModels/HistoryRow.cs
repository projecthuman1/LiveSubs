using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using LiveSubs.App.Overlay;
using LiveSubs.Core;

namespace LiveSubs.App.ViewModels;

/// <summary>One sentence in the history list. An open one still grows.</summary>
public sealed partial class HistoryRow : ObservableObject
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasOriginal), nameof(Spoken))] private string _original = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasOriginal), nameof(MainText), nameof(Spoken))] private string _translation = "";
    [ObservableProperty] private bool _isOpen;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Mark), nameof(SpeakerName), nameof(Spoken))] private int _speaker;

    public long SentenceId { get; init; }
    public long SessionId { get; private set; }
    public DateTimeOffset At { get; private init; } = DateTimeOffset.Now;
    public string When { get; private init; } = "";
    public HistoryLine? Saved { get; private set; }

    public static HistoryRow Live(SubtitleLine line, Func<SpeakerColours>? colours = null) => new()
    {
        Colours = colours, Speaker = line.Speaker, SentenceId = line.SentenceId, IsOpen = true, Original = line.Original, Translation = line.Translation, When = $"{DateTimeOffset.Now:HH:mm:ss}",
    };

    /// <param name="withDate">For search results, which come from many days.</param>
    public static HistoryRow Past(HistoryLine line, bool withDate, Func<SpeakerColours>? colours = null) => new()
    {
        Colours = colours, Speaker = line.Speaker,
        Saved = line, SessionId = line.SessionId, At = line.At, Original = line.Original, Translation = line.Translation,
        When = withDate ? line.At.ToString("d MMM", Words.English) + $"\n{line.At:HH:mm:ss}" : $"{line.At:HH:mm:ss}",
    };

    public void Finish(HistoryLine line)
    {
        (Original, Translation, Speaker, IsOpen) = (line.Original, line.Translation, line.Speaker, false);
        (Saved, SessionId) = (line, line.SessionId);
    }

    /// <summary>The colours on the screen; white when not given.</summary>
    private Func<SpeakerColours>? Colours { get; init; }
    /// <summary>The colour of who says it, or null when nobody knows.</summary>
    public Brush? Mark => Speaker == 0 ? null : new SolidColorBrush((Colours?.Invoke() ?? new(System.Windows.Media.Colors.White, System.Windows.Media.Colors.White)).Mark(Speaker));
    public void OnColoursChanged() => OnPropertyChanged(nameof(Mark));
    public string? SpeakerName => Speaker == 0 ? null : $"Speaker {Speaker}";

    /// <summary>False when nothing was translated: one text is enough then.</summary>
    public bool HasOriginal => Original.Length > 0 && Original != Translation;
    /// <summary>The translation needs a moment longer than the original.</summary>
    public string MainText => Translation.Length > 0 ? Translation : "…";
    public string Spoken => $"{When}. {(SpeakerName is { } name ? name + ". " : "")}{Translation}. {(HasOriginal ? Original : "")}";

    /// <summary>What a screen reader says for a row that is not on the screen.</summary>
    public override string ToString() => Spoken;

    public string CopyText => HasOriginal ? $"{Original}{Environment.NewLine}{Translation}" : Translation;
}
