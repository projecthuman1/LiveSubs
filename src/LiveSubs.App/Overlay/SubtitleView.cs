using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiveSubs.Core;
using LiveSubs.Core.Pipeline;

namespace LiveSubs.App.Overlay;

/// <summary>What moves when the text changes.</summary>
public enum SubtitleMotion
{
    /// <summary>Everything changes at once.</summary>
    None,
    /// <summary>Words fade in and out, nothing glides. For people who switched animations off in Windows.</summary>
    Fade,
    Smooth
}

/// <summary>
/// Draws the subtitle: the original on top, the translation under it. Sentences that were finished before stand above them,
/// a little quieter. Every line has a fixed place: the live translation always begins in the same line, and a second one is
/// added under it, so nothing is pushed away while somebody speaks.
/// Words that stay the same stay where they are. New ones fade in; a corrected one fades out before the new one comes.
/// </summary>
public sealed class SubtitleView : FrameworkElement
{
    private const double OutlineWidth = 0.13;           // of the text size, half of it hidden behind the letters
    private const double EarlierOpacity = 0.8;
    private const double Far = 10_000;
    private static readonly Color BoxColor = Color.FromRgb(8, 8, 8);

    // Why these times: see DESIGN.md, "Calm text".
    private static readonly TimeSpan In = TimeSpan.FromMilliseconds(120), Out = TimeSpan.FromMilliseconds(100),
        Aside = TimeSpan.FromMilliseconds(200),
        Wider = TimeSpan.FromMilliseconds(80), BoxLeads = TimeSpan.FromMilliseconds(65), GoneAhead = TimeSpan.FromMilliseconds(60),
        Up = TimeSpan.FromMilliseconds(300), Clear = TimeSpan.FromMilliseconds(170),
        Frame = TimeSpan.FromSeconds(1 / 75.0);     // about 60 pictures a second are enough, also on a faster screen

    /// <summary>A word and the part of its line that belongs to it. Start is the edge where reading begins.</summary>
    private readonly record struct Part(string Word, double Left, double Right, double Start);
    private sealed record Line(double Width, bool RightToLeft, Drawing Drawing, IReadOnlyList<Part> Parts);

    /// <summary>Where a line belongs.</summary>
    private sealed record Place(long Id, bool Original, Line Line, double X, double Top, double Height, bool Earlier);

    /// <summary>A line on the screen, and how far each word is away from its place.</summary>
    private sealed class Row
    {
        public required Place Place;
        public Glide Top, Left, Right, Box;     // Box: how visible the dark box is
        public (Glide Shift, Glide Opacity)[] Words = [];
    }

    /// <summary>A word or a box that is on its way out.</summary>
    private sealed record Leaving(Line? Line, Part Part, double X, Glide Top, double Height, Glide Opacity);

    private SubtitleStyle? _style;
    private double _maxTextWidth;
    private bool _earlierRoom;
    private PresenterFrame _frame = PresenterFrame.Hidden;
    private bool _hasGrown;                                         // sentences come in pieces: then all of them begin at the edge
    private Dictionary<long, bool> _atEdge = [];                    // of every sentence on screen; the others are centred
    private double _pixels = 1;
    private Dictionary<(string Text, bool Original, Color Color, bool RightToLeft), Line> _cache = [];
    private List<Row> _rows = [];
    private List<Leaving> _leaving = [];
    private IReadOnlyList<string> _originalLines = [];
    private Dictionary<long, IReadOnlyList<string>> _translationLines = [];     // of every sentence on screen
    private TimeSpan _freeAt, _calmAt, _drawnAt;                    // the live lines are free, nothing moves any more, last picture
    private bool _isTicking;

    /// <summary>What moves. Nothing, until somebody says so.</summary>
    public SubtitleMotion Motion { get; set; }

    /// <summary>For tests, which set the time themselves.</summary>
    internal Func<TimeSpan>? Clock { get; set; }
    private static readonly Stopwatch Watch = Stopwatch.StartNew();
    private TimeSpan Now => Clock?.Invoke() ?? Watch.Elapsed;

    public bool HasText => _frame.Original.Length + _frame.Translation.Length + _frame.Earlier.Count > 0;

