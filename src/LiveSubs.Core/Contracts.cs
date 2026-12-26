namespace LiveSubs.Core;

// ---------- Audio ----------

/// <summary>16 kHz mono float audio. Start is time since capture began, counting silence too.</summary>
public readonly record struct AudioChunk(float[] Samples16k, TimeSpan Start);

public enum AudioSourceKind { AllSound, OneApp, OneDevice }

/// <summary>What to listen to. Target is an exe name ("chrome.exe") for OneApp, an endpoint id for OneDevice.</summary>
public sealed record AudioSourceSpec(AudioSourceKind Kind, string? Target = null);

public interface IAudioSource : IAsyncDisposable
{
    /// <summary>Never stalls while capturing: when Windows delivers nothing (silence), zeros are produced in real time.</summary>
    IAsyncEnumerable<AudioChunk> ReadAsync(CancellationToken ct);
    /// <summary>Peak 0..1 of recent audio, for a level meter.</summary>
    float Level { get; }
    /// <summary>Plain-English problem text. The source keeps trying to recover by itself.</summary>
    event Action<string>? Faulted;
}

// ---------- Speech ----------

public sealed record Word(string Text, TimeSpan Start, TimeSpan End);

public interface ISpeechEngine : IAsyncDisposable
{
    string Name { get; }
    /// <summary>Two-letter codes this engine understands.</summary>
    IReadOnlySet<string> Languages { get; }
    Task LoadAsync(CancellationToken ct);
    /// <summary>Transcribes the whole window. Word times are on the capture clock (windowStart added). lang null = detect.
    /// Not called concurrently. Text keeps punctuation and capitals, attached to the word.</summary>
    Task<IReadOnlyList<Word>> DecodeAsync(ReadOnlyMemory<float> window, TimeSpan windowStart, string? lang, CancellationToken ct);
}

public interface IVad : IDisposable
{
    const int FrameSize = 512;
    /// <summary>Exactly 512 samples at 16 kHz. True when speech is present.</summary>
    bool Accept(ReadOnlySpan<float> frame);
    void Reset();
}

/// <summary>What a voice sounds like, as a list of numbers. Two prints of the same person point the same way.</summary>
public interface IVoicePrints : IDisposable
{
    /// <summary>16 kHz mono speech, better more than a second of it. The result has length 1. Not called concurrently.</summary>
    float[] Of(float[] sound);
}

/// <summary>One sentence as it grows. Same SentenceId until IsFinal; Revision rises by one each time.
/// Committed text no longer changes; Tail is a guess that may change. Final has an empty Tail, and it can be shorter than Committed
/// was: when a full stop comes out late, the rest moves on to the next sentence.</summary>
public sealed record CaptionUpdate(long SentenceId, int Revision, string Committed, string Tail, bool IsFinal, TimeSpan Start, TimeSpan End)
{
    public string Text => Tail.Length == 0 ? Committed : Committed.Length == 0 ? Tail : Committed + " " + Tail;
}

public interface ISegmenter
{
    IAsyncEnumerable<CaptionUpdate> RunAsync(IAsyncEnumerable<AudioChunk> audio, CancellationToken ct);
}

// ---------- Translation ----------

/// <summary>From is null when unknown (automatic).</summary>
public sealed record TranslationRequest(string Text, string? From, string To, bool IsFinal)
{
    /// <summary>The start of the translation, already read by somebody: the rest should go on from there. Only for a translator that <see cref="ITranslator.GoesOn"/>.</summary>
    public string Keep { get; init; } = "";
}

public interface ITranslator : IAsyncDisposable
{
    string Name { get; }
    Task LoadAsync(CancellationToken ct);
    /// <summary>from null = automatic.</summary>
    bool Supports(string? from, string to);
    /// <summary>It goes on from <see cref="TranslationRequest.Keep"/>.</summary>
    bool GoesOn { get; }
    Task<string> TranslateAsync(TranslationRequest r, CancellationToken ct);
}

// ---------- Output ----------

/// <summary>What the overlay and history show. Translation of a draft may lag Original.</summary>
public sealed record SubtitleLine(long SentenceId, int Revision, string Original, string Translation, bool IsFinal, TimeSpan Start, TimeSpan End)
{
    /// <summary>Who says it: 1 for the first person heard, 2 for the next. 0 when that is not known (yet).</summary>
    public int Speaker { get; init; }
}

// ---------- History ----------

public sealed record SessionInfo(long Id, DateTimeOffset Started, DateTimeOffset? Ended, string From, string To, string Source, int LineCount);
public sealed record HistoryLine(long Id, long SessionId, DateTimeOffset At, TimeSpan Start, TimeSpan End, string Original, string Translation)
{
    /// <summary>As in SubtitleLine. Begins at 1 again each time listening starts.</summary>
    public int Speaker { get; init; }
}
public enum ExportFormat { Txt, Srt, Csv }
public enum ExportText { Both, Translation, Original }

public interface IHistoryStore : IDisposable
{
    Task<long> StartSessionAsync(string from, string to, string source);
    Task EndSessionAsync(long session);
    Task<HistoryLine> AppendAsync(long session, SubtitleLine line);
    /// <summary>For a line that was saved before its speaker was known.</summary>
    Task SetSpeakerAsync(long line, int speaker);
    Task<IReadOnlyList<SessionInfo>> SessionsAsync();
    /// <summary>query null/empty = all, oldest first; with a query the newest first. session null = every session.</summary>
    Task<IReadOnlyList<HistoryLine>> SearchAsync(string? query, long? session, int skip, int take);
    Task ExportAsync(long session, ExportFormat format, ExportText text, string path);
    Task DeleteSessionAsync(long session);
    Task DeleteAllAsync();
}

// ---------- Models ----------

/// <summary>Bytes = size of the download. Sha256 is of the downloaded bytes (before Gunzip), lower-case hex, or null if unknown.
/// FileName is the final name inside the pack folder (without .gz when Gunzip).</summary>
public sealed record ModelFile(string Url, string FileName, long Bytes, string? Sha256 = null, bool Gunzip = false);
public sealed record ModelPack(string Id, string Title, string Licence, IReadOnlyList<ModelFile> Files)
{
    public long Bytes => Files.Sum(f => f.Bytes);
}
public sealed record DownloadProgress(string PackId, long Done, long Total, double BytesPerSecond);

public interface IModelStore
{
    string Root { get; }
    string FolderOf(ModelPack pack);
    bool IsInstalled(ModelPack pack);
    /// <summary>Resumable; checks size and hash; safe to call when already installed.</summary>
    Task InstallAsync(ModelPack pack, IProgress<DownloadProgress>? progress, CancellationToken ct);
    void Delete(ModelPack pack);
}
