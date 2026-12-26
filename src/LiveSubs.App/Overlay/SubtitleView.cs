using System.Windows;
using System.Windows.Media;
using LiveSubs.Core;
using LiveSubs.Core.Pipeline;

namespace LiveSubs.App.Overlay;

/// <summary>
/// Draws the subtitle: the original on top, the translation under it, both resting on the bottom edge. Sentences that
/// were finished before stand above them, a little quieter.
/// Lines are cached, so only the line that changed is built again.
/// </summary>
public sealed class SubtitleView : FrameworkElement
{
    private const double OutlineWidth = 0.13;           // of the text size, half of it hidden behind the letters
    private const double EarlierOpacity = 0.8;
    private static readonly Color BoxColor = Color.FromRgb(8, 8, 8);

    private sealed record Line(double Width, bool RightToLeft, Drawing Drawing);
    private readonly record struct Row(Line Line, double X, double Top, double Height, bool Earlier);

    private SubtitleStyle? _style;
    private double _maxTextWidth;
    private bool _earlierRoom;
    private PresenterFrame _frame = PresenterFrame.Hidden;
    private long _live;                 // sentence at the bottom
    private double _liveHeight;
    private Dictionary<long, bool> _atEdge = [];                    // of every sentence on screen; the others are centred
    private double _pixels = 1;
    private Dictionary<(string Text, bool Original, Color Color), Line> _cache = [];
    private List<Row> _rows = [];
    private IReadOnlyList<string> _originalLines = [];
    private Dictionary<long, IReadOnlyList<string>> _translationLines = [];     // of every sentence on screen

    public bool HasText => _frame.Original.Length + _frame.Translation.Length + _frame.Earlier.Count > 0;

    /// <param name="earlierRoom">There is room above for earlier sentences.</param>
    public void SetStyle(SubtitleStyle style, double maxTextWidth, bool earlierRoom)
    {
        double pixels = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (style == _style && maxTextWidth == _maxTextWidth && pixels == _pixels && earlierRoom == _earlierRoom) return;
        (_style, _maxTextWidth, _pixels, _earlierRoom) = (style, maxTextWidth, pixels, earlierRoom);
        _cache.Clear();
        (_originalLines, _translationLines, _liveHeight) = ([], [], 0);
        Rebuild();
    }

    /// <summary>While a sentence grows its starting edge stays put, also when it is finished: centring it again would make
    /// the words jump. Text that arrives complete is centred, unless it joins others that have their edge already. It stays
    /// there when it moves up.</summary>
    public void SetText(PresenterFrame frame)
    {
        frame = frame with
        {
            Original = OneLine(frame.Original), Translation = OneLine(frame.Translation),
            Earlier = frame.Earlier.Select(e => e with { Text = OneLine(e.Text) }).ToList()
        };
        if (frame.Earlier.SequenceEqual(_frame.Earlier) && frame with { Earlier = _frame.Earlier } == _frame) return;
        bool live = frame.Original.Length + frame.Translation.Length > 0;
        if (live && frame.Id != _live) (_live, _liveHeight) = (frame.Id, 0);
        _frame = frame;
        if (!HasText) _live = 0;

        var before = _atEdge;
        bool edge = frame.Earlier.Any(e => before.GetValueOrDefault(e.Id));
        _atEdge = frame.Earlier.ToDictionary(e => e.Id, e => before.GetValueOrDefault(e.Id, edge));
        if (live) _atEdge[frame.Id] = frame.Growing || before.GetValueOrDefault(frame.Id, edge);
        Rebuild();
    }

    /// <summary>The lines of a translation, also when there are more than are shown.</summary>
    /// <param name="before">What this gave for the same sentence last time: its breaks stay.</param>
    public IReadOnlyList<string> AllLines(string text, IReadOnlyList<string> before) => _style is null ? [text] : Break(OneLine(text), false, 99, before);

    private static string OneLine(string text) => text.ReplaceLineEndings(" ").Trim();

