using LiveSubs.App.Overlay;
using Xunit;

namespace LiveSubs.Tests.Overlay;

public class WholeWordsTests
{
    private const string Thai = "สวัสดีครับวันนี้เราจะพูดถึงเมืองเก่าและผู้คน";     // ... เมือง|เก่า|และ|ผู้คน

    private static IReadOnlyList<string> Keep(string text, double maxWidth, params string[] lines) =>
        WholeWords.Keep(text, lines, t => t.Length, maxWidth);

    [Fact]
    public void A_break_inside_a_thai_word_moves_to_its_start()
    {
        int cut = Thai.IndexOf("และ") + 2;
        var lines = Keep(Thai, 100, Thai[..cut], Thai[cut..]);
        Assert.Equal(["สวัสดีครับวันนี้เราจะพูดถึงเมืองเก่า", "และผู้คน"], lines);
    }

    [Fact]
    public void It_moves_to_the_end_when_the_next_line_is_full()
    {
        int cut = Thai.IndexOf("และ") + 2;
        var lines = Keep(Thai, Thai.Length - cut, Thai[(cut - 5)..cut], Thai[cut..]);
        Assert.Equal("ผู้คน", lines[1]);
    }

    [Fact]
    public void The_newest_part_alone_starts_with_a_whole_word() =>
        Assert.Equal(["และผู้คน"], Keep(Thai, 100, Thai[(Thai.IndexOf("และ") + 2)..]));

    [Fact]
    public void Good_breaks_and_other_languages_are_left_alone()
    {
        string[] thai = [Thai[..Thai.IndexOf("และ")], Thai[Thai.IndexOf("และ")..]];
        Assert.Same(thai, Keep(Thai, 100, thai));
        string[] english = ["one two", "three"];
        Assert.Same(english, Keep("zero one two three", 100, english));
        string[] other = ["not in the", "text"];
        Assert.Same(other, Keep("something else", 100, other));
    }
}
