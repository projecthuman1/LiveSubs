namespace LiveSubs.Engines.Audio;

/// <summary>Level meter: jumps up at once, falls to a tenth in about half a second.</summary>
internal static class PeakLevel
{
    private const float FallPerChunk = 0.87f;

    public static float Next(float level, float[] chunk)
    {
        level *= FallPerChunk;
        foreach (float s in chunk) level = Math.Max(level, Math.Abs(s));
        return level < 0.0001f ? 0 : Math.Min(level, 1);
    }
}
