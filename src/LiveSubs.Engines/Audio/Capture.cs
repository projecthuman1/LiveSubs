using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace LiveSubs.Engines.Audio;

/// <summary>One piece of 48 kHz stereo sound as Windows gave it. Return the buffer to the shared pool after use.</summary>
internal readonly record struct Packet(byte[] Buffer, int Bytes, long Start)
{
    public ReadOnlySpan<float> Samples => MemoryMarshal.Cast<byte, float>(Buffer.AsSpan(0, Bytes));
    public void Return() => ArrayPool<byte>.Shared.Return(Buffer);
}

/// <summary>One open recording. Its callback only copies, because Windows drops sound when it is late.</summary>
internal sealed class Capture : IAsyncDisposable
{
    public const int SampleRate = 48000;
    private const int FrameBytes = 2 * sizeof(float);

    private readonly WasapiRecorder _recorder;
    private readonly MMDevice? _device;
    private readonly ChannelWriter<Packet> _output;
    private long _lastPacket = Now;
    private volatile bool _stopped;

    public bool IsProcessCapture { get; private init; }
    /// <summary>Windows ended the recording by itself, for example because the device was unplugged.</summary>
    public bool Stopped => _stopped;
    public TimeSpan SinceLastPacket => TimeSpan.FromTicks(Now - Interlocked.Read(ref _lastPacket));

    /// <summary>The performance counter in 100 ns ticks, the unit Windows stamps packets with.</summary>
    public static long Now => Stopwatch.GetElapsedTime(0).Ticks;

    private Capture(WasapiRecorder recorder, MMDevice? device, ChannelWriter<Packet> output)
    {
        (_recorder, _device, _output) = (recorder, device, output);
        _recorder.DataAvailable += OnData;
        _recorder.RecordingStopped += (_, _) => _stopped = true;
    }

    /// <summary>Everything except one process and its children, or only those.</summary>
    public static async Task<Capture> OpenProcessAsync(int pid, ProcessLoopbackMode mode, ChannelWriter<Packet> output)
    {
        var recorder = await Builder().WithProcessLoopback((uint)pid, mode).BuildAsync().ConfigureAwait(false);
        return Start(new Capture(recorder, null, output) { IsProcessCapture = true });
    }

    /// <summary>Everything one output device plays; null = the default device.</summary>
    public static Capture OpenDevice(string? deviceId, ChannelWriter<Packet> output)
    {
        using var enumerator = new MMDeviceEnumerator();
        var device = deviceId is null
            ? enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)
            : enumerator.GetDevice(deviceId);
        WasapiRecorder recorder;
        try { recorder = Builder().WithDevice(device).WithLoopbackCapture().Build(); }
        catch
        {
            device.Dispose();
            throw;
        }
        return Start(new Capture(recorder, device, output));
    }

    private static WasapiRecorderBuilder Builder() => new WasapiRecorderBuilder()
        .WithFormat(WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 2))
        .WithMmcssThreadPriority("Audio");

    private static Capture Start(Capture capture)
    {
        try { capture._recorder.StartRecording(); }
        catch
        {
            capture._recorder.Dispose();
            capture._device?.Dispose();
            throw;
        }
        return capture;
    }

    private void OnData(ReadOnlySpan<byte> data, AudioClientBufferFlags flags, long devicePosition, long time)
    {
        if (data.IsEmpty) return;
        long now = Now;
        Interlocked.Exchange(ref _lastPacket, now);
        if (time == 0 || (flags & AudioClientBufferFlags.TimestampError) != 0)
            time = now - data.Length / FrameBytes * TimeSpan.TicksPerSecond / SampleRate;

        var buffer = ArrayPool<byte>.Shared.Rent(data.Length);
        data.CopyTo(buffer);
        _output.TryWrite(new Packet(buffer, data.Length, time));     // always fits: a full queue drops its oldest packet
    }

    public async ValueTask DisposeAsync()
    {
        await _recorder.DisposeAsync().ConfigureAwait(false);
        _device?.Dispose();
    }
}