    /// <param name="earlierRoom">There is room above for earlier sentences.</param>
    public void SetStyle(SubtitleStyle style, double maxTextWidth, bool earlierRoom)
    {
        double pixels = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (style == _style && maxTextWidth == _maxTextWidth && pixels == _pixels && earlierRoom == _earlierRoom) return;
        (_style, _maxTextWidth, _pixels, _earlierRoom) = (style, maxTextWidth, pixels, earlierRoom);
        _cache.Clear();
        (_originalLines, _translationLines) = ([], []);
        Rebuild(SubtitleMotion.None);
    }

    /// <summary>While a sentence grows its starting edge stays put, also when it is finished and when it moves up. Once sentences
    /// come in pieces, all begin at that edge, so the eye always finds the start in the same place. Text that only ever arrives
    /// complete is centred.</summary>
    public void SetText(PresenterFrame frame)
    {
        frame = frame with
        {
            Original = OneLine(frame.Original), Translation = OneLine(frame.Translation),
            Earlier = frame.Earlier.Select(e => e with { Text = OneLine(e.Text) }).ToList()
        };
        if (frame.Earlier.SequenceEqual(_frame.Earlier) && frame with { Earlier = _frame.Earlier } == _frame) return;
        bool wasEmpty = !HasText;
        _frame = frame;
        _hasGrown |= frame.Growing;

        var before = _atEdge;
        _atEdge = frame.Earlier.ToDictionary(e => e.Id, e => before.GetValueOrDefault(e.Id, _hasGrown));
        if (frame.Original.Length + frame.Translation.Length > 0) _atEdge[frame.Id] = frame.Growing || before.GetValueOrDefault(frame.Id, _hasGrown);
        // The window fades in and out as a whole.
        Rebuild(wasEmpty || !HasText ? SubtitleMotion.None : Motion);
    }

    /// <summary>The lines of a translation, also when there are more than are shown.</summary>
    /// <param name="before">What this gave for the same sentence last time: its breaks stay.</param>
    public IReadOnlyList<string> AllLines(string text, IReadOnlyList<string> before) => _style is null ? [text] : Break(OneLine(text), false, 99, before);

    private static string OneLine(string text) => text.ReplaceLineEndings(" ").Trim();

    // ---------- Where everything belongs ----------

    private void Rebuild(SubtitleMotion motion)
    {
        if (_style is not { } style) return;
        var old = _cache;
        _cache = [];
        var places = new List<Place>();

        double floor = Snap(style.MaxHeight + (_earlierRoom ? style.EarlierHeight : 0)), height = Snap(style.LineHeight(false));
        double top = floor - SubtitleStyle.TranslationLines * height;
        var drawn = _translationLines;
        _translationLines = [];
        bool rightToLeft = IsRightToLeft(_frame.Translation);
        foreach (var text in Translation(_frame.Id, _frame.Translation, _frame.Growing)) { Add(text, false, _frame.Id, _frame.Speaker, top); top += height; }

        top = floor - SubtitleStyle.TranslationLines * height;
        _originalLines = Break(_frame.Original, true, 1, _originalLines);
        if (style.ShowOriginal)
        {
            top -= height = Snap(style.LineHeight(true));
            rightToLeft = IsRightToLeft(_frame.Original);
            foreach (var text in _originalLines) Add(text, true, _frame.Id, _frame.Speaker, top);
        }

        top -= Snap(style.EarlierGap);
        height = Snap(style.LineHeight(false));
        if (_earlierRoom)
            foreach (var sentence in _frame.Earlier.Reverse())
            {
                rightToLeft = IsRightToLeft(sentence.Text);
                foreach (var text in Translation(sentence.Id, sentence.Text, false).Reverse()) Add(text, false, sentence.Id, sentence.Speaker, top -= height, earlier: true);
            }
        places.Sort((a, b) => a.Top.CompareTo(b.Top));
        Go(places, motion);

        IReadOnlyList<string> Translation(long id, string text, bool growing)
        {
            // The lines on screen go along, so words that are already drawn keep their place.
            var broken = Break(text, false, SubtitleStyle.TranslationLines, drawn.GetValueOrDefault(id) ?? []);
            // Finished, and it fits when the lines are filled better: then show all of it.
            if (!growing && broken.Count > 0 && !text.StartsWith(broken[0], StringComparison.Ordinal) && AllLines(text, []).Count <= SubtitleStyle.TranslationLines)
                broken = Break(text, false, SubtitleStyle.TranslationLines, []);
            return _translationLines[id] = broken;
        }

        void Add(string text, bool original, long id, int speaker, double top, bool earlier = false)
        {
            var color = style.ColorOf(original, speaker);
            if (!old.TryGetValue((text, original, color, rightToLeft), out var line)) line = Build(text, original, color, rightToLeft);
            _cache[(text, original, color, rightToLeft)] = line;
            double free = _maxTextWidth - line.Width;
            double x = !_atEdge[id] ? free / 2 : line.RightToLeft ? free : 0;
            places.Add(new Place(id, original, line, Snap(style.PadX + x), top, height, earlier));
        }
    }

