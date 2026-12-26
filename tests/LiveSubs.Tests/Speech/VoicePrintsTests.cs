using LiveSubs.Core;
using LiveSubs.Engines.Speech;
using Xunit;

namespace LiveSubs.Tests.Speech;

[Collection("Models")]
public class VoicePrintsTests
{
    private static double Likeness(float[] a, float[] b) => a.Zip(b, (x, y) => (double)x * y).Sum();

    [ModelFact(nameof(SpeechTestData.Voices), nameof(SpeechTestData.Fleurs))]
    public void The_same_person_is_more_alike_than_two_people()
    {
        using var prints = new VoicePrints(SpeechTestData.Voices);
        List<double> same = [], other = [];
        foreach (var (one, second) in SpeechTestData.TwoReaders(8))
        {
            var start = prints.Of(one[..(one.Length / 2)]);
            same.Add(Likeness(start, prints.Of(one[(one.Length / 2)..])));
            other.Add(Likeness(start, prints.Of(second)));
            Assert.Equal(1, Likeness(start, start), 3);
        }
        // Some sentences were read twice by the same person, and the recordings do not say which. So: clearly alike or clearly not.
        string numbers = $"the same person: {string.Join(' ', same.Select(s => $"{s:0.00}"))}, two readers: {string.Join(' ', other.Select(s => $"{s:0.00}"))}";
        Assert.True(same.Min() > 0.6, numbers);
        Assert.True(other.Count(l => l < 0.35) >= 4 && other.TrueForAll(l => l is < 0.35 or > 0.6), numbers);
    }

    [ModelFact(nameof(SpeechTestData.Voices))]
    public void Very_short_and_silent_sound_is_no_problem()
    {
        using var prints = new VoicePrints(SpeechTestData.Voices);
        foreach (var sound in new[] { new float[160], new float[16000], SpeechTestData.Noise(3000, 0.1f) })
            Assert.All(prints.Of(sound), x => Assert.True(float.IsFinite(x)));
    }

    [Fact]
    public void A_missing_or_broken_file_is_told()
    {
        Assert.Throws<FileNotFoundException>(() => new VoicePrints(@"C:\no\such\file.onnx"));
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "not a model");
            Assert.ThrowsAny<Exception>(() => new VoicePrints(file));
        }
        finally { File.Delete(file); }
    }
}
