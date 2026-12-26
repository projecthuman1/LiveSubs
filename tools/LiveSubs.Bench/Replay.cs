using LiveSubs.Core;
using LiveSubs.Core.Pipeline;

/// <summary>Shows recorded lines on a pretended screen and measures what a reader gets of them, old presenter against new.</summary>
static partial class Replay
{
    private static string? show;
    private const double Tick = 0.1, FontSize = 48.6, Width = 0.59 * 1920;      // a screen of 1920 x 1080
    private static readonly double[] Speeds = [20, 15];

    /// <summary>One sentence on screen; Seen is what fits of its text.</summary>
    private sealed record Text(long Id, string Full, IReadOnlyList<string> Lines)
    {
        /// <summary>A part of a long sentence has an id below zero.</summary>
        public long Sentence => Id < 0 ? -Id / 1000 : Id;
        public string Seen { get; } = string.Join(' ', Lines);
    }
    /// <summary>Texts from top to bottom, the live one last.</summary>
    private sealed record Moment(double At, List<Text> Texts, long Live, string Original);

    /// <param name="args">Files from "trace"; "show:talk:new" also prints everything that was on screen in that run.</param>
    public static void Run(string[] args)
    {
        show = args.FirstOrDefault(a => a.StartsWith("show:"));
        var traces = args.Where(a => a != show).Select(f => (Path.GetFileNameWithoutExtension(f), Traces.Read(f))).ToList();
        for (int seed = 1; seed <= 5; seed++) traces.Add(($"quick{seed}", QuickDialogue(seed)));
        for (int seed = 1; seed <= 5; seed++) traces.Add(($"stall{seed}", Stall(QuickDialogue(seed))));
        foreach (var original in new[] { true, false })
        {
            Console.WriteLine($"\noriginal {(original ? "on" : "off")}");
            Console.WriteLine("                   | too short for 20/s  | final too short 20/s 15/s | words lost | live text later: mean  max | moved up (most) down | most lines | earlier shown");
            foreach (var (name, events) in traces)
            {
                Report(name, "old", events, Old(events, original));
                Report(name, "new", events, New(events, original, 2));
                Report(name, "top", events, New(events, original, 0));
            }
        }
        foreach (var (name, events) in traces.Where(t => t.Item2.Count > 0)) Long(name, events, New(events, true, 2));
        foreach (var (name, events) in traces.Where(t => t.Item1.StartsWith("quick"))) Describe(name, events);
    }

    // ---------- The two presenters ----------

    private static List<Moment> New(List<Event> events, bool original, int room)
    {
        double now = 0;
        var options = new PresenterOptions { ShowOriginal = original, EarlierLines = room, Break = (t, before) => Lines(t, 99, before) };
        var presenter = new SubtitlePresenter(options, () => TimeSpan.FromSeconds(now));
        var drawn = new Dictionary<long, IReadOnlyList<string>>();
        return Play(events, t => now = t, presenter.Push, () =>
        {
            var f = presenter.Tick();
            var texts = f.Earlier.Select(e => Draw(e.Id, e.Text, false, drawn)).ToList();
            if (f.Visible && f.Id != 0) texts.Add(Draw(f.Id, f.Translation, f.Growing, drawn));
            return new Moment(now, texts, f.Visible ? f.Id : 0, f.Original);
        });
    }

    private static List<Moment> Old(List<Event> events, bool original)
    {
        double now = 0;
        var presenter = new OldPresenter(new OldOptions { ShowOriginal = original }, () => TimeSpan.FromSeconds(now));
        var drawn = new Dictionary<long, IReadOnlyList<string>>();
        var lines = new List<SubtitleLine>();
        return Play(events, t => now = t, l => { lines.Add(l); presenter.Push(l); }, () =>
        {
            var f = presenter.Tick();
            if (!f.Visible) return new Moment(now, [], 0, "");
            long id = lines.Last(l => l.Translation == f.Translation && (f.Original == "" || l.Original == f.Original)).SentenceId;
            return new Moment(now, [Draw(id, f.Translation, f.Growing, drawn)], id, f.Original);
        });
    }

    /// <summary>Like the app: a look every tenth of a second and one for every line that arrives.</summary>
    private static List<Moment> Play(List<Event> events, Action<double> setTime, Action<SubtitleLine> push, Func<Moment> look)
    {
        var moments = new List<Moment>();
        int next = 0;
        double end = events.Count == 0 ? 0 : events[^1].At + 12;
        for (double tick = 0; tick < end; tick += Tick)
        {
            for (; next < events.Count && events[next].At <= tick; next++)
            {
                setTime(events[next].At);
                push(events[next].Line);
                moments.Add(look());
            }
            setTime(tick);
            moments.Add(look());
        }
        return moments;
    }

