using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using LiveSubs.App.Services;
using LiveSubs.Core;
using LiveSubs.Engines.Storage;

namespace LiveSubs.App;

public partial class App : Application
{
    private readonly SingleInstance _instance = new();
    private readonly Queue<DateTime> _crashes = new();
    private Shell? _shell;
    private MainWindow? _window;
    private TrayIcon? _tray;
    private SetupWindow? _firstSetup;   // while it is open
    private DispatcherTimer? _updates;
    private bool _isInstalled;          // by the installer, so it can also be updated by it
    private bool _started;              // the main window has been shown
    private bool _toldAboutTray;
    private bool _quitting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (!_instance.IsFirst)
        {
            _instance.WakeFirst();
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnCrash;
        AppDomain.CurrentDomain.UnhandledException += (_, x) => { if (x.ExceptionObject is Exception ex) Log.Error("Crashed", ex); };
        TaskScheduler.UnobservedTaskException += (_, x) => { Log.Error("Unnoticed problem", x.Exception); x.SetObserved(); };
        Log.Info($"LiveSubs {typeof(App).Assembly.GetName().Version?.ToString(3)} starts on {Environment.OSVersion.VersionString}");

        var store = new SettingsStore(AppPaths.SettingsFile);
        var settings = store.Load();
        var isFirstStart = !settings.SetupDone;
        if (isFirstStart) settings.OverlayVisible = false;   // one thing at a time; they appear after the setup
        var history = new HistoryStore(AppPaths.HistoryFile);
        if (history.CannotSave is { } reason) Log.Error("Could not open the history", reason);
        _shell = new Shell(store, settings, history, new EngineParts()) { AskForFiles = AskForFiles };

        _window = new MainWindow(_shell);
        _window.Closing += (_, x) =>
        {
            if (_quitting) return;
            x.Cancel = true;
            if (_shell.Settings.CloseToTray && _tray is { IsThere: true }) HideToTray(); else Quit();
        };
        _tray = new TrayIcon(_shell, _window, ShowMain, Quit);
        _instance.OnWake(() => Dispatcher.BeginInvoke(ShowMain));
        _isInstalled = Directory.EnumerateFiles(AppContext.BaseDirectory, "unins*.exe").Any();
        if (!_isInstalled) _shell.Updates.WhyNot = "This LiveSubs was not put here by its installer, so it cannot update itself.";
        _shell.Updates.Install = InstallUpdate;     // now: the main window can be opened during the first setup

        // The first start asks for the languages and gets the files. Closing it is fine: Start asks again.
        if (isFirstStart)
        {
            // Started already, from the tray or with the shortcut: then they are wanted now.
            _shell.StateChanged += () => { if (_firstSetup is not null && _shell.Host.State == HostState.Listening) _shell.SetSubtitlesVisible(true); };
            _firstSetup = new SetupWindow(_shell);
            _firstSetup.Run();
            _firstSetup = null;
            if (_quitting) return;
            _shell.SetSubtitlesVisible(true);
        }
        _window.Show();
        _started = true;
        StartUpdates(justUpdated: e.Args.Contains(UpdatedArgument));

        var problems = new List<string>();
        if (history.CannotSave is not null) problems.Add("The history file cannot be opened, so what is said now is gone after closing LiveSubs. Another program may be using it.");
        if (_shell.TakenKeys is { Count: > 0 } keys) problems.Add($"{string.Join(" and ", keys)} {(keys.Count == 1 ? "is" : "are")} already in use. Choose other keys in Settings.");
        if (problems.Count > 0) _window.ShowProblem(string.Join(Environment.NewLine, problems));
    }

    /// <summary>The installer starts LiveSubs with this after an update.</summary>
    private const string UpdatedArgument = "--updated";

