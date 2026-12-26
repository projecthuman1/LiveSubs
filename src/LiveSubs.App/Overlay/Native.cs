using System.Runtime.InteropServices;

namespace LiveSubs.App.Overlay;

/// <summary>The few Win32 calls the windows need and WPF does not offer.</summary>
internal static class Native
{
    public const int WM_MOUSEACTIVATE = 0x0021, WM_DISPLAYCHANGE = 0x007E;
    public const int MA_NOACTIVATE = 3;

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;
    private const uint GW_HWNDPREV = 3;
    private const uint EVENT_SYSTEM_FOREGROUND = 3;
    private const uint WDA_NONE = 0, WDA_EXCLUDEFROMCAPTURE = 0x11;
    private static readonly IntPtr HWND_TOPMOST = -1;

    /// <summary>Never takes focus and stays out of Alt+Tab. With clickThrough the mouse does not see the window at all.</summary>
    public static void SetOverlayStyle(IntPtr window, bool clickThrough)
    {
        long style = GetWindowLongPtr(window, GWL_EXSTYLE) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        style = clickThrough ? style | WS_EX_TRANSPARENT : style & ~WS_EX_TRANSPARENT;
        SetWindowLongPtr(window, GWL_EXSTYLE, (IntPtr)style);
    }

    public static void Place(IntPtr window, PxRect r) =>
        SetWindowPos(window, HWND_TOPMOST, r.Left, r.Top, r.Width, r.Height, SWP_NOACTIVATE);

    /// <summary>For an ordinary window: does not touch what is in front of what.</summary>
    public static void Move(IntPtr window, PxRect r) =>
        SetWindowPos(window, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, SWP_NOACTIVATE | SWP_NOZORDER);

    /// <summary>Neither maximised nor minimised.</summary>
    public static bool IsNormal(IntPtr window) => !IsZoomed(window) && !IsIconic(window);

    public static void Raise(IntPtr window) =>
        SetWindowPos(window, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

    /// <summary>True when the window lost its topmost place or another program's window lies over all of it.
    /// Small things above it (menus, tips) do not count, so they are not pushed under the subtitles.</summary>
    public static bool IsCovered(IntPtr window)
    {
        if ((GetWindowLongPtr(window, GWL_EXSTYLE) & WS_EX_TOPMOST) == 0) return true;
        GetWindowRect(window, out var mine);
        for (var w = GetWindow(window, GW_HWNDPREV); w != IntPtr.Zero; w = GetWindow(w, GW_HWNDPREV))
        {
            if (!IsWindowVisible(w) || !GetWindowRect(w, out var r)) continue;
            if (r.Left > mine.Left || r.Top > mine.Top || r.Right < mine.Right || r.Bottom < mine.Bottom) continue;
            // Click-through windows are other overlays; fighting them for the top would never end.
            if ((GetWindowLongPtr(w, GWL_EXSTYLE) & WS_EX_TRANSPARENT) == 0) return true;
        }
        return false;
    }

    public static void HideFromCapture(IntPtr window, bool hide) =>
        SetWindowDisplayAffinity(window, hide ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);

    public static (int X, int Y) Cursor()
    {
        GetCursorPos(out var p);
        return (p.X, p.Y);
    }

    public static List<MonitorInfo> Monitors()
    {
        var list = new List<MonitorInfo>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var info = new MONITORINFOEX { Size = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(monitor, ref info))
                list.Add(new MonitorInfo(info.Device, info.Monitor, (info.Flags & 1) != 0) { Work = info.Work });
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public delegate void WinEventProc(IntPtr hook, uint ev, IntPtr window, int obj, int child, uint thread, uint time);

    /// <summary>The caller must keep the delegate alive until <see cref="UnhookWinEvent"/>.</summary>
    public static IntPtr HookForegroundChange(WinEventProc proc) =>
        SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, proc, 0, 0, 0);

    [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out PxRect r);

    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint process, uint thread, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern long GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint which);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int Size;
        public PxRect Monitor;
        public PxRect Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
}
