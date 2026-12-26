using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveSubs.App.Controls;
using LiveSubs.App.Hotkeys;
using LiveSubs.App.Services;
using LiveSubs.Core;
using LiveSubs.Engines.Audio;

namespace LiveSubs.App.ViewModels;

/// <summary>Colour of the dot next to the status text.</summary>
public enum Mood { Quiet, Busy, Good, Careful, Bad }

/// <summary>The upper part of the main window: what to listen to, Start and Stop, and how it is going.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private static readonly TimeSpan SilenceBeforeHint = TimeSpan.FromSeconds(6);
    private readonly Shell _shell;
    private DateTime _lastSound = DateTime.UtcNow;

    [ObservableProperty] private IReadOnlyList<PickerItem> _sounds;
    [ObservableProperty] private string _status = "";
    /// <summary>What is wrong and what to do about it. Empty when all is well.</summary>
    [ObservableProperty] private string _notice = "";
    [ObservableProperty] private Mood _mood;
    /// <summary>0 to 1, as it should look, not as it is measured.</summary>
    [ObservableProperty] private double _meter;

    public MainViewModel(Shell shell)
    {
        _shell = shell;
        _sounds = Choices.Sounds(shell.Settings.Source, [], []);
        shell.SettingsChanged += () => OnPropertyChanged(string.Empty);
        shell.StateChanged += () =>
        {
            _lastSound = DateTime.UtcNow;
            OnPropertyChanged(nameof(IsRunning));
            UpdateStatus();
        };
        UpdateStatus();
    }

    private AppSettings S => _shell.Settings;
    public UpdateViewModel Updates => _shell.Updates;

    public IReadOnlyList<PickerItem> FromChoices => Choices.From;
    public IReadOnlyList<PickerItem> ToChoices => Choices.To;
    public string From { get => Choices.FromKey(S); set => Change(From, value, s => Choices.SetFrom(s, value)); }
    public string To { get => S.To; set => Change(To, value, s => s.To = value); }
    public string Sound { get => Choices.SoundKey(S.Source); set => Change(Sound, value, s => Choices.SetSound(s, value)); }
    public bool ShowOriginal { get => S.ShowOriginal; set => Change(ShowOriginal, value, s => s.ShowOriginal = value); }
    public bool Locked { get => S.Locked; set { if (value != S.Locked) _shell.SetLocked(value); } }
    public bool SubtitlesVisible { get => S.OverlayVisible; set { if (value != S.OverlayVisible) _shell.SetSubtitlesVisible(value); } }
    public string LockTip => "Keeps the subtitles in place. Mouse clicks go through them." + Shortcut(HotkeyAction.Lock);
    public string VisibleTip => "Shows the subtitles on the screen. They are written down here either way." + Shortcut(HotkeyAction.ShowHide);
    public string StartTip => (IsRunning ? "Stops listening." : "Starts listening.") + Shortcut(HotkeyAction.StartStop);

    public bool IsRunning => _shell.IsRunning;
    public bool CanSwap => Languages.All.Any(l => l.Code == S.From && l.CanTranslate) && Choices.From.Any(i => i.Key == S.To);

    [RelayCommand] private Task Toggle() => _shell.ToggleAsync();

    [RelayCommand]
    private void Swap()
    {
        if (CanSwap) _shell.Change(s => (s.From, s.To) = (s.To, s.From));
    }

    /// <summary>Asks Windows which apps are playing. Call before the list is shown.</summary>
    public async Task RefreshSoundsAsync()
    {
        try
        {
            var (apps, devices) = await Task.Run(() => (SoundSources.Apps(), SoundSources.Devices()));
            Sounds = Choices.Sounds(S.Source, apps, devices);
        }
        catch (Exception e) { Log.Error("Could not list the sound sources", e); }
    }

    /// <summary>Call about 20 times per second while the window can be seen.</summary>
    public void Tick()
    {
        var level = _shell.Host.State == HostState.Listening ? _shell.Host.Level : 0;
        if (level > 0.003) _lastSound = DateTime.UtcNow;
        // Loudness is heard in steps of multiplication, so the bar shows -50 to 0 dB. It falls slower than it rises.
        var target = level <= 0 ? 0 : Math.Clamp((20 * Math.Log10(level) + 50) / 50, 0, 1);
        var next = target > Meter ? target : Math.Max(target, Meter - 0.05);
        if (Math.Abs(next - Meter) > 0.002) Meter = next;
        UpdateStatus();
    }

    /// <summary>Something outside the engines went wrong.</summary>
    public async void ShowProblem(string text)
    {
        _problem = (text, DateTime.UtcNow);
        UpdateStatus();
        await Task.Delay(TimeSpan.FromSeconds(10.5));
        UpdateStatus();
    }
    private (string Text, DateTime At)? _problem;

    private void UpdateStatus()
    {
        var host = _shell.Host;
        if (_problem is { } p && DateTime.UtcNow - p.At > TimeSpan.FromSeconds(10)) _problem = null;
        (Status, Mood) = host.State switch
        {
            HostState.Stopped => ("Ready", Mood.Quiet),
            HostState.Preparing => (host.Status, Mood.Busy),
            HostState.Problem => ("Stopped", Mood.Bad),
            _ when host.HasNotice => ("Listening", Mood.Careful),
            _ when DateTime.UtcNow - _lastSound > SilenceBeforeHint => ("Listening. No sound right now.", Mood.Careful),
            _ => ("Listening", Mood.Good),
        };
        Notice = _problem is { } problem ? problem.Text : host.State == HostState.Problem || host.HasNotice ? host.Status : "";
    }

    private string Shortcut(HotkeyAction action) => _shell.KeysOf(action) is { Length: > 0 } keys ? $" ({keys})" : "";

    private void Change<T>(T old, T value, Action<AppSettings> change)
    {
        if (!Equals(old, value) && value is not null) _shell.Change(change);
    }
}
