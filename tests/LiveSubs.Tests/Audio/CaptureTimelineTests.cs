using LiveSubs.Engines.Audio;
using Xunit;

namespace LiveSubs.Tests.Audio;

public class CaptureTimelineTests
{
    private const long Ms = TimeSpan.TicksPerMillisecond;
    private const long Start = 1_000_000 * Ms;
    private readonly CaptureTimeline _timeline = new(48000, Start);

    [Fact]
    public void Quiet_time_becomes_zeros_with_a_running_clock()
    {
        for (int ms = 30; ms <= 3000; ms += 30) _timeline.FillTo(Start + ms * Ms);
        var chunks = Take();

        Assert.InRange(chunks.Sum(c => c.Samples16k.Length), 47000, 48000);
        Assert.All(chunks, c => Assert.All(c.Samples16k, s => Assert.Equal(0, s)));
        for (int i = 0; i < chunks.Count; i++) Assert.Equal(i * 0.032, chunks[i].Start.TotalSeconds, 6);
    }

    [Fact]
    public void Sound_after_a_hole_lands_at_its_own_time()
    {
        Packets(0, 500);
        _timeline.FillTo(Start + 1300 * Ms);        // the reader noticed the silence
        Packets(1450, 500);                          // and sound comes back with 150 ms still open

        var all = Take().SelectMany(c => c.Samples16k).ToArray();
        Assert.All(all[8200..23000], s => Assert.Equal(0, s, 0.001f));
        int back = Array.FindIndex(all, 9000, s => Math.Abs(s) > 0.2f);
        Assert.InRange(back, 1450 * 16 - 16, 1450 * 16 + 16);
    }

    [Fact]
    public void Wobbling_packet_times_do_not_cut_the_sound()
    {
        var random = new Random(3);
        for (int ms = 0; ms < 1000; ms += 10) _timeline.Add(Loud(10), Start + ms * Ms + random.Next(-8, 8) * Ms);
        var all = Take().SelectMany(c => c.Samples16k).ToArray();
        Assert.All(all[200..], s => Assert.Equal(0.4f, s, 0.01f));
    }

    [Fact]
    public void Waking_the_pc_does_not_bring_hours_of_zeros()
    {
        Packets(0, 100);
        Packets(3 * 3600 * 1000, 100);
        Assert.InRange(Take().Sum(c => c.Samples16k.Length), 16 * 2100, 16 * 2300);
    }

    [Fact]
    public void Broken_sample_values_do_not_spread()
    {
        _timeline.Add([float.NaN, 0, float.PositiveInfinity, 1], Start);
        Packets(0, 200);
        Assert.All(Take().SelectMany(c => c.Samples16k), s => Assert.True(float.IsFinite(s)));
    }

    private void Packets(int from, int length)
    {
        for (int ms = from; ms < from + length; ms += 10) _timeline.Add(Loud(10), Start + ms * Ms);
    }

    /// <summary>Left 0.5 and right 0.3, so mono is 0.4.</summary>
    private static float[] Loud(int ms) => [.. Enumerable.Range(0, ms * 96).Select(i => i % 2 == 0 ? 0.5f : 0.3f)];

    private List<LiveSubs.Core.AudioChunk> Take()
    {
        var chunks = new List<LiveSubs.Core.AudioChunk>();
        while (_timeline.TryTake(out var chunk)) chunks.Add(chunk.Value);
        return chunks;
    }
}
