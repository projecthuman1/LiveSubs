namespace LiveSubs.App.Overlay;

/// <summary>A rectangle in physical screen pixels.</summary>
public readonly record struct PxRect(int Left, int Top, int Right, int Bottom)
{
    public static PxRect Of(int left, int top, int width, int height) => new(left, top, left + width, top + height);

    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public double CenterX => (Left + Right) / 2.0;

    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
    public PxRect Union(PxRect o) =>
        new(Math.Min(Left, o.Left), Math.Min(Top, o.Top), Math.Max(Right, o.Right), Math.Max(Bottom, o.Bottom));
}

public sealed record MonitorInfo(string Name, PxRect Bounds, bool IsPrimary)
{
    /// <summary>Without the taskbar.</summary>
    public PxRect Work { get; init; } = Bounds;
}

/// <summary>
/// Where the subtitles go. "Area" is the space reserved for the largest subtitle plus a thin edge that holds the frame.
/// The saved position is the middle and the bottom of the text, as fractions of the monitor.
/// </summary>
public static class OverlayPlacement
{
    /// <summary>The saved monitor, or the main one when it is unplugged. Null when Windows reports no monitor at all.</summary>
    public static MonitorInfo? Pick(IReadOnlyList<MonitorInfo> monitors, string? name) =>
        monitors.FirstOrDefault(m => m.Name == name)
        ?? monitors.FirstOrDefault(m => m.IsPrimary)
        ?? monitors.FirstOrDefault();

    public static MonitorInfo? At(IReadOnlyList<MonitorInfo> monitors, int x, int y) =>
        monitors.FirstOrDefault(m => m.Bounds.Contains(x, y));

    /// <summary>Letter height in pixels for a size in percent of the height. A screen that stands upright counts as less high,
    /// or a line would hold only a few words.</summary>
    public static double TextSize(PxRect monitor, double percent) => percent / 100 * Math.Min(monitor.Height, monitor.Width * 0.75);

    public static PxRect Area(PxRect monitor, double centerX, double bottom, int width, int height, int edge)
    {
        // A hand-edited or broken settings file must never put the subtitles out of reach.
        if (!double.IsFinite(centerX)) centerX = 0.5;
        if (!double.IsFinite(bottom)) bottom = 0.92;
        int left = (int)Math.Round(monitor.Left + Math.Clamp(centerX, 0, 1) * monitor.Width - width / 2.0);
        int low = (int)Math.Round(monitor.Top + Math.Clamp(bottom, 0, 1) * monitor.Height) + edge;
        return Clamp(new PxRect(left, low - height, left + width, low), monitor);
    }

    /// <summary>Moves the rectangle fully onto the monitor. When it is larger than the monitor its middle and bottom stay in view.</summary>
    public static PxRect Clamp(PxRect r, PxRect monitor)
    {
        int left = r.Width >= monitor.Width
            ? monitor.Left + (monitor.Width - r.Width) / 2
            : Math.Clamp(r.Left, monitor.Left, monitor.Right - r.Width);
        int top = r.Height >= monitor.Height
            ? monitor.Bottom - r.Height
            : Math.Clamp(r.Top, monitor.Top, monitor.Bottom - r.Height);
        return new PxRect(left, top, left + r.Width, top + r.Height);
    }

    /// <summary>The reverse of <see cref="Area"/>: what to save for an area the user dragged somewhere.</summary>
    public static (double CenterX, double Bottom) Fractions(PxRect area, PxRect monitor, int edge) =>
        ((area.CenterX - monitor.Left) / monitor.Width, (double)(area.Bottom - edge - monitor.Top) / monitor.Height);

    /// <summary>The tool bar sits above the area, or under it when there is no room above.</summary>
    public static PxRect Bar(PxRect area, PxRect monitor, int width, int height, int gap)
    {
        int left = (int)Math.Round(area.CenterX - width / 2.0);
        int top = area.Top - gap - height;
        if (top < monitor.Top) top = area.Bottom + gap;
        return Clamp(new PxRect(left, top, left + width, top + height), monitor);
    }
}
