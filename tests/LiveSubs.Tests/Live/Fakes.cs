using System.Runtime.CompilerServices;
using LiveSubs.Core;
using LiveSubs.Core.Live;
using Xunit;

namespace LiveSubs.Tests.Live;

/// <summary>What is really said, word by word on the capture clock.</summary>
sealed class Speech
{
    public List<Word> Words { get; } = [];
    /// <summary>Words that the voice detector does not notice.</summary>
    public HashSet<Word> Soft { get; } = [];
    public double Now { get; private set; }
    public string Text => string.Join(' ', Words.Select(w => w.Text));

    public Speech Pause(double seconds) { Now += seconds; return this; }

    public Speech Say(string text, double perWord = 0.4)
    {
        foreach (var word in text.Split(' '))
        {
            Words.Add(new(word, TimeSpan.FromSeconds(Now), TimeSpan.FromSeconds(Now + perWord)));
            Now += perWord;
        }
        return this;
    }

    public Speech SaySoftly(string word, double seconds)
    {
        Say(word, seconds);
        Soft.Add(Words[^1]);
        return this;
    }
}

/// <summary>Hears the scripted words that lie in the window. Behaves like a real one where it hurts: words cut off at the edges
/// come out broken, the last word gets a full stop, times shift with the window. Change overrides the result per decode.</summary>
sealed class FakeEngine(Speech speech) : ISpeechEngine
{
    int _running;

    public string Name { get; init; } = "Fake";
    public IReadOnlySet<string> Languages { get; } = new HashSet<string> { "de" };
    public Func<int, TimeSpan, TimeSpan, List<Word>, List<Word>>? Change { get; init; }
    public Func<int, CancellationToken, Task>? Before { get; init; }
    public double Jitter { get; init; }
    /// <summary>Set: every decode waits here until the test lets it go on.</summary>
    public bool Waits { get; set; }
    public volatile TaskCompletionSource? Waiting;

    public List<(TimeSpan From, TimeSpan To, float[] Samples)> Decodes { get; } = [];
    public bool Busy => Volatile.Read(ref _running) > 0;
    public bool Overlapped { get; private set; }

    public Task LoadAsync(CancellationToken ct) => Task.CompletedTask;
    public ValueTask DisposeAsync() => default;

    public async Task<IReadOnlyList<Word>> DecodeAsync(ReadOnlyMemory<float> window, TimeSpan from, string? lang, CancellationToken ct)
    {
        if (Interlocked.Increment(ref _running) > 1) Overlapped = true;
        try
        {
            var to = from + TimeSpan.FromSeconds(window.Length / 16000.0);
            var number = Decodes.Count;
            Decodes.Add((from, to, window.ToArray()));
            if (Before is not null) await Before(number, ct);
            if (Waits) await (Waiting = new(TaskCreationOptions.RunContinuationsAsynchronously)).Task.WaitAsync(ct);
            var words = new List<Word>();
            foreach (var word in speech.Words)
            {
                if (word.End <= from || word.Start >= to) continue;
                var part = (Min(word.End, to) - Max(word.Start, from)) / (word.End - word.Start);
                if (part < 0.3) continue;
                var shift = TimeSpan.FromSeconds(Jitter * Math.Sin(from.TotalSeconds * 7 + words.Count));
                var text = part > 0.95 ? word.Text : word.Start < from ? word.Text[(word.Text.Length / 2)..] : word.Text[..((word.Text.Length + 1) / 2)];
                words.Add(new(text, Max(word.Start + shift, from), Min(word.End + shift, to)));
            }
            if (words.Count > 0 && char.IsLetterOrDigit(words[^1].Text[^1])) words[^1] = words[^1] with { Text = words[^1].Text + "." };
            return Change?.Invoke(number, from, to, words) ?? words;
        }
        finally { Interlocked.Decrement(ref _running); }
    }

    static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
    static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
}

/// <summary>Speech wherever the script has a word, or where Also says so.</summary>
sealed class FakeVad(Speech speech, Func<double, bool>? also = null) : IVad
{
    long _frames;
    int _word;

    public bool Accept(ReadOnlySpan<float> frame)
    {
        var t = _frames++ * IVad.FrameSize / 16000.0 + 0.016;
        while (_word < speech.Words.Count && speech.Words[_word].End.TotalSeconds <= t) _word++;
        return _word < speech.Words.Count && speech.Words[_word].Start.TotalSeconds <= t && !speech.Soft.Contains(speech.Words[_word]) || also?.Invoke(t) == true;
    }

