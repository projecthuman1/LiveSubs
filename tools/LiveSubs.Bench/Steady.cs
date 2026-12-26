using LiveSubs.Core;
using LiveSubs.Core.Pipeline;

/// <summary>German sentences with a translation made by people, given to the translator word by word as if somebody was speaking. Compares
/// translating anew each time with going on from the words that are on screen: how many words are taken back, how good the end is.</summary>
static class Steady
{
    private const int WordsPerDraft = 2;    // about 0.8 s of speech

    private sealed class Score
    {
        public int Steps, Back, BackAtEnd, Words;
        public double Behind;
        public List<(string Said, string Meant)> Pairs = [];
    }

    /// <param name="only">Names of the ways to try, or none for all.</param>
    public static async Task Run(string folder, int from, int count, ITranslator translator, string[] only)
    {
        Dictionary<string, string> Read(string file) => File.ReadLines(Path.Combine(folder, file)).Select(l => l.Split('\t')).DistinctBy(p => p[0]).ToDictionary(p => p[0], p => p[2]);
        var (german, english) = (Read("de_dev.tsv"), Read("en_dev.tsv"));
        var pairs = german.Where(g => english.ContainsKey(g.Key)).Select(g => (g.Value, english[g.Key])).Skip(from).Take(count).ToList();
        Console.WriteLine($"{pairs.Count} sentences");
        var ways = new (string Name, Func<string, string, Task<(List<string> Shown, string End)>> Go)[]
        {
            ("anew, two agree (now)", (de, _) => Anew(translator, de)),
            ("hide 2, end 3", (de, _) => GoOn(translator, de, 2, 0, 3)),
            ("hide 2, end 6", (de, _) => GoOn(translator, de, 2, 0, 6)),
            ("hide 3, end 4", (de, _) => GoOn(translator, de, 3, 0, 4)),
            ("hide 3, 3 when two agree, end 3", (de, _) => GoOn(translator, de, 3, 3, 3)),
            ("hide 3, 3 when two agree, end 5", (de, _) => GoOn(translator, de, 3, 3, 5)),
            ("hide 3, 5 when two agree, end 5", (de, _) => GoOn(translator, de, 3, 5, 5)),
            ("hide 4, 3 when two agree, end 3", (de, _) => GoOn(translator, de, 4, 3, 3)),
            ("hide 2, 3 when two agree, end 3", (de, _) => GoOn(translator, de, 2, 3, 3)),
            ("hide 2, 5 when two agree, end 5", (de, _) => GoOn(translator, de, 2, 5, 5)),
        };
        if (only.Length > 0) ways = [.. ways.Where(w => only.Contains(w.Name))];
        foreach (var (name, go) in ways)
        {
            var score = new Score();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            foreach (var (de, en) in pairs)
            {
                var (shown, end) = await go(de, en);
                int n = de.Split(' ').Length, m = end.Split(' ').Length;
                for (int i = 0; i < shown.Count; i++)
                {
                    if (i > 0) score.Back += Gone(shown[i - 1], shown[i]);
                    // How much of the translation is missing, measured against its share of the sentence so far.
                    score.Behind += (double)m * Math.Min(n, (i + 1) * WordsPerDraft) / n - Words(shown[i]).Length;
                    score.Steps++;
                }
                if (shown.Count > 0) score.BackAtEnd += Gone(shown[^1], end);
                score.Words += m;
                score.Pairs.Add((end, en));
            }
            Console.WriteLine($"{name,-24} | taken back per 100 words: {100.0 * score.Back / score.Words,5:0.0} while growing, {100.0 * score.BackAtEnd / score.Words,5:0.0} at the end | behind {score.Behind / score.Steps,4:0.0} words | chrF {ChrF(score.Pairs):0.0}  BLEU {Bleu(score.Pairs):0.0} | {clock.Elapsed.TotalSeconds:0} s");
            File.WriteAllLines($"steady-{name.Replace(' ', '-').Replace(',', '_')}.txt", score.Pairs.Zip(pairs).Select(p => $"{p.Second.Item1}\n  {p.First.Said}\n  {p.First.Meant}"));
        }
    }

    private static async Task<(List<string>, string)> Anew(ITranslator t, string de)
    {
        var words = de.Split(' ');
        var shown = new List<string>();
        string before = "", screen = "";
        int beforeWords = 0, shownFor = 0;
        for (int n = WordsPerDraft; n < words.Length; n += WordsPerDraft)
        {
            string now = await t.TranslateAsync(new(string.Join(' ', words.Take(n)), "de", "en", false), default), newest = Hide(now, 2);
            string[] a = now.Split(' '), b = before.Split(' ');
            int agreed = a.Zip(b).TakeWhile(p => p.First == p.Second).Count();
            string agree = string.Join(' ', a.Take(agreed));
            string next = before == "" ? newest : !screen.StartsWith(agree, StringComparison.OrdinalIgnoreCase) ? (agree.Length < screen.Length && newest.Length > agree.Length ? newest : agree)
                : n - shownFor >= 3 && !screen.StartsWith(newest, StringComparison.OrdinalIgnoreCase) ? newest : screen;
            if (next != screen) shownFor = n;
            (before, beforeWords, screen) = (now, n, next);
            shown.Add(screen);
        }
        return (shown, await t.TranslateAsync(new(de, "de", "en", true), default));
    }

