using System.Diagnostics;
using LiveSubs.Core;
using LiveSubs.Core.Pipeline;
using Xunit;

namespace LiveSubs.Tests.Pipeline;

public class SubtitlePipelineTests
{
    private static Task<string> Quick(TranslationRequest r, CancellationToken ct) => Task.FromResult(FakeTranslator.Of(r.Text));

    [Fact]
    public async Task Sentence_from_first_words_to_final()
    {
        await using var rig = new Rig(Quick);
        rig.Segmenter.Draft(1, "guten morgen zusammen heute");
        await Rig.Until(() => rig.Lines.Any(l => l.Translation == "GUTEN MORGEN"));
        rig.Segmenter.Final(1, "guten morgen zusammen heute.");
        rig.Segmenter.Finish();
        await rig.Run;
        var final = Assert.Single(rig.Finals);
        Assert.Equal(("guten morgen zusammen heute.", "GUTEN MORGEN ZUSAMMEN HEUTE."), (final.Original, final.Translation));
        Assert.Same(final, rig.Lines.Last());
        Assert.Single(rig.Threads);
        Assert.Empty(rig.Problems);
    }

    [Fact]
    public async Task Original_does_not_wait_for_a_slow_translator()
    {
        var release = new TaskCompletionSource<string>();
        await using var rig = new Rig((_, _) => release.Task);
        rig.Segmenter.Draft(1, "eins");
        rig.Segmenter.Draft(1, "eins zwei");
        rig.Segmenter.Final(1, "eins zwei drei.");
        rig.Segmenter.Draft(2, "vier");
        await Rig.Until(() => rig.Lines.Count == 4);
        Assert.Equal(["eins", "eins zwei", "eins zwei drei.", "vier"], rig.Lines.Select(l => l.Original));
        Assert.Empty(rig.Finals);
        release.SetResult("X");
        rig.Segmenter.Finish();
        await rig.Run;
        Assert.Equal([1L, 2L], rig.Finals.Select(l => l.SentenceId));
    }

