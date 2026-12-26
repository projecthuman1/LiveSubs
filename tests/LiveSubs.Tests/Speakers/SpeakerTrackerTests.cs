using LiveSubs.Core.Speakers;
using Xunit;

namespace LiveSubs.Tests.Speakers;

public class SpeakerTrackerTests
{
    private const int Size = 64;
    private readonly SpeakerTracker _tracker = new(new SpeakerOptions());
    private readonly Random _random = new(1);

    /// <summary>A voice, and a print of it that is this much like it.</summary>
    private float[] Voice() => SpeakerTracker.OfLengthOne([.. Enumerable.Range(0, Size).Select(_ => (float)(_random.NextDouble() - 0.5))]);
    private float[] Print(float[] voice, double like = 0.8)
    {
        var noise = Voice();
        double along = noise.Zip(voice, (a, b) => (double)a * b).Sum();
        var across = SpeakerTracker.OfLengthOne([.. noise.Zip(voice, (a, b) => (float)(a - along * b))]);
        return [.. voice.Zip(across, (v, a) => (float)(like * v + Math.Sqrt(1 - like * like) * a))];
    }

    private int Say(float[] print, double seconds = 3) => _tracker.Hear(print, TimeSpan.FromSeconds(seconds), isFinal: true);
    private int Guess(float[] print, double seconds) => _tracker.Hear(print, TimeSpan.FromSeconds(seconds), isFinal: false);

    [Fact]
    public void Everybody_keeps_the_number_they_got_first()
    {
        float[] anna = Voice(), ben = Voice(), carla = Voice();
        Assert.Equal(1, Say(Print(anna)));
        Assert.Equal(1, Say(Print(anna)));
        Assert.Equal(2, Say(Print(ben)));
        Assert.Equal(1, Say(Print(anna)));
        Assert.Equal(3, Say(Print(carla)));
        for (int i = 0; i < 50; i++)
        {
            Assert.Equal(2, Say(Print(ben)));
            Assert.Equal(3, Say(Print(carla)));
            Assert.Equal(1, Say(Print(anna)));
        }
    }

    [Fact]
    public void A_growing_sentence_shows_a_new_number_early_but_only_the_finished_one_counts()
    {
        float[] anna = Voice(), ben = Voice(), carla = Voice();
        Say(Print(anna));
        Assert.Equal(2, Guess(Print(ben), 1.6));
        Assert.Equal(1, Guess(Print(anna), 3));
        Assert.Equal(1, Say(Print(anna), 4));
        Assert.Equal(2, Say(Print(carla)));
        Assert.Equal(3, Say(Print(ben)));
    }

    [Fact]
    public void A_short_word_never_makes_a_new_person()
    {
        float[] anna = Voice(), ben = Voice();
        Say(Print(anna));
        Say(Print(ben));
        Assert.InRange(Say(Print(Voice()), 0.5), 0, 2);
        Assert.Equal(2, Say(Print(ben, 0.4), 0.5));
        Assert.Equal(3, Say(Print(Voice())));
    }

    [Fact]
    public void Nobody_is_learned_from_a_short_first_word()
    {
        float[] anna = Voice(), ben = Voice();
        Assert.Equal(0, Guess(Print(anna, 0.4), 0.6));
        Assert.Equal(0, Say(Print(anna, 0.4), 0.5));
        Assert.Equal(1, Say(Print(anna)));
        Assert.Equal(1, Say(Print(anna)));
        Assert.Equal(2, Say(Print(ben)));
    }

    [Fact]
    public void A_voice_that_changes_slowly_stays_the_same_person()
    {
        float[] then = Voice(), later = Voice();
        for (int i = 0; i <= 100; i++)
            Assert.Equal(1, Say(Print(SpeakerTracker.OfLengthOne([.. then.Zip(later, (a, b) => a * (100 - i) + b * i)]), 0.9)));
        Assert.Equal(2, Say(Print(then, 0.9)));
    }

    [Fact]
    public void When_the_colours_run_out_the_one_silent_for_longest_gives_way()
    {
        var voices = Enumerable.Range(0, 9).Select(_ => Voice()).ToArray();
        for (int i = 0; i < 8; i++) Assert.Equal(i + 1, Say(Print(voices[i])));
        Assert.Equal(1, Say(Print(voices[0])));
        Assert.Equal(2, Say(Print(voices[8])));
        Assert.Equal(1, Say(Print(voices[0])));
        Assert.Equal(2, Say(Print(voices[8])));
    }
}
