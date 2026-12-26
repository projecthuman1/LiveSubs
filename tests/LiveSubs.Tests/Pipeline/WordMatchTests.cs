using LiveSubs.Core.Pipeline;
using Xunit;

namespace LiveSubs.Tests.Pipeline;

public class WordMatchTests
{
    [Theory]
    [InlineData("he went and slept", "He went, and slept!", "00 11 22 33")]
    [InlineData("I saw a horse there", "I saw a big house there", "00 11 22 45")]
    [InlineData("don't", "don’t", "00")]
    [InlineData("a b", "c d", "")]
    [InlineData("", "c d", "")]
    public void Words_in_common(string a, string b, string pairs) => Assert.Equal(pairs, Text(WordMatch.Common(WordMatch.Words(a), WordMatch.Words(b))));

    [Theory]
    [InlineData("and he slept and we", "and we waited", "30 41")]      // not the first "and"
    [InlineData("I saw a horse there", "I saw a house there", "00 11 22 44")]
    [InlineData("the cat the", "the dog the", "00 22")]
    [InlineData("The man in the", "The woman is here", "00")]
    [InlineData("It is what it is", "It is not", "00 11")]
    [InlineData("no no no", "no no", "00 11")]
    [InlineData("a b c", "a b c d", "00 11 22")]
    public void A_line_that_lost_its_start(string a, string b, string pairs) => Assert.Equal(pairs, Text(WordMatch.CommonOrScrolled(WordMatch.Words(a), WordMatch.Words(b))));

    private static string Text(List<(int A, int B)> pairs) => string.Join(' ', pairs.Select(p => $"{p.A}{p.B}"));
}
