using System.Diagnostics;
using LiveSubs.Core;
using LiveSubs.Engines.Speech;
using Xunit;
using Xunit.Abstractions;
using static LiveSubs.Tests.Speech.SpeechTestData;

namespace LiveSubs.Tests.Speech;

[Collection("Models")]
public class WhisperEngineTests(ITestOutputHelper log)
{
    [ModelFact(nameof(WhisperFile), nameof(Parakeet), nameof(Fleurs))]
    public async Task Writes_down_German_with_good_word_times()
    {
        await using var engine = new WhisperEngine(WhisperFile);
        await using var other = new ParakeetEngine(Parakeet);
        var watch = Stopwatch.StartNew();
        await engine.LoadAsync(default);
        log.WriteLine($"load {watch.ElapsedMilliseconds} ms, graphics card {engine.UsesGpu}");
        await other.LoadAsync(default);
        Assert.Equal(global::Whisper.net.WhisperFactory.GetSupportedLanguages().Order(), engine.Languages.Order());

        int errors = 0, total = 0;
        var times = new List<double>();
        List<double> starts = [], ends = [];
        var at = TimeSpan.FromSeconds(50);
        foreach (var (samples, text) in Clips(60).Where((_, i) => i % 6 == 0))
        {
            watch.Restart();
            var words = await engine.DecodeAsync(samples, at, "de", default);
            times.Add(watch.Elapsed.TotalMilliseconds);
            errors += Errors(Normalize(text), Normalize(string.Join(" ", words.Select(w => w.Text))));
            total += Normalize(text).Length;
            var reference = await other.DecodeAsync(samples, at, null, default);
            if (reference.Count != words.Count) continue;
            starts.AddRange(words.Zip(reference, (a, b) => (a.Start - b.Start).TotalSeconds));
            ends.AddRange(words.Zip(reference, (a, b) => (a.End - b.End).TotalSeconds));
        }
        string Spread(List<double> d) => $"{d.Order().ElementAt(d.Count / 20):0.00} / {d.Order().ElementAt(d.Count / 2):0.00} / {d.Order().ElementAt(d.Count * 19 / 20):0.00}";
        log.WriteLine($"WER {100.0 * errors / total:0.0} % over {total} words, decode {string.Join(" ", times.Select(t => t.ToString("0")))} ms");
        log.WriteLine($"compared with Parakeet, 5/50/95 %: start {Spread(starts)} s, end {Spread(ends)} s, {starts.Count} words");
        Assert.True(errors < 0.09 * total);
        Assert.True(starts.Count(d => Math.Abs(d) < 0.5) > 0.9 * starts.Count);
    }

    [ModelFact(nameof(WhisperFile), nameof(Fleurs))]
    public async Task Stays_quiet_for_noise_and_survives_cancel_and_dispose()
    {
        var engine = new WhisperEngine(WhisperFile);
        await engine.LoadAsync(default);
        foreach (string? lang in new[] { "de", "ja", null })
            foreach (var sound in new[] { new float[80000], Noise(80000, 0.02f), Noise(80000, 0.3f), new float[100] })
            {
                var watch = Stopwatch.StartNew();
                Assert.Empty(await engine.DecodeAsync(sound, default, lang, default));
                log.WriteLine($"{lang ?? "any"}: {watch.ElapsedMilliseconds} ms");
            }

        var clip = Clips(1).First().Samples;
        using var cancel = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.DecodeAsync(clip, default, "de", cancel.Token));
        var running = engine.DecodeAsync(clip, default, null, default);     // finds German by itself
        await engine.DisposeAsync();
        Assert.Contains(await running, w => w.Text == "Biosphäre");
        await Assert.ThrowsAsync<ObjectDisposedException>(() => engine.DecodeAsync(clip, default, "de", default));
    }

    [Theory]
    [InlineData("", " [", "Musik", "]")]
    [InlineData("Ja,|gut.", " (App", "laus)", " Ja", ",", " *", "seufzt", "*", " gut", ".")]
    [InlineData("Lied", " ♪", " Lied", " ♪")]
    public void Leaves_out_notes(string expected, params string[] tokens)
    {
        var words = WordBuilder.Build(WhisperEngine.WithoutNotes(tokens.Select((t, i) => new SpeechPiece(t, i, i))), TimeSpan.Zero);
        Assert.Equal(expected, string.Join("|", words.Select(w => w.Text)));
    }

    [Fact]
    public void Makes_spans_from_moments()
    {
        var spans = WhisperEngine.FromMoments([new(" a", 0.1, 0.1), new(" b", 1, 1), new("c", 1.05, 1.05), new(" d", 1.5, 1.5)]);
        Assert.Equal([(0, 0.5), (0.85, 1.0), (1.0, 1.35), (1.35, 1.9)], spans.Select(s => (Math.Round(s.Start, 2), Math.Round(s.End, 2))));
    }
}
