using System.Diagnostics;
using System.Windows.Threading;
using LiveSubs.Core;
using LiveSubs.Core.Pipeline;

namespace LiveSubs.App.Overlay;

/// <summary>
/// The subtitles on screen, as seen by the rest of the app. Create it on the UI thread; every method may be called from any thread.
/// It writes the user's changes (place, width, size, buttons) into the settings and then calls settingsChanged on the UI thread.
/// </summary>
public sealed class OverlayController : IDisposable
{
    private static readonly PresenterFrame Sample = new("The original words appear here", "Your subtitles appear here", true, false)
    {
        Id = long.MinValue, Speaker = 1, Earlier = [new(long.MinValue + 1, "The sentence before stays here for a moment") { Speaker = 2 }]
    };
    private static readonly TimeSpan SampleTime = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan IdleAfter = TimeSpan.FromSeconds(10);

    private readonly AppSettings _settings;
    private readonly Action _settingsChanged;
    private readonly OverlayWindow _window;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly PresenterOptions _options = new();
    private readonly SubtitlePresenter _presenter;
    private TimeSpan _lastNews, _sampleUntil;
    private bool _locked, _visible, _lockExplained;

    /// <summary>Raised on the UI thread with the new state, whoever changed it.</summary>
    public event Action<bool>? LockedChanged, VisibleChanged;

    public bool Locked => _settings.Locked;

    /// <summary>The shortcuts that work right now, empty for one that does not, so nothing here names a dead key.</summary>
    public void SetKeys(string lockKeys, string showHideKeys) => OnUi(() =>
    {
        (_window.LockKeys, _window.ShowHideKeys) = (lockKeys, showHideKeys);
        _window.ApplySettings();
    });

    public OverlayController(AppSettings settings, Action settingsChanged)
    {
        _settings = settings;
        _settingsChanged = settingsChanged;
        (_locked, _visible) = (settings.Locked, settings.OverlayVisible);
        _presenter = new SubtitlePresenter(_options, () => _clock.Elapsed);
        _window = new OverlayWindow(settings);
        _options.Break = _window.AllLines;
        _window.Edited += settingsChanged;
        _window.LockClicked += () => SetLocked(true);
        _window.HideClicked += () => SetVisible(false);
        _timer = new DispatcherTimer(DispatcherPriority.Normal, _window.Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
        _timer.Tick += (_, _) => Refresh();
        Refresh();
    }

    public void Show(SubtitleLine line) => OnUi(() =>
    {
        _presenter.Push(line);
        _lastNews = _clock.Elapsed;
        Refresh();
    });

    /// <summary>It became known who said a sentence that was finished already.</summary>
    public void SetSpeaker(long sentence, int speaker) => OnUi(() =>
    {
        _presenter.SetSpeaker(sentence, speaker);
        Refresh();
    });

    /// <summary>Shows example text for a moment, to try out the look also when locked.</summary>
    public void ShowSample() => OnUi(() =>
    {
        _sampleUntil = _clock.Elapsed + SampleTime;
        Refresh();
    });

    /// <summary>Removes the text and forgets old sentences. Call it when a new session starts.</summary>
    public void Clear() => OnUi(() =>
    {
        _presenter.Clear();
        _sampleUntil = TimeSpan.Zero;
        Refresh();
    });

    public void ApplySettings() => OnUi(() =>
    {
        _window.ApplySettings();
        Refresh();
    });

    public void SetLocked(bool locked) => OnUi(() =>
    {
        // Compared with our own copy: the caller may have changed the shared settings object already.
        bool changed = _locked != locked;
        _settings.Locked = _locked = locked;
        _window.ApplySettings();
        Refresh();
        if (!changed) return;
        if (locked && !_lockExplained && _settings.OverlayVisible)
        {
            _lockExplained = true;
            _window.ShowMessage(_window.LockKeys.Length > 0
                ? $"Locked. Press {_window.LockKeys} to unlock."
                : "Locked. Unlock it in the LiveSubs window.");
        }
        _settingsChanged();
        LockedChanged?.Invoke(locked);
    });

    public void SetVisible(bool visible) => OnUi(() =>
    {
        bool changed = _visible != visible;
        _settings.OverlayVisible = _visible = visible;
        _window.ApplySettings();
        if (!changed) return;
        _settingsChanged();
        VisibleChanged?.Invoke(visible);
    });

    /// <summary>Back to the bottom middle of the main screen.</summary>
    public void ResetPosition() => OnUi(() =>
    {
        var normal = new AppSettings();
        (_settings.OverlayMonitor, _settings.OverlayCenterX, _settings.OverlayBottom) = (null, normal.OverlayCenterX, normal.OverlayBottom);
        _window.ApplySettings();
        _settingsChanged();
    });

    public void Dispose() => OnUi(() =>
    {
        _timer.Stop();
        _window.Close();
    });

    private void Refresh()
    {
        var now = _clock.Elapsed;
        _options.ShowOriginal = _settings.ShowOriginal;
        _options.EarlierLines = _window.EarlierLines;
        var frame = _presenter.Tick();
        bool sample = !frame.Visible && (!_settings.Locked || now < _sampleUntil);
        _window.SetText(sample ? Sample : frame);
        // Nothing happens by itself once the last sentence and the sample are gone.
        _timer.IsEnabled = frame.Visible || now < _sampleUntil || now - _lastNews < IdleAfter;
    }

    private void OnUi(Action action)
    {
        if (_window.Dispatcher.CheckAccess()) action();
        else _window.Dispatcher.BeginInvoke(action);
    }
}
