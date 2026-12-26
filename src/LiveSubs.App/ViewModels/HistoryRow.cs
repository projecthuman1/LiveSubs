using CommunityToolkit.Mvvm.ComponentModel;
using LiveSubs.Core;

namespace LiveSubs.App.ViewModels;

/// <summary>One sentence in the history list. An open one still grows.</summary>
public sealed partial class HistoryRow : ObservableObject
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasOriginal), nameof(Spoken))] private string _original = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasOriginal), nameof(MainText), nameof(Spoken))] private string _translation = "";
    [ObservableProperty] private bool _isOpen;

    public long SentenceId { get; init; }
    public long SessionId { get; private set; }
    public DateTimeOffset At { get; private init; } = DateTimeOffset.Now;
    public string When { get; private init; } = "";
    public HistoryLine? Saved { get; private set; }

    public static HistoryRow Live(SubtitleLine line) => new()
    {
        SentenceId = line.SentenceId, IsOpen = true, Original = line.Original, Translation = line.Translation, When = $"{DateTimeOffset.Now:HH:mm:ss}",
    };

    /// <param name="withDate">For search results, which come from many days.</param>
    public static HistoryRow Past(HistoryLine line, bool withDate) => new()
    {
        Saved = line, SessionId = line.SessionId, At = line.At, Original = line.Original, Translation = line.Translation,
        When = withDate ? line.At.ToString("d MMM", Words.English) + $"\n{line.At:HH:mm:ss}" : $"{line.At:HH:mm:ss}",
    };

    public void Finish(HistoryLine line)
    {
        (Original, Translation, IsOpen) = (line.Original, line.Translation, false);
        (Saved, SessionId) = (line, line.SessionId);
    }

    /// <summary>False when nothing was translated: one text is enough then.</summary>
    public bool HasOriginal => Original.Length > 0 && Original != Translation;
    /// <summary>The translation needs a moment longer than the original.</summary>
    public string MainText => Translation.Length > 0 ? Translation : "…";
    public string Spoken => $"{When}. {Translation}. {(HasOriginal ? Original : "")}";

    /// <summary>What a screen reader says for a row that is not on the screen.</summary>
    public override string ToString() => Spoken;

    public string CopyText => HasOriginal ? $"{Original}{Environment.NewLine}{Translation}" : Translation;
}
