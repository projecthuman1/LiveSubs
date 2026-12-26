using System.Diagnostics.CodeAnalysis;
using LiveSubs.Core;

namespace LiveSubs.Engines.Audio;

/// <summary>Lines up captured packets on one unbroken clock: any time Windows sent nothing for becomes zeros.
/// Times are in 100 ns ticks of the performance counter, the clock Windows stamps packets with.</summary>
internal sealed class CaptureTimeline(int sampleRate, long start)
{
    /// <summary>Packet times wobble a little; smaller holes are not real.</summary>
    private const long SmallestGap = 30 * TimeSpan.TicksPerMillisecond;
    /// <summary>After sleep or a long stall the hole can be hours. Nobody needs that much silence, so the clock skips the rest.</summary>
    private const long LargestGap = 2 * TimeSpan.TicksPerSecond;

    private readonly ChunkMaker _chunks = new(sampleRate);
    private readonly float[] _zeros = new float[sampleRate / 10];
    private float[] _mono = [];
    private long _covered = start;       // everything before this time is already written

    /// <param name="packetStart">When the first sample was played.</param>
    public void Add(ReadOnlySpan<float> stereo, long packetStart)
    {
        if (packetStart - _covered > SmallestGap) FillTo(packetStart);

        int frames = stereo.Length / 2;
        if (_mono.Length < frames) _mono = new float[frames];
        for (int i = 0; i < frames; i++)
        {
            float value = (stereo[2 * i] + stereo[2 * i + 1]) * 0.5f;
            _mono[i] = float.IsFinite(value) ? value : 0;     // one NaN would poison the filter and the speech model
        }
        _chunks.Add(_mono.AsSpan(0, frames));
        _covered = packetStart + frames * TimeSpan.TicksPerSecond / sampleRate;
    }

    /// <summary>Writes zeros up to the given time if nothing is there yet.</summary>
    public void FillTo(long time)
    {
        if (time <= _covered) return;
        long gap = Math.Min(time - _covered, LargestGap);
        for (long left = gap * sampleRate / TimeSpan.TicksPerSecond; left > 0; left -= _zeros.Length)
            _chunks.Add(_zeros.AsSpan(0, (int)Math.Min(left, _zeros.Length)));
        _covered = time;
    }

    public bool TryTake([NotNullWhen(true)] out AudioChunk? chunk) => _chunks.TryTake(out chunk);
}
