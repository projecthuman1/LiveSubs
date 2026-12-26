using LiveSubs.Core.Pipeline;
using Xunit;

namespace LiveSubs.Tests.Pipeline;

public class LineBreakerTests
{
    private static double Length(string s) => s.Length;

    /// <summary>Uneven letter widths plus an overlap at spaces, so summed word widths are a little wrong, as with real fonts.</summary>
    private static double Uneven(string s) => s.Sum(c => c is 'i' or 'l' or '.' or ',' ? 0.5 : c is 'm' or 'w' ? 1.6 : c == ' ' ? 0.55 : 1.0);

    private static IReadOnlyList<string> Break(string text, int width = 42, int lines = 2, IReadOnlyList<string>? drawn = null) =>
        LineBreaker.Break(text, Length, width, lines, drawn);

    [Fact]
    public void Short_text_is_one_line_and_empty_text_is_none()
    {
        Assert.Equal(["Good morning."], Break("  Good \n morning. "));
        Assert.Empty(Break("  "));
    }

    [Theory]
    [InlineData("I wanted to come over yesterday, but the train was cancelled again.",
        "I wanted to come over yesterday,", "but the train was cancelled again.")]
    [InlineData("We had to leave the house early because the water kept rising.",
        "We had to leave the house early", "because the water kept rising.")]
    [InlineData("That is all we know. The police will speak to us tomorrow.",
        "That is all we know.", "The police will speak to us tomorrow.")]
    public void Breaks_where_the_sentence_allows_it(string text, params string[] expected) => Assert.Equal(expected, Break(text));

    [Fact]
    public void Never_ends_a_line_with_an_article_or_leaves_a_short_word_alone()
    {
        Assert.Equal(["My brother finally sold", "the car to my neighbour"], Break("My brother finally sold the car to my neighbour", 28));
        foreach (string text in new[] { "He told everybody in the whole office about it", "aaaa bbbb cccc dddd eeee ffff gggg hhhh iiii jj" })
            Assert.All(Break(text, text.Length - 1), l => Assert.Contains(' ', l));
    }

    [Fact]
    public void Too_long_text_gives_its_newest_lines()
    {
        string text = string.Join(' ', Enumerable.Range(100, 40));
        var lines = Break(text, 30);
        Assert.Equal(2, lines.Count);
        Assert.EndsWith(string.Join(' ', lines), text);
        Assert.Single(Break(text, 30, 1));
        Assert.EndsWith(Break(text, 30, 1)[0], text);
        Assert.True(Break(text, 30, 1)[0].Length > 15);
    }

    [Fact]
    public void Drawn_breaks_never_move_while_text_grows()
    {
        const string text = "In the past two million years, human evolution was carried by a stable state of the biosphere, and science " +
            "now tells us that this massive carbon economy has pushed it out of that state, which nobody had expected at all.";
        foreach (int maxLines in new[] { 1, 2, 3 })
        {
            IReadOnlyList<string> drawn = [];
            for (int end = 1; end <= text.Length; end++)
            {
                if (end < text.Length && text[end] != ' ') continue;
                var next = LineBreaker.Break(text[..end], Uneven, 34, maxLines, drawn);
                Assert.InRange(next.Count, 1, maxLines);
                Assert.All(next, l => Assert.True(Uneven(l) <= 34, l));
                Assert.EndsWith(string.Join(' ', next), text[..end]);
                if (drawn.Count > 1)
                {
                    // Either the same first lines, or everything moved up by one line.
                    bool same = next.Take(drawn.Count - 1).SequenceEqual(drawn.SkipLast(1));
                    bool rolled = drawn.Count == maxLines && next.SkipLast(2).SequenceEqual(drawn.Skip(1).SkipLast(1));
                    Assert.True(same || rolled, $"{string.Join('|', drawn)} -> {string.Join('|', next)}");
                }
                // No word goes to another line, not even to give a new one company.
                if (maxLines > 1 && drawn.Count > 0) Assert.StartsWith(drawn[^1], next[next[0].StartsWith(drawn[0], StringComparison.Ordinal) ? drawn.Count - 1 : drawn.Count - 2]);
                drawn = next;
            }
        }
    }

