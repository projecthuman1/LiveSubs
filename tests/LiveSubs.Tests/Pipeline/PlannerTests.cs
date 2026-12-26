using LiveSubs.Core;
using LiveSubs.Core.Pipeline;
using Xunit;

namespace LiveSubs.Tests.Pipeline;

public class PlannerTests
{
    private readonly List<SubtitleLine> _lines = [];
    private readonly List<string> _problems = [];

    private TranslationPlanner Planner(SubtitlePace pace = SubtitlePace.Fast, string? from = "de") =>
        new(new PipelineOptions { From = from, To = "en", Pace = pace }, _lines.Add, _problems.Add);

    private static TimeSpan Ms(int ms) => TimeSpan.FromMilliseconds(ms);
    private static CaptionUpdate Draft(long id, string text, double at = 0) => FakeSegmenter.Update(id, 1, text, false, at);
    private static CaptionUpdate Final(long id, string text, double at = 0) => FakeSegmenter.Update(id, 1, text, true, at);

    [Fact]
    public void Original_shows_at_once_with_the_previous_translation()
    {
        var p = Planner();
        p.Caption(Draft(1, "a b c d"));
        p.Done(p.Next(Ms(0), out _)!, "A B C D", false);
        p.Caption(Draft(1, "a b c d e"));
        Assert.Equal([("a b c d", ""), ("a b c d", "A B"), ("a b c d e", "A B")], _lines.Select(l => (l.Original, l.Translation)));
        Assert.Equal([1, 2, 3], _lines.Select(l => l.Revision));
    }

    [Fact]
    public void Drafts_are_paced_and_the_newest_text_wins()
    {
        var p = Planner();
        p.Caption(Draft(1, "a"));
        var job = p.Next(Ms(0), out _)!;
        p.Caption(Draft(1, "a b"));
        p.Caption(Draft(1, "a b c"));
        Assert.Null(p.Next(Ms(600), out var wake)); // one at a time
        Assert.Null(wake);
        p.Done(job, "A", false);
        Assert.Null(p.Next(Ms(499), out wake));
        Assert.Equal(Ms(500), wake);
        job = p.Next(Ms(500), out _)!;
        Assert.Equal("a b c", job.Request.Text);
        p.Done(job, "A B C", false);
        Assert.Null(p.Next(Ms(5000), out wake)); // same text is not asked twice
        Assert.Null(wake);
    }

    [Theory]
    [InlineData(SubtitlePace.Fast, "one two three four")]
    [InlineData(SubtitlePace.Steady, "one two")]
    public void Draft_hides_its_last_words(SubtitlePace pace, string expected)
    {
        var p = Planner(pace);
        p.Caption(Draft(1, "x"));
        p.Done(p.Next(Ms(0), out _)!, "one two three four five six", false);
        Assert.Equal(expected, _lines[^1].Translation);
    }

    [Fact]
    public void A_word_is_shown_once_two_drafts_agree_and_then_stays_until_two_agree_on_another()
    {
        var Next = DraftByDraft();
        Assert.Equal("the cat sat", Next("1", "the cat sat on it", 0)); // nothing to agree with yet
        Assert.Equal("the cat sat", Next("2", "the cat sat down there", 1000));
        Assert.Equal("the cat sat down there", Next("3", "the cat sat down there and slept", 2000));
        Assert.Equal("the cat sat down there", Next("4", "the cat's satisfied with it", 3000)); // one draft alone changes nothing
        Assert.Equal("the cat’s satisfied", Next("5", "the cat’s satisfied and slept", 4000));
    }

    [Fact]
    public void The_translation_does_not_stand_still_when_every_draft_is_different()
    {
        var Next = DraftByDraft();
        Assert.Equal("one two", Next("a b", "one two three four", 0));
        Assert.Equal("one two", Next("a b c d", "uno dos tres cuatro", 1000));
        Assert.Equal("eins zwei", Next("a b c d e", "eins zwei drei vier", 2000)); // three words behind the original
        Assert.Equal("eins zwei", Next("a b c d e f g", "un deux trois quatre", 3000));
        Assert.Equal("eins zwei", Next("a b c d e f g h", "eins zwei drei", 4000)); // the same words again
    }

