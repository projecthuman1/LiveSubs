using LiveSubs.Core;
using LiveSubs.Core.Live;
using Xunit;

namespace LiveSubs.Tests.Live;

public class TextFiltersTests
{
    [Theory]
    [InlineData("Haus.", "Dann", true)]
    [InlineData("Haus?", "Dann", true)]
    [InlineData("Haus!“", "Dann", true)]
    [InlineData("Haus...", "Dann", true)]
    [InlineData("2015.", "Danach", true)]
    [InlineData("です。", "私", true)]
    [InlineData("Haus", "Dann", false)]
    [InlineData("Haus,", "Dann", false)]
    [InlineData("Was?“", "fragte", false)]
    [InlineData("z.", "B.", false)]
    [InlineData("B.", "Bonn", false)]
    [InlineData("z.B.", "Bonn", false)]
    [InlineData("Dr.", "Meier", false)]
    [InlineData("(Dr.", "Meier", false)]
    [InlineData("usw.", "Dann", false)]
    [InlineData("3.", "Oktober", false)]
    [InlineData("31.", "Dezember", false)]
    [InlineData("II.", "Weltkrieg", false)]
    [InlineData("Mr.", "Smith", false)]
    public void Sentence_ends(string word, string next, bool ends) => Assert.Equal(ends, TextFilters.EndsSentence(word, next));

    [Theory]
    [InlineData("„Haus“,", "haus")]
    [InlineData("WLAN-Türklingel.", "wlantürklingel")]
    [InlineData("5%", "5%")]
    [InlineData("–", "")]
    public void Words_are_compared_without_marks(string word, string expected) => Assert.Equal(expected, TextFilters.Normalize(word));

    [Theory]
    [InlineData("", "nein nein nein", "nein nein nein")]
    [InlineData("", "ja ja ja ja ja ja ja gut", "ja ja ja gut")]
    [InlineData("", "das ist das ist gut", "das ist das ist gut")]
    [InlineData("", "und dann ist es und dann ist es und dann ist es vorbei", "und dann ist es vorbei")]
    [InlineData("a b c a b c", "a b c a b c d", "d")]
    [InlineData("a b", "c d", "c d")]
    public void Loops_are_cut(string before, string words, string expected) =>
        Assert.Equal(expected, Join(TextFilters.CollapseLoops(Words(before), Words(words))));

    [Fact]
    public void Nobody_says_more_than_8_words_a_second()
    {
        Assert.True(TextFilters.TooFast(Words("a b c d e f g h i j k l", 0.1)));
        Assert.False(TextFilters.TooFast(Words("a b c d e f g h i j k l", 0.2)));
        Assert.False(TextFilters.TooFast(Words("ja gut", 0.05)));
    }

    [Theory]
    [InlineData("Untertitel der Amara.org-Community", true, "")]
    [InlineData("Untertitel im Auftrag des ZDF für funk, 2017", true, "")]
    [InlineData("Untertitelung des ZDF, 2020", true, "")]
    [InlineData("Untertitel von Stephanie Geiges", true, "")]
    [InlineData("Er ging heim. Untertitel von Stephanie Geiges", false, "Er ging heim.")]
    [InlineData("Copyright WDR 2021", true, "")]
    [InlineData("Subtitles by the Amara.org community", true, "")]
    [InlineData("Thanks for watching!", true, "")]
    [InlineData("Thanks for watching!", false, "Thanks for watching!")]
    [InlineData("Vielen Dank fürs Zuschauen und bis morgen", true, "Vielen Dank fürs Zuschauen und bis morgen")]
    [InlineData("Die Untertitel sind heute sehr gut.", true, "Die Untertitel sind heute sehr gut.")]
    [InlineData("Das ZDF zeigt den Film.", true, "Das ZDF zeigt den Film.")]
    public void Made_up_lines_are_removed(string text, bool alone, string expected) =>
        Assert.Equal(expected, Join(TextFilters.RemovePhantoms(Words(text), alone)));

    static List<Word> Words(string text, double each = 0.4) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Select((w, i) => new Word(w, TimeSpan.FromSeconds(i * each), TimeSpan.FromSeconds((i + 1) * each))).ToList();
    static string Join(IEnumerable<Word> words) => string.Join(' ', words.Select(w => w.Text));
}
