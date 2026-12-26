using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.Input;
using H.NotifyIcon;

namespace LiveSubs.App.Services;

/// <summary>The icon next to the clock.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly Shell _shell;
    private readonly TaskbarIcon _icon;
    private readonly MenuItem _start = new();
    private readonly MenuItem _lock = new() { Header = "_Lock subtitles", IsCheckable = true };
    private readonly MenuItem _show = new() { Header = "S_how subtitles", IsCheckable = true };

    /// <param name="theme">Its resources give the menu the look of the main window; a tray menu has no window of its own.</param>
    public TrayIcon(Shell shell, Window theme, Action open, Action quit)
    {
        _shell = shell;
        _start.Click += (_, _) => _ = shell.ToggleAsync();
        _lock.Click += (_, _) => shell.SetLocked(_lock.IsChecked);
        _show.Click += (_, _) => shell.SetSubtitlesVisible(_show.IsChecked);
        var openItem = new MenuItem { Header = "_Open LiveSubs", FontWeight = FontWeights.SemiBold };
        openItem.Click += (_, _) => open();
        var quitItem = new MenuItem { Header = "_Quit" };
        quitItem.Click += (_, _) => quit();

        Menu = new ContextMenu { Items = { openItem, new Separator(), _start, _lock, _show, new Separator(), quitItem } };
        Menu.Opened += (_, _) => Refresh();
        Menu.Resources = theme.Resources;

        using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/LiveSubs;component/Assets/LiveSubs.ico")).Stream;
        _icon = new TaskbarIcon
        {
            Icon = new System.Drawing.Icon(stream, SystemParameters.SmallIconWidth > 16 ? 32 : 16, SystemParameters.SmallIconHeight > 16 ? 32 : 16),
            ContextMenu = Menu,
            NoLeftClickDelay = true,
            LeftClickCommand = new RelayCommand(open),
        };
        // Efficiency mode would put the whole program on slow cores, and speech recognition needs the fast ones.
        // Without a taskbar there is no icon; the window alone is enough to work with.
        try { _icon.ForceCreate(enablesEfficiencyMode: false); }
        catch (InvalidOperationException e) { Log.Error("No icon next to the clock", e); }

        shell.StateChanged += Refresh;
        shell.SettingsChanged += Refresh;
        Refresh();
    }

    internal ContextMenu Menu { get; }

    /// <summary>False when Windows did not take the icon. Then the window must not hide behind it.</summary>
    public bool IsThere => _icon.IsCreated;

    public void Tell(string text) => _icon.ShowNotification("LiveSubs", text);

    private void Refresh()
    {
        _start.Header = _shell.IsRunning ? "_Stop" : "_Start";
        _lock.IsChecked = _shell.Settings.Locked;
        _show.IsChecked = _shell.Settings.OverlayVisible;
        _icon.ToolTipText = _shell.Host.State switch
        {
            HostState.Listening => "LiveSubs is listening",
            HostState.Preparing => "LiveSubs is getting ready",
            HostState.Problem => "LiveSubs has a problem",
            _ => "LiveSubs",
        };
    }

    public void Dispose()
    {
        // Quitting still changes the state, and a disposed icon does not take a new text.
        _shell.StateChanged -= Refresh;
        _shell.SettingsChanged -= Refresh;
        _icon.Dispose();
    }
}