    // ---------- Getting there ----------

    private void Go(List<Place> places, SubtitleMotion motion)
    {
        var now = Now;
        var before = _rows;
        _rows = [];
        _leaving.RemoveAll(l => l.Opacity.End <= now);
        // The live lines are taken by a sentence that moves up now: the next one waits until it is out of the way.
        if (motion != SubtitleMotion.None && places.Exists(p => p.Earlier && before.Exists(r => r.Place.Id == p.Id && !r.Place.Earlier && !r.Place.Original)))
            _freeAt = now + (motion == SubtitleMotion.Smooth ? Clear : Out);

        var arrivals = new List<Action>();
        foreach (var text in before.Select(r => (r.Place.Id, r.Place.Original)).Concat(places.Select(p => (p.Id, p.Original))).Distinct().ToList())
            arrivals.Add(Change([.. before.Where(r => (r.Place.Id, r.Place.Original) == text)], [.. places.Where(p => (p.Id, p.Original) == text)], now, motion));
        foreach (var arrive in arrivals) arrive();
        _rows.Sort((a, b) => a.Place.Top.CompareTo(b.Place.Top));

        if (motion == SubtitleMotion.None)
        {
            foreach (var row in _rows)
            {
                (row.Top, row.Left, row.Right, row.Box) = (Glide.Still(row.Top.To), Glide.Still(row.Left.To), Glide.Still(row.Right.To), Glide.Still(row.Box.To));
                row.Words = [.. row.Words.Select(w => (Glide.Still(0), Glide.Still(w.Opacity.To)))];
            }
            _leaving.Clear();
            _freeAt = now;
        }
        _calmAt = _rows.SelectMany(r => r.Words.SelectMany(w => new[] { w.Shift.End, w.Opacity.End }).Concat([r.Top.End, r.Left.End, r.Right.End, r.Box.End]))
            .Concat(_leaving.Select(l => l.Opacity.End)).DefaultIfEmpty().Max();
        InvalidateVisual();
        Tick(_calmAt > now);
    }