    [Fact]
    public void Single_line_keeps_about_half_when_it_moves_on()
    {
        IReadOnlyList<string> drawn = ["aaaa bbbb cccc dddd eeee ffff"];
        Assert.Equal(["dddd eeee ffff gggg"], Break(drawn[0] + " gggg", 30, 1, drawn));
    }

    [Fact]
    public void Corrected_last_word_keeps_the_first_line()
    {
        IReadOnlyList<string> drawn = ["I wanted to come over", "yesterday but the tray"];
        Assert.Equal("I wanted to come over", Break("I wanted to come over yesterday but the train was late", drawn: drawn)[0]);
    }

    [Fact]
    public void Lines_begin_with_the_same_words_when_others_change()
    {
        IReadOnlyList<string> drawn = ["This has been a success at", "600 places where"];
        var next = Break("It has been a big success at 600 places where soldiers", drawn: drawn);
        Assert.Equal(["It has been a big success at", "600 places where soldiers"], next);
        // One more word than there is room for: then the lines are made anew.
        Assert.All(Break("It has already been an unexpectedly big success at 600 places where", drawn: drawn), l => Assert.True(l.Length <= 42));
        // The only line stays the first one.
        Assert.StartsWith("But the train was late again", Break("But the train was late again and nobody told us anything", 30, drawn: ["And the train was late again"])[0]);
    }

    [Fact]
    public void Lines_that_scrolled_begin_with_the_same_words_when_others_change()
    {
        IReadOnlyList<string> drawn = ["rules for trains will start next year in", "April"];
        Assert.Equal(["rules for trains will start next year,", "from April"],
            Break("The government said on Monday that the rules for trains will start next year, from April", drawn: drawn));
    }

    [Fact]
    public void A_word_does_not_come_down_when_the_one_after_it_goes()
    {
        IReadOnlyList<string> drawn = ["I was told yesterday that the old man", "really went home by train"];
        Assert.Equal(["He was told yesterday that the old man", "went home by train"], Break("He was told yesterday that the old man went home by train", drawn: drawn));
    }

    [Fact]
    public void Words_after_a_corrected_one_stay_in_their_line_too()
    {
        IReadOnlyList<string> drawn = ["Nobody knows what he did all this time", "he went to school yesterday, with his"];
        Assert.Equal("he walked to school yesterday, with his", Break("Nobody knows what he did all this time he walked to school yesterday, with his brother and sister", drawn: drawn)[0]);
    }

    [Fact]
    public void Lines_of_another_sentence_do_not_matter()
    {
        const string text = "Well, everybody here says I know that already, but nobody listens.";
        Assert.Equal(Break(text), Break(text, drawn: ["I know", "that"]));
        Assert.Equal(Break(text, lines: 1), Break(text, lines: 1, drawn: ["here"]));
    }

    [Fact]
    public void Narrower_window_breaks_again()
    {
        const string text = "I wanted to come over yesterday but the train was late";
        Assert.All(Break(text, 20, 4, Break(text)), l => Assert.True(l.Length <= 20));
    }

    [Fact]
    public void Text_without_spaces_and_giant_words_still_fit()
    {
        var chinese = Break("我们昨天本来想过来，但是火车又取消了，所以只好待在家里。", 16);
        Assert.Equal(["我们昨天本来想过来，", "但是火车又取消了，所以只好待在家里。"], Break("我们昨天本来想过来，但是火车又取消了，所以只好待在家里。", 18));
        Assert.All(chinese, l => Assert.DoesNotContain(l[0], "，。"));
        string giant = new('x', 95);
        Assert.Equal(giant, string.Concat(Break(giant, 40, 5)));
        Assert.All(Break("Donaudampfschifffahrtsgesellschaftskapitän 😀😀😀", 3, 50), l => Assert.True(l.Length <= 3));
        Assert.NotEmpty(Break("abc", 0));
    }
}
