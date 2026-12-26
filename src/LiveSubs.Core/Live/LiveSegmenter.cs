using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading.Channels;

[assembly: InternalsVisibleTo("LiveSubs.Tests")]

namespace LiveSubs.Core.Live;

/// <summary>Turns endless audio into growing sentences. The open sentence is decoded again and again; words that two decodes
/// in a row agree on are fixed. Works for speech without pauses. All times are on the capture clock.
/// To stop without losing the last sentence, end the audio; cancelling throws and drops the open sentence.
/// Throws SpeechException when the engine keeps failing or hangs.</summary>
public sealed class LiveSegmenter(ISpeechEngine engine, IVad vad, LiveSegmenterOptions options) : ISegmenter
{
    ISpeechEngine Engine { get; } = engine;
    IVad Vad { get; } = vad;
    LiveSegmenterOptions Options { get; } = options;

    /// <summary>For tests, which do not run in real time: a decode is on its way; updates sent so far.</summary>
    internal volatile bool Decoding;
    internal volatile int Sent;

    /// <summary>One decode went wrong and was skipped. Raised on a worker thread; for the log.</summary>
    public event Action<Exception>? DecodeFailed;

    public async IAsyncEnumerable<CaptionUpdate> RunAsync(IAsyncEnumerable<AudioChunk> audio, [EnumeratorCancellation] CancellationToken ct)
    {
        // The work goes on in its own task, so a slow reader of the updates never holds up the audio.
        var updates = Channel.CreateUnbounded<CaptionUpdate>(new() { SingleReader = true, SingleWriter = true });
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var run = new Run(this, updates.Writer);
        var work = Task.Run(async () =>
        {
            try { await run.WorkAsync(audio, stop.Token).ConfigureAwait(false); updates.Writer.Complete(); }
            catch (Exception e) { updates.Writer.Complete(e); }     // rethrown by ReadAllAsync below
        }, CancellationToken.None);
        try
        {
            await foreach (var update in updates.Reader.ReadAllAsync(ct).ConfigureAwait(false)) yield return update;
        }
        finally
        {
            stop.Cancel();
            await work.ConfigureAwait(false);   // the engine and the audio must be free when we return
        }
    }

    /// <summary>Everything that changes during one run. Only touched by one task.</summary>
    sealed class Run
    {
        /// <summary>A decode in progress. Last = it ends with a silence, maybe a short one. Words is null if the engine failed.</summary>
        record Job(TimeSpan From, TimeSpan To, bool Last, Task<IReadOnlyList<Word>?> Words);

        /// <summary>A closer look at a gap in the result of another decode, which waits for it.</summary>
        sealed record GapJob(Job Main, IReadOnlyList<Word> MainWords, TimeSpan GapFrom, TimeSpan GapTo, Task<IReadOnlyList<Word>?> Words)
            : Job(Main.From, Main.To, Main.Last, Words);

        /// <summary>A stretch where the engine wrote nothing although somebody spoke, and what a closer look found there.</summary>
        sealed record Gap(TimeSpan From, TimeSpan To, List<Word> Words)
        {
            public bool Has(TimeSpan time) => time > From && time < To;
        }

        readonly LiveSegmenter _owner;
        readonly LiveSegmenterOptions _options;
        readonly SampleRing _ring;
        readonly SpeechTracker _speech;
        readonly SentenceBuilder _sentences;
        readonly List<Gap> _gaps = [];      // of the current utterance
        readonly float[] _window, _frame = new float[IVad.FrameSize];
        int _inFrame;
        long _clockShift;                   // samples to add to a chunk's own time, after its clock jumped back

        Job? _job;
        Utterance? _utterance;              // the one being decoded
        TimeSpan _pauseTried;               // where the voice stopped when the last early decode began
        TimeSpan? _heardAll;                // where it stopped when such a decode has heard everything up to there
        TimeSpan _heardUntil;               // where the window of that decode ended
        TimeSpan _earliest;                 // no window starts before this
        TimeSpan _startedAt, _nextDecode;
        int _failures;                      // in a row; also set by the running decode, which the loop waits for
        Exception? _lastFailure;

