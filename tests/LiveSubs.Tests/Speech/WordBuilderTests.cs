using LiveSubs.Core;
using LiveSubs.Engines.Speech;
using Xunit;

namespace LiveSubs.Tests.Speech;

public class WordBuilderTests
{
    static IReadOnlyList<Word> Build(params string[] tokens) =>
        WordBuilder.Build(tokens.Select((t, i) => new SpeechPiece(t, i, i + 0.5)), TimeSpan.FromSeconds(10));
    static string Join(IEnumerable<Word> words) => string.Join("|", words.Select(w => w.Text));

    [Fact]
    public void Joins_tokens_and_attaches_punctuation()
    {
        var words = Build(" Hal", "lo", ",", " Wel", "t", ".");
        Assert.Equal("Hallo,|Welt.", Join(words));
        Assert.Equal((10, 11.5), (words[0].Start.TotalSeconds, words[0].End.TotalSeconds));     // the comma is not counted
        Assert.Equal((13, 14.5), (words[1].Start.TotalSeconds, words[1].End.TotalSeconds));
    }

    [Theory]
    [InlineData("Ja?|Nein", " Ja", " ?", " Nein")]                      // French style space before ?
    [InlineData("er|sagte|„Ja“|und", " er", " sagte", " „", "Ja", "“", " und")]
    [InlineData("er|„Ja“", " er", " „", " Ja", "“")]
    [InlineData("5 %|mehr", " 5", " %", " mehr")]
    [InlineData("Wort –|Wort", " Wort", " –", " Wort")]
    [InlineData("WLAN-Kabel", " W", "LAN", "-", "K", "abel")]
    [InlineData("A|B", "A", " ", "B")]
    [InlineData("A|B", "\u2581A", "\u2581B")]
    [InlineData("今日は、|天気がいい。|はい", "今日", "は", "、", "天気", "がいい", "。", "はい")]
    [InlineData("", " .", " ♪", " ")]
    public void Splits(string expected, params string[] tokens) => Assert.Equal(expected, Join(Build(tokens)));

    [Fact]
    public void Missing_durations_get_a_frame_and_stay_in_the_window()
    {
        var pieces = ParakeetEngine.Pieces([" a", " b", "<unk>", " c"], [0f, 0.4f, 0.6f, 0.98f], [], 1.0).ToList();
        Assert.Equal([0.08, 0.48, 1.0], pieces.Select(p => Math.Round(p.End, 2)));
    }
}
