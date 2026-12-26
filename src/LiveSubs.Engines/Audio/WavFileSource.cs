using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using LiveSubs.Core;

namespace LiveSubs.Engines.Audio;

/// <summary>Plays a WAV file (16 or 24 bit, or 32 bit float; any rate and channels) into the pipeline. Ends with the file.
/// A file that can't be read throws FileNotFoundException or InvalidDataException with a text fit for the user.</summary>
public sealed class WavFileSource(string path, bool realTime) : IAudioSource
{
    private readonly CancellationTokenSource _disposed = new();
    private volatile float _level;

    public float Level => _level;

    /// <summary>Never raised: a file has no problem that goes away by waiting.</summary>
    public event Action<string>? Faulted { add { } remove { } }

    public async IAsyncEnumerable<AudioChunk> ReadAsync([EnumeratorCancellation] CancellationToken ct)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("The sound file was not found.", path);
        using var file = File.OpenRead(path);
        var format = ReadHeader(file);
        var chunks = new ChunkMaker(format.Rate);
        var block = new byte[format.FrameBytes * (format.Rate / 10)];
        var mono = new float[format.Rate / 10];
        long left = format.DataBytes;
        var clock = Stopwatch.StartNew();
        bool ended = false;

        while (!ended)
        {
            int want = (int)Math.Min(left, block.Length);
            int read = file.ReadAtLeast(block.AsSpan(0, want), want, throwOnEndOfStream: false);
            left -= read;
            int frames = read / format.FrameBytes;
            ToMono(block, frames, format, mono);
            chunks.Add(mono.AsSpan(0, frames));
            ended = frames < mono.Length;
            if (ended) chunks.Finish();

            while (chunks.TryTake(out var chunk, partial: ended))
            {
                ct.ThrowIfCancellationRequested();
                if (_disposed.IsCancellationRequested) yield break;
                if (realTime)
                {
                    // A sound card hands over a chunk once its last sample has been played.
                    var due = chunk.Value.Start + TimeSpan.FromSeconds((double)chunk.Value.Samples16k.Length / Resampler.OutputRate);
                    var wait = due - clock.Elapsed;
                    if (wait > TimeSpan.Zero) await Task.Delay(wait, ct).ConfigureAwait(false);
                }
                _level = PeakLevel.Next(_level, chunk.Value.Samples16k);
                yield return chunk.Value;
            }
        }
        _level = 0;
    }

    public ValueTask DisposeAsync()
    {
        _disposed.Cancel();
        return ValueTask.CompletedTask;
    }

    private readonly record struct Format(bool Float, int Channels, int Rate, int SampleBytes, long DataBytes)
    {
        public int FrameBytes => Channels * SampleBytes;
    }

    private static Format ReadHeader(FileStream file)
    {
        Span<byte> head = stackalloc byte[12];
        if (file.ReadAtLeast(head, 12, false) < 12 || !head[..4].SequenceEqual("RIFF"u8) || !head[8..].SequenceEqual("WAVE"u8))
            throw new InvalidDataException("This is not a WAV file.");

        Format? format = null;
        Span<byte> fmt = stackalloc byte[26];
        while (file.ReadAtLeast(head[..8], 8, false) == 8)
        {
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
            long body = file.Position;
            if (head[..4].SequenceEqual("fmt "u8) && size >= 16)
            {
                fmt.Clear();
                file.ReadAtLeast(fmt[..(int)Math.Min(size, 26)], (int)Math.Min(size, 26), false);
                int kind = BinaryPrimitives.ReadUInt16LittleEndian(fmt);
                if (kind == 0xFFFE) kind = BinaryPrimitives.ReadUInt16LittleEndian(fmt[24..]);   // the real kind of an "extensible" file
                int channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt[2..]);
                int rate = BinaryPrimitives.ReadInt32LittleEndian(fmt[4..]);
                int bits = BinaryPrimitives.ReadUInt16LittleEndian(fmt[14..]);
                bool known = (kind == 1 && bits is 16 or 24) || (kind == 3 && bits == 32);
                if (!known || channels == 0 || rate is < 1000 or > 768000)
                    throw new InvalidDataException("This kind of WAV file is not supported. Use 16 bit, 24 bit or 32 bit float.");
                format = new Format(kind == 3, channels, rate, bits / 8, 0);
            }
            else if (head[..4].SequenceEqual("data"u8) && format is { } found)
            {
                // Programs that write to a pipe leave a wrong size, so never trust it beyond the end of the file.
                return found with { DataBytes = Math.Min(size, file.Length - body) };
            }
            file.Position = body + size + (size & 1);
        }
        throw new InvalidDataException("There is no sound in this WAV file.");
    }

    private static void ToMono(byte[] data, int frames, Format format, float[] mono)
    {
        int offset = 0;
        for (int i = 0; i < frames; i++)
        {
            float sum = 0;
            for (int c = 0; c < format.Channels; c++, offset += format.SampleBytes)
            {
                var sample = data.AsSpan(offset);
                sum += format switch
                {
                    { Float: true } => BinaryPrimitives.ReadSingleLittleEndian(sample),
                    { SampleBytes: 2 } => BinaryPrimitives.ReadInt16LittleEndian(sample) / 32768f,
                    _ => (sample[0] | sample[1] << 8 | (sbyte)sample[2] << 16) / 8388608f,
                };
            }
            float value = sum / format.Channels;
            mono[i] = float.IsFinite(value) ? value : 0;
        }
    }
}
