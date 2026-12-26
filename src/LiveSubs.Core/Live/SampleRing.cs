namespace LiveSubs.Core.Live;

/// <summary>The newest audio, addressed by capture time.</summary>
internal sealed class SampleRing(TimeSpan length)
{
    public const int Rate = 16000;
    readonly float[] _data = new float[ToSamples(length)];
    long _end;

    public static long ToSamples(TimeSpan t) => t.Ticks * Rate / TimeSpan.TicksPerSecond;
    public static TimeSpan ToTime(long samples) => new(samples * (TimeSpan.TicksPerSecond / Rate));

    /// <summary>Time just after the newest sample.</summary>
    public TimeSpan End => ToTime(_end);
    public TimeSpan Start => ToTime(Math.Max(0, _end - _data.Length));

    /// <summary>Moves on to a later time; the audio in between is silence.</summary>
    public void SkipTo(long sample)
    {
        var count = Math.Min(sample - _end, _data.Length);
        for (var i = sample - count; i < sample; i++) _data[i % _data.Length] = 0;
        _end = sample;
    }

    public void Write(ReadOnlySpan<float> samples)
    {
        while (samples.Length > 0)
        {
            var at = (int)(_end % _data.Length);
            var n = Math.Min(samples.Length, _data.Length - at);
            samples[..n].CopyTo(_data.AsSpan(at));
            samples = samples[n..];
            _end += n;
        }
    }

    /// <summary>Copies [from, to) into target and returns the number of samples. The range must still be here.</summary>
    public int Read(TimeSpan from, TimeSpan to, Span<float> target)
    {
        long first = ToSamples(from);
        var total = (int)(ToSamples(to) - first);
        for (var done = 0; done < total;)
        {
            var at = (int)((first + done) % _data.Length);
            var n = Math.Min(total - done, _data.Length - at);
            _data.AsSpan(at, n).CopyTo(target[done..]);
            done += n;
        }
        return total;
    }
}
