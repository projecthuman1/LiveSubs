using LiveSubs.Engines.Audio;
using Xunit;

namespace LiveSubs.Tests.Audio;

public class ResamplerTests
{
    [Theory]
    [InlineData(48000, 300)]
    [InlineData(48000, 6800)]
    [InlineData(44100, 1000)]
    [InlineData(22050, 1000)]
    [InlineData(8000, 1000)]
    public void Speech_tones_come_through_unchanged_and_in_time(int rate, double tone)
    {
        var output = Run(rate, Signal.Tone(rate, tone, 0.5), rate / 100);

        Assert.Equal(8000, output.Count);
        var wanted = Signal.Tone(16000, tone, 0.5);
        for (int i = 400; i < 7600; i++) Assert.Equal(wanted[i], output[i], 0.002f);
    }

    [Theory]
    [InlineData(48000, 8200)]
    [InlineData(48000, 15000)]
    [InlineData(44100, 12000)]
    [InlineData(96000, 30000)]
    public void Tones_that_do_not_fit_are_removed_instead_of_folding_back(int rate, double tone)
    {
        var output = Run(rate, Signal.Tone(rate, tone, 0.5), rate / 100);
        Assert.True(output.Skip(400).Take(7200).Max(Math.Abs) < 0.001f);
    }

    [Theory]
    [InlineData(48000)]
    [InlineData(44100)]
    public void Block_size_makes_no_difference(int rate)
    {
        var noise = Signal.Noise(rate / 2);
        var whole = Run(rate, noise, noise.Length);
        foreach (int block in new[] { 1, 7, 480, 4096 })
            Assert.Equal(whole, Run(rate, noise, block));
    }

    private static List<float> Run(int rate, float[] input, int block)
    {
        var resampler = new Resampler(rate);
        var output = new List<float>();
        foreach (var part in input.Chunk(block)) resampler.Process(part, output);
        resampler.Flush(output);
        return output;
    }
}
