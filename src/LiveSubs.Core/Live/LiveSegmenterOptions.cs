namespace LiveSubs.Core.Live;

/// <summary>The defaults were tuned on German speech with Parakeet; see the comments for what each one trades.</summary>
public sealed record LiveSegmenterOptions
{
    /// <summary>Two-letter code, or null to let the engine detect it.</summary>
    public string? Language { get; init; }

    // ---- Speech and silence
    public TimeSpan MinSpeech { get; init; } = TimeSpan.FromMilliseconds(250);
    public TimeSpan PreRoll { get; init; } = TimeSpan.FromMilliseconds(800);
    /// <summary>After this much silence everything said is fixed, and the sentence ends if it has a full stop.</summary>
    public TimeSpan EndSilence { get; init; } = TimeSpan.FromMilliseconds(600);
    /// <summary>After this much silence there is an extra decode at once. If the silence goes on, its result is the final one.</summary>
    public TimeSpan ShortPause { get; init; } = TimeSpan.FromMilliseconds(150);
    /// <summary>That result only counts as the final one when the rest of the silence is this much weaker than the speech before it.
    /// Else there may be a softly spoken word in it.</summary>
    public double QuietPause { get; init; } = 0.03;
    /// <summary>Zeros added after the last words, so the engine does not swallow them.</summary>
    public TimeSpan EndPadding { get; init; } = TimeSpan.FromMilliseconds(300);
    /// <summary>A sentence without a full stop goes on after a pause up to this long: people also stop to think.
    /// Zero = every silence ends the sentence.</summary>
    public TimeSpan JoinPause { get; init; } = TimeSpan.FromSeconds(1.5);

    // ---- How often to decode
    public TimeSpan FirstDecodeAfter { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan MinStep { get; init; } = TimeSpan.FromMilliseconds(500);
    /// <summary>The next decode starts no sooner than this many times the length of the last one, to leave the PC some air.</summary>
    public double StepPerDecode { get; init; } = 1.2;
    /// <summary>Longest wait between decodes, however slow the last one was.</summary>
    public TimeSpan MaxStep { get; init; } = TimeSpan.FromSeconds(3);

    // ---- When the engine is broken
    /// <summary>A decode that takes this long will never end. Normal ones take a second or two.</summary>
    public TimeSpan DecodeLimit { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>One failed decode is skipped. After this many in a row the run ends with a SpeechException.</summary>
    public int MaxFailures { get; init; } = 5;

    // ---- What to decode
    /// <summary>Audio before the open sentence that is decoded again, so its first words have context.</summary>
    public TimeSpan LeftContext { get; init; } = TimeSpan.FromSeconds(1.5);
    /// <summary>Fixed words older than this are not decoded again. Smaller is faster, larger is more exact.</summary>
    public TimeSpan MaxFixedContext { get; init; } = TimeSpan.FromSeconds(4);
    /// <summary>Longest window. Whisper cannot take more than 30 s.</summary>
    public TimeSpan MaxWindow { get; init; } = TimeSpan.FromSeconds(24);
    /// <summary>When the PC cannot keep up, audio older than this is skipped.</summary>
    public TimeSpan MaxLag { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>False: stop reading audio instead of skipping. Only for files that are read faster than real time.</summary>
    public bool SkipWhenBehind { get; init; } = true;

    // ---- When words are fixed
    /// <summary>Words this close to the end of the window may still be cut off.</summary>
    public TimeSpan HoldBack { get; init; } = TimeSpan.FromMilliseconds(400);
    /// <summary>A sentence ends when two decodes in a row heard its full stop and nothing in this time after it. The voice detector
    /// often hears no silence there, because of music, noise or a second voice. Shorter is a little sooner, but people also stop to think
    /// and engines put a full stop there: 500 ms cut almost twice as many sentences in the middle.</summary>
    public TimeSpan StopWait { get; init; } = TimeSpan.FromMilliseconds(800);
    /// <summary>The first of those two decodes must have heard at least this much after the full stop: engines also put one behind the
    /// last word just because the audio ends there.</summary>
    public TimeSpan StopHeard { get; init; } = TimeSpan.FromMilliseconds(100);
    /// <summary>Words this far from the end of the window are fixed even if the last two decodes differ: more audio will not make
    /// them better, and one unclear word would hold up everything after it.</summary>
    public TimeSpan FixAnyway { get; init; } = TimeSpan.FromSeconds(4);

    // ---- Where a sentence without a full stop is cut
    public TimeSpan CutAtComma { get; init; } = TimeSpan.FromSeconds(9);
    /// <summary>Later than at a comma: a cut in the middle of a phrase makes the translation worse.</summary>
    public TimeSpan CutAtGap { get; init; } = TimeSpan.FromSeconds(12);
    public TimeSpan CutAtWord { get; init; } = TimeSpan.FromSeconds(14);
    public TimeSpan MinGap { get; init; } = TimeSpan.FromMilliseconds(150);
    /// <summary>Do not cut off a piece shorter than this at a comma or a gap.</summary>
    public TimeSpan MinPiece { get; init; } = TimeSpan.FromSeconds(2);

    // ---- Words the engine skipped
    public TimeSpan GapSpeech { get; init; } = TimeSpan.FromSeconds(1.5);
    public TimeSpan GapMargin { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Remove phrases Whisper makes up. Null: only when the engine name says Whisper.</summary>
    public bool? RemovePhantoms { get; init; }
}
