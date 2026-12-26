using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using LiveSubs.Core.Speakers;

namespace LiveSubs.Core.Pipeline;

/// <summary>
/// Sound in, subtitle lines out. One background thread owns all state and raises all events; the segmenter and the
/// translator run elsewhere and only post their results to it, so there is nothing to lock.
/// The source, segmenter, translator and speaker listener belong to the caller: they are not loaded or disposed here.
/// </summary>
public sealed class SubtitlePipeline : IAsyncDisposable
{
    /// <summary>How long a cancelled translation may take to return before the next one starts anyway.</summary>
    private static readonly TimeSpan CancelGrace = TimeSpan.FromSeconds(1);
    /// <summary>How long Dispose waits for engine calls that cannot be cancelled.</summary>
    private static readonly TimeSpan DisposeWait = TimeSpan.FromSeconds(10);

    private readonly IAudioSource _source;
    private readonly ISegmenter _segmenter;
    private readonly ITranslator? _translator;
    private readonly SpeakerListener? _speakers;
    private readonly PipelineOptions _options;
    private readonly TranslationPlanner _planner;

    private readonly BlockingCollection<Action> _inbox = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly CancellationTokenSource _stop = new();     // the user pressed Stop: no more sound
    private readonly CancellationTokenSource _abort = new();    // time is up for everything
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _started;

    // Only touched by the pipeline thread (Dispose reads the tasks after it has ended).
    private Task _listening = Task.CompletedTask;
    private Task _translating = Task.CompletedTask;
    private CancellationTokenSource? _job;
    private bool _speechEnded;
    private Exception? _failure;
    private TimeSpan _speechDeadline = TimeSpan.MaxValue, _deadline = TimeSpan.MaxValue;

    /// <param name="translator">May be null only when From and To are the same.</param>
    /// <param name="speakers">Finds out who is speaking, or null. No line ever waits for it.</param>
    public SubtitlePipeline(IAudioSource source, ISegmenter segmenter, ITranslator? translator, PipelineOptions options, SpeakerListener? speakers = null)
    {
        if (translator is null && !options.SameLanguage) throw new ArgumentNullException(nameof(translator));
        (_source, _segmenter, _translator, _options, _speakers) = (source, segmenter, translator, options, speakers);
        _planner = new TranslationPlanner(options, line => Raise(LineChanged, line), text => Raise(Problem, text),
            () => Raise(TranslationIsBack), (sentence, speaker) => Raise(SpeakerFound, (sentence, speaker)), () => translator?.GoesOn == true);
    }

    /// <summary>Raised in order from one background thread. Every sentence gives exactly one line with IsFinal, and
    /// nothing after it. Revision counts the lines of a sentence. A final with empty Original takes back a wrong draft.</summary>
    public event Action<SubtitleLine>? LineChanged;

    /// <summary>The speaker of a sentence whose final line is already out. Same thread as LineChanged.</summary>
    public event Action<(long Sentence, int Speaker)>? SpeakerFound;

    /// <summary>Plain-English text for the user, also passed on from the sound source. Same thread as LineChanged.</summary>
    public event Action<string>? Problem;

    /// <summary>What is wrong with the translation right now, for the user; null when it works. Unlike Problem it lasts as
    /// long as the trouble does, so it can be asked for at any time, from any thread.</summary>
    public string? TranslationTrouble => _planner.Trouble;

    /// <summary>TranslationTrouble has just become null. Same thread as LineChanged.</summary>
    public event Action? TranslationIsBack;

