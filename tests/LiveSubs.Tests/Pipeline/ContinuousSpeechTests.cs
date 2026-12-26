using LiveSubs.Core;
using LiveSubs.Core.Pipeline;
using Xunit;
using Xunit.Abstractions;

namespace LiveSubs.Tests.Pipeline;

/// <summary>Someone talks fast without a pause; the real planner and presenter run on a clock of their own.</summary>
public class ContinuousSpeechTests(ITestOutputHelper output)
{
    private const double Step = 0.05, WordsPerSecond = 3.2;

    private sealed record Spoken(double End, string[] Words)
    {
        public string Original(int words) => string.Join(' ', Words.Take(words));
        public string Translation => Original(Words.Length).ToUpperInvariant();
        public double ReadingTime => Math.Min(84, Translation.Length) / 20.0;
    }

    /// <summary>Sentence is the live one, 0 while there is none. Texts holds every translation on screen, the live one last. Behind
    /// counts nothing while the screen is empty.</summary>
    private sealed record Moment(double At, int Sentence, IReadOnlyList<(int Sentence, string Translation)> Texts, int Behind);

    /// <param name="answer">Given the time now: seconds from the end of a sentence to its final translation, or null when translating fails.</param>
    /// <param name="pace">Seconds between drafts.</param>
    /// <returns>Also how long each sentence waited from its first translation until that was on screen; null when it never was.</returns>
    private static (List<Spoken> Spoken, List<Moment> Screen, List<double?> Waits) Play(int seed, double seconds, bool showOriginal, Func<Random, double, double?> answer, int room, bool stall, double pace)
    {
        var random = new Random(seed);
        var spoken = new List<Spoken>();
        var captions = new List<(double At, CaptionUpdate Update)>();
        for (double start = 0; start < seconds; start = spoken[^1].End + 0.3 * random.NextDouble())
        {
            int id = spoken.Count + 1;
            var words = Enumerable.Range(1, random.Next(3, 21)).Select(w => $"s{id}w{w}" + new string('x', random.Next(4))).ToArray();
            var s = new Spoken(start + words.Length / WordsPerSecond, words);
            spoken.Add(s);
            double end = s.End + 0.8 + 0.7 * random.NextDouble();
            for (double at = start + 1.5; at < end; at += pace)
                captions.Add((at, FakeSegmenter.Update(id, 1, s.Original((int)((at - start - 0.4) * WordsPerSecond)), false)));
            captions.Add((end, FakeSegmenter.Update(id, 1, s.Original(words.Length), true)));
        }

        double now = 0, doneAt = 0;
        var presenter = new SubtitlePresenter(new PresenterOptions { ShowOriginal = showOriginal, EarlierLines = room }, () => TimeSpan.FromSeconds(now));
        int newest = 0; // sentence that could be on screen
        var translated = new Dictionary<int, double>();
        var planner = new TranslationPlanner(new PipelineOptions { From = "de", To = "en" }, line =>
        {
            presenter.Push(line);
            if (line.Translation.Length > 0) translated.TryAdd((int)line.SentenceId, now);
            if (showOriginal || line.Translation.Length > 0) newest = Math.Max(newest, (int)line.SentenceId);
        }, _ => { });
        TranslationPlanner.Job? job = null;
        string? translation = null;
        var screen = new List<Moment>();
        var waiting = new Queue<(double At, CaptionUpdate Update)>(captions.OrderBy(c => c.At));
        for (; now < seconds + 30; now += Step)
        {
            while (waiting.TryPeek(out var c) && c.At <= now) planner.Caption(waiting.Dequeue().Update);
            if (job is not null && (now >= doneAt || planner.RunningIsUseless))
            {
                planner.Done(job, planner.RunningIsUseless ? null : translation, broken: false);
                job = null;
            }
            if (job is null && (job = planner.Next(TimeSpan.FromSeconds(now), out _)) is not null)
            {
                translation = job.Request.Text.ToUpperInvariant();
                doneAt = now + 0.25 + 0.2 * random.NextDouble();
                double end = spoken[(int)job.Sentence.Id - 1].End;
                if (answer(random, now) is not { } after) (translation, doneAt) = (null, now + (job.Request.IsFinal ? 15 : 5));
                else if (job.Request.IsFinal) doneAt = Math.Max(doneAt, end + after);
                if (stall && now is > 60 and < 72) doneAt = 72;     // it answers, but only then
            }
            var frame = presenter.Tick();
            // Too many new words at once come in parts; the later ones have ids below zero.
            static int Sentence(long id) => (int)(id < 0 ? -id / 1000 : id);
            int shown = Sentence(frame.Id);
            var texts = frame.Earlier.Append(new EarlierSentence(frame.Id, frame.Translation)).Where(e => e.Text != "").Select(e => (Sentence(e.Id), e.Text)).ToList();
            screen.Add(new Moment(now, shown, texts, shown == 0 ? 0 : newest - shown));
        }
        var waits = spoken.Select((_, i) => screen.Find(m => m.Texts.Any(t => t.Sentence == i + 1))?.At - (translated.TryGetValue(i + 1, out double at) ? at : null)).ToList();
        return (spoken, screen, waits);
    }