    /// <param name="open">So many of the words on screen may still change, once two drafts in a row have it so.</param>
    /// <param name="openAtEnd">The same for the finished sentence.</param>
    private static async Task<(List<string>, string)> GoOn(ITranslator t, string de, int hide, int open, int openAtEnd)
    {
        string before = "";
        var words = de.Split(' ');
        var shown = new List<string>();
        string screen = "";
        for (int n = WordsPerDraft; n < words.Length; n += WordsPerDraft)
        {
            string now = await t.TranslateAsync(new(string.Join(' ', words.Take(n)), "de", "en", false) { Keep = Kept(open) }, default), newest = Hide(now, hide);
            string agree = string.Join(' ', Words(now).Zip(Words(before)).TakeWhile(p => p.First == p.Second).Select(p => p.First));
            if (newest.StartsWith(screen, StringComparison.OrdinalIgnoreCase)) screen = newest;
            else if (!screen.StartsWith(agree, StringComparison.OrdinalIgnoreCase)) screen = Words(newest).Length > Words(agree).Length ? newest : agree;
            before = now;
            shown.Add(screen);
        }
        return (shown, await t.TranslateAsync(new(de, "de", "en", true) { Keep = Kept(openAtEnd) }, default));

        string Kept(int open) => string.Join(' ', Words(screen).SkipLast(open));
    }

    private static string Hide(string text, int words) => string.Join(' ', text.Split(' ').SkipLast(words)).TrimEnd('.', '…');
    private static string[] Words(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Words that were there and are not any more, or not in that order.</summary>
    private static int Gone(string before, string now)
    {
        string[] a = [.. Words(before).Select(Bare)], b = [.. Words(now).Select(Bare)];
        var length = new int[a.Length + 1, b.Length + 1];
        for (int i = a.Length - 1; i >= 0; i--) for (int j = b.Length - 1; j >= 0; j--) length[i, j] = a[i] == b[j] ? length[i + 1, j + 1] + 1 : Math.Max(length[i + 1, j], length[i, j + 1]);
        return a.Length - length[0, 0];
    }

    private static string Bare(string w) => w.Trim('.', ',', '!', '?', ';', ':', '"', '“', '”').Replace('’', '\'').ToLowerInvariant();

    /// <summary>How much two texts have in common, by pieces of 1-6 letters. The usual measure together with BLEU; 100 is the same.</summary>
    private static double ChrF(List<(string Said, string Meant)> pairs)
    {
        double precision = 0, recall = 0;
        for (int n = 1; n <= 6; n++)
        {
            long hit = 0, said = 0, meant = 0;
            foreach (var (s, m) in pairs) { var (h, a, b) = Overlap(Pieces(s.Replace(" ", ""), n), Pieces(m.Replace(" ", ""), n)); (hit, said, meant) = (hit + h, said + a, meant + b); }
            precision += hit / (double)Math.Max(1, said) / 6;
            recall += hit / (double)Math.Max(1, meant) / 6;
        }
        return 100 * 5 * precision * recall / (4 * precision + recall);

        static IEnumerable<string> Pieces(string t, int n) => Enumerable.Range(0, Math.Max(0, t.Length - n + 1)).Select(i => t.Substring(i, n));
    }

    private static double Bleu(List<(string Said, string Meant)> pairs)
    {
        double log = 0;
        long saidWords = 0, meantWords = 0;
        for (int n = 1; n <= 4; n++)
        {
            long hit = 0, said = 0;
            foreach (var (s, m) in pairs)
            {
                string[] a = [.. Words(s).Select(Bare)], b = [.. Words(m).Select(Bare)];
                var (h, x, _) = Overlap(Rows(a, n), Rows(b, n));
                (hit, said) = (hit + h, said + x);
                if (n == 1) (saidWords, meantWords) = (saidWords + a.Length, meantWords + b.Length);
            }
            log += Math.Log(Math.Max(hit, 0.5) / Math.Max(1, said)) / 4;
        }
        return 100 * Math.Exp(log + Math.Min(0, 1 - meantWords / (double)saidWords));

        static IEnumerable<string> Rows(string[] w, int n) => Enumerable.Range(0, Math.Max(0, w.Length - n + 1)).Select(i => string.Join(' ', w.Skip(i).Take(n)));
    }

    private static (int Hit, int A, int B) Overlap(IEnumerable<string> a, IEnumerable<string> b)
    {
        var left = b.CountBy(x => x).ToDictionary();
        int all = left.Values.Sum(), hit = 0, n = 0;
        foreach (var x in a) { n++; if (left.TryGetValue(x, out int c) && c > 0) { left[x] = c - 1; hit++; } }
        return (hit, n, all);
    }
}
