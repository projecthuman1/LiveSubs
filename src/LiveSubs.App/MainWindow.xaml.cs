using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using LiveSubs.App.Overlay;
using LiveSubs.App.Services;
using LiveSubs.App.ViewModels;
using LiveSubs.App.Views;
using LiveSubs.Core;

namespace LiveSubs.App;

public partial class MainWindow : Window
{
    private readonly Shell _shell;
    private readonly MainViewModel _main;
    private readonly HistoryViewModel _history;
    private readonly DispatcherTimer _tick;
    private long? _session;

    public MainWindow(Shell shell)
    {
        _shell = shell;
        ThemeMode = Theme.Mode;
        InitializeComponent();

        DataContext = _main = new MainViewModel(shell);
        History.DataContext = _history = new HistoryViewModel(shell.History, () => shell.Host.SessionId, () => SubtitleStyle.ColoursOf(shell.Settings));
        shell.LineChanged += _history.OnLine;
        shell.LineFinished += OnFinished;
        shell.LineCorrected += _history.OnCorrected;
        shell.SettingsChanged += _history.OnSettings;
        shell.StateChanged += OnState;
        _main.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(MainViewModel.IsRunning) or "") ShowStartButton(); };
        shell.Updates.Confirm = update => AskWindow.Ask(this, $"Update to version {update.Version}?",
            "LiveSubs closes for about half a minute and comes back by itself. Your settings and history stay."
            + (UpdateViewModel.PlainNotes(update.Notes) is { Length: > 0 } notes ? $"\n\nWhat is new:\n{notes}" : ""), "Update now");
        ShowStartButton();
        _ = _history.RefreshSessionsAsync();
        _ = _main.RefreshSoundsAsync();

        _tick = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
        _tick.Tick += (_, _) => _main.Tick();
        IsVisibleChanged += (_, _) => SetTicking();
        StateChanged += (_, _) => SetTicking();
        LocationChanged += (_, _) => SaveBounds();
        SizeChanged += (_, _) => SaveBounds();
    }

    /// <summary>For problems outside the engines.</summary>
    public void ShowProblem(string text) => _main.ShowProblem(text);

    private void OnFinished(SubtitleLine line, HistoryLine saved)
    {
        _history.OnFinished(line, saved);
        // With other languages a new session begins, and the one before it moves to the list.
        if (_session == _shell.Host.SessionId) return;
        _session = _shell.Host.SessionId;
        _ = _history.RefreshSessionsAsync();
    }

    private void OnState()
    {
        _history.IsListening = _shell.IsRunning;
        SetTicking();
    }

    /// <summary>The loudness bar needs no work while nobody can see it.</summary>
    private void SetTicking()
    {
        _tick.IsEnabled = _shell.IsRunning && IsVisible && WindowState != WindowState.Minimized;
        if (!_tick.IsEnabled) _main.Tick();
    }

    private void ShowStartButton()
    {
        var running = _main.IsRunning;
        StartText.Text = running ? "Stop" : "Start";
        StartIcon.Text = running ? "\uE71A" : "\uE768";
        System.Windows.Automation.AutomationProperties.SetName(StartButton, StartText.Text);
        // Only Start is coloured: it is what to do first. Stop should not shout during a whole film.
        StartButton.SetResourceReference(StyleProperty, running ? "DefaultButtonStyle" : "AccentButtonStyle");
    }

    private void SoundPicker_Opening(object? sender, EventArgs e) => _ = _main.RefreshSoundsAsync();

    // ---------- Settings page ----------

    private void Settings_Click(object sender, RoutedEventArgs e) => ShowSettings(true);

    private void ShowSettings(bool show)
    {
        if (show)
        {
            var page = new SettingsPage(_shell, _history);
            page.BackClicked += () => ShowSettings(false);
            SettingsHost.Content = page;
        }
        SettingsHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        MainPage.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        if (show) return;
        (SettingsHost.Content as SettingsPage)?.Close();
        SettingsHost.Content = null;
        SettingsButton.Focus();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var inSettings = SettingsHost.Content is not null;
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && !inSettings) History.FocusSearch();
        else if (e.Key == Key.OemComma && Keyboard.Modifiers == ModifierKeys.Control && !inSettings) ShowSettings(true);
        else return;
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // Not the preview event: an open list or a shortcut being set gets Esc first.
        if (e is not { Handled: false, Key: Key.Escape } || SettingsHost.Content is null) return;
        ShowSettings(false);
        e.Handled = true;
    }

    // ---------- Place on the screen ----------
    // Saved in pixels: WPF's own numbers mean something else on every screen with another scaling.

    public void SaveBounds()
    {
        var window = new WindowInteropHelper(this).Handle;
        if (!IsLoaded || !Native.IsNormal(window) || !Native.GetWindowRect(window, out var place)) return;
        var s = _shell.Settings;
        (s.WindowLeft, s.WindowTop, s.WindowWidth, s.WindowHeight) = (place.Left, place.Top, place.Width, place.Height);
    }

    /// <summary>Back to where it was, or the middle of the screen where WPF has put it. Before it is shown, so nothing jumps.</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var window = new WindowInteropHelper(this).Handle;
        Native.GetWindowRect(window, out var middle);
        var monitors = Native.Monitors();
        var s = _shell.Settings;
        var saved = s is { WindowLeft: { } left, WindowTop: { } top, WindowWidth: { } width, WindowHeight: { } height }
            ? MainWindowPlacement.Fit(PxRect.Of((int)left, (int)top, (int)width, (int)height), monitors) : null;
        if ((saved ?? MainWindowPlacement.Fit(middle, monitors)) is not { } place || place == middle) return;
        Native.Move(window, place);
        // On a screen with another scaling Windows has now changed the size.
        if (Native.GetWindowRect(window, out var now) && now != place) Native.Move(window, place);
    }
}
