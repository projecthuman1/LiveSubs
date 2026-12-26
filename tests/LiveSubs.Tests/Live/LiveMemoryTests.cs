using LiveSubs.Core.Live;
using Xunit;

namespace LiveSubs.Tests.Live;

/// <summary>Measures the memory of the whole process, so nothing else may run at the same time.</summary>
[CollectionDefinition("Alone", DisableParallelization = true)]
public class Alone;

[Collection("Alone")]
public class LiveMemoryTests
{
    [Fact]
    public async Task Memory_stays_the_same_over_a_long_time()
    {
        var speech = LiveSegmenterTests.NonStop(700, 12);
        var engine = new FakeEngine(speech);
        var bench = new Bench(speech, engine);
        long early = 0, late = 0;
        await foreach (var u in bench.Segmenter.RunAsync(bench.Audio(speech.Now), default))
        {
            engine.Decodes.Clear();
            if (early == 0 && bench.Heard > 120) early = GC.GetTotalMemory(true);
            if (late == 0 && bench.Heard > 660) late = GC.GetTotalMemory(true);
        }
        Assert.True(late > 0);
        // Keeping the sound of these nine minutes would be 35 MB; the test runner itself moves by a few.
        Assert.True(late - early < 8_000_000, $"grew by {late - early} bytes");
    }
}
