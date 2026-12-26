using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using LiveSubs.Core;
using LiveSubs.Core.Pipeline;

namespace LiveSubs.App.Overlay;

/// <summary>
/// The see-through window that holds the subtitles. It has room for the largest subtitle and does not change size while
/// people speak: resizing a see-through window moves the old picture for a moment before the new one is drawn.
/// All placing is done in physical pixels, because WPF units mean different things on monitors with different scaling.
/// </summary>
public partial class OverlayWindow : Window
{
    private const double EdgeUnits = 12, BarGapUnits = 8, SnapUnits = 10;
    private const double MinWidthPercent = 30, MaxWidthPercent = 95, MinSizePercent = 2.5, MaxSizePercent = 9;

    private readonly AppSettings _settings;
    private readonly IntPtr _handle;
    private readonly Native.WinEventProc _onForeground;     // a field, or the garbage collector takes it while Windows still calls it
    private readonly IntPtr _foregroundHook;
    private readonly DispatcherTimer _onTopTimer, _messageTimer, _monitorTimer;

    private MonitorInfo? _monitor;
    private PxRect _area, _window;
    private double _around;         // pixels of the area width that are not text
    private int _earlierHeight;     // pixels above the area for earlier sentences
    private SubtitleStyle? _style;
    private double _textWidth;
    private bool _textShown, _hasMessage;
    private Drag? _drag;

    private sealed record Drag((int X, int Y) Cursor, PxRect Start, PxRect Area, IReadOnlyList<MonitorInfo> Monitors, bool Width);

    /// <summary>The user changed something here: position, width, size or a button. The settings object is already updated.</summary>
    public event Action? Edited;
    public event Action? LockClicked, HideClicked;

    /// <summary>Shortcuts for the tips on the buttons, empty while they do not work. ApplySettings shows them.</summary>
    public string LockKeys { get; set; } = "";
    public string ShowHideKeys { get; set; } = "";

    /// <summary>Lines free above the live sentence. 0 close to the top of the screen.</summary>
    public int EarlierLines { get; private set; }

    /// <summary>The lines of a translation with this size and width.</summary>
    public IReadOnlyList<string> AllLines(string text, IReadOnlyList<string> before) => View.AllLines(text, before);

    public OverlayWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();

        Bar.LockClicked += () => LockClicked?.Invoke();
        Bar.HideClicked += () => HideClicked?.Invoke();
        Bar.OriginalClicked += () => Edit(() => _settings.ShowOriginal = !_settings.ShowOriginal);
        Bar.SmallerClicked += () => Edit(() => ChangeSize(-0.5));
        Bar.BiggerClicked += () => Edit(() => ChangeSize(+0.5));
        foreach (var part in new[] { Grab, LeftHandle, RightHandle })
        {
            part.MouseLeftButtonDown += StartDrag;
            part.MouseMove += ContinueDrag;
            part.MouseLeftButtonUp += (_, _) => part.ReleaseMouseCapture();
            part.LostMouseCapture += EndDrag;
        }

        _handle = new WindowInteropHelper(this).EnsureHandle();
        HwndSource.FromHwnd(_handle)!.AddHook(OnMessage);

