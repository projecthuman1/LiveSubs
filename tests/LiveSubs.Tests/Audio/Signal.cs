using System.Numerics;
using System.Runtime.InteropServices;

namespace LiveSubs.Tests.Audio;

internal static class Signal
{
    public static float[] Tone(int rate, double hertz, double seconds) =>
        [.. Enumerable.Range(0, (int)(rate * seconds)).Select(i => (float)(0.5 * Math.Sin(2 * Math.PI * hertz * i / rate)))];

    public static float[] Noise(int count)
    {
        var random = new Random(1);
        return [.. Enumerable.Range(0, count).Select(_ => random.NextSingle() - 0.5f)];
    }

    /// <summary>Finds a clip in a recording. Match is 1 when it is all there, in one piece and undamaged, near 0 when it is not
    /// there. A different tone colour does not count, because sound effects of the PC (equalizer, bass boost) change that.</summary>
    public static (double Match, int At) Find(float[] clip, float[] recording)
    {
        // One second from the middle is enough to find the place, and much faster.
        int middle = clip.Length / 2;
        int at = Place(clip[middle..(middle + 16000)], recording) - middle;
        return at < 0 || at + clip.Length > recording.Length ? (0, at) : (Coherence(clip, recording.AsSpan(at, clip.Length).ToArray()), at);
    }

    private static int Place(float[] clip, float[] recording)
    {
        double energy = recording.Take(clip.Length).Sum(x => (double)x * x), best = 0;
        int place = -1;
        for (int at = 0; at + clip.Length <= recording.Length; at++)
        {
            double match = energy > 1e-9 ? Dot(clip, recording.AsSpan(at, clip.Length)) / Math.Sqrt(energy) : 0;
            if (match > best) (best, place) = (match, at);
            if (at + clip.Length < recording.Length)
                energy += (double)recording[at + clip.Length] * recording[at + clip.Length] - (double)recording[at] * recording[at];
        }
        return place;
    }

    /// <summary>How steadily each tone of one sound follows the other over time, 250 to 7000 Hz, louder tones counting more.</summary>
    private static double Coherence(float[] a, float[] b)
    {
        const int size = 512;
        double sum = 0, weight = 0;
        for (int bin = 8; bin <= 224; bin += 3)
        {
            var wave = Enumerable.Range(0, size).Select(i =>
                Complex.FromPolarCoordinates(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / size), -2 * Math.PI * bin * i / size)).ToArray();
            double powerA = 0, powerB = 0;
            Complex cross = 0;
            for (int start = 0; start + size <= a.Length; start += size / 2)
            {
                Complex toneA = 0, toneB = 0;
                for (int i = 0; i < size; i++)
                {
                    toneA += a[start + i] * wave[i];
                    toneB += b[start + i] * wave[i];
                }
                powerA += toneA.Magnitude * toneA.Magnitude;
                powerB += toneB.Magnitude * toneB.Magnitude;
                cross += toneB * Complex.Conjugate(toneA);
            }
            if (powerA * powerB > 0) sum += powerA * cross.Magnitude / Math.Sqrt(powerA * powerB);
            weight += powerA;
        }
        return sum / weight;
    }

    private static double Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var va = MemoryMarshal.Cast<float, Vector<float>>(a);
        var vb = MemoryMarshal.Cast<float, Vector<float>>(b);
        var sum = Vector<float>.Zero;
        for (int i = 0; i < va.Length; i++) sum += va[i] * vb[i];
        return Vector.Sum(sum);
    }
}