    private static double? Usual(Random r, double now) => r.Next(10) == 0 ? 6 : 2 + 2 * r.NextDouble();

    private sealed record Run(int Sentence, double Seconds);

    /// <summary>One entry each time another sentence becomes the live one; sentence 0 is an empty screen.</summary>
    private static List<Run> Runs(IReadOnlyList<Moment> screen)
    {
        var runs = new List<Run>();
        for (int i = 0, end; i < screen.Count; i = end)
        {
            for (end = i; end < screen.Count && screen[end].Sentence == screen[i].Sentence; end++) { }
            runs.Add(new Run(screen[i].Sentence, (end - i) * Step));
        }
        return runs;
    }

    private static double Share(IEnumerable<Moment> screen, Func<Moment, bool> condition) => screen.Average(m => condition(m) ? 1.0 : 0);

    private void Check(int seed, bool showOriginal, Func<Random, double, double?> answer, bool outage = false, int room = 2, bool stall = false, double pace = 0.7)
    {
        var (spoken, all, waits) = Play(seed, 600, showOriginal, answer, room, stall, pace);
        var screen = all.SkipWhile(m => m.Sentence == 0).ToList();
        var runs = Runs(screen);
        var talk = screen.Where(m => m.At < 600).ToList();
        // Live or above it: how long each translation could be read, and whether all of it came.
        var times = spoken.Select((_, i) => screen.Count(m => m.Texts.Any(t => t.Sentence == i + 1)) * Step).ToList();
        int complete = spoken.Where((s, i) => s.Translation.Split(' ')
            .Except(screen.SelectMany(m => m.Texts).Where(t => t.Sentence == i + 1).Distinct().SelectMany(t => t.Translation.Split(' '))).Count() == 0).Count();
        output.WriteLine($"behind by 0: {Share(talk, m => m.Behind == 0):P1}, 1: {Share(talk, m => m.Behind == 1):P1}, 2: {Share(talk, m => m.Behind == 2):P1}, "
            + $"more: {Share(talk, m => m.Behind > 2):P1}, most: {talk.Max(m => m.Behind)}; empty {runs.Count(r => r.Sentence == 0) - 1}; "
            + $"longest wait {waits.Max():0.0} s; complete {complete} of {spoken.Count}; live at least {runs.SkipLast(1).Min(r => r.Seconds):0.00} s; "
            + $"hurried {spoken.Where((s, i) => times[i] < s.ReadingTime - 0.1).Count()}, worst {times.Select((t, i) => t / spoken[i].ReadingTime).Min():P0}");

        // Every sentence is live once, in order. The screen is empty only at the end, or when there is nothing to show for long.
        Assert.Equal(Enumerable.Range(1, spoken.Count), Runs(screen.Where(m => m.Sentence != 0).ToList()).Select(r => r.Sentence));
        Assert.InRange(runs.SkipLast(1).Count(r => r.Sentence == 0), 0, stall && !showOriginal ? 1 : 0);
        Assert.True(runs.SkipLast(1).Min(r => r.Seconds) > 0.25);
        // The others stand above it in order, in two lines at most.
        Assert.All(screen, m => Assert.Equal(m.Texts.Select(t => t.Sentence).Order(), m.Texts.Select(t => t.Sentence)));
        Assert.All(screen, m => Assert.True(m.Texts.Where(t => t.Sentence != m.Sentence).Sum(t => t.Translation.Length > 42 ? 2 : 1) <= 2));
        // A translation stays once it is there: it never goes and comes back, unless the screen was empty.
        for (int i = 1; i <= spoken.Count; i++)
        {
            var there = screen.Where(m => m.Texts.Count > 0).Select(m => m.Texts.Any(t => t.Sentence == i)).ToList();
            Assert.True(there.Zip(there.Skip(1)).Count(p => !p.First && p.Second) <= 1);
        }
        // With few drafts long texts come at once, and reading them takes its time.
        bool fewDrafts = pace > 1;
        Assert.True(talk.Max(m => m.Behind) <= (fewDrafts ? 4 : 3));
        Assert.True(Share(talk, m => m.Behind > 1) < (fewDrafts ? 0.32 : room > 0 ? 0.04 : 0.2));
        // Waits do not add up, also after the translator was stuck: three seconds, and a moment for the parts of a long live one.
        Assert.True(waits.Max() <= (fewDrafts ? 4.05 : 3.55));
        if (outage) return;
        // No word is lost, except of finals that came much too late.
        Assert.InRange(complete, spoken.Count - (stall && showOriginal ? 3 : fewDrafts ? 1 : 0), spoken.Count);
        if (room == 0 || stall || fewDrafts) return;
        // This is more than anybody can read at 20 characters a second, so once in a while the three seconds cut a sentence short.
        var share = spoken.Select((s, i) => times[i] / s.ReadingTime).ToList();
        Assert.True(share.Min() > 0.85 && share.Count(t => t < 0.95) <= 1);
    }