    /// <summary>The same rules as in SubtitleView.</summary>
    private static Text Draw(long id, string text, bool growing, Dictionary<long, IReadOnlyList<string>> drawn)
    {
        var lines = text == "" ? [] : Lines(text, 2, drawn.GetValueOrDefault(id) ?? []);
        if (!growing && lines.Count > 0 && !text.StartsWith(lines[0], StringComparison.Ordinal) && Lines(text, 99, []).Count <= 2) lines = Lines(text, 2, []);
        return new(id, text, drawn[id] = lines);
    }

    private static IReadOnlyList<string> Lines(string text, int most, IReadOnlyList<string> drawn) =>
        LineBreaker.Break(text, t => t.Sum(Letter) * FontSize, Width, most, drawn);

    /// <summary>About as wide as in Segoe UI.</summary>
    private static double Letter(char c) => c switch
    {
        ' ' or 'i' or 'l' or 'j' or '.' or ',' or '\'' or '’' or ':' or ';' or 'I' or '!' => 0.26,
        'f' or 't' or 'r' or '-' => 0.36,
        'm' or 'w' or 'M' or 'W' or '—' => 0.85,
        _ => char.IsUpper(c) ? 0.65 : 0.54
    };

    // ---------- Measuring ----------

    private static void Report(string name, string which, List<Event> events, List<Moment> screen)
    {
        var finals = events.Where(e => e.Line.IsFinal && e.Line.Translation != "").ToList();
        int n = Math.Max(1, finals.Count);
        // Too short: a reader who follows along at this speed does not reach the end.
        var missed = Speeds.Select(v => { var reader = Read(screen, v); return finals.Count(f => !IsRead(f.Line, reader)); }).ToArray();
        // The same without credit for the draft: the finished wording alone, from its first moment on.
        var strict = Speeds.Select(v => finals.Count(f => !Stood(f.Line, screen, v))).ToArray();
        int lost = finals.Count(f => NeverSeen(f.Line, screen) > 0);

        if (show == $"show:{name}:{which}") Show(finals, screen);

        var late = new List<double>();
        foreach (var f in finals)
        {
            double could = events.First(e => e.Line.SentenceId == f.Line.SentenceId && e.Line.Translation != "").At;
            if (screen.Find(m => m.Texts.Exists(t => t.Sentence == f.Line.SentenceId && t.Full != "")) is { } first) late.Add(first.At - could);
        }

        int up = 0, down = 0, highest = 0;
        var ups = new Dictionary<long, int>();
        foreach (var (a, b) in screen.Zip(screen.Skip(1)))
            foreach (var t in b.Texts.Where(t => t.Id != b.Live || a.Live != b.Live))
            {
                if (!a.Texts.Exists(x => x.Id == t.Id)) continue;
                double before = Below(a, t.Id), after = Below(b, t.Id);
                if (after > before) { up++; ups[t.Id] = ups.GetValueOrDefault(t.Id) + 1; }
                if (after < before) down++;
            }
        foreach (var m in screen) highest = Math.Max(highest, m.Texts.Sum(t => t.Lines.Count) + (m.Original == "" ? 0 : 1));
        double earlier = screen.Count == 0 ? 0 : screen.Count(m => m.Texts.Exists(t => t.Id != m.Live)) / (double)Math.Max(1, screen.Count(m => m.Texts.Count > 0));
        Console.WriteLine($"{name,-8} {finals.Count,3} {which,3}    | {missed[0],3} ({100 * missed[0] / n,3}%) {missed[1],3}/15s | {strict[0],3} ({100 * strict[0] / n,3}%) {strict[1],3} ({100 * strict[1] / n,3}%)   "
            + $"| {lost,3}        | {late.DefaultIfEmpty().Average(),5:0.00} s {late.DefaultIfEmpty().Max(),5:0.0} s            | {up,3} ({ups.Values.DefaultIfEmpty().Max()}) {down,3}            | {highest}          | {earlier:P0}");
    }

    private static void Show(List<Event> finals, List<Moment> screen)
    {
        string before = "";
        foreach (var m in screen)
        {
            string now = string.Join(" / ", m.Texts.Select(t => (t.Id == m.Live ? "*" : "") + t.Id + ":" + t.Seen)) + (m.Original == "" ? "" : " (o)");
            if (now != before) Console.WriteLine($"   {m.At,6:0.00} {now}");
            before = now;
        }
        var reader = Read(screen, 20);
        foreach (var f in finals.Select(f => f.Line)) Console.WriteLine($"{f.SentenceId}{(IsRead(f, reader) ? "" : " too short")}: {f.Translation}");
    }