    /// <summary>From the lines a text had to those it has now.</summary>
    /// <returns>Brings in what is new. To be done when it is known of all texts what goes: no letters are drawn over other ones.</returns>
    private Action Change(List<Row> before, List<Place> after, TimeSpan now, SubtitleMotion motion)
    {
        bool glides = motion == SubtitleMotion.Smooth;
        var lineOfOld = before.SelectMany((r, i) => r.Place.Line.Parts.Select(_ => i)).ToList();
        var lineOfNew = after.SelectMany((p, i) => p.Line.Parts.Select(_ => i)).ToList();
        var same = WordMatch.CommonOrScrolled([.. before.SelectMany(r => Words(r.Place))], [.. after.SelectMany(Words)]);

        // Which line became which: the ones with the most words in common. Words that went to another line do not fly there, they fade.
        var from = new Row?[after.Count];
        foreach (var pair in same.GroupBy(s => (Old: lineOfOld[s.A], New: lineOfNew[s.B])).OrderByDescending(g => g.Count()))
        {
            var (old, place) = (before[pair.Key.Old], after[pair.Key.New]);
            if (from[pair.Key.New] is null && !from.Contains(old) && (glides || old.Place.Top == place.Top) && old.Place.Line.RightToLeft == place.Line.RightToLeft)
                from[pair.Key.New] = old;
        }
        bool moved = after.Where((p, i) => from[i] is { } old && old.Top.To != p.Top).Any();

        var rows = after.Select(p => new Row { Place = p, Words = new (Glide, Glide)[p.Line.Parts.Count] }).ToList();
        var (waits, starts) = (new TimeSpan[after.Count], new TimeSpan[after.Count]);
        var isNew = rows.Select(r => Enumerable.Repeat(true, r.Words.Length).ToArray()).ToList();
        _rows.AddRange(rows);

        // What stays, and how far it has to go.
        var stays = new HashSet<(Row, int)>();
        for (int p = 0; p < after.Count; p++)
        {
            var (place, row, source) = (after[p], rows[p], from[p]);
            if (source is not null) row.Top = source.Top.Go(place.Top, now, Up, soft: true);
            // It does not glide in over another text or from outside of the window. It comes when the line that was here has gone.
            else (row.Top, waits[p]) = (Glide.Still(place.Top), glides && moved ? Clear : TimeSpan.Zero);
            if (source is null) continue;

            (row.Left, row.Right, row.Box) = (source.Left, source.Right, source.Box);
            // What has not begun yet goes on waiting, and what is new in this line does not come before it.
            if (row.Box.Start - now > waits[p]) waits[p] = row.Box.Start - now;
            var moves = new List<(int Old, int New, double By)>();
            foreach (var (a, b) in WordMatch.CommonOrScrolled([.. Words(source.Place)], [.. Words(place)]))
            {
                double by = WordAt(a) + source.Place.Line.Parts[a].Start - (place.X + place.Line.Parts[b].Start);
                moves.Add((a, b, Math.Abs(by) < 0.1 ? 0 : by));
            }
            // All together or not at all: words that go different ways are harder to follow than a fade.
            bool together = glides && moves.Where(m => Math.Abs(m.By) >= 1).Select(m => Math.Round(m.By / 3)).Distinct().Count() <= 1;
            // Letters that go and are in the way of others get a little ahead.
            double WordAt(int word) => source.Place.X + source.Words[word].Shift.At(now);
            var going = Enumerable.Range(0, source.Words.Length).Except(moves.Select(m => m.Old)).Select(w => Sides(source.Place.Line, source.Place.Line.Parts[w], WordAt(w))).ToList();
            if (together && moves.Exists(m => Math.Abs(m.By) >= 1 && Sides(place.Line, place.Line.Parts[m.New], place.X) is var there
                && going.Exists(g => g.Left + 3 < Math.Max(there.Right, there.Right + m.By) && g.Right - 3 > Math.Min(there.Left, there.Left + m.By)))) starts[p] = GoneAhead;
            foreach (var (a, b, by) in moves)
            {
                // Less than a pixel is only the rounding of the letters.
                if (Math.Abs(by) >= 1 && !together) continue;
                // Nobody has seen it yet: then it waits for all that is in its way now, like a new one.
                if (glides && source.Words[a].Opacity.At(now) <= 0.02) continue;
                stays.Add((source, a));
                isNew[p][b] = false;
                var (shift, opacity) = source.Words[a];
                // On its way to the same place already: it goes on.
                bool goesOn = Math.Abs(source.Place.X + source.Place.Line.Parts[a].Start - (place.X + place.Line.Parts[b].Start)) < 0.1;
                if (!goesOn) shift = by == 0 ? Glide.Still(0) : new Glide(by, 0, now + starts[p], Aside, true);
                row.Words[b] = (shift, opacity.Go(place.Earlier ? EarlierOpacity : 1, now, Up));
                if (Math.Abs(by) >= 1 && shift.Near(6) - now is var free && free > waits[p]) waits[p] = free;
            }
        }

        foreach (var row in before)
        {
            // Where the line went, or would have gone.
            int to = Array.IndexOf(from, row);
            var top = to >= 0 ? rows[to].Top : row.Top;
            for (int w = 0; w < row.Words.Length; w++)
                if (!stays.Contains((row, w)) && row.Words[w].Opacity.At(now) is > 0.02 and var visible)
                    _leaving.Add(new Leaving(row.Place.Line, row.Place.Line.Parts[w], row.Place.X + row.Words[w].Shift.At(now), top, row.Place.Height, new Glide(visible, 0, now, Out, false)));
            if (to < 0 && row.Box.At(now) is > 0.02 and var box)
                _leaving.Add(new Leaving(null, new Part("", row.Left.At(now), row.Right.At(now), 0), 0, row.Top, row.Place.Height, new Glide(box, 0, now, Out, false)));
        }

        return () =>
        {
            for (int p = 0; p < after.Count; p++)
            {
                var (place, row) = (after[p], rows[p]);
                double left = place.X, right = place.X + place.Line.Width;
                if (!place.Earlier && _freeAt - now > waits[p]) waits[p] = _freeAt - now;
                if (isNew[p].Contains(true) && Passed(row, now) is var passed && passed > waits[p]) waits[p] = passed;
                bool hasBox = from[p] is not null;
                // The box of what was here before stays for what comes now.
                if (!hasBox && waits[p] <= Out && _leaving.FindLast(l => l.Line is null && l.Height == place.Height && l.Top.To == row.Top.To && l.Top.At(now) == row.Top.At(now)) is { } old)
                {
                    _leaving.Remove(old);
                    (row.Left, row.Right, row.Box) = (Glide.Still(old.Part.Left), Glide.Still(old.Part.Right), Glide.Still(old.Opacity.At(now)).Go(1, now, In));
                    hasBox = true;
                }
                if (hasBox && row.Box.At(now) > 0.02) (row.Left, row.Right) = (Edge(row.Left, left, left < row.Left.To, starts[p]), Edge(row.Right, right, right > row.Right.To, starts[p]));
                else (row.Left, row.Right, row.Box) = (Glide.Still(left), Glide.Still(right), new Glide(0, 1, now + waits[p], In, false));

                for (int w = 0; w < row.Words.Length; w++)
                {
                    if (!isNew[p][w]) continue;
                    var (a, b) = Sides(place.Line, place.Line.Parts[w], place.X);
                    var wait = waits[p];
                    // The letters that are here have to be gone.
                    foreach (var l in _leaving)
                        if (l.Line is not null && l.Opacity.End - now > wait && l.Opacity.At(now) > 0.05 && Math.Min(Math.Abs(l.Top.At(now) - place.Top), Math.Abs(l.Top.To - place.Top)) < place.Height * 0.6
                            && Sides(l.Line, l.Part, l.X) is var there && there.Left < b && there.Right > a) wait = l.Opacity.End - now;
                    if (hasBox && wait < BoxLeads && (a < row.Left.At(now) - 1 || b > row.Right.At(now) + 1)) wait = BoxLeads;
                    row.Words[w] = (Glide.Still(0), new Glide(0, place.Earlier ? EarlierOpacity : 1, now + wait, In, false));
                }
            }
        };

        // The box is quickly there when it has to be bigger, so new words never stand outside of it.
        Glide Edge(Glide edge, double to, bool wider, TimeSpan start) => glides ? edge.Go(to, now, wider ? Wider : Aside, wider ? default : start, soft: true)
            : wider ? Glide.Still(to) : edge.Go(to, now, TimeSpan.Zero, Out);
        static IEnumerable<string> Words(Place place) => place.Line.Parts.Select(p => p.Word);
        static (double Left, double Right) Sides(Line line, Part part, double x) => (x + Math.Max(0, part.Left), x + Math.Min(line.Width, part.Right));
    }

