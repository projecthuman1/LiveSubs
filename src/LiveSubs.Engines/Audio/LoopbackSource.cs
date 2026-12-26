using System.Runtime.CompilerServices;
using System.Threading.Channels;
using LiveSubs.Core;
using NAudio.CoreAudioApi;

namespace LiveSubs.Engines.Audio;

/// <summary>Listens to what the PC plays. One reader at a time; reading again after the first one ended starts fresh.
/// Cancelling the token throws OperationCanceledException as usual; DisposeAsync ends the reading quietly.</summary>
public sealed class LoopbackSource(AudioSourceSpec spec) : IAudioSource
{
    /// <summary>No sound from Windows for this long means it is quiet, and zeros take over.</summary>
    private static readonly TimeSpan QuietAfter = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan ReadEvery = TimeSpan.FromMilliseconds(30);
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan LookForAppEvery = TimeSpan.FromSeconds(1);
    /// <summary>Process capture sends packets all the time, even silent ones. When they end without an error it is broken.</summary>
    private static readonly TimeSpan DeadAfter = TimeSpan.FromSeconds(5);
    private const int QueuedPackets = 1000;     // 10 seconds; if the reader is slower than that the oldest sound is lost

    private readonly string _app = AppName(spec);
    private readonly CancellationTokenSource _disposed = new();
    private Task _recording = Task.CompletedTask;
    private int _reading;
    private volatile bool _defaultDeviceChanged;
    private volatile float _level;
    private string? _problem;

    /// <summary>Opens the recording of one app. Tests put something in between.</summary>
    internal Func<int, ChannelWriter<Packet>, Task<Capture>> OpenApp { get; init; } =
        (app, output) => Capture.OpenProcessAsync(app, ProcessLoopbackMode.IncludeTargetProcessTree, output);
    internal TimeSpan TryAppAgain { get; init; } = TimeSpan.FromSeconds(15);

    public float Level => _level;

    /// <summary>Raised once per problem, on a background thread. Handlers must not throw or wait for the UI.</summary>
    public event Action<string>? Faulted;

    /// <summary>The problem last told by Faulted is over.</summary>
    public event Action? Recovered;

