using System.Collections.Concurrent;
using LiveSubs.Core;
using LiveSubs.Core.Speakers;
using LiveSubs.Tests.Pipeline;
using Xunit;

namespace LiveSubs.Tests.Speakers;

public class SpeakerListenerTests
{
    /// <summary>The voice is the level of the sound: 0.1 is one person, 0.2 the next.</summary>
    private sealed class FakePrints : IVoicePrints
    {
        public readonly ConcurrentQueue<float[]> Sounds = new();
        public readonly ConcurrentDictionary<int, ThreadPriority> Threads = new();
        public readonly SemaphoreSlim Gate = new(0);
        public bool Waits, Disposed;

        public float[] Of(float[] sound)
        {
            Threads[Environment.CurrentManagedThreadId] = Thread.CurrentThread.Priority;
            Sounds.Enqueue(sound);
            if (Waits) Gate.Wait(TimeSpan.FromSeconds(10));
            var print = new float[10];
            print[(int)Math.Round(sound[sound.Length / 2] * 10)] = 1;
            return print;
        }
        public void Dispose() => Disposed = true;
    }

    private static AudioChunk Sound(double start, double seconds, float level) => new([.. Enumerable.Repeat(level, (int)(seconds * 16000))], TimeSpan.FromSeconds(start));
    private static CaptionUpdate Caption(long id, double start, double end, bool final = false) =>
        new(id, 1, final ? "text" : "", final ? "" : "text", final, TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end));

    [Fact]
    public async Task Tells_who_speaks_and_only_when_that_changes()
    {
        var prints = new FakePrints();
        var found = new ConcurrentQueue<(long, int)>();
        using (var listener = new SpeakerListener(() => prints))
        {
            listener.Found += (s, n) => found.Enqueue((s, n));
            listener.Hear(Sound(0, 3, 0.1f));
            listener.Hear(Sound(3, 5, 0.2f));
            listener.Follow(Caption(1, 0, 0.5));        // too short to tell
            listener.Follow(Caption(1, 0, 1.2));
            await Rig.Until(() => found.Count == 1);
            listener.Follow(Caption(1, 0, 1.5));        // hardly longer than before
            listener.Follow(Caption(1, 0, 2.5, final: true));
            listener.Follow(Caption(2, 3, 5));
            await Rig.Until(() => found.Count == 2);
            listener.Follow(Caption(2, 3, 7.5, final: true));
            await Rig.Until(() => prints.Sounds.Count == 4);
            Assert.Equal([(1, 1), (2, 2)], found);
        }
        Assert.True(prints.Disposed);
        Assert.Equal(ThreadPriority.BelowNormal, Assert.Single(prints.Threads).Value);
        Assert.Equal([1.3, 2.6, 2.1, 4.6], prints.Sounds.Select(s => Math.Round(s.Length / 16000.0, 1)));
    }

    [Fact]
    public async Task When_it_is_slow_nobody_waits_and_old_guesses_are_skipped()
    {
        var prints = new FakePrints { Waits = true };
        using var listener = new SpeakerListener(() => prints);
        listener.Hear(Sound(0, 20, 0.1f));
        listener.Follow(Caption(1, 0, 1));
        await Rig.Until(() => prints.Sounds.Count == 1);
        listener.Follow(Caption(1, 0, 2));
        listener.Follow(Caption(1, 0, 4));
        listener.Follow(Caption(1, 0, 5, final: true));
        listener.Follow(Caption(2, 6, 8));
        listener.Follow(Caption(2, 6, 10));
        prints.Gate.Release(10);
        await Rig.Until(() => prints.Sounds.Count == 3);
        await Task.Delay(50);
        Assert.Equal([1.1, 5.1, 4.1], prints.Sounds.Select(s => Math.Round(s.Length / 16000.0, 1)));
    }

    [Fact]
    public async Task Sound_that_is_gone_or_never_came_does_no_harm()
    {
        var prints = new FakePrints();
        using var listener = new SpeakerListener(() => prints);
        listener.Follow(Caption(1, 500, 502, final: true));         // never heard
        for (int i = 0; i < 40; i++) listener.Hear(Sound(i, 1, 0.1f));
        listener.Follow(Caption(2, 1, 3, final: true));             // more than 30 s ago
        listener.Hear(Sound(100, 2, 0.2f));                         // the PC stood still in between
        listener.Follow(Caption(3, 99, 102, final: true));
        await Rig.Until(() => prints.Sounds.Count == 1);
        Assert.True(prints.Sounds.TryPeek(out var sound));
        Assert.Equal(3 * 16000, sound.Length);
        Assert.Equal((0f, 0.2f), (sound[8000], sound[32000]));
    }

    [Fact]
    public async Task Without_its_model_it_gives_up_quietly()
    {
        var failed = new TaskCompletionSource<Exception>();
        var go = new ManualResetEventSlim();
        using var listener = new SpeakerListener(() => { go.Wait(); throw new FileNotFoundException("no model"); });
        listener.Failed += failed.SetResult;
        go.Set();
        Assert.IsType<FileNotFoundException>(await failed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        listener.Hear(Sound(0, 3, 0.1f));
        listener.Follow(Caption(1, 0, 2, final: true));
    }

    [Fact]
    public async Task The_pipeline_gives_lines_their_speaker_without_waiting()
    {
        var prints = new FakePrints { Waits = true };
        using var listener = new SpeakerListener(() => prints);
        var source = new SteadySource();
        var segmenter = new FakeSegmenter();
        await using var pipeline = new Core.Pipeline.SubtitlePipeline(source, segmenter, null, new Core.Pipeline.PipelineOptions { From = "en", To = "en" }, listener);
        var lines = new ConcurrentQueue<SubtitleLine>();
        var late = new ConcurrentQueue<(long, int)>();
        pipeline.LineChanged += lines.Enqueue;
        pipeline.SpeakerFound += late.Enqueue;
        var run = pipeline.RunAsync(default);
        await Rig.Until(() => source.Given);

        segmenter.Final(1, "Hello there.");
        await Rig.Until(() => lines.Any(l => l.IsFinal));       // although the voice is still looked at
        Assert.Equal(0, lines.Last().Speaker);
        await Rig.Until(() => prints.Sounds.Count == 1);
        prints.Gate.Release();
        await Rig.Until(() => late.Count == 1);
        Assert.Equal((1, 1), late.Single());

        segmenter.Draft(2, "And", 2);
        await Rig.Until(() => prints.Sounds.Count == 2);
        prints.Gate.Release();
        await Rig.Until(() => lines.Last() is { SentenceId: 2, Speaker: 1, IsFinal: false });
        segmenter.Final(2, "And more.", 2);
        await Rig.Until(() => lines.Last() is { SentenceId: 2, IsFinal: true });
        Assert.Equal(1, lines.Last().Speaker);
        prints.Gate.Release();
        segmenter.Finish();
        await run;
        Assert.Single(late);
    }

    /// <summary>Ten seconds at once, then silence for ever.</summary>
    private sealed class SteadySource : IAudioSource
    {
        public volatile bool Given;
        public event Action<string>? Faulted { add { } remove { } }
        public float Level => 0;
        public async IAsyncEnumerable<AudioChunk> ReadAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            yield return Sound(0, 10, 0.1f);
            Given = true;
            await Task.Delay(Timeout.Infinite, ct);
        }
        public ValueTask DisposeAsync() => default;
    }
}
