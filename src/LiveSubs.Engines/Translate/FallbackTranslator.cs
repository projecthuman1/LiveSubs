using System.Diagnostics;
using LiveSubs.Core;

namespace LiveSubs.Engines.Translate;

/// <summary>Uses the first translator until it cannot start, breaks, or proves too slow, then the second one for good.
/// The second is only made when needed (it may have to be downloaded). No request is lost in the change.</summary>
public sealed class FallbackTranslator(ITranslator first, Func<CancellationToken, Task<ITranslator?>> second) : ITranslator
{
    // Too slow = more than half of the first 10 requests took longer than this, so their median did too.
    private static readonly TimeSpan SlowLimit = TimeSpan.FromMilliseconds(700);
    private const int Samples = 10;
    private static readonly TimeSpan TryAgainAfter = TimeSpan.FromSeconds(30);

    private readonly CancellationTokenSource _closing = new();
    private readonly Lock _lock = new();
    private readonly ITranslator _first = first;
    private volatile ITranslator _active = first;
    private Task<ITranslator?>? _change;
    private DateTime _changeFailed;
    private int _seen, _slow;

    public string Name => _active.Name;
    public bool GoesOn => _active.GoesOn;

    /// <summary>The second translator has taken over. Raised on a background thread.</summary>
    public event Action? Switched;

    /// <summary>Why the first one was given up, or the second could not be had. For the log.</summary>
    public event Action<Exception>? Failed;

    public bool Supports(string? from, string to) => _active.Supports(from, to);

    public async Task LoadAsync(CancellationToken ct)
    {
        if (_active != _first) return;
        try
        {
            await _first.LoadAsync(ct).ConfigureAwait(false);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            if (await Change(e).WaitAsync(ct).ConfigureAwait(false) is null) throw;
        }
    }

    public async Task<string> TranslateAsync(TranslationRequest r, CancellationToken ct)
    {
        if (_active != _first) return await _active.TranslateAsync(r, ct).ConfigureAwait(false);

        var started = Stopwatch.GetTimestamp();
        try
        {
            var answer = await _first.TranslateAsync(r, ct).ConfigureAwait(false);
            Measure(Stopwatch.GetElapsedTime(started), finished: true);
            return answer;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Drafts given up on because a newer one came: with a slow translator that may be all of them.
            Measure(Stopwatch.GetElapsedTime(started), finished: false);
            throw;
        }
        catch (Exception e)
        {
            // Giving up on this request does not stop the change itself.
            var other = await Change(e).WaitAsync(ct).ConfigureAwait(false);
            if (other is null) throw;
            return await other.TranslateAsync(r, ct).ConfigureAwait(false);
        }
    }

    private void Measure(TimeSpan took, bool finished)
    {
        lock (_lock)
        {
            if (_seen >= Samples || (!finished && took <= SlowLimit)) return;
            _seen++;
            if (took <= SlowLimit || ++_slow != Samples / 2 + 1) return;
        }
        _ = Change(null); // in the background: the first one still works until the second is ready
    }

    /// <summary>Makes and loads the second translator once, however many ask. Null when there is none.</summary>
    private Task<ITranslator?> Change(Exception? why)
    {
        lock (_lock)
        {
            if (_change is not null) return _change;
            if (DateTime.UtcNow - _changeFailed < TryAgainAfter) return Task.FromResult<ITranslator?>(null);
            return _change = Task.Run(() => ChangeAsync(why));
        }
    }

    private async Task<ITranslator?> ChangeAsync(Exception? why)
    {
        if (why is not null) Failed?.Invoke(why);
        ITranslator? other = null;
        try
        {
            other = await second(_closing.Token).ConfigureAwait(false);
            if (other is not null) await other.LoadAsync(_closing.Token).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            // The caller reports why the first one failed, which is the real problem.
            if (!_closing.IsCancellationRequested) Failed?.Invoke(e);
            if (other is not null) await other.DisposeAsync().ConfigureAwait(false);
            other = null;
        }
        if (other is null)
        {
            lock (_lock) (_change, _changeFailed) = (null, DateTime.UtcNow);
            return null;
        }
        _active = other;
        // Frees the graphics card. A request still running there fails and is done again by the second one.
        await _first.DisposeAsync().ConfigureAwait(false);
        Switched?.Invoke();
        return other;
    }

    public async ValueTask DisposeAsync()
    {
        await _closing.CancelAsync().ConfigureAwait(false);
        Task? change;
        lock (_lock) change = _change;
        if (change is not null) await change.ConfigureAwait(false);
        await _active.DisposeAsync().ConfigureAwait(false);
    }
}