    /// <summary>Lines under a text. The live one and the original have a fixed place, whether they need it or not.</summary>
    private static double Below(Moment m, long id) => id == m.Live ? 0
        : m.Texts.SkipWhile(t => t.Id != id).Skip(1).Where(t => t.Id != m.Live).Sum(t => (double)Math.Max(1, t.Lines.Count)) + 2.72;

    /// <summary>What the reader got of one text. Scrolled: characters that went off at the top before they were reached.</summary>
    private sealed class Got
    {
        public required Text Text;
        public double Read, Scrolled;
    }

    /// <summary>One pair of eyes: the oldest sentence on screen is read to its end before the next. Words that change are read again.</summary>
    private static Dictionary<long, Got> Read(List<Moment> screen, double speed)
    {
        var got = new Dictionary<long, Got>();
        foreach (var (before, now) in screen.Prepend(new Moment(0, [], 0, "")).Zip(screen))
        {
            double could = (now.At - before.At) * speed;
            foreach (var text in before.Texts)
            {
                var g = got[text.Id];
                double step = Math.Min(could, text.Full.Length - g.Read);
                (g.Read, could) = (g.Read + step, could - step);
            }
            foreach (var text in now.Texts)
            {
                if (!got.TryGetValue(text.Id, out var g)) got[text.Id] = g = new Got { Text = text };
                if (text.Full != g.Text.Full)
                {
                    int same = text.Full.AsSpan().CommonPrefixLength(g.Text.Full);
                    if (same < g.Text.Full.Length && same < text.Full.Length) while (same > 0 && text.Full[same - 1] != ' ') same--;
                    g.Read = Math.Min(g.Read, same);
                }
                g.Text = text;
                int hidden = text.Full.Length - text.Seen.Length;
                if (g.Read < hidden) (g.Scrolled, g.Read) = (g.Scrolled + hidden - g.Read, hidden);
            }
        }
        return got;
    }

    private static bool IsRead(SubtitleLine final, Dictionary<long, Got> reader)
    {
        var parts = reader.Values.Where(g => g.Text.Sentence == final.SentenceId).OrderByDescending(g => g.Text.Id).ToList();
        return string.Join(' ', parts.Select(p => p.Text.Full)) == final.Translation && parts.TrueForAll(p => p.Read >= p.Text.Full.Length - 1);
    }

    private static bool Stood(SubtitleLine final, List<Moment> screen, double speed)
    {
        var last = screen.SelectMany(m => m.Texts).Where(t => t.Sentence == final.SentenceId).GroupBy(t => t.Id).Select(g => g.Last()).OrderByDescending(t => t.Id).ToList();
        return string.Join(' ', last.Select(t => t.Full)) == final.Translation
            && last.TrueForAll(t => Seconds(t) >= Lines(t.Full, 2, []).Sum(l => l.Length) / speed - 0.05);

        double Seconds(Text text)
        {
            double from = -1, best = 0;
            foreach (var m in screen)
            {
                bool there = m.Texts.Exists(t => t.Id == text.Id && t.Full == text.Full);
                if (there && from < 0) from = m.At;
                if (from >= 0) best = Math.Max(best, m.At - from);
                if (!there) from = -1;
            }
            return best;
        }
    }

