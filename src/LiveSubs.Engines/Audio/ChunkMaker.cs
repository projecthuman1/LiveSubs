using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using LiveSubs.Core;

namespace LiveSubs.Engines.Audio;

/// <summary>Resamples mono audio and cuts it into chunks of 512 samples (32 ms, one voice-detection frame).</summary>
internal sealed class ChunkMaker(int inputRate)
{
    public const int ChunkSize = IVad.FrameSize;

    private readonly Resampler _resampler = new(inputRate);
    private readonly List<float> _ready = [];
    private int _taken;            // samples of _ready already given out
    private long _position;        // samples given out since the start

    public void Add(ReadOnlySpan<float> mono) => _resampler.Process(mono, _ready);

    public void Finish() => _resampler.Flush(_ready);

    /// <param name="partial">Also give out a last chunk that is shorter.</param>
    public bool TryTake([NotNullWhen(true)] out AudioChunk? chunk, bool partial = false)
    {
        chunk = null;
        int size = Math.Min(ChunkSize, _ready.Count - _taken);
        if (size < ChunkSize && !(partial && size > 0))
        {
            _ready.RemoveRange(0, _taken);
            _taken = 0;
            return false;
        }
        var samples = CollectionsMarshal.AsSpan(_ready).Slice(_taken, size).ToArray();
        chunk = new AudioChunk(samples, TimeSpan.FromSeconds((double)_position / Resampler.OutputRate));
        _taken += size;
        _position += size;
        return true;
    }
}
