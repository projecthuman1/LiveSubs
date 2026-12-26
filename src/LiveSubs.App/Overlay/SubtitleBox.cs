using System.Windows;
using System.Windows.Media;

namespace LiveSubs.App.Overlay;

/// <summary>
/// The dark box behind the lines. Lines that touch share one outline with rounded corners: separate see-through boxes
/// would show darker seams where they overlap and notches where they meet.
/// </summary>
internal static class SubtitleBox
{
    /// <param name="boxes">One per line, top to bottom, each starting where the one above ends.</param>
    public static Geometry Outline(IReadOnlyList<Rect> boxes, double radius)
    {
        var geometry = new StreamGeometry { FillRule = FillRule.Nonzero };     // boxes may lie over each other while one moves
        using (var g = geometry.Open())
            for (int start = 0; start < boxes.Count;)
            {
                int end = start + 1;
                while (end < boxes.Count && Touch(boxes[end - 1], boxes[end], radius)) end++;
                Draw(g, Corners(Even(boxes.Skip(start).Take(end - start).ToArray(), radius * 2)), radius);
                start = end;
            }
        geometry.Freeze();
        return geometry;
    }

    private static bool Touch(Rect a, Rect b, double radius) =>
        Math.Abs(a.Bottom - b.Top) < 0.01 && Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left) > radius * 2;

    /// <summary>Lines of almost the same width get the same width; a tiny step looks like a mistake.</summary>
    internal static Rect[] Even(Rect[] boxes, double step)
    {
        for (int pass = 1; pass < boxes.Length; pass++)
            for (int i = 1; i < boxes.Length; i++)
            {
                ref var a = ref boxes[i - 1];
                ref var b = ref boxes[i];
                double left = Math.Min(a.Left, b.Left), right = Math.Max(a.Right, b.Right);
                bool evenLeft = Math.Abs(a.Left - b.Left) < step, evenRight = Math.Abs(a.Right - b.Right) < step;
                a = new Rect(new Point(evenLeft ? left : a.Left, a.Top), new Point(evenRight ? right : a.Right, a.Bottom));
                b = new Rect(new Point(evenLeft ? left : b.Left, b.Top), new Point(evenRight ? right : b.Right, b.Bottom));
            }
        return boxes;
    }

    /// <summary>Clockwise: down the right side, then up the left side.</summary>
    private static List<Point> Corners(Rect[] boxes)
    {
        var points = new List<Point>();
        foreach (var b in boxes) { Add(b.TopRight); Add(b.BottomRight); }
        foreach (var b in boxes.Reverse()) { Add(b.BottomLeft); Add(b.TopLeft); }
        return points;

        void Add(Point p)
        {
            if (points.Count > 0 && points[^1] == p) points.RemoveAt(points.Count - 1);   // same width: no corner here
            else points.Add(p);
        }
    }

    private static void Draw(StreamGeometryContext g, List<Point> points, double radius)
    {
        for (int i = 0; i < points.Count; i++)
        {
            Point before = points[(i + points.Count - 1) % points.Count], corner = points[i], after = points[(i + 1) % points.Count];
            Vector back = before - corner, on = after - corner;
            double r = Math.Min(radius, Math.Min(back.Length, on.Length) / 2);
            back.Normalize();
            on.Normalize();
            if (i == 0) g.BeginFigure(corner + back * r, true, true);
            else g.LineTo(corner + back * r, true, false);
            g.QuadraticBezierTo(corner, corner + on * r, true, true);
        }
    }
}