    [Fact]
    public void A_long_line_does_not_shrink_to_the_few_words_two_drafts_agree_on()
    {
        var Next = DraftByDraft();
        Assert.Equal("where there used to be", Next("a", "where there used to be barracks and", 0));
        Assert.Equal("where there used to be", Next("a b", "Where in the past soldiers lived", 1000));
        Assert.Equal("where there used to be", Next("a b c", "Where long ago there were many barracks", 2000));     // only a capital letter
        Next = DraftByDraft();
        Assert.Equal("and we have a problem", Next("a", "and we have a problem in there", 0));
        Assert.Equal("and we have a problem", Next("a b", "But at one point we have trouble", 1000));
        Assert.Equal("But at that point we have", Next("a b c", "But at that point we have a problem", 2000));
    }

    [Fact]
    public void Drafts_that_come_seldom_are_shown_without_waiting_for_a_second_one()
    {
        var Next = DraftByDraft();
        Assert.Equal("A B", Next("a b c d", "A B C D", 0));
        Assert.Equal("A B C D E F G H", Next("a b c d e f g h i j", "A B C D E F G H I J", 4000));
        Assert.Equal("A B C D E F G H I J", Next("a b c d e f g h i j k l", "A B C D E F G H I J K L", 4700)); // often again: two have to agree
    }

    /// <summary>Gives one draft after another of the same sentence; returns the translation on screen.</summary>
    private Func<string, string, int, string> DraftByDraft()
    {
        var p = Planner();
        return (source, translation, at) =>
        {
            p.Caption(Draft(1, source));
            p.Done(p.Next(Ms(at), out _)!, translation, false);
            return _lines[^1].Translation;
        };
    }

    [Fact]
    public void In_a_pause_the_whole_translation_is_shown()
    {
        var p = Planner();
        CaptionUpdate Fixed(string text) => new(1, 1, text, "", false, default, default);
        p.Caption(Draft(1, "a b c d"));
        p.Done(p.Next(Ms(0), out _)!, "A B C D", false);
        Assert.Equal("A B", _lines[^1].Translation);
        p.Caption(Fixed("a b c d"));            // the same words, but now they are sure
        Assert.Equal("A B C D", _lines[^1].Translation);
        p.Caption(Fixed("a b c d e"));
        var job = p.Next(Ms(600), out _)!;
        p.Caption(Draft(1, "a b c d e f"));     // too late: the speaker went on
        p.Done(job, "A B X", false);
        Assert.Equal("A B C D", _lines[^1].Translation);
        Assert.False(_lines[^1].IsFinal);
    }

    [Fact]
    public void Hiding_counts_characters_in_scripts_without_spaces()
    {
        Assert.Equal(3, TextUnits.Words("我们昨天本来"));
        Assert.Equal("我们昨天本来想", TextUnits.HideLast("我们昨天本来想过来，但是", 2));
        Assert.Equal("a b", TextUnits.HideLast("a b c, d.", 2));
        Assert.Equal("", TextUnits.HideLast("a b", 4));
    }

    [Fact]
    public void Finals_go_first_in_order_and_make_the_running_draft_useless()
    {
        var p = Planner();
        p.Caption(Draft(1, "a"));
        var draft = p.Next(Ms(0), out _)!;
        Assert.False(p.RunningIsUseless);
        p.Caption(Final(1, "a b."));
        Assert.True(p.RunningIsUseless);
        p.Caption(Final(2, "c."));
        p.Caption(Draft(3, "d"));
        p.Done(draft, "late", false); // the translator did not listen to the cancel

        var first = p.Next(Ms(1), out _)!;
        Assert.Equal(("a b.", true), (first.Request.Text, first.Request.IsFinal));
        p.Done(first, "A B.", false);
        var second = p.Next(Ms(2), out _)!;
        Assert.Equal("c.", second.Request.Text);
        p.Done(second, "C.", false);
        var third = p.Next(Ms(3), out _)!;
        Assert.Equal(("d", false), (third.Request.Text, third.Request.IsFinal));
        Assert.DoesNotContain(_lines, l => l.Translation.Contains("late"));
        Assert.Equal(["A B.", "C."], _lines.Where(l => l.IsFinal).Select(l => l.Translation));
    }

