using System.Diagnostics;

namespace LiveSubs.Core.Speakers;

/// <summary>Finds out who is speaking, next to the subtitles and never in their way: it works on a thread of its own with low
/// priority, nobody waits for it, and when the PC cannot keep up it skips what is no longer needed.</summary>
public sealed class SpeakerListener : IDisposable
{
    private const int Rate = 16000, Kept = 30 * Rate;
    private const int MostWaiting = 20;     // finished sentences; more only when the PC stands still
    private static readonly TimeSpan After = TimeSpan.FromMilliseconds(100);    // word ends are often given a little too early

    private sealed record Job(long Sentence, TimeSpan Start, TimeSpan End, bool IsFinal);

    private readonly Func<IVoicePrints> _open;
    private readonly SpeakerOptions _options;
    private readonly Thread _thread;

    // Guarded by _lock, which is never held for long. Only SoundOf reads the sound without it.
    private readonly object _lock = new();
    private readonly float[] _sound = new float[Kept];      // the last 30 s, the sample at time t is at t % Kept
    private long _soundEnd;
    private readonly Queue<Job> _finals = [];
    private Job? _draft;
    private long _sentence = -1;
    private TimeSpan _asked;        // how much of that sentence was looked at last time
    private bool _ends;

    /// <param name="open">Opens the voice model. Called on the thread of this class, because it can take a second.</param>
    public SpeakerListener(Func<IVoicePrints> open, SpeakerOptions? options = null)
    {
        (_open, _options) = (open, options ?? new SpeakerOptions());
        _thread = new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "LiveSubs speakers" };
        _thread.Start();
    }

    /// <summary>A sentence has a speaker (1 and up), another one than before, or none any more (0). On the thread of this class.</summary>
    public event Action<long, int>? Found;

    /// <summary>It does not work and gave up. The subtitles go on without it.</summary>
    public event Action<Exception>? Failed;

    /// <summary>Everything that is heard, in order.</summary>
    public void Hear(AudioChunk chunk)
    {
        lock (_lock)
        {
            long at = (long)Math.Round(chunk.Start.TotalSeconds * Rate);
            for (long gap = Math.Max(_soundEnd, at - Kept); gap < at; gap++) _sound[gap % Kept] = 0;
            for (int i = 0; i < chunk.Samples16k.Length; i++) _sound[(at + i) % Kept] = chunk.Samples16k[i];
            _soundEnd = at + chunk.Samples16k.Length;
        }
    }

    public void Follow(CaptionUpdate update)
    {
        var length = update.End - update.Start;
        lock (_lock)
        {
            if (update.SentenceId != _sentence) (_sentence, _asked) = (update.SentenceId, TimeSpan.Zero);
            if (update.IsFinal ? update.Text.Length == 0 || length < _options.Shortest
                : length < _options.First || length < _asked * _options.Grow) return;
            _asked = length;
            var job = new Job(update.SentenceId, update.Start, update.End, update.IsFinal);
            if (!update.IsFinal) _draft = job;
            else
            {
                _finals.Enqueue(job);
                if (_finals.Count > MostWaiting) _finals.Dequeue();
                if (_draft?.Sentence == job.Sentence) _draft = null;
            }
            Monitor.Pulse(_lock);
        }
    }

    private void Work()
    {
        try
        {
            using var prints = _open();
            var tracker = new SpeakerTracker(_options);
            var (told, speaker) = (-1L, 0);
            while (Next() is var (job, from, to))
            {
                if (SoundOf(from, to) is not { } sound) continue;   // too long ago
                int now = tracker.Hear(prints.Of(sound), job.End - job.Start, job.IsFinal);
                if (now == (told == job.Sentence ? speaker : 0)) continue;
                (told, speaker) = (job.Sentence, now);
                Found?.Invoke(job.Sentence, now);
            }
        }
        catch (Exception e)
        {
            Trace.TraceError($"The speakers are not told apart any more: {e}");
            Failed?.Invoke(e);
        }
    }

    /// <summary>Waits for work. Finished sentences come first and in order, because the voices are learned from them.</summary>
    private (Job Job, long From, long To)? Next()
    {
        lock (_lock)
        {
            while (!_ends && _finals.Count == 0 && _draft is null) Monitor.Wait(_lock);
            if (_ends) return null;
            if (!_finals.TryDequeue(out var job)) (job, _draft) = (_draft!, null);

            long to = Math.Min(_soundEnd, (long)((job.End + After).TotalSeconds * Rate));
            long from = Math.Max((long)(job.Start.TotalSeconds * Rate), to - (long)(_options.Longest.TotalSeconds * Rate));
            return (job, from, to);
        }
    }

    /// <summary>Copies without the lock: on a busy PC this thread can be made to wait in the middle, and the subtitles must not wait
    /// with it. Whether the sound was still there is looked at afterwards.</summary>
    private float[]? SoundOf(long from, long to)
    {
        if (from < 0 || from >= to) return null;
        var sound = new float[to - from];
        for (int i = 0; i < sound.Length; i++) sound[i] = _sound[(from + i) % Kept];
        lock (_lock) return from >= _soundEnd - Kept ? sound : null;
    }

    /// <summary>Waits until the model is closed.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            _ends = true;
            Monitor.Pulse(_lock);
        }
        if (Thread.CurrentThread != _thread) _thread.Join();
    }
}
