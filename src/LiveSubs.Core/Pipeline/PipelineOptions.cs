namespace LiveSubs.Core.Pipeline;

public sealed record PipelineOptions
{
    /// <summary>Two-letter code, or null (or "auto") when the language is not known.</summary>
    public string? From { get; init; }
    public required string To { get; init; }
    public SubtitlePace Pace { get; init; } = SubtitlePace.Fast;

    // Tunables. The defaults follow DESIGN.md.
    public TimeSpan? DraftInterval { get; init; }
    public TimeSpan DraftTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan FinalTimeout { get; init; } = TimeSpan.FromSeconds(15); // long enough for a restart of the translator
    /// <summary>After Stop everything is delivered within this time.</summary>
    public TimeSpan StopTime { get; init; } = TimeSpan.FromSeconds(2);

    internal TimeSpan Interval => DraftInterval ?? TimeSpan.FromMilliseconds(Pace == SubtitlePace.Fast ? 500 : 900);
    internal int HiddenWords => Pace == SubtitlePace.Fast ? 2 : 4;
    internal string? KnownFrom => Languages.Auto.Equals(From, StringComparison.OrdinalIgnoreCase) ? null : From;
    internal bool SameLanguage => To.Equals(KnownFrom, StringComparison.OrdinalIgnoreCase);
}
