namespace LiveSubs.Engines.Speech;

/// <summary>Runs native work one at a time on the thread pool. A cancelled caller returns at once while the native call
/// finishes in the background; closing waits for it, so native memory is never freed while in use.</summary>
internal sealed class DecodeGate(string owner)
{
    readonly SemaphoreSlim _turn = new(1, 1);
    bool _closed;

    public async Task<T> RunAsync<T>(Func<T> work, CancellationToken ct)
    {
        await _turn.WaitAsync(ct).ConfigureAwait(false);
        if (_closed) { _turn.Release(); throw new ObjectDisposedException(owner); }
        var running = Task.Run(() =>
        {
            try { return work(); }
            finally { _turn.Release(); }
        }, CancellationToken.None);
        // Nobody may be waiting any more when it fails.
        _ = running.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        return await running.WaitAsync(ct).ConfigureAwait(false);
    }

    public async Task CloseAsync(Action free)
    {
        await _turn.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_closed) return;
            _closed = true;
            free();
        }
        finally { _turn.Release(); }
    }
}