    /// <summary>For tests: every word that is drawn now, where, and how much of it can be seen.</summary>
    internal IReadOnlyList<(string Word, Rect Place, double Opacity)> Seen()
    {
        var now = Now;
        (string, Rect, double) Word(Line line, Part part, double x, double top, double height, double opacity) =>
            (part.Word, new Rect(new Point(x + Math.Max(0, part.Left), top), new Point(x + Math.Min(line.Width, part.Right), top + height)), opacity);
        return [.. _rows.SelectMany(r => r.Words.Select((w, i) => Word(r.Place.Line, r.Place.Line.Parts[i], r.Place.X + w.Shift.At(now), r.Top.At(now), r.Place.Height, w.Opacity.At(now)))),
            .. _leaving.Where(l => l.Line is not null).Select(l => Word(l.Line!, l.Part, l.X, l.Top.At(now), l.Height, l.Opacity.At(now)))];
    }

    /// <summary>How long other lines still glide through the place of this one.</summary>
    private TimeSpan Passed(Row row, TimeSpan now)
    {
        var passed = TimeSpan.Zero;
        foreach (var other in _rows)
        {
            if (other == row) continue;
            var end = other.Top.End > row.Top.End ? other.Top.End : row.Top.End;
            for (var t = now + passed; t < end; t += TimeSpan.FromMilliseconds(5))
            {
                double top = row.Top.At(t), above = other.Top.At(t);
                double both = Math.Min(top + row.Place.Height, above + other.Place.Height) - Math.Max(top, above);
                if (both > 0.4 * Math.Min(row.Place.Height, other.Place.Height)) passed = t - now + TimeSpan.FromMilliseconds(5);
            }
        }
        return passed;
    }

