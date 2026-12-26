using System.Numerics;
using System.Runtime.InteropServices;

namespace LiveSubs.Engines.Audio;

/// <summary>Turns mono audio of any rate into 16 kHz with a steep low-pass (flat to 7 kHz, about -80 dB from 8 kHz).
/// Keeps its state between calls, so block borders are not audible and output stays aligned with the input.</summary>
internal sealed class Resampler
{
    public const int OutputRate = 16000;
    private const double StopBandDb = 80;

    private readonly int _up, _down, _half;
    private readonly float[]?[] _phases;   // one filter per output position between two input samples, built when first used
    private readonly double _cutoff, _beta;
    private float[] _input;
    private int _count;                    // valid samples in _input
    private int _position;                 // input sample at or just before the next output sample
    private int _phase;                    // the rest of that position, in 1/_up samples

    public Resampler(int inputRate)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(inputRate, 1000);
        int gcd = (int)BigInteger.GreatestCommonDivisor(inputRate, OutputRate);
        _up = OutputRate / gcd;
        _down = inputRate / gcd;
        double lowRate = Math.Min(inputRate, OutputRate);
        double transition = lowRate / 16 / inputRate;             // 1 kHz when the low rate is 16 kHz
        _cutoff = lowRate / 2 / inputRate - transition / 2;
        _beta = 0.1102 * (StopBandDb - 8.7);
        _half = (int)Math.Ceiling((StopBandDb - 8) / (2.285 * 2 * Math.PI * transition) / 2);
        _phases = new float[_up][];
        _input = new float[8 * _half];
        _count = _position = _half - 1;                            // silence before the first sample
    }

    public void Process(ReadOnlySpan<float> input, List<float> output)
    {
        if (_up == _down)
        {
            output.AddRange(input);
            return;
        }
        if (_count + input.Length > _input.Length)
            Array.Resize(ref _input, Math.Max(_input.Length * 2, _count + input.Length));
        input.CopyTo(_input.AsSpan(_count));
        _count += input.Length;

        while (_position + _half < _count)
        {
            var filter = _phases[_phase] ??= BuildPhase(_phase);
            output.Add(Dot(_input.AsSpan(_position - _half + 1, filter.Length), filter));
            _phase += _down;
            _position += _phase / _up;
            _phase %= _up;
        }

        int used = Math.Min(_position - _half + 1, _count);
        _input.AsSpan(used, _count - used).CopyTo(_input);
        _count -= used;
        _position -= used;
    }

    /// <summary>Pushes out the last samples that were waiting for audio after them.</summary>
    public void Flush(List<float> output)
    {
        if (_up != _down) Process(new float[_half], output);
    }

    private float[] BuildPhase(int phase)
    {
        var filter = new float[2 * _half];
        double sum = 0;
        for (int j = 0; j < filter.Length; j++)
        {
            double t = j - _half + 1 - (double)phase / _up;
            double x = t / _half;
            double window = Math.Abs(x) >= 1 ? 0 : Bessel0(_beta * Math.Sqrt(1 - x * x));
            double angle = 2 * Math.PI * _cutoff * t;
            double value = window * (Math.Abs(angle) < 1e-9 ? 1 : Math.Sin(angle) / angle);
            filter[j] = (float)value;
            sum += value;
        }
        for (int j = 0; j < filter.Length; j++) filter[j] = (float)(filter[j] / sum);
        return filter;
    }

    private static double Bessel0(double x)
    {
        double sum = 1, term = 1;
        for (int k = 1; term > sum * 1e-12; k++)
        {
            term *= x / (2 * k) * (x / (2 * k));
            sum += term;
        }
        return sum;
    }

    private static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var va = MemoryMarshal.Cast<float, Vector<float>>(a);
        var vb = MemoryMarshal.Cast<float, Vector<float>>(b);
        var sum = Vector<float>.Zero;
        for (int i = 0; i < va.Length; i++) sum += va[i] * vb[i];
        float result = Vector.Sum(sum);
        for (int i = va.Length * Vector<float>.Count; i < a.Length; i++) result += a[i] * b[i];
        return result;
    }
}
