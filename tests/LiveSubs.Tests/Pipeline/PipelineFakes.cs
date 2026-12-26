using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using LiveSubs.Core;
using LiveSubs.Core.Pipeline;

namespace LiveSubs.Tests.Pipeline;

internal sealed class FakeSource : IAudioSource
{
    public event Action<string>? Faulted;
    public float Level => 0;
    public bool IgnoresCancel;
    public void Fault(string text) => Faulted?.Invoke(text);

    public async IAsyncEnumerable<AudioChunk> ReadAsync([EnumeratorCancellation] CancellationToken ct)
    {
        while (true)
        {
            yield return new AudioChunk(new float[160], default);
            await Task.Delay(10, IgnoresCancel ? default : ct);
        }
    }

    public ValueTask DisposeAsync() => default;
}

/// <summary>Sends what the test puts in; when the sound ends it runs AtEnd, like a last decode.</summary>
internal sealed class FakeSegmenter : ISegmenter
{
    private readonly Channel<CaptionUpdate> _updates = Channel.CreateUnbounded<CaptionUpdate>();
    private int _revision;
    public Func<CancellationToken, Task<CaptionUpdate?>> AtEnd = _ => Task.FromResult<CaptionUpdate?>(null);
    public volatile bool Ended;

    public void Draft(long id, string text, double at = 0) => Send(id, text, false, at);
    public void Final(long id, string text, double at = 0) => Send(id, text, true, at);
    public void Finish(Exception? error = null) => _updates.Writer.Complete(error);

    public static CaptionUpdate Update(long id, int revision, string text, bool final, double at = 0) =>
        new(id, revision, final ? text : "", final ? "" : text, final, TimeSpan.FromSeconds(at), TimeSpan.FromSeconds(at + 1));

    private void Send(long id, string text, bool final, double at) => _updates.Writer.TryWrite(Update(id, ++_revision, text, final, at));

    public async IAsyncEnumerable<CaptionUpdate> RunAsync(IAsyncEnumerable<AudioChunk> audio, [EnumeratorCancellation] CancellationToken ct)
    {
        var sound = Task.Run(async () => { await foreach (var _ in audio) { } });
        var more = _updates.Reader.WaitToReadAsync(ct).AsTask();
        while (await Task.WhenAny(more, sound) == more && await more)
        {
            while (_updates.Reader.TryRead(out var u)) yield return u;
            more = _updates.Reader.WaitToReadAsync(ct).AsTask();
        }
        if (sound.IsCompleted && await AtEnd(ct) is { } last) yield return last;
        Ended = true;
    }
}

internal sealed class FakeTranslator(Func<TranslationRequest, CancellationToken, Task<string>> translate) : ITranslator
{
    public readonly ConcurrentQueue<TranslationRequest> Requests = new();
    public int Running, MostRunning;
    public string Name => "fake";
    public Task LoadAsync(CancellationToken ct) => Task.CompletedTask;
    public bool GoesOn => false;
    public bool Supports(string? from, string to) => true;
    public ValueTask DisposeAsync() => default;

    public async Task<string> TranslateAsync(TranslationRequest r, CancellationToken ct)
    {
        Requests.Enqueue(r);
        MostRunning = Math.Max(MostRunning, Interlocked.Increment(ref Running));
        try { return await translate(r, ct); }
        finally { Interlocked.Decrement(ref Running); }
    }

    public static string Of(string text) => text.ToUpperInvariant();
}

/// <summary>A pipeline with fakes that writes down everything it raises.</summary>
internal sealed class Rig : IAsyncDisposable
{
    public readonly FakeSource Source = new();
    public readonly FakeSegmenter Segmenter = new();
    public readonly FakeTranslator Translator;
    public readonly SubtitlePipeline Pipeline;
    public readonly CancellationTokenSource Stop = new();
    public readonly ConcurrentQueue<SubtitleLine> Lines = new();
    public readonly ConcurrentQueue<string> Problems = new();
    public readonly ConcurrentDictionary<int, bool> Threads = new();
    public readonly Task Run;

    public Rig(Func<TranslationRequest, CancellationToken, Task<string>> translate, PipelineOptions? options = null,
        Action<SubtitlePipeline>? before = null)
    {
        Translator = new FakeTranslator(translate);
        Pipeline = new SubtitlePipeline(Source, Segmenter, Translator,
            options ?? new PipelineOptions { From = "de", To = "en", DraftInterval = TimeSpan.FromMilliseconds(50) });
        before?.Invoke(Pipeline);
        Pipeline.LineChanged += l => { Threads[Environment.CurrentManagedThreadId] = true; Lines.Enqueue(l); };
        Pipeline.Problem += p => { Threads[Environment.CurrentManagedThreadId] = true; Problems.Enqueue(p); };
        Run = Pipeline.RunAsync(Stop.Token);
    }

    public IEnumerable<SubtitleLine> Finals => Lines.Where(l => l.IsFinal);

    public static async Task Until(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("The expected state never came.");
            await Task.Delay(5);
        }
    }

    public ValueTask DisposeAsync() => Pipeline.DisposeAsync();
}