    private void Tick(bool on)
    {
        if (on == _isTicking) return;
        _isTicking = on;
        // WPF draws all the time while somebody listens to this, so only when needed.
        if (on) CompositionTarget.Rendering += OnTick;
        else CompositionTarget.Rendering -= OnTick;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var now = Now;
        if (now >= _calmAt) Tick(false);
        else if (now - _drawnAt < Frame - TimeSpan.FromMilliseconds(2)) return;
        _drawnAt = now;
        InvalidateVisual();
    }

    // ---------- Drawing ----------

    private IReadOnlyList<string> Break(string text, bool original, int maxLines, IReadOnlyList<string> drawn)
    {
        if (text.Length == 0) return [];
        bool rightToLeft = IsRightToLeft(text);
        double Measure(string t) => Format(t, original, Colors.White, rightToLeft).Width;
        return WholeWords.Keep(text, LineBreaker.Break(text, Measure, _maxTextWidth, maxLines, drawn), Measure, _maxTextWidth);
    }

    /// <param name="rightToLeft">Of the whole sentence: a line of it may be only a number or a name.</param>
    private FormattedText Format(string text, bool original, Color color, bool rightToLeft)
    {
        var style = _style!;
        var weight = style.Look == SubtitleLook.Movie ? FontWeights.SemiBold : FontWeights.Normal;
        var face = new Typeface(new FontFamily(style.FontFamily), FontStyles.Normal, weight, FontStretches.Normal);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        // Digits stay as the translator wrote them; by default WPF swaps them for Arabic or Indian ones.
        var digits = new NumberSubstitution(NumberCultureSource.Text, null, NumberSubstitutionMethod.European);
        return new FormattedText(text, style.Culture(original), rightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            face, style.SizeOf(original), brush, digits, _pixels);
    }

    /// <summary>The line drawn at (0,0), without its box.</summary>
    private Line Build(string text, bool original, Color color, bool rtl)
    {
        var style = _style!;
        var ft = Format(text, original, color, rtl);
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
        return new Line(ft.Width, rtl, style.Look == SubtitleLook.Movie ? Painted(drawing, ft.Width, style.LineHeight(original), style.SizeOf(original)) : drawing, Cut(text, ft, origin, rtl));
    }