    public void Reset() { _frames = 0; _word = 0; }
    public void Dispose() { }
}

/// <summary>Runs a script through the segmenter much faster than real time, but no faster than the fake engine can follow.</summary>
sealed class Bench(Speech speech, FakeEngine engine, FakeVad? vad = null, LiveSegmenterOptions? options = null)
{
    public LiveSegmenter Segmenter { get; } = new(engine, vad ?? new FakeVad(speech), options ?? new());
    public List<(double At, CaptionUpdate Update)> Updates { get; } = [];
    public IEnumerable<string> Finals => Updates.Where(u => u.Update.IsFinal).Select(u => u.Update.Committed);
    public string FinalText => string.Join(' ', Finals.Where(t => t.Length > 0));
    public double Heard { get; private set; }
    public bool AudioClosed { get; private set; }
    public bool WaitForEngine { get; init; } = true;
    /// <summary>Seconds of audio that go by while a decode runs.</summary>
    public double DecodeTime { get; init; }
    double? _decodeEnds;

    Func<bool> _allSeen = () => true;

    public Task<Bench> RunAsync(double tail = 2, CancellationToken ct = default) => RunAsync(Audio(speech.Now + tail), ct);

    public async Task<Bench> RunAsync(IAsyncEnumerable<AudioChunk> audio, CancellationToken ct = default)
    {
        var before = Segmenter.Sent;
        engine.Waits = DecodeTime > 0;
        _allSeen = () => Updates.Count == Segmenter.Sent - before;
        await foreach (var u in Segmenter.RunAsync(audio, ct)) Updates.Add((Heard, u));
        Check();
        return this;
    }

    public async IAsyncEnumerable<AudioChunk> Audio(double seconds, [EnumeratorCancellation] CancellationToken ct = default)
    {
        const int size = 1600;
        try
        {
            for (long at = 0; at < seconds * 16000; at += size)
            {
                await Breathe(ct);
                Heard = (at + size) / 16000.0;
                yield return new(Sound(at, size), TimeSpan.FromSeconds(at / 16000.0));
            }
        }
        finally { AudioClosed = true; }
    }

    /// <summary>Waits until the segmenter has the result of the decode it asked for and its updates have arrived here.</summary>
    public async Task Breathe(CancellationToken ct)
    {
        while (WaitForEngine && (Segmenter.Decoding || !_allSeen()))
        {
            ct.ThrowIfCancellationRequested();
            if (engine.Waiting is { } decode)
            {
                if (Heard < (_decodeEnds ??= Heard + DecodeTime)) return;
                (engine.Waiting, _decodeEnds) = (null, null);
                decode.SetResult();
            }
            await Task.Yield();
        }
    }

    /// <summary>Almost silent between the words, as in real life.</summary>
    float[] Sound(long at, int count)
    {
        var s = new float[count];
        Array.Fill(s, 0.001f);
        foreach (var w in speech.Words)
            for (var i = Math.Max(0, (long)(w.Start.TotalSeconds * 16000) - at); i < Math.Min(count, (long)(w.End.TotalSeconds * 16000) - at); i++) s[i] = speech.Soft.Contains(w) ? 0.01f : 0.1f;
        return s;
    }

    public static float[] Samples(int count) { var s = new float[count]; Array.Fill(s, 0.1f); return s; }

    /// <summary>What must hold in every run.</summary>
    void Check()
    {
        Assert.False(engine.Overlapped, "two decodes at a time");
        long id = 0;
        CaptionUpdate? open = null;
        foreach (var (_, u) in Updates)
        {
            if (open is null)
            {
                Assert.True(u.SentenceId > id, "ids must rise");
                Assert.Equal(0, u.Revision);
            }
            else
            {
                Assert.Equal(open.SentenceId, u.SentenceId);
                Assert.Equal(open.Revision + 1, u.Revision);
                // Fixed text never changes. (A final can be shorter: the rest moves on to the next sentence.)
                if (!u.IsFinal) Assert.StartsWith(open.Committed, u.Committed);
                // Only a full stop that came out later may replace the punctuation after its last word.
                else Assert.True(Plain(u.Committed).StartsWith(Plain(open.Committed)) || Plain(open.Committed).StartsWith(Plain(u.Committed)), $"{open} -> {u}");
            }
            if (u.IsFinal) Assert.Equal("", u.Tail);
            Assert.True(u.End >= u.Start);
            id = u.SentenceId;
            open = u.IsFinal ? null : u;
        }
        Assert.Null(open);

        static string Plain(string text) => text.TrimEnd('.', ',', '?', '!');
    }
}
