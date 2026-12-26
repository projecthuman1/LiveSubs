using System.Globalization;

namespace LiveSubs.Core.Pipeline;

/// <summary>Breaks subtitle text into lines the way film subtitles do.</summary>
public static class LineBreaker
{
    // Costs are on the scale of 100 x (unused part of a line)^2, so a half empty line costs 25.
    private const double AfterSentence = -20, AfterComma = -12, BeforeJoiner = -6, AfterSmallWord = 8, LoneWord = 1000;

    // Lines read better when they start with these.
    private static readonly HashSet<string> Joiners = Words(
        "and but or because that which who when while if so although before after until since though unless where whereas " +
        "in on at of to for with from by about into over under between through during without " +
        "und aber oder weil dass denn wenn als ob obwohl während bevor nachdem damit sondern auf mit von zu aus bei nach für " +
        "et mais ou que qui parce car dans avec pour sur y pero porque o con para por e ma perché che con per en maar omdat dat");

    // Lines should not end with these: they belong to the next word.
    private static readonly HashSet<string> SmallWords = Words(
        "the a an my your his her its our their this these those i he she we they " +
        "der die das den dem des ein eine einen einem einer eines ich er sie wir le la les un une el los las una il lo gli het de");

    /// <summary>
    /// At most maxLines lines that fit maxWidth. Text that needs more lines gives its newest lines.
    /// Pass the lines on screen as <paramref name="drawn"/>: when the text is the same sentence grown longer, their
    /// breaks stay where they are, and a word on screen does not go to another line. When some words changed, the breaks stay
    /// next to the words they were at. Without it (or with other text) the lines are balanced freely.
    /// </summary>
    public static IReadOnlyList<string> Break(string text, Func<string, double> measure, double maxWidth, int maxLines,
        IReadOnlyList<string>? drawn = null)
    {
        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length == 0 || maxLines < 1) return [];
        if (measure(text) <= maxWidth) return [text];