    /// <summary>The outlines are a lot of work for something that is drawn 60 times a second. So they are drawn once, and then only that picture is.</summary>
    private Drawing Painted(Drawing drawing, double width, double height, double size)
    {
        double around = Math.Ceiling(size * 0.3 * _pixels) / _pixels;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new TranslateTransform(around, around));
            dc.DrawDrawing(drawing);
        }
        var picture = new RenderTargetBitmap((int)Math.Ceiling((width + 2 * around) * _pixels), (int)Math.Ceiling((height + 2 * around) * _pixels),
            96 * _pixels, 96 * _pixels, PixelFormats.Pbgra32);
        picture.Render(visual);
        picture.Freeze();
        var painted = new ImageDrawing(picture, new Rect(-around, -around, picture.PixelWidth / _pixels, picture.PixelHeight / _pixels));
        painted.Freeze();
        return painted;
    }

    private static Pen Stroke(double width, double alpha)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)(alpha * 255), 0, 0, 0));
        var pen = new Pen(brush, width) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }

    /// <summary>Cuts a line between its words, so that each can be drawn on its own while the letters stay as they are in the whole line
    /// (Arabic letters join, and numbers in it go the other way).</summary>
    private IReadOnlyList<Part> Cut(string text, FormattedText ft, Point origin, bool rtl)
    {
        var words = TextUnits.Split(text).Select(u => (Word: text[u.Start..u.End], Bounds: ft.BuildHighlightGeometry(origin, u.Start, u.End - u.Start)?.Bounds ?? Rect.Empty)).ToList();
        var order = Enumerable.Range(0, words.Count).Where(i => !words[i].Bounds.IsEmpty).OrderBy(i => words[i].Bounds.Left).ToList();
        if (order.Count < words.Count || order.Zip(order.Skip(1)).Any(p => words[p.First].Bounds.Right > words[p.Second].Bounds.Left + 1))
            return [new Part(text, -Far, Far, rtl ? ft.Width : 0)];
        var parts = new Part[words.Count];
        for (int i = 0; i < order.Count; i++)
        {
            var bounds = words[order[i]].Bounds;
            parts[order[i]] = new Part(words[order[i]].Word,
                i == 0 ? -Far : Snap((words[order[i - 1]].Bounds.Right + bounds.Left) / 2),
                i == order.Count - 1 ? Far : Snap((bounds.Right + words[order[i + 1]].Bounds.Left) / 2),
                rtl ? bounds.Right : bounds.Left);
        }
        return parts;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_style is not { } style) return;
        var now = Now;
        if (style.Look == SubtitleLook.YouTube && style.BoxOpacity > 0)
        {
            Rect BoxOf(double left, double right, double top, double height) =>
                new(new Point(Snap(left - style.PadX), top), new Point(Math.Max(Snap(left - style.PadX), Snap(right + style.PadX)), top + height));
            void Draw(IReadOnlyList<Rect> boxes, double visible)
            {
                var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(style.BoxOpacity * visible * 255), BoxColor.R, BoxColor.G, BoxColor.B));
                dc.DrawGeometry(brush, null, SubtitleBox.Outline(boxes, style.FontSize * 0.14));
            }
            foreach (var box in _leaving.Where(l => l.Line is null)) Draw([BoxOf(box.Part.Left, box.Part.Right, box.Top.At(now), box.Height)], box.Opacity.At(now));
            foreach (var row in _rows.Where(r => r.Box.At(now) < 1)) Draw([BoxOf(row.Left.At(now), row.Right.At(now), row.Top.At(now), row.Place.Height)], row.Box.At(now));
            var whole = _rows.Where(r => r.Box.At(now) >= 1).Select(r => BoxOf(r.Left.At(now), r.Right.At(now), r.Top.At(now), r.Place.Height)).OrderBy(b => b.Top).ToList();
            if (whole.Count > 0) Draw(whole, 1);
        }

        foreach (var word in _leaving)
            if (word.Line is { } line) DrawPart(line, word.Part.Left, word.Part.Right, word.X, word.Top.At(now), word.Opacity.At(now));
        foreach (var row in _rows)
        {
            // Neighbours that are in the same state are drawn in one go; when nothing moves that is the whole line.
            var line = row.Place.Line;
            var parts = line.Parts.Select((part, i) => (Part: part, Shift: row.Words[i].Shift.At(now), Opacity: row.Words[i].Opacity.At(now))).OrderBy(p => p.Part.Left).ToList();
            for (int i = 0; i < parts.Count;)
            {
                int end = i + 1;
                while (end < parts.Count && parts[end].Shift == parts[i].Shift && parts[end].Opacity == parts[i].Opacity) end++;
                DrawPart(line, parts[i].Part.Left, parts[end - 1].Part.Right, row.Place.X + parts[i].Shift, row.Top.At(now), parts[i].Opacity);
                i = end;
            }
        }

        void DrawPart(Line line, double left, double right, double x, double top, double opacity)
        {
            if (opacity <= 0) return;
            dc.PushTransform(new TranslateTransform(x, top));
            bool cut = left > -Far || right < Far;
            if (cut) dc.PushClip(new RectangleGeometry(new Rect(left, -Far, Math.Max(0, right - left), 2 * Far)));
            if (opacity < 1) dc.PushOpacity(opacity);
            dc.DrawDrawing(line.Drawing);
            if (opacity < 1) dc.Pop();
            if (cut) dc.Pop();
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
