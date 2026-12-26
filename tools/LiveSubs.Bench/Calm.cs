using LiveSubs.Core;
using LiveSubs.Core.Pipeline;

/// <summary>Counts what disturbs somebody who reads the subtitles: words on screen that change, and words that move.</summary>
static partial class Replay
{
    private const double ReadingSpeed = 17;     // characters per second

    private sealed record Word(string Text, int Line, double X);

    /// <summary>Counted over a whole recording.</summary>
    private sealed class Disturbed
    {
        public int Words, Changed, ChangedRead, Pushed, NewLine, Lifts, Moments;
        public double Seconds;
        public List<double> Quiet = [];
        public Dictionary<int, int> Sizes = [];
    }

    public static void Calm(string[] args)
    {
        show = args.FirstOrDefault(a => a.StartsWith("show"));
        Console.WriteLine("clip     | per 100 words: taken back, of them read already | same word pushed sideways, to another line | lines lifted /min | disturbed moments /min, quiet between them: median");
        var all = new Disturbed();
        foreach (var file in args.Where(a => a != show))
        {
            var events = Traces.Read(file);
            var one = Count(events, New(events, true, 2));
            Print(Path.GetFileNameWithoutExtension(file), one);
            all.Words += one.Words; all.Changed += one.Changed; all.ChangedRead += one.ChangedRead; all.Pushed += one.Pushed; all.NewLine += one.NewLine;
            all.Lifts += one.Lifts; all.Moments += one.Moments; all.Seconds += one.Seconds; all.Quiet.AddRange(one.Quiet);
            foreach (var (size, n) in one.Sizes) all.Sizes[size] = all.Sizes.GetValueOrDefault(size) + n;
        }
        Print("all", all);
        Console.WriteLine("words taken back at once: " + string.Join(", ", all.Sizes.OrderBy(s => s.Key).Select(s => $"{s.Key}: {s.Value}x")));
    }

    private static void Print(string name, Disturbed d)
    {
        d.Quiet.Sort();
        double hundred = Math.Max(1, d.Words) / 100.0, minutes = Math.Max(1, d.Seconds) / 60;
        Console.WriteLine($"{name,-8} | {d.Changed / hundred,5:0.0} {d.ChangedRead / hundred,5:0.0} | {d.Pushed / hundred,5:0.0} {d.NewLine / hundred,5:0.0} | {d.Lifts / minutes,5:0.0} | {d.Moments / minutes,5:0.0} {(d.Quiet.Count == 0 ? 0 : d.Quiet[d.Quiet.Count / 2]),5:0.0} s");
    }

    private static Disturbed Count(List<Event> events, List<Moment> screen)
    {
        var d = new Disturbed { Seconds = events[^1].At, Words = events.Where(e => e.Line.IsFinal).Sum(e => Units(e.Line.Translation).Length) };
        var read = new Dictionary<long, double>();      // characters of each text that were read
        double last = 0;
        foreach (var (a, b) in screen.Zip(screen.Skip(1)))
        {
            double could = (b.At - a.At) * ReadingSpeed;
            foreach (var t in a.Texts)
            {
                double step = Math.Min(could, t.Full.Length - Math.Min(t.Full.Length, read.GetValueOrDefault(t.Id)));
                read[t.Id] = read.GetValueOrDefault(t.Id) + step;
                could -= step;
            }
            bool disturbed = false;
            foreach (var now in b.Texts)
            {
                if (a.Texts.Find(t => t.Id == now.Id) is not { Lines.Count: > 0 } before) continue;
                if (Below(b, now.Id) > Below(a, now.Id) + (now.Id == b.Live ? 99 : 0)) { d.Lifts++; disturbed = true; }
                // What scrolled away is not read any more.
                read[now.Id] = Math.Max(read.GetValueOrDefault(now.Id), before.Full.Length - before.Seen.Length);
                if (now.Full == before.Full && now.Lines.SequenceEqual(before.Lines)) continue;
                Word[] was = Placed(before), next = Placed(now);
                var same = Common(was, next);
                int gone = was.Length - same.Count;
                if (now.Full.Length < before.Full.Length && next.Length == 0) gone = was.Length;
                // Lines that scrolled away at the top were not taken back.
                int scrolled = same.Count > 0 && same[0].A > 0 && same[0].B == 0 && !now.Full.StartsWith(next[0].Text, StringComparison.Ordinal) ? same[0].A : 0;
                gone -= scrolled;
                if (gone > 0)
                {
                    d.Changed += gone;
                    d.Sizes[gone] = d.Sizes.GetValueOrDefault(gone) + 1;
                    int offset = before.Full.Length - before.Seen.Length;
                    var kept = same.Select(s => s.A).ToHashSet();
                    int at = offset;
                    for (int i = 0; i < was.Length; at += was[i++].Text.Length + 1)
                        if (!kept.Contains(i) && i >= scrolled && at < read.GetValueOrDefault(now.Id)) d.ChangedRead++;
                    disturbed = true;
                    if (show == "show") Console.WriteLine($"   {b.At,6:0.0} {string.Join(" / ", before.Lines)}\n       -> {string.Join(" / ", now.Lines)}");
                }
                // The second line became the first one, as a whole: one movement, not one for each word.
                bool rolled = same.Count > 0 && same.TrueForAll(s => was[s.A].Line == next[s.B].Line + 1 && Math.Abs(was[s.A].X - next[s.B].X) <= 2);
                if (rolled) { d.Lifts++; disturbed = true; }
                foreach (var (i, j) in rolled ? [] : same)
                    if (was[i].Line != next[j].Line) { d.NewLine++; disturbed = true; }
                    else if (Math.Abs(was[i].X - next[j].X) > 2) { d.Pushed++; disturbed = true; }
                int first = 0;
                while (first < Math.Min(before.Full.Length, now.Full.Length) && before.Full[first] == now.Full[first]) first++;
                read[now.Id] = Math.Min(read.GetValueOrDefault(now.Id), first);
            }
            if (!disturbed) continue;
            d.Moments++;
            if (last > 0) d.Quiet.Add(b.At - last);
            last = b.At;
        }
        return d;
    }

    private static string[] Units(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static Word[] Placed(Text t) => [.. t.Lines.SelectMany((line, n) =>
    {
        double x = 0;
        return Units(line).Select(w => { var word = new Word(w, n, x); x += (w.Sum(Letter) + 0.26) * FontSize; return word; }).ToArray();
    })];

    /// <summary>The longest row of words that both have in the same order. Case and punctuation do not count.</summary>
    private static List<(int A, int B)> Common(Word[] a, Word[] b)
    {
        var length = new int[a.Length + 1, b.Length + 1];
        for (int i = a.Length - 1; i >= 0; i--)
            for (int j = b.Length - 1; j >= 0; j--)
                length[i, j] = Bare(a[i]) == Bare(b[j]) ? length[i + 1, j + 1] + 1 : Math.Max(length[i + 1, j], length[i, j + 1]);
        var pairs = new List<(int, int)>();
        for (int i = 0, j = 0; i < a.Length && j < b.Length;)
            if (Bare(a[i]) == Bare(b[j])) pairs.Add((i++, j++));
            else if (length[i + 1, j] >= length[i, j + 1]) i++;
            else j++;
        return pairs;

        static string Bare(Word w) => w.Text.Trim('.', ',', '!', '?', ';', ':', '…', '"', '“', '”').Replace('’', '\'').ToLowerInvariant();
    }
}