    [Fact]
    public void Draft_with_the_final_words_is_used_for_the_final()
    {
        var p = Planner();
        p.Caption(Draft(1, "a b."));
        var draft = p.Next(Ms(0), out _)!;
        p.Caption(Final(1, "a b."));
        Assert.False(p.RunningIsUseless);
        p.Done(draft, "A B.", false);
        Assert.Null(p.Next(Ms(1), out _));
        Assert.Equal(("A B.", true), (_lines[^1].Translation, _lines[^1].IsFinal));
        Assert.False(p.HasFinals);
    }

    [Fact]
    public void Withdrawn_sentence()
    {
        var p = Planner();
        p.Caption(Final(1, ""));
        Assert.Empty(_lines); // never shown: nothing to say
        p.Caption(Draft(2, "Untertitel"));
        p.Done(p.Next(Ms(0), out _)!, "Subtitles by nobody", false);
        p.Caption(Final(2, ""));
        Assert.Null(p.Next(Ms(1), out _));
        Assert.Equal(("", "", true), (_lines[^1].Original, _lines[^1].Translation, _lines[^1].IsFinal));
    }

    [Fact]
    public void Problem_is_told_again_only_after_a_real_recovery()
    {
        var p = Planner();
        long id = 0;
        void Line(bool works)
        {
            p.Caption(Final(++id, "t" + id));
            p.Done(p.Next(Ms(0), out _)!, works ? "T" : null, !works);
        }
        for (int i = 0; i < 4; i++) Line(false);
        Line(true);
        Line(false);
        Assert.Single(_problems);
        for (int i = 0; i < 5; i++) Line(true);
        Line(false);
        Assert.Equal(2, _problems.Count);
        Assert.Equal(id, _lines.Count(l => l.IsFinal));
        Assert.Equal("", _lines[^1].Translation);
    }

    [Fact]
    public void A_draft_that_becomes_the_final_also_ends_the_trouble()
    {
        var p = Planner();
        p.Caption(Final(1, "a."));
        p.Done(p.Next(Ms(0), out _)!, null, broken: true);
        Assert.NotNull(p.Trouble);
        p.Caption(Draft(2, "b."));
        p.Done(p.Next(Ms(1), out _)!, "B.", false);
        p.Caption(Final(2, "b."));
        Assert.Null(p.Next(Ms(2), out _));
        Assert.Null(p.Trouble);
    }

    [Fact]
    public void Automatic_language_is_passed_on_as_unknown()
    {
        var p = Planner(from: "auto");
        p.Caption(Draft(1, "a"));
        Assert.Null(p.Next(Ms(0), out _)!.Request.From);
    }

    [Fact]
    public void Failed_final_keeps_the_best_draft()
    {
        var p = Planner();
        p.Caption(Draft(1, "a b c"));
        p.Done(p.Next(Ms(0), out _)!, "A B C", false);
        p.Caption(Final(1, "a b c d."));
        p.Done(p.Next(Ms(1), out _)!, null, true);
        Assert.Equal(("a b c d.", "A B C", true), (_lines[^1].Original, _lines[^1].Translation, _lines[^1].IsFinal));
    }

    [Fact]
    public void Trouble_lasts_until_the_first_good_final()
    {
        int back = 0;
        var p = new TranslationPlanner(new PipelineOptions { From = "de", To = "en" }, _lines.Add, _problems.Add, () => back++);
        long id = 0;
        void Line(bool works)
        {
            p.Caption(Final(++id, "t" + id));
            p.Done(p.Next(Ms(0), out _)!, works ? "T" : null, !works);
        }
        Line(true);
        Assert.Null(p.Trouble);
        Line(false);
        Line(false);
        Assert.Equal((TranslationPlanner.TranslationProblem, 0), (p.Trouble, back));
        Line(true);
        Line(true);
        Assert.Equal((null, 1), (p.Trouble, back));
        Line(false); // told only once, but the trouble is there
        Assert.Single(_problems);
        Assert.NotNull(p.Trouble);
        p.Caption(Draft(++id, "a b"));
        p.Done(p.Next(Ms(0), out _)!, "A B", false);
        p.Caption(Final(id, "a b")); // the draft already had these words
        p.Next(Ms(1), out _);
        Assert.Equal((null, 2), (p.Trouble, back));
    }
}
