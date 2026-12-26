namespace LiveSubs.Core.Speakers;

/// <summary>The defaults were tuned on conversations from the internet, cut into sentences by the live segmenter. See DESIGN.md.</summary>
public sealed record SpeakerOptions
{
    // ---- Whose voice it is. Likeness goes from -1 to 1; the more speech, the more alike two prints of the same person are.
    /// <summary>From here on it is the same person, for one second of speech and for three. A little lower or higher makes no
    /// difference; much lower mixes people up, much higher makes several out of one.</summary>
    public double SameShort { get; init; } = 0.34;
    public double SameLong { get; init; } = 0.5;
    /// <summary>Speech needed to believe in a new person. Anything shorter goes to the person it is most like.</summary>
    public TimeSpan NewFrom { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>Or to nobody, when it is less alike than this or nobody is known yet.</summary>
    public double Weak { get; init; }
    /// <summary>As many as there are colours. A new one then takes the place of whoever has been silent the longest.</summary>
    public int Most { get; init; } = 8;

    // ---- When to listen
    /// <summary>First guess for a sentence after this much speech, and again each time it has become this many times as long.</summary>
    public TimeSpan First { get; init; } = TimeSpan.FromSeconds(0.6);
    public double Grow { get; init; } = 2;
    /// <summary>A finished sentence shorter than this says nothing about the voice.</summary>
    public TimeSpan Shortest { get; init; } = TimeSpan.FromSeconds(0.3);
    /// <summary>Only the last part of a long sentence is used: more takes longer and hardly helps.</summary>
    public TimeSpan Longest { get; init; } = TimeSpan.FromSeconds(6);
}

/// <summary>Gives every voice a number: 1 for the first person heard, 2 for the next. It only knows what it has heard so far, and a
/// number that was given to a finished sentence is not taken back. No threads and no clock.</summary>
public sealed class SpeakerTracker(SpeakerOptions options)
{
    private const double MostWeight = 5, Forget = 60;   // seconds

    private sealed class Speaker(int number)
    {
        public int Number => number;
        public float[] Sum = [], Mean = [];
        public double Seconds;
        public long LastHeard;
    }

    private readonly List<Speaker> _known = [];
    private long _heard;

    /// <summary>Who says this sentence, or 0 when nobody can tell. Voices are learned from finished sentences only.</summary>
    /// <param name="print">The voice print of the sentence so far, of length 1.</param>
    /// <param name="speech">How much speech there is.</param>
    public int Hear(float[] print, TimeSpan speech, bool isFinal)
    {
        double same = options.SameShort + (options.SameLong - options.SameShort) * Math.Clamp((speech.TotalSeconds - 1) / 2, -0.25, 1);
        var (best, like) = _known.Select(s => (Speaker: s, Like: Likeness(print, s.Mean))).OrderByDescending(s => s.Like).FirstOrDefault();

        bool known = best is not null && like >= same;
        if (!known && speech < options.NewFrom) return best is not null && like >= options.Weak ? best.Number : 0;
        if (!known)
        {
            var gone = _known.Count < options.Most ? null : _known.MinBy(s => s.LastHeard)!;
            int number = gone?.Number ?? _known.Count + 1;
            if (!isFinal) return number;
            if (gone is not null) _known.Remove(gone);
            _known.Add(best = new Speaker(number));
        }
        if (isFinal) Learn(best!, print, speech);
        return best!.Number;
    }

    private void Learn(Speaker s, float[] print, TimeSpan speech)
    {
        if (s.Sum.Length == 0) s.Sum = new float[print.Length];
        // Voices change with the mood and the microphone, so old sentences count less and less.
        float keep = s.Seconds > Forget ? 0.5f : 1, weight = (float)Math.Min(speech.TotalSeconds, MostWeight);
        for (int i = 0; i < print.Length; i++) s.Sum[i] = s.Sum[i] * keep + print[i] * weight;
        s.Seconds = s.Seconds * keep + weight;
        s.Mean = OfLengthOne(s.Sum);
        s.LastHeard = ++_heard;
    }

    private static double Likeness(float[] a, float[] b)
    {
        double sum = 0;
        for (int i = 0; i < a.Length; i++) sum += a[i] * b[i];
        return sum;
    }

    public static float[] OfLengthOne(float[] v)
    {
        double length = Math.Sqrt(v.Sum(x => (double)x * x));
        return length > 0 ? [.. v.Select(x => (float)(x / length))] : v;
    }
}