        public Run(LiveSegmenter owner, ChannelWriter<CaptionUpdate> updates)
        {
            _owner = owner;
            _options = owner.Options;
            _ring = new SampleRing(_options.MaxLag);
            _speech = new SpeechTracker(_options);
            var phantoms = _options.RemovePhantoms ?? owner.Engine.Name.Contains("whisper", StringComparison.OrdinalIgnoreCase);
            _sentences = new SentenceBuilder(_options, phantoms, u => { owner.Sent++; updates.TryWrite(u); });
            _window = new float[SampleRing.ToSamples(_options.MaxWindow + _options.EndPadding)];
        }

        public async Task WorkAsync(IAsyncEnumerable<AudioChunk> audio, CancellationToken ct)
        {
            _owner.Vad.Reset();
            var chunks = audio.GetAsyncEnumerator(ct);
            Task<bool>? next = null;
            Exception? audioError = null;
            try
            {
                for (var ended = false; !ended || _job is not null;)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!ended && !MustWaitForEngine) next ??= chunks.MoveNextAsync().AsTask();
                    await Task.WhenAny(new Task?[] { next, _job?.Words }.OfType<Task>()).ConfigureAwait(false);

                    if (next is { IsCompleted: true })
                    {
                        // After an audio error the open sentence still ends properly; then the error is passed on.
                        try { ended = !await next.ConfigureAwait(false); }
                        catch (Exception e) when (!ct.IsCancellationRequested) { ended = true; audioError = e; }
                        next = null;
                        if (ended) EndOfAudio(); else Take(chunks.Current);
                    }
                    if (_job is { Words.IsCompleted: true } job)
                    {
                        _job = null;
                        var words = await job.Words.ConfigureAwait(false);
                        if (_failures >= _options.MaxFailures)
                        {
                            _owner.Decoding = false;
                            throw new SpeechException("The speech recognition stopped working. Press Start to try again.", _lastFailure);
                        }
                        Decoded(job, words, ct);
                    }
                    if (_job is null) Schedule(ended, ct);
                    _owner.Decoding = _job is not null;
                }
            }
            finally
            {
                // The engine must not be used twice at a time, nor the audio closed while it is being read.
                foreach (var task in new Task?[] { next, _job?.Words }.OfType<Task>())
                    await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                _owner.Decoding = false;
                await chunks.DisposeAsync().ConfigureAwait(false);
            }
            if (audioError is not null) ExceptionDispatchInfo.Throw(audioError);
        }

        // ---------- Audio ----------

        bool MustWaitForEngine => !_options.SkipWhenBehind && _job is not null && _ring.End - WindowStart() >= _options.MaxWindow;

        void Take(AudioChunk chunk)
        {
            const int second = SampleRing.Rate, tolerance = SampleRing.Rate / 10;
            ReadOnlySpan<float> samples = chunk.Samples16k;
            var here = SampleRing.ToSamples(_ring.End) + _inFrame;
            var ahead = SampleRing.ToSamples(chunk.Start) + _clockShift - here;
            if (ahead < -second) _clockShift -= ahead;                                              // its clock started over: just go on
            else if (ahead < -tolerance) samples = samples[(int)Math.Min(-ahead, samples.Length)..];  // heard already
            else if (ahead > tolerance)                                                             // a hole: silence
            {
                Push(new float[IVad.FrameSize - _inFrame]);
                var from = _ring.End;
                _ring.SkipTo(here + ahead);
                _speech.Add(false, from, _ring.End);
            }
            Push(samples);
        }

        void Push(ReadOnlySpan<float> samples)
        {
            while (samples.Length > 0)
            {
                var n = Math.Min(samples.Length, _frame.Length - _inFrame);
                samples[..n].CopyTo(_frame.AsSpan(_inFrame));
                samples = samples[n..];
                _inFrame += n;
                if (_inFrame < _frame.Length) return;
                _inFrame = 0;
                var start = _ring.End;
                _ring.Write(_frame);
                _speech.Add(_owner.Vad.Accept(_frame), start, _ring.End);
            }
        }

        void EndOfAudio()
        {
            if (_inFrame > 0) Push(new float[IVad.FrameSize - _inFrame]);
            _speech.EndUtterance(_ring.End);
        }

        // ---------- Decoding ----------

        TimeSpan WindowStart()
        {
            var from = Later(_sentences.SentenceStart, _sentences.FixedUntil - _options.MaxFixedContext) - _options.LeftContext;
            return Later(Later(from, _earliest), _ring.Start);
        }

        void Schedule(bool ended, CancellationToken ct)
        {
            _speech.Forget(_ring.Start);
            _gaps.RemoveAll(g => g.To <= _ring.Start);
            while (_speech.Utterances.TryPeek(out var utterance))
            {
                if (_utterance != utterance)
                {
                    _utterance = utterance;
                    if (_sentences.BeginUtterance(utterance.Start)) _earliest = utterance.Start;
                    _nextDecode = utterance.SpeechStart + _options.FirstDecodeAfter;
                }
                var end = utterance.End ?? _ring.End;
                var from = WindowStart();
                if (utterance.End is { } silent && _heardAll == utterance.SpeechEnd && IsQuiet(_heardUntil, silent, utterance)) { FinishUtterance(null); continue; }
                if (end <= from) { FinishUtterance(null); continue; }   // too late, the audio is gone

                var to = Earlier(end, from + _options.MaxWindow);
                var last = utterance.End == to;
                if (!last && end - from < _options.MaxWindow)
                {
                    // Somebody stops speaking: decode at once, so the sentence is ready when the pause turns out to be its end.
                    // Until the voice comes back there is nothing new to hear.
                    last = _ring.End - utterance.SpeechEnd >= _options.ShortPause;
                    if (last ? _pauseTried == utterance.SpeechEnd : _ring.End < _nextDecode) return;
                    if (last) _pauseTried = utterance.SpeechEnd;
                }
                _startedAt = _ring.End;
                _job = new Job(from, to, last, DecodeAsync(from, to, last, ct));
                return;
            }
            _sentences.Pause(ended ? TimeSpan.MaxValue : _ring.End);
        }

        /// <summary>Many people drop their voice at the end, and the detector misses a softly spoken last word. True when there is
        /// nothing of the kind: all sound in this stretch is far weaker than the speech before it.</summary>
        bool IsQuiet(TimeSpan from, TimeSpan to, Utterance utterance)
        {
            const int block = SampleRing.Rate / 20;
            var speech = Later(Later(utterance.SpeechStart, utterance.SpeechEnd - TimeSpan.FromSeconds(2)), _ring.Start);
            if (from < _ring.Start || speech >= utterance.SpeechEnd) return false;
            // No decode is running now, so its buffer is free.
            var limit = Loudness(_window.AsSpan(0, _ring.Read(speech, utterance.SpeechEnd, _window))) * _options.QuietPause;
            var rest = _window.AsSpan(0, from < to ? _ring.Read(from, to, _window) : 0);
            for (; rest.Length > 0; rest = rest[Math.Min(block, rest.Length)..])
                if (Loudness(rest[..Math.Min(block, rest.Length)]) > limit) return false;
            return true;

            static double Loudness(ReadOnlySpan<float> samples)
            {
                double sum = 0;
                foreach (var x in samples) sum += x * x;
                return Math.Sqrt(sum / samples.Length);
            }
        }

        /// <summary>Copies the audio now and decodes it in the background. Only one at a time, so one buffer is enough.</summary>
        Task<IReadOnlyList<Word>?> DecodeAsync(TimeSpan from, TimeSpan to, bool last, CancellationToken ct)
        {
            var count = _ring.Read(from, to, _window);
            if (last)
            {
                var padding = (int)SampleRing.ToSamples(_options.EndPadding);
                _window.AsSpan(count, padding).Clear();
                count += padding;
            }
            return Task.Run(async () =>
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(_options.DecodeLimit);
                try
                {
                    var words = await _owner.Engine.DecodeAsync(_window.AsMemory(0, count), from, _options.Language, limit.Token).ConfigureAwait(false);
                    _failures = 0;
                    return words;
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    // After a hang there is no point in trying again: the engine is still busy with it.
                    _failures = limit.IsCancellationRequested ? _options.MaxFailures : _failures + 1;
                    _lastFailure = e;
                    _owner.DecodeFailed?.Invoke(e);
                    return (IReadOnlyList<Word>?)null;
                }
            }, CancellationToken.None);
        }

        void Decoded(Job job, IReadOnlyList<Word>? words, CancellationToken ct)
        {
            if (job is GapJob look)
            {
                var gap = new Gap(look.GapFrom, look.GapTo, []);
                if (words is not null) gap.Words.AddRange(words.Where(w => gap.Has(Middle(w))));
                _gaps.Add(gap);
                (job, words) = (look.Main, look.MainWords);
            }
            if (words is not null)
            {
                words = WithFoundWords(words);
                if (FindGap(words, job) is var (gapFrom, gapTo))
                {
                    var from = Later(gapFrom - _options.GapMargin, _ring.Start);
                    var to = Earlier(Earlier(gapTo + _options.GapMargin, _ring.End), from + _options.MaxWindow);
                    _job = new GapJob(job, words, gapFrom, gapTo, DecodeAsync(from, to, false, ct));
                    return;
                }
            }

            if (job.Last && _utterance!.End == job.To) { FinishUtterance(words); return; }
            // Nobody has said anything since this decode began, so another one would tell nothing new.
            var pause = words is not null && job.Last && _pauseTried == _utterance!.SpeechEnd;
            var used = words is not null && _sentences.Grow(words, job.To, pause);
            if (pause && used) (_heardAll, _heardUntil) = (_pauseTried, job.To);
            // A full window cannot grow any more, so trying it again would go on forever.
            if (!used && job.To - job.From >= _options.MaxWindow) _sentences.GiveUp(job.To);
            var step = Later((_ring.End - _startedAt) * _options.StepPerDecode, _options.MinStep);
            _nextDecode = _startedAt + Earlier(step, _options.MaxStep);
        }

        void FinishUtterance(IReadOnlyList<Word>? words)
        {
            _sentences.Finish(words);
            _gaps.Clear();
            _heardAll = null;
            _speech.Utterances.Dequeue();
        }

        // ---------- Gaps ----------

        /// <summary>The first stretch with speech but no words that was not looked at before.</summary>
        (TimeSpan From, TimeSpan To)? FindGap(IReadOnlyList<Word> words, Job job)
        {
            var from = Later(_sentences.FixedUntil, job.From);
            foreach (var word in words)
            {
                if (IsNew(from, word.Start)) return (from, word.Start);
                from = Later(from, word.End);
            }
            // At the end the words may still be on their way, unless this was the last decode.
            return job.Last && IsNew(from, job.To) ? (from, job.To) : null;

            bool IsNew(TimeSpan a, TimeSpan b) => b - a >= _options.GapSpeech && _speech.SpeechIn(a, b) >= _options.GapSpeech
                && a >= _ring.Start && !_gaps.Any(g => g.Has((a + b) / 2));
        }

        IReadOnlyList<Word> WithFoundWords(IReadOnlyList<Word> words)
        {
            foreach (var gap in _gaps)
                if (gap.Words.Count > 0 && !words.Any(w => gap.Has(Middle(w))))
                    words = [.. words.TakeWhile(w => Middle(w) <= gap.From), .. gap.Words, .. words.SkipWhile(w => Middle(w) <= gap.From)];
            return words;
        }

        static TimeSpan Middle(Word w) => (w.Start + w.End) / 2;
        static TimeSpan Later(TimeSpan a, TimeSpan b) => a > b ? a : b;
        static TimeSpan Earlier(TimeSpan a, TimeSpan b) => a < b ? a : b;
    }
}
