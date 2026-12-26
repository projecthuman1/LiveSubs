namespace LiveSubs.App.Overlay;

/// <summary>A number that goes from one value to another in a little time. It can be sent somewhere else on the way and then goes on
/// from where it is, so nothing ever jumps.</summary>
internal readonly record struct Glide(double From, double To, TimeSpan Start, TimeSpan Length, bool Soft)
{
    public static Glide Still(double value) => new(value, value, TimeSpan.Zero, TimeSpan.Zero, false);

    public double At(TimeSpan now)
    {
        if (now >= End) return To;
        double t = Math.Max(0, (now - Start) / Length);
        // Starts and ends slowly: the eye follows that best. Fades are even, or their first steps would be seen as a flash.
        if (Soft) t = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(2 - 2 * t, 3) / 2;
        return From + (To - From) * t;
    }

    public TimeSpan End => Start + Length;

    /// <summary>When it is as good as there.</summary>
    public TimeSpan Near(double distance)
    {
        var time = End;
        while (time > Start && Math.Abs(At(time) - To) < distance) time -= TimeSpan.FromMilliseconds(5);
        return time;
    }

    /// <summary>To another value from now on. Nothing changes when it is on its way there already.</summary>
    public Glide Go(double to, TimeSpan now, TimeSpan length, TimeSpan delay = default, bool soft = false) =>
        to == To ? this : new(At(now), to, now + delay, length, soft);
}
