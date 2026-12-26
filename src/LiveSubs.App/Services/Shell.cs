using System.Windows.Threading;
using LiveSubs.App.Hotkeys;
using LiveSubs.App.Overlay;
using LiveSubs.App.ViewModels;
using LiveSubs.Core;
using LiveSubs.Engines.Storage;
using LiveSubs.Engines.Updates;

namespace LiveSubs.App.Services;

/// <summary>Holds the parts of the app together. The windows, the tray icon and the hotkeys all act through this, so they
/// always agree. Use it on the UI thread only.</summary>
public sealed class Shell : IAsyncDisposable
{
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly SettingsStore _store;
    private readonly DispatcherTimer _save;
    private readonly HotkeyService _hotkeys;

    public Shell(SettingsStore store, AppSettings settings, IHistoryStore history, IEngineParts parts, IUpdateSource? updates = null)
    {
        (_store, Settings, History, Parts) = (store, settings, history, parts);
        Updates = new UpdateViewModel(updates ?? new GitHubUpdates(), typeof(Shell).Assembly.GetName().Version!, AppPaths.Updates);
        _save = new DispatcherTimer(TimeSpan.FromMilliseconds(600), DispatcherPriority.Background, (_, _) => SaveNow(), _dispatcher) { IsEnabled = false };

        Host = new EngineHost(history, parts, () => Settings.SaveHistory,
            async (needed, ct) => await await _dispatcher.InvokeAsync(() => AskForFiles?.Invoke(needed, ct) ?? Task.FromResult(false)));
        Host.StateChanged += () => _dispatcher.BeginInvoke(() =>
        {
            if (Host.State == HostState.Listening && !Settings.SetupDone)
            {
                // It works, so there is nothing left to set up, whichever window got the files.
                Settings.SetupDone = true;
                SaveNow();
            }
            if (!IsRunning) Overlay!.Clear();
            StateChanged?.Invoke();
        });
        // Lines that arrive after Stop still belong in the history, but no longer on the screen.
        Host.LineChanged += line => _dispatcher.BeginInvoke(() =>
        {
            if (IsRunning) Overlay!.Show(line);
            LineChanged?.Invoke(line);
        });
        Host.LineFinished += (line, saved) => _dispatcher.BeginInvoke(() => LineFinished?.Invoke(line, saved));
        Host.SpeakerFound += (sentence, speaker) => _dispatcher.BeginInvoke(() => Overlay!.SetSpeaker(sentence, speaker));
        Host.LineCorrected += line => _dispatcher.BeginInvoke(() => LineCorrected?.Invoke(line));

        Overlay = new OverlayController(settings, Changed);
        _hotkeys = new HotkeyService();
        _hotkeys.Pressed += OnHotkey;
        ApplyHotkeys();
    }

    public AppSettings Settings { get; }
    public IHistoryStore History { get; }
    public IEngineParts Parts { get; }
    public EngineHost Host { get; }
    public OverlayController Overlay { get; }
    public UpdateViewModel Updates { get; }

    /// <summary>Shows the download window. Set by App.</summary>
    public Func<NeededFiles, CancellationToken, Task<bool>>? AskForFiles { get; set; }

    public bool IsRunning => Host.State is HostState.Preparing or HostState.Listening;
    public HotkeyState StateOf(HotkeyAction action) => _hotkeys.StateOf(action);
    /// <summary>What to press, or empty while the shortcut does not work. For texts that name it.</summary>
    public string KeysOf(HotkeyAction action) => _hotkeys.KeysOf(action);
    public IReadOnlyList<string> TakenKeys => _hotkeys.TakenKeys;

    public event Action? SettingsChanged;
    public event Action? StateChanged;
    public event Action<SubtitleLine>? LineChanged;
    public event Action<SubtitleLine, HistoryLine>? LineFinished;
    public event Action<HistoryLine>? LineCorrected;

    public Task ToggleAsync() => IsRunning ? Host.StopAsync() : Host.StartAsync(Settings);

    /// <summary>Changes settings and makes everything follow: subtitles, engines, windows, file.</summary>
    public void Change(Action<AppSettings> change, bool showSample = false)
    {
        change(Settings);
        Overlay.ApplySettings();
        if (showSample) Overlay.ShowSample();
        Changed();
    }

    public void SetLocked(bool locked) => Overlay.SetLocked(locked);

    public void SetSubtitlesVisible(bool visible) => Overlay.SetVisible(visible);

    /// <summary>While a new shortcut is being pressed, the old ones must not do anything.</summary>
    public void PauseHotkeys()
    {
        foreach (var action in Enum.GetValues<HotkeyAction>()) _hotkeys.Set(action, "");
    }

    public void ApplyHotkeys()
    {
        foreach (var action in _hotkeys.Apply(Settings)) Log.Info($"The shortcut for {action} does not work");
        Overlay.SetKeys(KeysOf(HotkeyAction.Lock), KeysOf(HotkeyAction.ShowHide));
        SettingsChanged?.Invoke();   // the tips name the keys
    }

    private void OnHotkey(HotkeyAction action)
    {
        switch (action)
        {
            case HotkeyAction.Lock: SetLocked(!Settings.Locked); break;
            case HotkeyAction.ShowHide: SetSubtitlesVisible(!Settings.OverlayVisible); break;
            case HotkeyAction.StartStop: _ = ToggleAsync(); break;
        }
    }

    /// <summary>Settings were changed by someone (also by the bar on the subtitles).</summary>
    private void Changed()
    {
        _save.Stop();
        _save.Start();
        _ = Host.ApplyAsync(Settings);
        SettingsChanged?.Invoke();
    }

    public void SaveNow()
    {
        _save.Stop();
        try { _store.Save(Settings); }
        catch (Exception e) { Log.Error("Could not save the settings", e); }
    }

    public async ValueTask DisposeAsync()
    {
        _hotkeys.Dispose();
        Updates.Dispose();
        SaveNow();
        await Host.DisposeAsync();
        History.Dispose();
        Overlay.Dispose();
    }
}
