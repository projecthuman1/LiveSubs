using System.Diagnostics;
using LiveSubs.Core;
using LiveSubs.Engines.Speech;
using Xunit;
using Xunit.Abstractions;
using static LiveSubs.Tests.Speech.SpeechTestData;

namespace LiveSubs.Tests.Speech;

[Collection("Models")]      // one model at a time
public class ParakeetEngineTests(ITestOutputHelper log)
{
    [ModelFact(nameof(Parakeet), nameof(Fleurs))]
    public async Task Writes_down_German()
    {
        await using var engine = new ParakeetEngine(Parakeet);
        await engine.LoadAsync(default);
        await engine.LoadAsync(default);    // a second load does nothing
        int errors = 0, total = 0;
        double audio = 0;
        var watch = Stopwatch.StartNew();
        foreach (var (samples, text) in Clips(20))
        {
            var start = TimeSpan.FromSeconds(100);
            var words = await engine.DecodeAsync(samples, start, "de", default);
            string written = string.Join(" ", words.Select(w => w.Text));
            string[] expected = Normalize(text);
            int e = Errors(expected, Normalize(written));
            if (e > 0) log.WriteLine($"{e}  {text}\n   {written}");
            errors += e;
            total += expected.Length;
            audio += samples.Length / 16000.0;
            Assert.All(words, w => Assert.True(w.Start >= start && w.End >= w.Start && w.End <= start + TimeSpan.FromSeconds(samples.Length / 16000.0 + 0.01)));
            Assert.Equal(words.OrderBy(w => w.Start), words);
        }
        log.WriteLine($"WER {100.0 * errors / total:0.0} % over {total} words, {audio / watch.Elapsed.TotalSeconds:0} x real time");
        Assert.True(errors < 0.09 * total);
    }

    [ModelFact(nameof(Parakeet), nameof(Fleurs))]
    public async Task Survives_odd_input_cancel_and_dispose()
    {
        var engine = new ParakeetEngine(Parakeet);
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.DecodeAsync(new float[16000], default, null, default));
        await engine.LoadAsync(default);
        foreach (int n in new[] { 0, 1, 1599, 1600, 2000, 5000, 16000 })
            Assert.Empty(await engine.DecodeAsync(new float[n], default, null, default));
        await engine.DecodeAsync(Noise(48000, 0.3f), default, null, default);

        var clip = Clips(1).First().Samples;
        using var cancel = new CancellationTokenSource(30);
        var watch = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.DecodeAsync(clip, default, null, cancel.Token));
        log.WriteLine($"cancelled after {watch.ElapsedMilliseconds} ms");

        var running = engine.DecodeAsync(clip, default, null, default);
        await engine.DisposeAsync();
        Assert.NotEmpty(await running);
        await engine.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => engine.DecodeAsync(clip, default, null, default));
    }

    [Theory]
    [InlineData("a 0\nb 1\n")]
    [InlineData("this is not a model")]
    [InlineData("\0\0\0\0")]
    public async Task Says_when_the_model_is_damaged(string tokens)
    {
        var folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "damaged model")).FullName;
        foreach (var name in new[] { "encoder.int8.onnx", "decoder.int8.onnx", "joiner.int8.onnx" })
            await File.WriteAllTextAsync(Path.Combine(folder, name), "this is not a model");
        await File.WriteAllTextAsync(Path.Combine(folder, "tokens.txt"), tokens);
        await using var engine = new ParakeetEngine(folder);
        for (int i = 0; i < 2; i++)     // also the second time
        {
            var e = await Assert.ThrowsAsync<SpeechException>(() => engine.LoadAsync(default));
            Assert.Contains(folder, e.Message);
        }
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }

    [Fact]
    public async Task Says_which_file_is_missing()
    {
        await using var engine = new ParakeetEngine(@"C:\no such folder");
        var e = await Assert.ThrowsAsync<FileNotFoundException>(() => engine.LoadAsync(default));
        Assert.Contains("encoder.int8.onnx", e.Message);
    }
}