        _onTopTimer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => KeepOnTop(), Dispatcher);
        _onTopTimer.Stop();
        _messageTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromSeconds(5) };
        _messageTimer.Tick += (_, _) => ShowMessage(null);
        // Monitors come and go one after the other, so look again when Windows has settled.
        _monitorTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _monitorTimer.Tick += (_, _) => { _monitorTimer.Stop(); ApplySettings(); };
        _onForeground = (_, _, _, _, _, _, _) => { if (IsVisible) Native.Raise(_handle); };
        _foregroundHook = Native.HookForegroundChange(_onForeground);

        ApplySettings();
    }

    /// <summary>Takes over everything from the settings: look, size, place, locked, visible.</summary>
    public void ApplySettings()
    {
        bool unlocked = !_settings.Locked;
        if (unlocked && _hasMessage) ShowMessage(null);
        Native.SetOverlayStyle(_handle, clickThrough: !unlocked);
        Native.HideFromCapture(_handle, _settings.HideFromRecordings);
        Frame.Visibility = Handles.Visibility = unlocked ? Visibility.Visible : Visibility.Collapsed;
        Bar.SetState(_settings.ShowOriginal, LockKeys, ShowHideKeys);
        PlaceFromSettings();
        ShowOrHide();
    }

    public void SetText(PresenterFrame frame)
    {
        if (frame.Visible)
        {
            View.Motion = !_settings.SmoothText ? SubtitleMotion.None : SystemParameters.ClientAreaAnimation ? SubtitleMotion.Smooth : SubtitleMotion.Fade;
            View.SetText(frame);
            if (_textShown) return;
            _textShown = true;
            ShowOrHide();
            Fade(1);
        }
        else if (_textShown)
        {
            _textShown = false;
            Fade(0);
        }
    }

    /// <summary>A short note above the subtitles for a few seconds.</summary>
    public void ShowMessage(string? text)
    {
        _messageTimer.Stop();
        _hasMessage = text is not null;
        if (_hasMessage) _messageTimer.Start();
        Bar.SetMessage(text);
        PlaceFromSettings();
        ShowOrHide();
    }

    private void Fade(double to)
    {
        var fade = new DoubleAnimation(to, TimeSpan.FromMilliseconds(120));
        if (to == 0) fade.Completed += (_, _) =>
        {
            if (_textShown) return;     // new text came while the old faded out
            View.SetText(PresenterFrame.Hidden);
            ShowOrHide();
        };
        View.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>Hidden for real when there is nothing to see: a window on top keeps Windows from showing full-screen video and
    /// games the fast way.</summary>
    private void ShowOrHide()
    {
        bool wanted = _settings.OverlayVisible && (!_settings.Locked || View.HasText || _hasMessage);
        if (wanted == IsVisible) return;
        _onTopTimer.IsEnabled = wanted;
        if (!wanted) { Hide(); return; }
        Show();
        Native.Place(_handle, _window);
    }

    private void KeepOnTop()
    {
        if (Native.IsCovered(_handle)) Native.Raise(_handle);
    }

    private void Edit(Action change)
    {
        change();
        ApplySettings();
        Edited?.Invoke();
    }

    private void ChangeSize(double step) =>
        _settings.SizePercent = Math.Clamp(_settings.SizePercent + step, MinSizePercent, MaxSizePercent);

    // ---------- Placing ----------

    private double Scale => VisualTreeHelper.GetDpi(this).DpiScaleX;
    private int Px(double units) => (int)Math.Round(units * Scale);

    private void PlaceFromSettings()
    {
        if (OverlayPlacement.Pick(Native.Monitors(), _settings.OverlayMonitor) is not { } monitor) return;
        var (width, height) = SizeFor(monitor);
        Place(monitor, OverlayPlacement.Area(monitor.Bounds, _settings.OverlayCenterX, _settings.OverlayBottom, width, height, Px(EdgeUnits)));
    }

    /// <summary>Sets up the text for this monitor and returns the area the live sentence needs, in pixels.</summary>
    private (int Width, int Height) SizeFor(MonitorInfo monitor)
    {
        double percent = Math.Clamp(_settings.SizePercent, MinSizePercent, MaxSizePercent);
        var style = SubtitleStyle.Create(_settings, OverlayPlacement.TextSize(monitor.Bounds, percent) / Scale);
        _around = 2 * (Px(EdgeUnits) + style.PadX * Scale);
        double text = Math.Clamp(_settings.WidthPercent, MinWidthPercent, MaxWidthPercent) / 100 * monitor.Bounds.Width;
        text = Math.Min(text, monitor.Bounds.Width - _around);
        int height = (int)Math.Ceiling(style.MaxHeight * Scale);
        _earlierHeight = (int)Math.Ceiling((style.MaxHeight + style.EarlierHeight) * Scale) - height;
        (_style, _textWidth) = (style, text / Scale);
        return ((int)Math.Ceiling(text + _around), height + 2 * Px(EdgeUnits));
    }

    /// <param name="area">For the live sentence; this is what the saved place belongs to. The room for earlier ones comes on top.</param>
    private void Place(MonitorInfo monitor, PxRect area)
    {
        (_monitor, _area) = (monitor, area);
        // Close to the top of the screen there is no room above, and the subtitles must not be pushed down for it.
        bool room = area.Top - _earlierHeight >= monitor.Bounds.Top;
        EarlierLines = room ? SubtitleStyle.EarlierLines : 0;
        View.SetStyle(_style!, _textWidth, room);
        if (room) area = area with { Top = area.Top - _earlierHeight };
        bool showBar = !_settings.Locked || _hasMessage;
        Bar.Visibility = showBar ? Visibility.Visible : Visibility.Collapsed;
        var window = area;
        if (showBar)
        {
            Bar.UpdateLayout();         // or the size of the previous content is used
            Bar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var bar = OverlayPlacement.Bar(area, monitor.Bounds, Px(Bar.DesiredSize.Width), Px(Bar.DesiredSize.Height), Px(BarGapUnits));
            window = area.Union(bar);
            MoveTo(Bar, bar, window);
        }
        MoveTo(AreaBox, area, window);
        AreaBox.Width = area.Width / Scale;
        AreaBox.Height = area.Height / Scale;
        View.Margin = new Thickness(Px(EdgeUnits) / Scale);
        _window = window;
        Native.Place(_handle, window);
    }

    private void MoveTo(UIElement part, PxRect to, PxRect window)
    {
        Canvas.SetLeft(part, (to.Left - window.Left) / Scale);
        Canvas.SetTop(part, (to.Top - window.Top) / Scale);
    }

    // ---------- Dragging ----------
    // Window.DragMove would activate the window, so the mouse is followed by hand.

    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        if (_monitor is null) return;
        _drag = new Drag(Native.Cursor(), _area, _area, Native.Monitors(), Width: sender != Grab);
        ((UIElement)sender).CaptureMouse();
        e.Handled = true;
    }

    private void ContinueDrag(object sender, MouseEventArgs e)
    {
        if (_drag is null || _monitor is null) return;
        if (_drag.Width) ChangeWidth(_drag, _monitor);
        else Move(_drag, _monitor);
    }

    private void Move(Drag drag, MonitorInfo monitor, bool scaleChanged = false)
    {
        var (x, y) = Native.Cursor();
        var under = OverlayPlacement.At(drag.Monitors, x, y) ?? monitor;
        if (under != monitor || scaleChanged)
        {
            // Text and scaling differ on the other monitor. Hold the new size at the same spot as the old one.
            monitor = under;
            var (width, height) = SizeFor(monitor);
            int left = x - (int)((drag.Cursor.X - drag.Area.Left) / (double)drag.Area.Width * width);
            int top = y - (int)((drag.Cursor.Y - drag.Area.Top) / (double)drag.Area.Height * height);
            _drag = drag = drag with { Cursor = (x, y), Area = new PxRect(left, top, left + width, top + height) };
        }
        int dx = x - drag.Cursor.X, dy = y - drag.Cursor.Y;
        double offCentre = drag.Area.CenterX + dx - monitor.Bounds.CenterX;
        if (Math.Abs(offCentre) < Px(SnapUnits)) dx -= (int)Math.Round(offCentre);
        Place(monitor, OverlayPlacement.Clamp(
            new PxRect(drag.Area.Left + dx, drag.Area.Top + dy, drag.Area.Right + dx, drag.Area.Bottom + dy), monitor.Bounds));
    }

    /// <summary>Both sides move together, so the subtitles stay centred where they are.</summary>
    private void ChangeWidth(Drag drag, MonitorInfo monitor)
    {
        double centre = drag.Area.CenterX;
        double pull = Math.Abs(Native.Cursor().X - centre) - Math.Abs(drag.Cursor.X - centre);
        double room = Math.Min(centre - monitor.Bounds.Left, monitor.Bounds.Right - centre) * 2;
        double text = Math.Min(drag.Area.Width + 2 * pull, room) - _around;
        _settings.WidthPercent = Math.Round(Math.Clamp(text / monitor.Bounds.Width * 100, MinWidthPercent, MaxWidthPercent), 1);
        PlaceFromSettings();
    }

    private void EndDrag(object sender, MouseEventArgs e)
    {
        if (_drag is not { } drag || _monitor is null) return;
        _drag = null;
        if (_area == drag.Start) return;        // a plain click must not overwrite the place saved for an unplugged monitor
        if (!drag.Width)
        {
            _settings.OverlayMonitor = _monitor.Name;
            (_settings.OverlayCenterX, _settings.OverlayBottom) = OverlayPlacement.Fractions(_area, _monitor.Bounds, Px(EdgeUnits));
        }
        PlaceFromSettings();
        Edited?.Invoke();
    }

    // ---------- Windows messages ----------

    private IntPtr OnMessage(IntPtr window, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        if (message == Native.WM_MOUSEACTIVATE)
        {
            handled = true;
            return Native.MA_NOACTIVATE;
        }
        if (message == Native.WM_DISPLAYCHANGE)
        {
            _monitorTimer.Stop();
            _monitorTimer.Start();
        }
        return IntPtr.Zero;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        // WPF is still resizing the window at this point; place it again afterwards.
        Dispatcher.BeginInvoke(() =>
        {
            if (_drag is { } drag && _monitor is { } monitor) Move(drag, monitor, scaleChanged: true);
            else PlaceFromSettings();
        });
    }

    protected override void OnClosed(EventArgs e)
    {
        Native.UnhookWinEvent(_foregroundHook);
        _onTopTimer.Stop();
        _messageTimer.Stop();
        _monitorTimer.Stop();
        base.OnClosed(e);
    }
}