        // Widths are added up from single words, which is quick but slightly off with real fonts (kerning), so the
        // finished lines are measured and the job is repeated a little narrower when one is too wide.
        var lines = new Layout(text, measure, maxWidth).Break(maxLines, drawn);
        for (double room = 0.97; room > 0.8 && lines.Any(l => measure(l) > maxWidth); room -= 0.03)
            lines = new Layout(text, measure, maxWidth * room).Break(maxLines, drawn);
        return lines;
    }

    private static HashSet<string> Words(string list) => new(list.Split(' '), StringComparer.OrdinalIgnoreCase);

    private sealed class Layout
    {
        private readonly string _text;
        private readonly double _max;
        private readonly List<TextUnits.Unit> _units = [];
        private readonly double[] _end;     // width from the start of the text to the end of a unit
        private readonly double[] _start;   // ... to the start of a unit

        public Layout(string text, Func<string, double> measure, double max)
        {
            _text = text;
            _max = Math.Max(max, 1);
            var widths = new List<double>();
            foreach (var unit in TextUnits.Split(text))
            {
                double width = measure(text[unit.Start..unit.End]);
                if (width <= max) { _units.Add(unit); widths.Add(width); }
                else CutLongWord(unit, measure, widths);
            }
            double space = Math.Max(0, measure("a a") - measure("aa"));
            _start = new double[_units.Count];
            _end = new double[_units.Count];
            double x = 0;
            for (int i = 0; i < _units.Count; i++)
            {
                if (i > 0 && _units[i].Start > _units[i - 1].End) x += space;
                _start[i] = x;
                _end[i] = x += widths[i];
            }
        }

        private void CutLongWord(TextUnits.Unit unit, Func<string, double> measure, List<double> widths)
        {
            int start = unit.Start;
            double width = 0;
            var elements = StringInfo.GetTextElementEnumerator(_text[unit.Start..unit.End]);
            while (elements.MoveNext())
            {
                int at = unit.Start + elements.ElementIndex, next = at + elements.GetTextElement().Length;
                double grown = measure(_text[start..next]);
                if (grown > _max && at > start)
                {
                    _units.Add(unit with { Start = start, End = at });
                    widths.Add(width);
                    start = at;
                    grown = measure(_text[start..next]);
                }
                width = grown;
            }
            _units.Add(unit with { Start = start });
            widths.Add(width);
        }

        public IReadOnlyList<string> Break(int maxLines, IReadOnlyList<string>? drawn)
        {
            var starts = (drawn is { Count: > 0 } ? Continue(drawn, maxLines) ?? Changed(drawn, maxLines) : null) ?? Balance();
            var lines = new List<string>();
            for (int i = Math.Max(0, starts.Count - maxLines); i < starts.Count; i++)
                lines.Add(Line(starts[i], i + 1 < starts.Count ? starts[i + 1] : _units.Count));
            return lines;
        }

        private string Line(int from, int to) => _text[_units[from].Start.._units[to - 1].End];
        private double Width(int from, int to) => _end[to - 1] - _start[from];

        private double LineCost(int from, int to)
        {
            double empty = 1 - Width(from, to) / _max;
            bool lone = to - from == 1 && !(from == 0 && to == _units.Count) && empty > 0.6;
            return 100 * empty * empty + (lone ? LoneWord : 0);
        }

        private double BreakCost(int before)
        {
            string last = _text[_units[before - 1].Start.._units[before - 1].End].TrimEnd('"', '”', '“', '’', ')', '»', '«');
            string next = _text[_units[before].Start.._units[before].End];
            if (last.Length > 0)
            {
                if (".!?…。！？".Contains(last[^1])) return AfterSentence;
                if (",;:–—、，；：".Contains(last[^1])) return AfterComma;
            }
            double cost = Joiners.Contains(next) ? BeforeJoiner : 0;
            // A lone connecting word at the end of a line belongs to the next line too.
            if (SmallWords.Contains(last) || Joiners.Contains(last)) cost += AfterSmallWord;
            return cost;
        }

        /// <summary>Fewest lines possible, then the split of the whole text with the lowest total cost.</summary>
        private List<int> Balance()
        {
            int n = _units.Count, lines = 0;
            for (int i = 0; i < n; lines++) i = LastFit(i);

            var cost = new double[lines + 1, n + 1];
            var from = new int[lines + 1, n + 1];
            for (int l = 0; l <= lines; l++) for (int i = 0; i <= n; i++) cost[l, i] = double.PositiveInfinity;
            cost[0, 0] = 0;
            for (int l = 1; l <= lines; l++)
                for (int start = 0; start < n; start++)
                {
                    if (double.IsPositiveInfinity(cost[l - 1, start])) continue;
                    double before = cost[l - 1, start] + (start > 0 ? BreakCost(start) : 0);
                    for (int end = start + 1, last = LastFit(start); end <= last; end++)
                    {
                        double total = before + LineCost(start, end);
                        if (total < cost[l, end]) { cost[l, end] = total; from[l, end] = start; }
                    }
                }

            var starts = new List<int>();
            for (int l = lines, i = n; l > 0; l--) starts.Insert(0, i = from[l, i]);
            return starts;
        }

        /// <summary>End (exclusive) of the longest line starting at a unit; always takes at least one unit.</summary>
        private int LastFit(int start)
        {
            int end = start + 1;
            while (end < _units.Count && Width(start, end + 1) <= _max) end++;
            return end;
        }

        /// <summary>Keeps the breaks already drawn and only adds new ones. Null when the text is not a continuation.</summary>
        private List<int>? Continue(IReadOnlyList<string> drawn, int maxLines)
        {
            // The last drawn line is still open, and its last word may have changed, so look for the text without it.
            string first = drawn[0];
            if (drawn.Count == 1 && first.LastIndexOf(' ') is > 0 and var space) first = first[..space];
            int at = Find(first, drawn.Count, mayBeScrolled: drawn.Count >= maxLines);
            if (at < 0) return null;

            var starts = new List<int> { at };
            for (int i = 0; i < drawn.Count - 1; i++)
            {
                int next = Follow(starts[^1], drawn[i]);
                if (next < 0 || Width(starts[^1], next) > _max) { if (i == 0) return null; break; }
                if (next == _units.Count) return starts;
                starts.Add(next);
            }
            return GoOn(starts, starts.Count == drawn.Count ? LastDrawn(starts[^1], drawn[^1]) : 0, maxLines, scrolled: at > 0);
        }

        /// <summary>Unit after the last word that is on screen in this line and still in the text from this unit on. 0 when there is none.</summary>
        private int LastDrawn(int unit, string line)
        {
            var words = WordMatch.Words(line);
            var same = WordMatch.Common(words, [.. Enumerable.Range(unit, Math.Min(words.Count + 3, _units.Count - unit)).Select(Word)]);
            return same.Count == 0 ? 0 : unit + same[^1].B + 1;
        }

        private string Word(int unit) => _text[_units[unit].Start.._units[unit].End];

        /// <summary>Words before the last ones changed. The lines begin with the same words as before where they can.
        /// Null when it is mostly another text.</summary>
        private List<int>? Changed(IReadOnlyList<string> drawn, int maxLines)
        {
            var before = drawn.Select(WordMatch.Words).ToList();
            var same = WordMatch.Common([.. before.SelectMany(w => w)], [.. Enumerable.Range(0, _units.Count).Select(Word)]);
            if (same.Count < 2 || same.Count * 2 < before.Sum(w => w.Count)) return null;
            int top = 0;
            if (same[0].B > same[0].A + 3)
            {
                // Older lines have scrolled away. As in Find, a good part of a line must come before.
                if (drawn.Count < maxLines) return null;
                same = AtTheEnd(before.SelectMany(w => w).ToList());
                if (same.Count * 2 < before.Sum(w => w.Count)) return null;
                top = Math.Max(0, same[0].B - same[0].A);
                if (top == 0 || Width(0, top) <= 0.4 * _max) return null;
            }
            var starts = new List<int> { top };
            int first = 0;
            for (int i = 1; i < before.Count; i++)
            {
                first += before[i - 1].Count;
                int at = same.FindIndex(p => p.A >= first);
                if (at < 0 || same[at].A >= first + before[i].Count) break;
                // Words before it that changed belong to this line too, but not those that stayed in the line above.
                int above = at > 0 ? same[at - 1].B + 1 : 0, start = Math.Max(same[at].B - (same[at].A - first), above);
                while (start > above && start > starts[^1] && Width(starts[^1], start) > _max) start--;
                if (start <= starts[^1] || Width(starts[^1], start) > _max) return null;
                starts.Add(start);
            }
            if (top > 0 && drawn.Count > 1 && (starts.Count < 2 || Width(top, starts[1]) <= 0.4 * _max)) return null;
            int last = same.FindLastIndex(p => p.B >= starts[^1]);
            return GoOn(starts, last < 0 ? 0 : same[last].B + 1, maxLines, scrolled: top > 0);
        }

        /// <summary>The drawn words in the last part of the text: the same words may have been in the lines that are gone.</summary>
        private List<(int A, int B)> AtTheEnd(List<string> drawn)
        {
            var text = Enumerable.Range(0, _units.Count).Select(Word).Reverse().ToList();
            drawn.Reverse();
            return [.. WordMatch.Common(drawn, text).Select(p => (drawn.Count - 1 - p.A, text.Count - 1 - p.B)).Reverse()];
        }

        /// <summary>Adds the lines that come after these.</summary>
        /// <param name="stays">The words before this one are on screen in the last line.</param>
        private List<int>? GoOn(List<int> starts, int stays, int maxLines, bool scrolled)
        {
            // New breaks depend only on the words up to the one that no longer fits, so later words cannot move them.
            while (LastFit(starts[^1]) is var fit && fit < _units.Count)
            {
                int start = starts[^1], best = fit;
                double lowest = double.PositiveInfinity;
                for (int end = maxLines > 1 && stays <= fit ? Math.Max(start + 1, stays) : start + 1; end <= fit; end++)
                {
                    double cost = Cost(start, end) + BreakCost(end);
                    if (end == fit && fit - start > 1) cost += LoneWord; // only one word is left for the next line so far
                    if (cost < lowest) { lowest = cost; best = end; }
                }
                starts.Add(best);
            }
            // With a single line the closed part vanishes at once, so about half of the words should stay to read on from.
            double Cost(int start, int end) => maxLines > 1 ? LineCost(start, end) : 100 * Math.Pow(Width(start, end) / _max - 0.5, 2);
            // A word alone on the second line gets company soon; alone on the only line it says nothing.
            bool lone = maxLines == 1 && _units.Count - starts[^1] == 1 && LineCost(starts[^1], _units.Count) >= LoneWord;
            if (lone || (scrolled && starts.Count < maxLines)) return null;
            return starts;
        }

        /// <summary>Unit where the drawn text begins: the very start, or further on when older lines have scrolled away.
        /// Then a good part of a line must come before it (and be in a closed line), or the
        /// same words merely turned up in another sentence.</summary>
        private int Find(string piece, int lines, bool mayBeScrolled)
        {
            if (Follow(0, piece) > 0) return 0;
            if (!mayBeScrolled) return -1;
            for (int i = _units.Count - 1; i > 0 && Width(0, i) > 0.4 * _max; i--)
                if (Follow(i, piece) is > 0 and var end && (lines == 1 || Width(i, end) > 0.4 * _max)) return i;
            return -1;
        }

        /// <summary>Unit after the piece when the text has it exactly at this unit, else -1.</summary>
        private int Follow(int unit, string piece)
        {
            int start = _units[unit].Start, end = start + piece.Length;
            if (string.CompareOrdinal(_text, start, piece, 0, piece.Length) != 0) return -1;
            for (int i = unit; i < _units.Count && _units[i].End <= end; i++)
                if (_units[i].End == end) return i + 1;
            return -1;
        }
    }
}
