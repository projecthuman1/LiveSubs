namespace LiveSubs.App.Overlay;

/// <summary>Keeps the main window usable on whatever screens are there today.</summary>
public static class MainWindowPlacement
{
    /// <summary>So much of the title bar must stay in reach of the mouse.</summary>
    private const int Grip = 120;

    /// <summary>The place, made to fit the screen that shows most of it. Null when no screen shows any of it.</summary>
    public static PxRect? Fit(PxRect window, IReadOnlyList<MonitorInfo> monitors)
    {
        if (monitors.MaxBy(m => Shared(window, m.Work)) is not { } monitor || Shared(window, monitor.Work) == 0) return null;
        var work = monitor.Work;
        int width = Math.Min(window.Width, work.Width), height = Math.Min(window.Height, work.Height);
        // Hanging over the left, right or lower edge is fine, the user may have put it there.
        int left = width < window.Width ? work.Left : Math.Clamp(window.Left, work.Left - width + Grip, work.Right - Grip);
        int top = height < window.Height ? work.Top : Math.Clamp(window.Top, work.Top, work.Bottom - Grip);
        return PxRect.Of(left, top, width, height);
    }

    private static long Shared(PxRect a, PxRect b) =>
        (long)Math.Max(0, Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left)) * Math.Max(0, Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top));
}