    public async IAsyncEnumerable<AudioChunk> ReadAsync([EnumeratorCancellation] CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed.IsCancellationRequested, this);
        if (Interlocked.Exchange(ref _reading, 1) == 1) throw new InvalidOperationException("Already reading.");

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposed.Token);
        var packets = Channel.CreateBounded<Packet>(
            new BoundedChannelOptions(QueuedPackets) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true },
            dropped => dropped.Return());
        var timeline = new CaptureTimeline(Capture.SampleRate, Capture.Now);
        // Task.Run: NAudio would post its events to the caller's UI thread if it were opened there.
        _recording = Task.Run(() => KeepRecordingAsync(packets.Writer, stop.Token), CancellationToken.None);
        try
        {
            while (true)
            {
                await Task.Delay(ReadEvery, stop.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                ct.ThrowIfCancellationRequested();
                if (stop.IsCancellationRequested) yield break;

                while (packets.Reader.TryRead(out var packet))
                {
                    timeline.Add(packet.Samples, packet.Start);
                    packet.Return();
                }
                timeline.FillTo(Capture.Now - QuietAfter.Ticks);

                while (timeline.TryTake(out var chunk))
                {
                    _level = PeakLevel.Next(_level, chunk.Value.Samples16k);
                    yield return chunk.Value;
                }
            }
        }
        finally
        {
            stop.Cancel();
            await _recording.ConfigureAwait(false);
            _level = 0;
            _problem = null;
            Volatile.Write(ref _reading, 0);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _disposed.Cancel();
        await _recording.ConfigureAwait(false);
    }

    /// <summary>Opens the recording and opens it again whenever it breaks, the default device changes or the app restarts.</summary>
    private async Task KeepRecordingAsync(ChannelWriter<Packet> output, CancellationToken stop)
    {
        using var devices = WatchDefaultDevice();
        Capture? capture = null;
        int app = 0, openedFor = 0;      // topmost process of the chosen app; stays 0 for the other kinds
        long nextLook = 0, nextTry = 0;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                if (spec.Kind == AudioSourceKind.OneApp && Capture.Now >= nextLook)
                {
                    nextLook = Capture.Now + LookForAppEvery.Ticks;
                    app = FindApp(app);
                    if (app == 0) Report($"{_app} is not open. Waiting for it to start.");
                }
                if (capture is not null && (IsBroken(capture) || openedFor != app))
                {
                    await capture.DisposeAsync().ConfigureAwait(false);
                    capture = null;
                }
                if (capture is null && (spec.Kind != AudioSourceKind.OneApp || app != 0))
                {
                    _defaultDeviceChanged = false;
                    capture = await OpenAsync(app, output).ConfigureAwait(false);
                    openedFor = app;
                    nextTry = Capture.Now + TryAppAgain.Ticks;
                }
                else if (capture is { IsProcessCapture: false } everything && spec.Kind == AudioSourceKind.OneApp && Capture.Now >= nextTry)
                {
                    nextTry = Capture.Now + TryAppAgain.Ticks;
                    if (await TryOpenAppAsync(app, output).ConfigureAwait(false) is { } alone)
                    {
                        capture = alone;
                        ReportFine();
                        await everything.DisposeAsync().ConfigureAwait(false);
                    }
                }
            }
            catch (Exception)
            {
                Report(spec.Kind == AudioSourceKind.OneDevice
                    ? "This speaker or headphone is not connected. Waiting for it."
                    : "No speaker or headphone found. Waiting for one.");
            }
            // After a failure this is also the pause before the next try.
            await Task.Delay(CheckEvery, stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        if (capture is not null) await capture.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>All sound stands in for the app. It goes on until this works, so nothing is missed.</summary>
    private async Task<Capture?> TryOpenAppAsync(int app, ChannelWriter<Packet> output)
    {
        try { return await OpenApp(app, output).ConfigureAwait(false); }
        catch (Exception) { return null; }
    }

    private bool IsBroken(Capture capture) =>
        capture.Stopped
        || (_defaultDeviceChanged && spec.Kind != AudioSourceKind.OneDevice)
        || (capture.IsProcessCapture && capture.SinceLastPacket > DeadAfter);

    private async Task<Capture> OpenAsync(int app, ChannelWriter<Packet> output)
    {
        if (spec.Kind == AudioSourceKind.OneDevice)
        {
            var device = Capture.OpenDevice(spec.Target, output);
            ReportFine();
            return device;
        }

        Capture capture;
        bool oneApp = spec.Kind == AudioSourceKind.OneApp;
        try
        {
            capture = oneApp
                ? await OpenApp(app, output).ConfigureAwait(false)
                : await Capture.OpenProcessAsync(Environment.ProcessId, ProcessLoopbackMode.ExcludeTargetProcessTree, output).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Older or unusual Windows: take everything the default device plays, our own sounds included.
            capture = Capture.OpenDevice(null, output);
            if (oneApp)
            {
                Report($"Could not listen to {_app} alone. Listening to all sound instead.");
                return capture;
            }
        }
        ReportFine();
        return capture;
    }

    /// <summary>The process to record for the chosen app, 0 when it is not running. An app can run more than once; the copy that
    /// plays wins, and the one we have stays as long as no other copy is the only one playing.</summary>
    private int FindApp(int current)
    {
        var tree = ProcessTree.Now();
        var roots = tree.Roots(_app);
        if (roots.Count <= 1) return roots.FirstOrDefault();

        var sound = SoundSources.Sessions()
            .Select(s => (Root: tree.WithParents(s.Pid).FirstOrDefault(p => roots.Contains(p)), s.Playing))
            .ToLookup(s => s.Root, s => s.Playing);
        return roots
            .OrderByDescending(r => sound[r].Any(playing => playing))
            .ThenByDescending(r => r == current)
            .ThenByDescending(r => sound[r].Any())
            .First();
    }

    private IDisposable? WatchDefaultDevice()
    {
        try
        {
            var enumerator = new MMDeviceEnumerator();
            enumerator.CreateNotificationClient(useSynchronizationContext: false).DefaultDeviceChanged += (_, e) =>
            {
                if (e.Flow == DataFlow.Render && e.Role == Role.Multimedia) _defaultDeviceChanged = true;
            };
            return enumerator;      // also ends the notifications
        }
        catch (Exception) { return null; }      // still works, only slower to notice a change
    }

    private void Report(string problem)
    {
        if (_problem == problem) return;
        _problem = problem;
        Faulted?.Invoke(problem);
    }

    private void ReportFine()
    {
        if (_problem is null) return;
        _problem = null;
        Recovered?.Invoke();
    }

    private static string AppName(AudioSourceSpec spec)
    {
        if (spec.Kind == AudioSourceKind.AllSound) return "";
        if (string.IsNullOrWhiteSpace(spec.Target)) throw new ArgumentException("Choose what to listen to first.");
        string name = Path.GetFileName(spec.Target.Trim());
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name : name + ".exe";
    }
}