    /// <summary>Words of the finished translation that were never on screen, in no version of it.</summary>
    private static int NeverSeen(SubtitleLine final, List<Moment> screen)
    {
        var seen = screen.SelectMany(m => m.Texts).Where(t => t.Sentence == final.SentenceId).SelectMany(t => Words(t.Seen)).ToHashSet();
        return Words(final.Translation).Count(w => !seen.Contains(w));
        static IEnumerable<string> Words(string t) => t.ToLowerInvariant().Split([' ', '—', ',', '.', ';', '?', '!', ':'], StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Sentences of more than two lines: how much of the start went away before it was read.</summary>
    private static void Long(string name, List<Event> events, List<Moment> screen)
    {
        var reader = Read(screen, 20);
        foreach (var f in events.Where(e => e.Line.IsFinal).Select(e => e.Line))
        {
            int lines = Lines(f.Translation, 99, []).Count;
            if (lines <= 2) continue;
            var parts = reader.Values.Where(g => g.Text.Sentence == f.SentenceId).ToList();
            Console.WriteLine($"{name}: {lines} lines, {f.Translation.Length} characters, in {parts.Count} parts, scrolled away unread {parts.Sum(p => p.Scrolled):0}, words never seen: {NeverSeen(f, screen)}");
        }
    }

    // ---------- Quick dialogue ----------

    /// <summary>The translator gives no answer for 12 seconds, then all of them quickly.</summary>
    private static List<Event> Stall(List<Event> events)
    {
        const double from = 60, to = 72;
        double free = to;
        var known = new Dictionary<long, string>();
        var changed = new List<Event>();
        foreach (var e in events)
        {
            if (e.At < from) known[e.Line.SentenceId] = e.Line.Translation;
            if (e.At < from) changed.Add(e);
            else if (e.Line.IsFinal) changed.Add(e with { At = free = Math.Max(e.At, free + 0.3) });
            else changed.Add(e.At < free + 0.3 ? e with { Line = e.Line with { Translation = known.GetValueOrDefault(e.Line.SentenceId, "") } } : e);
        }
        return changed.OrderBy(e => e.At).ToList();
    }

    /// <summary>Made up, like a film with quick dialogue: 82 sentences in 204 s, 2.1 s and 36 characters each, 52 of them with
    /// less than half a second before the next, finals 1-3.5 s after the end.</summary>
    private static List<Event> QuickDialogue(int seed)
    {
        const int count = 82;
        var random = new Random(seed);
        double Between(double a, double b) => a + (b - a) * random.NextDouble();
        var quick = Enumerable.Range(0, count).Select(i => i < 52).OrderBy(_ => random.Next()).ToArray();
        var lengths = Enumerable.Range(0, count).Select(_ => Math.Exp(Between(-1, 1) + Between(-1, 1) * 0.6)).ToArray();
        double scale = 2.1 * count / lengths.Sum();

        var events = new List<Event>();
        double start = 0.5, finalBefore = 0;
        for (int id = 1; id <= count; id++)
        {
            double end = start + Math.Max(0.4, lengths[id - 1] * scale);
            int size = Math.Max(3, (int)((end - start) * 17 * Between(0.8, 1.2)));
            var words = new List<string>();
            while (words.Sum(w => w.Length + 1) < size) words.Add(Word());
            words[^1] += ".";
            double final = Math.Max(finalBefore + 0.05, end + Between(1, 3.5));
            int revision = 0;
            void Send(double at, string original, string translation, bool isFinal) => events.Add(new Event(at,
                new SubtitleLine(id, ++revision, original, translation, isFinal, TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end))));

            string draft = "";
            for (double at = Math.Max(start + 1.1, finalBefore); at < final - 0.4; at += Between(0.55, 0.9))
            {
                int heard = (int)Math.Min(words.Count, words.Count * (at - start - 0.4) / (end - start));
                if (heard < 1) continue;
                string original = "o" + string.Join(' ', words.Take(heard));
                Send(at, original, draft, false);
                if (heard <= 2 || at + 0.15 < finalBefore + 0.05) continue;
                draft = string.Join(' ', words.Take(heard - 2));
                Send(at + 0.15, original, draft, false);
            }
            // As in the pipeline: the finished original goes out first, its translation a moment later.
            if (revision == 0) Send(Math.Max(finalBefore, final - 0.2), "o" + string.Join(' ', words), "", false);
            // The last words often change the ones before.
            if (random.NextDouble() < 0.5) for (int i = random.Next(words.Count); i < words.Count - 1; i++) words[i] = Word();
            string text = string.Join(' ', words);
            Send(final, "o" + text, text, true);
            finalBefore = final;
            start = end + (quick[id - 1] ? Between(0.05, 0.45) : Between(0.5, 1.0));
        }
        return events.OrderBy(e => e.At).ToList();

        string Word() => new((char)('a' + random.Next(26)), random.Next(1, 9));
    }

    private static void Describe(string name, List<Event> events)
    {
        var finals = events.Where(e => e.Line.IsFinal).ToList();
        int quick = finals.Zip(finals.Skip(1)).Count(p => p.Second.Line.Start - p.First.Line.End < TimeSpan.FromSeconds(0.5));
        int crowded = finals.Zip(finals.Skip(1)).Count(p => p.Second.At - p.First.At < p.First.Line.Translation.Length / 20.0);
        Console.WriteLine($"{name}: {finals.Count} sentences in {finals[^1].Line.End.TotalSeconds:0} s, {finals.Average(f => (f.Line.End - f.Line.Start).TotalSeconds):0.0} s and "
            + $"{finals.Average(f => f.Line.Translation.Length):0} characters each, {quick} quickly followed, {crowded} finals come before the last could be read");
    }
}