    [Theory]
    [InlineData(1, true)] [InlineData(1, false)] [InlineData(2, true)] [InlineData(2, false)] [InlineData(3, true)] [InlineData(3, false)]
    [InlineData(4, true)] [InlineData(5, true)] [InlineData(6, true)]
    public void Ten_minutes(int seed, bool showOriginal) => Check(seed, showOriginal, Usual);

    [Theory]
    [InlineData(1, true)] [InlineData(1, false)] [InlineData(2, true)] [InlineData(2, false)] [InlineData(3, true)] [InlineData(3, false)]
    public void Ten_minutes_without_room_above(int seed, bool showOriginal) => Check(seed, showOriginal, Usual, room: 0);

    [Theory]
    [InlineData(1, true, 2)] [InlineData(1, false, 2)] [InlineData(1, true, 0)] [InlineData(1, false, 0)] [InlineData(2, true, 2)] [InlineData(2, false, 0)]
    public void Ten_minutes_with_few_drafts(int seed, bool showOriginal, int room) => Check(seed, showOriginal, Usual, room: room, pace: 4);

    [Theory]
    [InlineData(1, true, 2)] [InlineData(1, false, 2)] [InlineData(2, true, 2)] [InlineData(2, false, 2)]
    [InlineData(1, true, 0)] [InlineData(1, false, 0)] [InlineData(2, true, 0)] [InlineData(2, false, 0)]
    public void Twelve_seconds_without_an_answer(int seed, bool showOriginal, int room) =>
        Check(seed, showOriginal, Usual, room: room, stall: true);

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public void Two_minutes_without_an_answer_from_the_translator(int seed) =>
        Check(seed, true, (r, now) => now is > 60 and < 180 ? null : Usual(r, now), outage: true);
}