    private void Rebuild()
    {
        if (_style is not { } style) return;
        var old = _cache;
        _cache = [];
        _rows = [];

        double floor = Snap(style.MaxHeight + (_earlierRoom ? style.EarlierHeight : 0)), bottom = floor;
        double height = Snap(style.LineHeight(false));
        var drawn = _translationLines;
        _translationLines = [];
        var lines = Translation(_frame.Id, _frame.Translation, _frame.Growing);
        foreach (var text in lines.Reverse()) Add(text, false, _frame.Id, _frame.Speaker);
        if (lines.Count == 0) bottom -= height;         // keep the place free, or the original hops up when the translation comes
        _originalLines = Break(_frame.Original, true, 1, _originalLines);
        if (style.ShowOriginal)
        {
            height = Snap(style.LineHeight(true));
            foreach (var text in _originalLines) Add(text, true, _frame.Id, _frame.Speaker);
        }

        // Earlier sentences may be pushed up by the live one but never come down again: somebody is reading them.
        _liveHeight = Math.Max(_liveHeight, floor - bottom);
        bottom = floor - _liveHeight - Snap(style.EarlierGap);
        height = Snap(style.LineHeight(false));
        if (_earlierRoom)
            foreach (var sentence in _frame.Earlier.Reverse())
                foreach (var text in Translation(sentence.Id, sentence.Text, false).Reverse()) Add(text, false, sentence.Id, sentence.Speaker, earlier: true);
        InvalidateVisual();

        IReadOnlyList<string> Translation(long id, string text, bool growing)
        {
            // The lines on screen go along, so words that are already drawn keep their place.
            var broken = Break(text, false, SubtitleStyle.TranslationLines, drawn.GetValueOrDefault(id) ?? []);
            // Finished, and it fits when the lines are filled better: then show all of it.
            if (!growing && broken.Count > 0 && !text.StartsWith(broken[0], StringComparison.Ordinal) && AllLines(text, []).Count <= SubtitleStyle.TranslationLines)
                broken = Break(text, false, SubtitleStyle.TranslationLines, []);
            return _translationLines[id] = broken;
        }

        void Add(string text, bool original, long id, int speaker, bool earlier = false)
        {
            var color = style.ColorOf(original, speaker);
            if (!old.TryGetValue((text, original, color), out var line)) line = Build(text, original, color);
            _cache[(text, original, color)] = line;
            bottom -= height;
            double free = _maxTextWidth - line.Width;
            double x = !_atEdge[id] ? free / 2 : line.RightToLeft ? free : 0;
            _rows.Insert(0, new Row(line, Snap(style.PadX + x), bottom, height, earlier));
        }
    }

    private IReadOnlyList<string> Break(string text, bool original, int maxLines, IReadOnlyList<string> drawn)
    {
        if (text.Length == 0) return [];
        double Measure(string t) => Format(t, original, Colors.White).Width;
        return WholeWords.Keep(text, LineBreaker.Break(text, Measure, _maxTextWidth, maxLines, drawn), Measure, _maxTextWidth);
    }

    private FormattedText Format(string text, bool original, Color color)
    {
        var style = _style!;
        var weight = style.Look == SubtitleLook.Movie ? FontWeights.SemiBold : FontWeights.Normal;
        var face = new Typeface(new FontFamily(style.FontFamily), FontStyles.Normal, weight, FontStretches.Normal);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        // Digits stay as the translator wrote them; by default WPF swaps them for Arabic or Indian ones.
        var digits = new NumberSubstitution(NumberCultureSource.Text, null, NumberSubstitutionMethod.European);
        return new FormattedText(text, style.Culture(original), IsRightToLeft(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            face, style.SizeOf(original), brush, digits, _pixels);
    }

    /// <summary>The line drawn at (0,0), without its box.</summary>
    private Line Build(string text, bool original, Color color)
    {
        var style = _style!;
        var ft = Format(text, original, color);
        bool rtl = ft.FlowDirection == FlowDirection.RightToLeft;
        // Right-to-left text is placed by its right edge.
        var origin = new Point(rtl ? ft.Width : 0, Snap(style.Baseline(original)) - ft.Baseline);
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            if (style.Look == SubtitleLook.Movie)
            {
                var letters = ft.BuildGeometry(origin);
                letters.Freeze();
                double size = style.SizeOf(original);
                // A few wide, faint strokes make a soft shadow without a blur effect, which would redraw the whole window slowly.
                dc.PushTransform(new TranslateTransform(size * 0.02, size * 0.045));
                foreach (var (extra, alpha) in new[] { (0.20, 0.10), (0.12, 0.16), (0.05, 0.26) })
                    dc.DrawGeometry(null, Stroke(size * (OutlineWidth + extra), alpha), letters);
                dc.Pop();
                dc.DrawGeometry(null, Stroke(size * OutlineWidth, 1), letters);
            }
            dc.DrawText(ft, origin);
        }
        drawing.Freeze();
        return new Line(ft.Width, rtl, drawing);
    }

    private static Pen Stroke(double width, double alpha)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)(alpha * 255), 0, 0, 0));
        var pen = new Pen(brush, width) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_style is not { } style || _rows.Count == 0) return;
        if (style.Look == SubtitleLook.YouTube && style.BoxOpacity > 0)
        {
            var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(style.BoxOpacity * 255), BoxColor.R, BoxColor.G, BoxColor.B));
            var boxes = _rows.Select(r => new Rect(new Point(Snap(r.X - style.PadX), r.Top),
                                                   new Point(Snap(r.X + r.Line.Width + style.PadX), r.Top + r.Height))).ToList();
            dc.DrawGeometry(brush, null, SubtitleBox.Outline(boxes, style.FontSize * 0.14));
        }
        foreach (var row in _rows)
        {
            dc.PushTransform(new TranslateTransform(row.X, row.Top));
            if (row.Earlier) dc.PushOpacity(EarlierOpacity);
            dc.DrawDrawing(row.Line.Drawing);
            if (row.Earlier) dc.Pop();
            dc.Pop();
        }
    }

    /// <summary>To whole screen pixels, so edges are sharp and neighbouring boxes meet exactly.</summary>
    private double Snap(double v) => Math.Round(v * _pixels) / _pixels;

    /// <summary>Decided by the first real letter, as in the Unicode rules.</summary>
    public static bool IsRightToLeft(string text)
    {
        foreach (char c in text)
        {
            if (c is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFC') return !char.IsDigit(c);
            if (char.IsLetter(c)) return false;
        }
        return false;
    }
}