    private void StartUpdates(bool justUpdated)
    {
        var updates = _shell!.Updates;
        if (justUpdated) updates.SayUpdated();
        if (!_isInstalled) return;

        // Not at once: the start has enough to do, and the installer of the last update may still be closing.
        _updates = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(15) };
        _updates.Tick += (_, _) =>
        {
            _updates.Interval = TimeSpan.FromDays(1);
            if (!_quitting && _shell.Settings.LookForUpdates) _ = updates.CheckAsync(quietly: true);
        };
        _updates.Start();
    }

    /// <summary>The installer waits until LiveSubs is gone, puts the new version in the same folder and starts it.</summary>
    private void InstallUpdate(string setup)
    {
        var start = new ProcessStartInfo(setup)
        {
            UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(setup)!,
            ArgumentList =
            {
                "/SILENT", "/NORESTART", "/DIR=" + Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
                "/UPDATE=" + _instance.Name, "/LOG=" + Path.Combine(AppPaths.Updates, "install.log"),
            },
        };
        Process.Start(start)?.Dispose();
        Log.Info("An update is being installed");
        Quit();
    }

    private Task<bool> AskForFiles(NeededFiles needed, CancellationToken ct)
    {
        if (_firstSetup is { IsVisible: true })
        {
            // It gets the same files. A second window would only get in its way.
            ToFront(_firstSetup);
            return Task.FromResult(false);
        }
        return Task.FromResult(new SetupWindow(_shell!, needed, ct) { Owner = _window is { IsVisible: true } ? _window : null }.Run());
    }

    private void ShowMain()
    {
        if (_window is null || _quitting) return;
        _window.Show();
        _started = true;
        ToFront(_window);
        // While the setup window is open, that is the one to look at.
        if (Windows.OfType<SetupWindow>().FirstOrDefault(w => w.IsVisible) is { } setup) ToFront(setup);
    }

    private static void ToFront(Window window)
    {
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private void HideToTray()
    {
        _window!.Hide();
        if (_toldAboutTray) return;
        _toldAboutTray = true;
        _tray!.Tell("LiveSubs is still here, next to the clock. Right-click the icon to quit.");
    }

    private async void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        _updates?.Stop();
        _window!.SaveBounds();
        _window.Hide();
        _tray!.Dispose();
        // Engines sometimes hang while closing. Nobody should have to end the program by hand for that.
        try { await _shell!.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(8)); }
        catch (Exception e) { Log.Error("While quitting", e); }
        _instance.Dispose();
        Log.Info("LiveSubs ends");
        Shutdown();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        if (_shell is null || _quitting) return;
        _quitting = true;
        _window?.SaveBounds();
        _shell.SaveNow();
        // Windows waits only a few seconds. Off this thread, because the history must not wait for the window.
        Task.Run(async () => await _shell.Host.DisposeAsync()).Wait(TimeSpan.FromSeconds(3));
    }

    /// <summary>One failed click should not end a running film's subtitles. The same failure again and again should.</summary>
    private void OnCrash(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unexpected problem", e.Exception);
        if (!_started && _firstSetup is not { IsVisible: true })
        {
            e.Handled = true;
            CannotStart(e.Exception);
            return;
        }
        _crashes.Enqueue(DateTime.UtcNow);
        while (DateTime.UtcNow - _crashes.Peek() > TimeSpan.FromSeconds(10)) _crashes.Dequeue();
        if (_crashes.Count > 5) return;
        e.Handled = true;
        _window?.ShowProblem("Something went wrong. The log file in Settings has the details.");
    }

    /// <summary>Nothing is on the screen yet, so going on would leave a program nobody can see or close.</summary>
    private void CannotStart(Exception e)
    {
        if (_quitting) return;
        _quitting = true;
        _tray?.Dispose();
        _instance.Dispose();   // the next start is a fresh one, also while the message is still open
        MessageBox.Show($"LiveSubs could not start.\n\n{e.GetBaseException().Message}\n\nMore about it is in this file:\n{Log.File}", "LiveSubs", MessageBoxButton.OK, MessageBoxImage.Error);
        Shutdown(1);
    }
}
