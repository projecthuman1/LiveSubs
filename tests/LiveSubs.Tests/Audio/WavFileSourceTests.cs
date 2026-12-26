using System.Diagnostics;
using System.Text;
using LiveSubs.Core;
using LiveSubs.Engines.Audio;
using Xunit;

namespace LiveSubs.Tests.Audio;

public sealed class WavFileSourceTests : IDisposable
{
    private readonly string _file = Path.Combine(AppContext.BaseDirectory, $"wav-{Guid.NewGuid():N}.wav");

    public void Dispose() => File.Delete(_file);

    [Theory]
    [InlineData(16000, 1, 16, false)]
    [InlineData(44100, 2, 16, false)]
    [InlineData(48000, 6, 24, false)]
    [InlineData(48000, 2, 32, true)]
    [InlineData(8000, 1, 16, true)]
    public async Task Reads_every_usual_kind(int rate, int channels, int bits, bool extensible)
    {
        Write(rate, channels, bits, extensible, Signal.Tone(rate, 440, 1));
        var chunks = await Read(new WavFileSource(_file, realTime: false));

        var all = chunks.SelectMany(c => c.Samples16k).ToArray();
        Assert.Equal(16000, all.Length);
        var wanted = Signal.Tone(16000, 440, 1);
        for (int i = 400; i < 15600; i++) Assert.Equal(wanted[i], all[i], 0.002f);
        Assert.All(chunks.SkipLast(1), c => Assert.Equal(512, c.Samples16k.Length));
        Assert.Equal(0.032 * 10, chunks[10].Start.TotalSeconds, 6);
    }

    [Fact]
    public async Task A_wrong_size_in_the_header_does_not_matter()
    {
        Write(16000, 1, 16, false, Signal.Tone(16000, 440, 0.5), dataSize: 0xFFFFFFFF);
        Assert.Equal(8000, (await Read(new WavFileSource(_file, false))).Sum(c => c.Samples16k.Length));
    }

    [Fact]
    public async Task Real_time_takes_as_long_as_the_sound()
    {
        Write(16000, 1, 16, false, Signal.Tone(16000, 440, 1));
        var clock = Stopwatch.StartNew();
        await Read(new WavFileSource(_file, realTime: true));
        Assert.InRange(clock.Elapsed.TotalSeconds, 0.95, 1.6);
    }

    [Fact]
    public async Task Other_files_give_a_clear_error()
    {
        await Assert.ThrowsAsync<FileNotFoundException>(() => Read(new WavFileSource(_file, false)));
        File.WriteAllText(_file, "hello, this is only text");
        await Assert.ThrowsAsync<InvalidDataException>(() => Read(new WavFileSource(_file, false)));
    }

    [Fact]
    public async Task Shows_a_level_while_playing_and_stops_when_disposed()
    {
        Write(16000, 1, 16, false, Signal.Tone(16000, 440, 5));
        var source = new WavFileSource(_file, realTime: true);
        int chunks = 0;
        await foreach (var _ in source.ReadAsync(default))
        {
            Assert.InRange(source.Level, 0.4f, 0.55f);
            if (++chunks == 5) await source.DisposeAsync();
        }
        Assert.Equal(5, chunks);
    }

    private static async Task<List<AudioChunk>> Read(IAudioSource source)
    {
        var chunks = new List<AudioChunk>();
        await foreach (var chunk in source.ReadAsync(default)) chunks.Add(chunk);
        return chunks;
    }

    private void Write(int rate, int channels, int bits, bool extensible, float[] mono, uint? dataSize = null)
    {
        using var writer = new BinaryWriter(File.Create(_file));
        int frame = channels * bits / 8, bytes = mono.Length * frame;
        ushort kind = (ushort)(bits == 32 ? 3 : 1);
        writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(bytes + 50); writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("LIST")); writer.Write(3); writer.Write(new byte[4]);     // odd size, padded
        writer.Write(Encoding.ASCII.GetBytes("fmt ")); writer.Write(extensible ? 40 : 16);
        writer.Write(extensible ? (ushort)0xFFFE : kind); writer.Write((ushort)channels); writer.Write(rate);
        writer.Write(rate * frame); writer.Write((ushort)frame); writer.Write((ushort)bits);
        if (extensible)
        {
            writer.Write((ushort)22); writer.Write((ushort)bits); writer.Write(0); writer.Write(kind);
            writer.Write([0, 0, 0, 0, 0x10, 0, 0x80, 0, 0, 0xAA, 0, 0x38, 0x9B, 0x71]);
        }
        writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(dataSize ?? (uint)bytes);
        foreach (float value in mono)
            for (int c = 0; c < channels; c++)
            {
                if (bits == 32) writer.Write(value);
                else if (bits == 16) writer.Write((short)(value * 32767));
                else writer.Write(BitConverter.GetBytes((int)(value * 8388607)).AsSpan(0, 3));
            }
    }
}
