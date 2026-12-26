using LiveSubs.Core;

namespace LiveSubs.App.Services;

public enum SpeechKind { Parakeet, Whisper }
public enum TranslateKind { None, GraphicsCard, Processor }

/// <summary>The part of the settings that needs a new pipeline when it changes. A copy, because AppSettings keeps changing.</summary>
public sealed record EngineWish(string From, string To, AudioSourceSpec Source, SubtitlePace Pace, SpeechChoice Speech, TranslateChoice Translate, string ModelRoot)
{
    /// <summary>Find out who is speaking.</summary>
    public bool Speakers { get; init; }

    public static EngineWish Of(AppSettings s) => new(s.From, s.To, s.Source, s.Pace, s.Speech, s.Translate, AppPaths.Models(s)) { Speakers = s.SpeakerColors };
}

/// <summary>What will really run. From is null for "detect it".</summary>
public sealed record EnginePlan(SpeechKind Speech, TranslateKind Translate, string? From, string To)
{
    public static EnginePlan For(EngineWish wish, bool hasGpu)
    {
        var from = wish.From == "auto" ? null : wish.From;
        // Parakeet is faster and better, but only knows its 25 European languages and would write nonsense for others.
        var parakeet = wish.Speech != SpeechChoice.Whisper && (from is null || Languages.Parakeet.Contains(from));
        var translate = from == wish.To ? TranslateKind.None
            : hasGpu && wish.Translate != TranslateChoice.Processor ? TranslateKind.GraphicsCard
            : TranslateKind.Processor;
        if (translate == TranslateKind.Processor && from is null)
            throw new PlainProblem("Choose the language you hear under From. Automatic only works when a graphics card does the translation.");
        return new(parakeet ? SpeechKind.Parakeet : SpeechKind.Whisper, translate, from, wish.To);
    }
}
