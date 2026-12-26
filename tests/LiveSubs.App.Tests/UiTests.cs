using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LiveSubs.App.Controls;
using LiveSubs.App.Hotkeys;
using LiveSubs.App.Overlay;
using LiveSubs.App.Services;
using LiveSubs.App.ViewModels;
using LiveSubs.Core;
using LiveSubs.Engines.Storage;

namespace LiveSubs.App.Tests;

/// <summary>The real windows, on a desktop of their own that nobody sees. All in one test class, because WPF allows one
/// Application per process.</summary>
public partial class UiTests
{
    private static readonly TaskCompletionSource<Dispatcher> Started = new();
    private static readonly ThreadStart Body = RunUi;     // a field, because Windows holds on to it
    private static readonly Lazy<Task<Dispatcher>> Ui = new(() =>
    {
        // Not a .NET thread: on those COM already has a hidden window, and then Windows refuses to change the desktop.
        if (CreateThread(0, 0, Marshal.GetFunctionPointerForDelegate(Body), 0, 0, 0) == 0) throw new Win32Exception();
        return Started.Task;
    });

    private static void RunUi()
    {
        try
        {
            if (!SetThreadDesktop(CreateDesktop("LiveSubs tests", 0, 0, 0, 0x10000000 /* GENERIC_ALL */, 0))) throw new Win32Exception();
            Thread.CurrentThread.SetApartmentState(ApartmentState.STA);
            Thread.CurrentThread.IsBackground = true;
            // Not LiveSubs' own App: that would start the whole program.
            _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown, Resources = new() { Source = new Uri("pack://application:,,,/LiveSubs;component/Styles.xaml") } };
            Started.SetResult(Dispatcher.CurrentDispatcher);
        }
        catch (Exception e) { Started.SetException(e); return; }
        Dispatcher.Run();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateThread(IntPtr security, nint stack, IntPtr start, IntPtr data, uint flags, IntPtr id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateDesktopW", SetLastError = true)]
    private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetThreadDesktop(IntPtr desktop);

    private static async Task OnUi(Func<Task> test) => await await (await Ui.Value).InvokeAsync(async () =>
    {
        ExceptionDispatchInfo? failure = null;
        void Note(object s, DispatcherUnhandledExceptionEventArgs e) { failure = ExceptionDispatchInfo.Capture(e.Exception); e.Handled = true; }
        Dispatcher.CurrentDispatcher.UnhandledException += Note;
        try { await test(); await Idle(); }
        finally { Dispatcher.CurrentDispatcher.UnhandledException -= Note; }
        failure?.Throw();
    });

    private static async Task Idle() => await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

    private static Shell NewShell(FakeParts parts, FakeHistory history, Action<AppSettings>? change = null, FakeUpdates? updates = null)
    {
        var settings = new AppSettings { OverlayVisible = false, HotkeyLock = "", HotkeyShowHide = "", HotkeyStartStop = "" };
        change?.Invoke(settings);
        return new(new SettingsStore(Path.Combine(AppContext.BaseDirectory, "data", Guid.NewGuid() + ".json")), settings, history, parts, updates ?? new FakeUpdates());
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(20);
        Assert.True(done());
    }

    private static void ShowAway(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        (window.Left, window.Top, window.ShowActivated, window.ShowInTaskbar) = (-5000, -5000, false, false);
        window.Show();
    }

    private static T Find<T>(DependencyObject root, Func<T, bool> which) where T : DependencyObject => All<T>(root).First(which);

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T hit) yield return hit;
            foreach (var deeper in All<T>(child)) yield return deeper;
        }
    }

    [Fact]
    public Task Start_speak_and_read_back() => OnUi(async () =>
    {
        var parts = new FakeParts();
        var shell = NewShell(parts, new FakeHistory());
        var window = new MainWindow(shell);
        ShowAway(window);
        await shell.ToggleAsync();
        await Idle();
        Assert.Equal("Stop", window.StartText.Text);

        for (var i = 1; i <= 60; i++) parts.Runs[0].Say(i, $"Satz {i}", $"Sentence {i}", true);
        parts.Runs[0].Say(61, "Und dann", "And", false);
        var lines = window.History.Lines;
        for (var i = 0; i < 100 && lines.Items.Count < 61; i++) await Task.Delay(20);
        await Task.Delay(200);

        var newest = (HistoryRow)lines.Items[^1];
        Assert.True(newest.IsOpen);
        // Follows: the newest row is there, the first ones do not even exist as controls.
        Assert.NotNull(lines.ItemContainerGenerator.ContainerFromItem(newest));
        Assert.Null(lines.ItemContainerGenerator.ContainerFromIndex(0));
        Assert.Equal(Visibility.Collapsed, window.History.NewestPill.Visibility);

        // Scrolling up stops the following, also when more is said.
        var scroller = Find<ScrollViewer>(lines, _ => true);
        scroller.ScrollToVerticalOffset(200);
        await Idle();
        parts.Runs[0].Say(61, "Und dann kam er.", "And then he came.", true);
        parts.Runs[0].Say(62, "Neu", "New", false);
        await Task.Delay(200);
        Assert.InRange(scroller.VerticalOffset, 150, 250);
        Assert.Equal(Visibility.Visible, window.History.NewestPill.Visibility);

        await shell.ToggleAsync();
        await Idle();
        Assert.Equal("Start", window.StartText.Text);
        window.Close();
        await shell.DisposeAsync();
    });

    [Fact]
    public Task Who_made_it_is_readable_on_every_background() => OnUi(() =>
    {
        // White and the green and cyan of contrast looks stand on black, so the gradient is light; black text stands on white.
        foreach (var (text, light) in new[] { (Colors.White, true), (Colors.Lime, true), (Colors.Cyan, true), (Colors.Yellow, true), (Colors.Black, false) })
        {
            var brush = (LinearGradientBrush)new MadeBy { Foreground = new SolidColorBrush(text) }.Maker.Foreground;
            Assert.All(brush.GradientStops, s => Assert.Equal(light, 0.299 * s.Color.R + 0.587 * s.Color.G + 0.114 * s.Color.B > 128));
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_heart_opens_the_page_for_support() => OnUi(async () =>
    {
        var opened = new List<string>();
        var usual = Links.Opener;
        Links.Opener = opened.Add;
        var window = new MainWindow(NewShell(new FakeParts(), new FakeHistory())) { Width = 860 };
        try
        {
            ShowAway(window);
            await Idle();
            window.MadeBy.Support.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal(["https://ko-fi.com/projectandbunny"], opened);
            // Whole and beside "Listen to", also in the smallest window.
            var label = Find<TextBlock>(window.MainPage, t => t.Text == "Listen to");
            double Edge(FrameworkElement e, double x) => e.TranslatePoint(new(x, 0), window.MainPage).X;
            Assert.True(Edge(window.MadeBy, 0) > Edge(label, 60));
            Assert.True(window.MadeBy.ActualWidth >= window.MadeBy.DesiredSize.Width - window.MadeBy.Margin.Left);
            Render(window.MainPage, "made-by-small");

            window.SettingsButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await Idle();
            var settings = (FrameworkElement)window.SettingsHost.Content;
            var about = Find<MadeBy>(settings, _ => true);
            about.BringIntoView();
            await Task.Delay(100);
            about.Support.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal(2, opened.Count);
            Render(settings, "made-by-about");
        }
        finally { Links.Opener = usual; window.Close(); }
    });

    [Fact]
    public Task Settings_open_and_close_with_escape() => OnUi(async () =>
    {
        var shell = NewShell(new FakeParts(), new FakeHistory());
        var window = new MainWindow(shell);
        ShowAway(window);
        window.SettingsButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Task.Delay(100);
        Assert.NotNull(window.SettingsHost.Content);
        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent });
        Assert.Null(window.SettingsHost.Content);
        window.Close();
        await shell.DisposeAsync();
    });

    [Fact]
    public Task An_update_is_offered_in_the_main_window_and_in_settings() => OnUi(async () =>
    {
        var source = new FakeUpdates();
        var shell = NewShell(new FakeParts(), new FakeHistory(), updates: source);
        var window = new MainWindow(shell);
        ShowAway(window);
        await Idle();
        Assert.Equal(Visibility.Collapsed, window.UpdateBar.Visibility);
        shell.Updates.SayUpdated();
        await Idle();
        Assert.Equal((Visibility.Visible, Visibility.Collapsed), (window.UpdateBar.Visibility, window.UpdateButton.Visibility));
        Render(window.MainPage, "updated");
        source.Newest = FakeUpdates.Version("99.0.0");
        await shell.Updates.CheckAsync(quietly: true);
        await Idle();
        Assert.Equal((Visibility.Visible, Visibility.Visible, "Update"), (window.UpdateBar.Visibility, window.UpdateButton.Visibility, (string)window.UpdateButton.Content));
        Render(window.MainPage, "update");

        window.SettingsButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Task.Delay(100);
        var row = Find<SettingRow>(window, r => r.Title == "Updates");
        Assert.Equal("Version 99.0.0 is ready for you", row.Details);
        var asked = 0;
        shell.Updates.Confirm = _ => { asked++; return false; };
        Find<Button>(row, _ => true).Command.Execute(null);
        Assert.Equal(1, asked);
        row.BringIntoView();
        await Idle();
        Render((FrameworkElement)window.SettingsHost.Content, "settings-update");
        Find<CheckBox>(Find<SettingRow>(window, r => r.Title == "Look for updates by itself"), _ => true).IsChecked = false;
        Assert.False(shell.Settings.LookForUpdates);
        window.Close();
        await shell.DisposeAsync();
    });

    [Fact]
    public Task A_shortcut_is_set_by_pressing_it() => OnUi(async () =>
    {
        var box = new HotkeyBox { Keys = "Ctrl+Shift+F9", Label = "Lock" };
        var window = new Window { Content = box, Width = 300, Height = 100 };
        ShowAway(window);
        var recording = new List<bool>();
        box.Recording += recording.Add;
        void Click() => box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box)!, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
        void Press(Key key) => box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });

        Click();
        Assert.Equal("Press the keys", box.Content);
        Press(Key.Escape);
        Assert.Equal("Ctrl+Shift+F9", box.Content);
        Click();
        Press(Key.A);   // would make typing impossible
        Assert.Equal("Hold Ctrl or Alt too", box.Content);
        Press(Key.F8);
        Assert.Equal(("F8", "F8"), (box.Keys, box.Content));
        Click();
        Press(Key.Back);
        Assert.Equal(("", "Off"), (box.Keys, box.Content));
        Assert.Equal([true, false, true, false, true, false], recording);
        window.Close();
        await Idle();
    });

    [Fact]
    public Task A_language_is_found_by_its_own_name_and_chosen_with_enter() => OnUi(async () =>
    {
        var picker = new SearchPicker { Items = Choices.To, SelectedKey = "en", Label = "To" };
        var window = new Window { Content = picker, Width = 300, Height = 100 };
        ShowAway(window);
        var picked = 0;
        picker.Picked += (_, _) => picked++;
        picker.Opener.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Task.Delay(300);
        Assert.True(picker.Flyout.IsOpen);
        Assert.Equal("en", ((PickerItem)picker.List.SelectedItem).Key);
        picker.Query.Text = "franç";
        await Idle();
        Assert.Equal("fr", ((PickerItem)Assert.Single(picker.List.Items.Cast<object>())).Key);
        picker.Query.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(picker.Query)!, 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Assert.Equal(("fr", "French", 1, false), (picker.SelectedKey, picker.Chosen.Text, picked, picker.Flyout.IsOpen));
        window.Close();
    });

    [Fact]
    public Task Tray_menu_follows_and_acts() => OnUi(async () =>
    {
        var shell = NewShell(new FakeParts(), new FakeHistory());
        var window = new MainWindow(shell);
        int opened = 0, quit = 0;
        using (var tray = new TrayIcon(shell, window, () => opened++, () => quit++))
        {
            var items = tray.Menu.Items.OfType<MenuItem>().ToList();
            Assert.Equal(["_Open LiveSubs", "_Start", "_Lock subtitles", "S_how subtitles", "_Quit"], items.Select(i => (string)i.Header));
            void Click(int i) => items[i].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Click(1);
            for (var i = 0; i < 100 && shell.Host.State != HostState.Listening; i++) await Task.Delay(20);
            await Idle();
            Assert.Equal("_Stop", items[1].Header);
            items[2].IsChecked = true;
            Click(2);
            Assert.True(shell.Settings.Locked);
            Click(0);
            Click(4);
            Assert.Equal((1, 1), (opened, quit));
            Render(tray.Menu, "tray");
        }
        await shell.DisposeAsync();
    });

    [Fact]
    public Task Main_window_fits_the_screen_and_comes_back_to_its_place() => OnUi(async () =>
    {
        var work = Native.Monitors().First(m => m.IsPrimary).Work;
        async Task<PxRect> Opened(Shell shell, Action<MainWindow> then)
        {
            var window = new MainWindow(shell);
            window.Show();
            await Idle();
            Native.GetWindowRect(new System.Windows.Interop.WindowInteropHelper(window).Handle, out var place);
            then(window);
            window.Close();
            return place;
        }

        var shell = NewShell(new FakeParts(), new FakeHistory());
        var first = await Opened(shell, w => { w.Height = work.Height + 90; w.SaveBounds(); });
        Assert.InRange(first.Top, work.Top, work.Bottom - first.Height);
        Assert.InRange(first.CenterX, work.CenterX - 2, work.CenterX + 2);
        shell.Settings.WindowTop = work.Top - 40;
        var tooHigh = await Opened(shell, w => (w.Left, w.Top, w.Width, w.Height) = (work.Left + 33, work.Top + 44, 900, 600));
        Assert.Equal((work.Top, work.Height), (tooHigh.Top, tooHigh.Height));

        // As it was left, also when it is closed while maximised.
        var saved = shell.Settings;
        var left = (saved.WindowLeft, saved.WindowTop, saved.WindowWidth, saved.WindowHeight);
        var back = await Opened(shell, w => w.WindowState = WindowState.Maximized);
        Assert.Equal(left, (back.Left, back.Top, back.Width, back.Height));
        Assert.Equal(left, (saved.WindowLeft, saved.WindowTop, saved.WindowWidth, saved.WindowHeight));
        await shell.DisposeAsync();
    });

    [Fact]
    public Task Listening_ends_the_setup_for_good() => OnUi(async () =>
    {
        var shell = NewShell(new FakeParts(), new FakeHistory());
        Assert.False(shell.Settings.SetupDone);
        await shell.ToggleAsync();
        await Until(() => shell.Settings.SetupDone);
        await shell.DisposeAsync();
    });

    [Fact]
    public Task Tips_name_a_shortcut_only_while_it_works() => OnUi(async () =>
    {
        const string taken = "Ctrl+Alt+Shift+F23", free = "Ctrl+Alt+Shift+F22";
        using var other = new HotkeyService();
        Assert.Equal(HotkeyState.Working, other.Set(HotkeyAction.Lock, taken));
        var shell = NewShell(new FakeParts(), new FakeHistory(), s => (s.HotkeyLock, s.HotkeyShowHide) = (taken, free));
        var main = new MainViewModel(shell);
        Assert.DoesNotContain("F23", main.LockTip);
        Assert.Contains($"({free})", main.VisibleTip);
        Assert.Equal([taken], shell.TakenKeys);

        other.Dispose();
        var told = 0;
        main.PropertyChanged += (_, _) => told++;
        shell.ApplyHotkeys();
        Assert.True(told > 0);
        Assert.Contains($"({taken})", main.LockTip);
        Assert.Empty(shell.TakenKeys);
        await shell.DisposeAsync();
    });

    [Fact]
    public Task Another_folder_is_asked_about_only_when_files_stay_behind() => OnUi(async () =>
    {
        var parts = new FakeParts();
        var shell = NewShell(parts, new FakeHistory());
        using var settings = new SettingsViewModel(shell);
        Assert.Equal(0, settings.BytesLeftBehind(@"C:\new"));
        parts.InstalledIn[settings.ModelFolder] = ["hy-mt3"];
        Assert.Equal(1_348_432_160, settings.BytesLeftBehind(@"C:\new"));
        parts.InstalledIn[@"C:\new"] = ["hy-mt3"];
        Assert.Equal(0, settings.BytesLeftBehind(@"C:\new"));
        await shell.DisposeAsync();
    });

    private static readonly ModelPack[] Packs =
        [new("speech", "Speech, 25 European languages", "", [new("", "s", 670_000_000)]), new("translation", "Translation on the graphics card", "", [new("", "t", 1_350_000_000)])];

    [Fact]
    public Task Setup_window_checks_files_that_are_there_and_goes_on() => OnUi(async () =>
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "data", Guid.NewGuid().ToString());
        ModelPack[] packs = [.. Packs.Select(p => p with { Files = [new("", "file", 1000)] })];
        foreach (var p in packs)
        {
            Directory.CreateDirectory(Path.Combine(folder, p.Id));
            using var file = File.Create(Path.Combine(folder, p.Id, p.Files[0].FileName));
            file.SetLength(p.Bytes);
        }
        var shell = NewShell(new FakeParts(), new FakeHistory());
        var store = new FakeStore(folder, []) { Waits = new TaskCompletionSource() };
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));     // or a failure would wait for a click
        var window = new SetupWindow(shell, new NeededFiles(null!, store, packs), limit.Token);
        window.Loaded += async (_, _) =>
        {
            await Idle();
            Render((FrameworkElement)window.Content, "setup-check");
            Assert.Equal("One moment", window.Heading.Text);
            store.Waits.SetResult();
        };
        Assert.True(window.Run());
        Assert.All(packs, p => Assert.True(store.IsInstalled(p)));
        Directory.Delete(folder, true);
        await shell.DisposeAsync();
    });

    [Fact]
    public Task Lists_have_words_for_a_screen_reader() => OnUi(async () =>
    {
        var shell = NewShell(new FakeParts(), new FakeHistory());
        var setup = new SetupWindow(shell, new NeededFiles(null!, new FakeStore(@"C:\models", ["speech"]), Packs), CancellationToken.None);
        setup.Show();
        await Idle();
        Render((FrameworkElement)setup.Content, "setup-download");
        Assert.Equal(["Speech, 25 European languages, Ready", "Translation on the graphics card, 1.4 GB"], Names(setup));
        setup.Close();

        var window = new MainWindow(shell);
        window.Show();
        window.SettingsButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Idle();
        var names = Names(window);
        Assert.Contains("White", names);
        Assert.Contains(names, n => n.StartsWith("Silero VAD"));
        Assert.DoesNotContain(names, n => n.Contains("LiveSubs.App") || n.Contains('{'));
        window.Close();
        await shell.DisposeAsync();

        static List<string> Names(Window window) => [.. All<ItemsControl>(window).Where(c => c is ListBox || c.GetType() == typeof(ItemsControl))
            .SelectMany(c => (UIElementAutomationPeer.CreatePeerForElement(c)?.GetChildren() ?? []).OfType<ItemAutomationPeer>()).Select(p => p.GetName())];
    });

    [Theory]
    [InlineData(0.92, 2)]
    [InlineData(0.2, 0)]
    public Task Room_for_earlier_sentences_does_not_move_the_live_one(double bottom, int lines) => OnUi(async () =>
    {
        var screen = Native.Monitors().First(m => m.IsPrimary).Bounds;
        var window = new OverlayWindow(new AppSettings { Locked = true, OverlayBottom = bottom });     // hidden: there is no text
        Native.GetWindowRect(new System.Windows.Interop.WindowInteropHelper(window).Handle, out var place);
        Assert.Equal(lines, window.EarlierLines);
        Assert.InRange(place.Bottom - screen.Top - bottom * screen.Height, 11, 30);     // the thin edge under the text
        Assert.True(place.Top >= screen.Top);
        window.Close();
        await Idle();
    });

    /// <summary>A picture to look at, next to the test program.</summary>
    private static void Render(FrameworkElement element, string name)
    {
        if (!element.IsVisible)
        {
            element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            element.Arrange(new Rect(element.DesiredSize));
        }
        element.UpdateLayout();
        Assert.InRange(element.ActualHeight, 50, 1000);
        var size = new Size(element.ActualWidth + element.Margin.Left + element.Margin.Right, element.ActualHeight + element.Margin.Top + element.Margin.Bottom);
        var picture = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        // The window itself is see-through, so that Windows can put its own background there.
        var back = new DrawingVisual();
        using (var draw = back.RenderOpen()) draw.DrawRectangle(Brushes.WhiteSmoke, null, new Rect(size));
        picture.Render(back);
        picture.Render(element);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } };
        using var file = File.Create(Path.Combine(AppContext.BaseDirectory, name + ".png"));
        png.Save(file);
    }
}