    /// <summary>Runs until the sound ends or ct is cancelled, then delivers what is left (at most StopTime after a cancel)
    /// and returns normally. Throws only when listening itself failed. Can be called once.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) throw new InvalidOperationException("A pipeline runs only once.");
        using var link = ct.Register(() => _ = _stop.CancelAsync());
        new Thread(Work) { IsBackground = true, Name = "LiveSubs pipeline" }.Start();
        await _finished.Task.ConfigureAwait(false);
    }

    /// <summary>Stops, then waits until the segmenter and translator are really idle, so that the caller may reuse or
    /// dispose the engines.</summary>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        if (Interlocked.Exchange(ref _started, 1) == 0) return;
        try { await _finished.Task.ConfigureAwait(false); }
        catch (Exception) { /* RunAsync already reported it */ }
        try { await Task.WhenAll(_listening, _translating).WaitAsync(DisposeWait).ConfigureAwait(false); }
        catch (Exception) { /* cancelled, failed or stuck: nothing more to do */ }
    }

    private void Work()
    {
        void Forward(string text) => _inbox.Add(() => Raise(Problem, text));
        void Speaks(long sentence, int speaker) => _inbox.Add(() => _planner.Speaker(sentence, speaker));
        _source.Faulted += Forward;
        if (_speakers is not null) _speakers.Found += Speaks;
        try
        {
            using var onStop = _stop.Token.Register(() => _inbox.Add(BeginStop));
            _listening = Task.Run(ListenAsync);
            while (true)
            {
                if (_planner.RunningIsUseless) _job?.Cancel();
                if (_planner.Next(_clock.Elapsed, out var wakeAt) is { } job) Start(job);
                if (_speechEnded && !_planner.HasFinals) break;

                var now = _clock.Elapsed;
                if (now >= _deadline) { _planner.GiveUp(); break; }
                if (now >= _speechDeadline && !_speechEnded) { EndSpeech(null); continue; }

                var until = _speechEnded || _deadline < _speechDeadline ? _deadline : _speechDeadline;
                if (wakeAt < until) until = wakeAt.Value;
                // Rounded up, or the loop would spin during the last fraction of a millisecond.
                int wait = until == TimeSpan.MaxValue ? Timeout.Infinite : (int)Math.Max(0, (until - now).TotalMilliseconds) + 1;
                if (_inbox.TryTake(out var action, wait)) action();
            }
        }
        catch (Exception e) { _failure = e; }
        _source.Faulted -= Forward;
        if (_speakers is not null) _speakers.Found -= Speaks;
        _ = _abort.CancelAsync(); // async, so that a slow cancel handler cannot delay the end
        if (_failure is null) _finished.SetResult();
        else _finished.SetException(_failure);
    }

    private void BeginStop()
    {
        // Most of the time goes to the segmenter for its last decode, the rest is kept for the last translation.
        _speechDeadline = _clock.Elapsed + _options.StopTime * 0.7;
        _deadline = _clock.Elapsed + _options.StopTime;
    }

    private void EndSpeech(Exception? failure)
    {
        if (_speechEnded) return;
        _speechEnded = true;
        if (!_stop.IsCancellationRequested) _failure = failure;
        _planner.FinishOpen();
    }

    // ---------- Listening ----------

    private async Task ListenAsync()
    {
        Exception? failure = null;
        try
        {
            await foreach (var update in _segmenter.RunAsync(SoundUntilStop(_abort.Token), _abort.Token).ConfigureAwait(false))
            {
                _inbox.Add(() => { if (!_speechEnded) _planner.Caption(update); });
                _speakers?.Follow(update);      // after that, so the planner knows the sentence when the answer comes
            }
        }
        catch (Exception e) { failure = e; }
        _inbox.Add(() => EndSpeech(failure));
    }

    /// <summary>On Stop the sound simply ends, as if a file were over, so the segmenter can still finish its last sentence.</summary>
    private async IAsyncEnumerable<AudioChunk> SoundUntilStop([EnumeratorCancellation] CancellationToken ct)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token);
        await using var chunks = _source.ReadAsync(both.Token).GetAsyncEnumerator(both.Token);
        while (true)
        {
            try { if (both.IsCancellationRequested || !await chunks.MoveNextAsync().ConfigureAwait(false)) yield break; }
            catch (Exception) when (both.IsCancellationRequested) { yield break; }
            _speakers?.Hear(chunks.Current);
            yield return chunks.Current;
        }
    }

    // ---------- Translating ----------

    private void Start(TranslationPlanner.Job job)
    {
        var cancel = CancellationTokenSource.CreateLinkedTokenSource(_abort.Token);
        cancel.CancelAfter(job.Request.IsFinal ? _options.FinalTimeout : _options.DraftTimeout);
        _job = cancel;
        // Task.Run because a translator may work before its first await, and that must not hold up this thread.
        var call = Task.Run(() => _translator!.TranslateAsync(job.Request, cancel.Token));
        _translating = call;
        _ = ReportAsync(job, call, cancel);
    }

    private async Task ReportAsync(TranslationPlanner.Job job, Task<string> call, CancellationTokenSource cancel)
    {
        string? translation = null;
        bool broken = false;
        using var tooLate = new CancellationTokenSource();
        using (cancel.Token.Register(() => tooLate.CancelAfter(CancelGrace)))
        {
            try { translation = await call.WaitAsync(tooLate.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { broken = job.Request.IsFinal; }
            catch (Exception) { broken = true; }
        }
        _inbox.Add(() =>
        {
            _job = null;
            cancel.Dispose();
            _planner.Done(job, translation, broken);
        });
    }

    // ---------- Events ----------

    private static void Raise(Action? handlers)
    {
        foreach (var handler in Delegate.EnumerateInvocationList(handlers)) Raise<object?>(_ => handler(), null);
    }

    /// <summary>A handler that throws must not stop the subtitles or keep the line from the other handlers.</summary>
    private static void Raise<T>(Action<T>? handlers, T value)
    {
        foreach (var handler in Delegate.EnumerateInvocationList(handlers))
        {
            try { handler(value); }
            catch (Exception e) { Trace.TraceError($"A subtitle handler failed: {e}"); }
        }
    }
}