    /// <summary>Random speech against a translator with random delays that sometimes fails or ignores its cancel.</summary>
    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)]
    public async Task Rules_hold_under_random_timing(int seed)
    {
        var random = new Random(seed);
        int Roll(int max) { lock (random) return random.Next(max); }
        await using var rig = new Rig(async (r, ct) =>
        {
            int kind = Roll(10);
            if (kind == 0) throw new IOException("server gone");
            await Task.Delay(Roll(25), kind < 5 ? ct : default);
            if (kind == 1) throw new IOException("server gone");
            return FakeTranslator.Of(r.Text);
        }, new PipelineOptions { From = "de", To = "en", DraftInterval = TimeSpan.FromMilliseconds(10) });

        const int sentences = 40;
        for (int id = 1; id <= sentences; id++)
        {
            string text = "satz" + id;
            for (int word = Roll(6); word > 0; word--)
            {
                rig.Segmenter.Draft(id, text += " w" + word);
                await Task.Delay(Roll(12));
            }
            rig.Segmenter.Final(id, text + (Roll(2) == 0 ? "." : ""));
            if (Roll(3) == 0) rig.Segmenter.Draft(id, "too late");
        }
        rig.Segmenter.Finish();
        await rig.Run;

        var lines = rig.Lines.ToList();
        Assert.Equal(Enumerable.Range(1, sentences).Select(i => (long)i), rig.Finals.Select(l => l.SentenceId));
        foreach (var sentence in lines.GroupBy(l => l.SentenceId))
        {
            Assert.True(sentence.Last().IsFinal);
            Assert.Equal(Enumerable.Range(1, sentence.Count()), sentence.Select(l => l.Revision));
            Assert.All(sentence, l => Assert.StartsWith("satz" + l.SentenceId, l.Original));
            Assert.All(sentence.Where(l => l.Translation != ""), l => Assert.StartsWith("SATZ" + l.SentenceId, l.Translation));
            Assert.StartsWith(sentence.Last().Translation, FakeTranslator.Of(sentence.Last().Original)); // whole, or a draft
        }
        Assert.Equal(1, rig.Translator.MostRunning);
        Assert.Single(rig.Threads);
        Assert.DoesNotContain(lines, l => l.Original.Contains("too late"));
    }

    [Fact]
    public async Task Broken_translator_keeps_every_original_and_complains_once()
    {
        await using var rig = new Rig((_, _) => throw new InvalidOperationException("broken"));
        for (int id = 1; id <= 5; id++) { rig.Segmenter.Draft(id, "text"); rig.Segmenter.Final(id, "text " + id); }
        rig.Segmenter.Finish();
        await rig.Run;
        Assert.Equal(Enumerable.Range(1, 5).Select(i => ("text " + i, "")), rig.Finals.Select(l => (l.Original, l.Translation)));
        Assert.Single(rig.Problems);
    }

    [Fact]
    public async Task Hanging_translator_is_given_up_after_its_time()
    {
        await using var rig = new Rig(async (r, _) => { if (r.Text == "a.") await Task.Delay(3000); return FakeTranslator.Of(r.Text); },
            new PipelineOptions { From = "de", To = "en", FinalTimeout = TimeSpan.FromMilliseconds(100) });
        rig.Segmenter.Final(1, "a.");
        rig.Segmenter.Final(2, "b.");
        await Rig.Until(() => rig.Finals.Count() == 2);
        Assert.Equal(["", "B."], rig.Finals.Select(l => l.Translation));
        Assert.Single(rig.Problems);
    }

    [Fact]
    public async Task Stop_delivers_the_last_final()
    {
        await using var rig = new Rig(async (r, ct) => { await Task.Delay(200, ct); return FakeTranslator.Of(r.Text); });
        rig.Segmenter.AtEnd = async ct => { await Task.Delay(500, ct); return FakeSegmenter.Update(1, 9, "ganz zum schluss.", true); };
        rig.Segmenter.Draft(1, "ganz zum");
        await Rig.Until(() => rig.Lines.Count > 0);
        var clock = Stopwatch.StartNew();
        rig.Stop.Cancel();
        await rig.Run;
        Assert.InRange(clock.ElapsedMilliseconds, 600, 1500);
        Assert.Equal("GANZ ZUM SCHLUSS.", Assert.Single(rig.Finals).Translation);
        Assert.Empty(rig.Problems);
    }

    [Fact]
    public async Task Stop_is_quick_even_when_everything_hangs()
    {
        await using var rig = new Rig(async (r, _) => { await Task.Delay(r.IsFinal ? 4000 : 0); return FakeTranslator.Of(r.Text); });
        rig.Source.IgnoresCancel = true;
        rig.Segmenter.AtEnd = async _ => { await Task.Delay(4000); return FakeSegmenter.Update(3, 9, "never", true); };
        rig.Segmenter.Final(1, "eins.");
        rig.Segmenter.Final(2, "zwei.");
        rig.Segmenter.Draft(3, "drei vier");
        await Rig.Until(() => rig.Lines.Count == 3);
        var clock = Stopwatch.StartNew();
        rig.Stop.Cancel();
        await rig.Run;
        Assert.InRange(clock.ElapsedMilliseconds, 1500, 2600);
        Assert.Equal(["eins.", "zwei.", "drei vier"], rig.Finals.Select(l => l.Original));
        int count = rig.Lines.Count;
        await rig.Pipeline.DisposeAsync(); // waits for the calls that cannot be cancelled
        Assert.True(rig.Segmenter.Ended);
        Assert.Equal(0, rig.Translator.Running);
        Assert.Equal(count, rig.Lines.Count);
    }

    [Fact]
    public async Task Stop_uses_the_last_draft_when_there_is_no_time_for_the_final()
    {
        await using var rig = new Rig(async (r, ct) => { if (r.IsFinal) await Task.Delay(-1, ct); return FakeTranslator.Of(r.Text); });
        rig.Segmenter.Draft(1, "eins zwei drei");
        await Rig.Until(() => rig.Lines.Any(l => l.Translation != ""));
        rig.Segmenter.Final(1, "eins zwei drei vier.");
        rig.Stop.Cancel();
        await rig.Run;
        Assert.Equal(("eins zwei drei vier.", "EINS ZWEI DREI"), rig.Finals.Select(l => (l.Original, l.Translation)).Single());
    }

    [Fact]
    public async Task Same_language_passes_the_text_through()
    {
        var s = new FakeSegmenter();
        await using var pipeline = new SubtitlePipeline(new FakeSource(), s, null, new PipelineOptions { From = "en", To = "EN" });
        var lines = new List<SubtitleLine>();
        pipeline.LineChanged += lines.Add;
        s.Draft(1, "hello");
        s.Final(1, "hello there.");
        s.Finish();
        await pipeline.RunAsync(default);
        Assert.Equal([("hello", false), ("hello there.", true)], lines.Select(l => (l.Translation, l.IsFinal)));
        Assert.Throws<ArgumentNullException>(() => new SubtitlePipeline(new FakeSource(), s, null, new PipelineOptions { To = "en" }));
    }

    [Fact]
    public async Task Failed_listening_delivers_the_rest_and_then_throws()
    {
        await using var rig = new Rig(Quick);
        rig.Segmenter.Final(1, "eins.");
        rig.Segmenter.Draft(2, "zwei");
        await Rig.Until(() => rig.Lines.Any(l => l.SentenceId == 2));
        rig.Segmenter.Finish(new IOException("model gone"));
        await Assert.ThrowsAsync<IOException>(() => rig.Run);
        Assert.Equal(["EINS.", "ZWEI"], rig.Finals.Select(l => l.Translation));
    }

    [Fact]
    public async Task Bad_handler_does_not_hurt_and_source_problems_are_passed_on()
    {
        await using var rig = new Rig(Quick, before: p => p.LineChanged += _ => throw new Exception("handler"));
        rig.Segmenter.Final(1, "eins.");
        await Rig.Until(() => rig.Finals.Any());
        rig.Source.Fault("No sound device.");
        await Rig.Until(() => rig.Problems.Contains("No sound device."));
        Assert.Single(rig.Threads);
    }

    [Fact]
    public async Task Runs_only_once_and_dispose_without_run_is_fine()
    {
        await using var unused = new SubtitlePipeline(new FakeSource(), new FakeSegmenter(), null, new PipelineOptions { From = "en", To = "en" });
        await using var rig = new Rig(Quick);
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Pipeline.RunAsync(default));
    }

    [Fact]
    public async Task Stop_before_start_ends_at_once()
    {
        var pipeline = new SubtitlePipeline(new FakeSource(), new FakeSegmenter(), new FakeTranslator(Quick), new PipelineOptions { To = "en" });
        await pipeline.RunAsync(new CancellationToken(true)).WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task Tells_how_long_the_translation_trouble_lasts()
    {
        var back = new List<string?>();
        await using var rig = new Rig((r, ct) => r.Text == "a." ? throw new IOException("server gone") : Quick(r, ct), before: p =>
        {
            p.TranslationIsBack += () => throw new Exception("handler");
            p.TranslationIsBack += () => back.Add(p.TranslationTrouble);
        });
        Assert.Null(rig.Pipeline.TranslationTrouble);
        rig.Segmenter.Final(1, "a.");
        await Rig.Until(() => rig.Finals.Any());
        Assert.Equal(Assert.Single(rig.Problems), rig.Pipeline.TranslationTrouble);
        rig.Segmenter.Final(2, "b.");
        await Rig.Until(() => rig.Finals.Count() == 2);
        Assert.Null(rig.Pipeline.TranslationTrouble);
        Assert.Null(Assert.Single(back));
    }
}
