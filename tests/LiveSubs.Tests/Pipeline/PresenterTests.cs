using LiveSubs.Core;
using LiveSubs.Core.Pipeline;
using Xunit;

namespace LiveSubs.Tests.Pipeline;

public class PresenterTests
{
    private TimeSpan _now = TimeSpan.FromSeconds(100);
    private readonly PresenterOptions _options = new();
    private readonly SubtitlePresenter _presenter;
    private int _revision;

    public PresenterTests() => _presenter = new SubtitlePresenter(_options, () => _now);

    private void Push(long id, string original, string translation, bool final = false) =>
        _presenter.Push(new SubtitleLine(id, ++_revision, original, translation, final, default, default));

    private static (string Original, string Translation, bool Visible, bool Growing) Live(PresenterFrame f) => (f.Original, f.Translation, f.Visible, f.Growing);

    private static string Above(PresenterFrame f) => string.Join(" / ", f.Earlier.Select(e => e.Text));

    private PresenterFrame After(double seconds) { _now += TimeSpan.FromSeconds(seconds); return _presenter.Tick(); }

    [Fact]
    public void Draft_grows_then_final_goes_away_after_speech()
    {
        Assert.False(After(0).Visible);
        Push(1, "Guten", "");
        Assert.Equal(("Guten", "", true, true), Live(After(0)));
        Push(1, "Guten Morgen", "Good");
        Assert.Equal(("Guten Morgen", "Good", true, true), Live(After(0.5)));
        Push(1, "Guten Morgen.", "Good morning.", true);
        Assert.Equal(("Guten Morgen.", "Good morning.", true, false), Live(After(0)));
        Assert.True(After(2.4).Visible);
        Assert.False(After(0.2).Visible);
    }

    [Fact]
    public void Who_speaks_goes_along_and_is_nothing_new_to_read()
    {
        SubtitleLine Line(long id, string text, int speaker, bool final) => new(id, ++_revision, text, text.ToUpperInvariant(), final, default, default) { Speaker = speaker };
        _presenter.Push(Line(1, "eins", 0, false));
        Assert.Equal(0, After(0).Speaker);
        _presenter.Push(Line(1, "eins zwei " + new string('a', 40), 2, true));
        Assert.Equal(2, After(0).Speaker);
        _presenter.Push(Line(2, "drei", 1, false));
        var frame = After(1);
        Assert.Equal((1, 2), (frame.Speaker, frame.Earlier.Single().Speaker));
        _presenter.SetSpeaker(1, 3);        // known after the final line
        frame = After(0);
        Assert.Equal((1, 3), (frame.Speaker, frame.Earlier.Single().Speaker));
        _presenter.Push(Line(2, "drei", 1, true));
        After(3);
        Assert.False(After(3).Visible);
        _presenter.SetSpeaker(2, 1);        // gone already

        _presenter.Push(Line(3, "vier", 1, true));
        Assert.Equal(1, After(0).Speaker);
        After(2.4);
        _presenter.SetSpeaker(3, 2);
        Assert.Equal(2, After(0).Speaker);
        Assert.False(After(0.2).Visible);
    }

    [Fact]
    public void Long_final_gets_reading_time_when_nothing_waits()
    {
        Push(1, "x", new string('a', 60), true);
        After(0);
        Assert.True(After(3.9).Visible);
        Assert.False(After(0.2).Visible);
    }

    [Fact]
    public void Finished_sentence_moves_up_when_the_next_one_has_a_translation()
    {
        string first = new('a', 40);
        Push(1, "eins", first, true);
        After(0);
        Push(2, "zwei", "");
        var frame = After(0.9);         // the original alone is not worth it, this one can still be read
        Assert.Equal(("eins", ""), (frame.Original, Above(frame)));
        Push(2, "zwei drei", "two");
        frame = After(0);
        Assert.Equal((2, "zwei drei", "two", first), (frame.Id, frame.Original, frame.Translation, Above(frame)));
        Push(2, "zwei drei vier", "two three");
        Assert.Equal(first, Above(After(1.9)));
        Assert.Equal("", Above(After(0.2)));        // 40 characters, calmly read
        Assert.Equal("two three", After(0).Translation);
    }

    [Fact]
    public void Sentence_that_was_read_does_not_move_up()
    {
        Push(1, "eins", "one", true);
        After(0);
        Push(2, "zwei", "two");
        var frame = After(1.5);
        Assert.Equal(("two", ""), (frame.Translation, Above(frame)));
    }

    [Fact]
    public void Corrected_words_get_their_time_again()
    {
        string start = new('a', 20), wrong = new('b', 20), right = new('c', 20);
        Push(1, "eins", start + " " + wrong);
        After(0);
        After(5);
        Push(1, "eins", start + " " + right, true);
        After(0);
        Push(2, "zwei", "two");
        Assert.Equal(start + " " + right, Above(After(0.1)));
        Push(2, "zwei", string.Join(' ', Enumerable.Repeat("two", 13)), true);
        After(0);
        Push(3, "drei", "three " + wrong + wrong);          // needs the place, but the new words take a second
        Assert.StartsWith(start, Above(After(0.8)));
        Push(4, "vier", "");
        Assert.DoesNotContain(start, Above(After(1.2)));
    }

    [Fact]
    public void Final_like_the_draft_was_read_before()
    {
        string text = new('a', 84);
        Push(1, "eins", text);
        After(0);
        After(6);
        Push(1, "eins", text, true);
        After(0);
        Push(2, "zwei", "two");
        var frame = After(0);
        Assert.Equal(("two", ""), (frame.Translation, Above(frame)));
    }

    [Fact]
    public void Two_short_sentences_fit_above_and_the_oldest_goes_first()
    {
        string[] lines = ["Where have you been all this time?", "At home, where else should I have been?", "I do not believe a single word."];
        for (int i = 1; i <= 3; i++) { Push(i, "o" + i, lines[i - 1], true); After(0.6); }
        Assert.Equal((lines[0] + " / " + lines[1], lines[2]), (Above(After(0)), After(0).Translation));
        Push(4, "o4", "So");            // only two fit, and the first one was read by now
        Assert.Equal(lines[1] + " / " + lines[2], Above(After(0.6)));
    }

    [Fact]
    public void Next_sentence_is_held_only_so_long_for_one_that_is_not_read()
    {
        Push(1, "eins", new string('a', 84), true);
        After(0);
        Push(2, "zwei", new string('b', 84), true);
        Assert.Equal(2, After(0.5).Id);
        Push(3, "drei", "three");
        After(0);
        Assert.Equal(2, After(2.9).Id);     // 84 characters take 4.2 seconds
        Assert.Equal(3, After(0.2).Id);
    }

    [Fact]
    public void Late_final_corrects_the_sentence_above()
    {
        Push(1, "eins", "on");
        After(0);
        Push(2, "zwei", "");
        Assert.Equal("eins", After(0.9).Original);
        var frame = After(0.2);
        Assert.Equal(("zwei", "on"), (frame.Original, Above(frame)));
        Push(1, "eins", "one", true);
        Assert.Equal("one", Above(After(0.5)));
        Assert.Equal("one", Above(After(0.1)));
        Assert.Equal("", Above(After(1)));
    }

    [Fact]
    public void Translation_that_comes_late_waits_for_the_one_above_to_be_read()
    {
        string first = new('a', 80);
        Push(1, "eins", first);
        After(0);
        Push(2, "zwei", "");
        Assert.Equal(first, Above(After(1)));
        Push(3, "drei", "");
        After(0);
        Assert.Equal(3, After(1).Id);       // nothing to see of the second one yet
        Push(1, "eins", new string('b', 80), true);
        After(0);
        Push(2, "zwei", "two", true);
        Assert.DoesNotContain("two", Above(After(2.5)));
        Assert.Equal("two", Above(After(1.6)));
    }

    [Fact]
    public void Long_final_without_a_draft_comes_in_pieces()
    {
        string text = string.Join(' ', Enumerable.Range(10, 40));       // 119 characters
        Push(1, "eins", "");
        After(0);
        Push(1, "eins", text, true);
        var frame = After(0);
        Assert.StartsWith(frame.Translation + " ", text);
        frame = After(0.6);
        Assert.Equal(text, Above(frame) + " " + frame.Translation);
        Assert.Equal("eins", frame.Original);
        Assert.False(After(8).Visible);
    }

    private static string Count(int words) => string.Join(' ', Enumerable.Range(10, words));       // 14 words fill a line

    /// <summary>Everything that was on screen for some seconds, only the last two lines of each text.</summary>
    private HashSet<string> Seen(double seconds)
    {
        var seen = new HashSet<string>();
        for (double t = 0; t < seconds; t += 0.1)
        {
            var frame = After(0.1);
            foreach (var text in frame.Earlier.Select(e => e.Text).Append(frame.Translation))
                seen.UnionWith(LiveSubs.Core.Pipeline.LineBreaker.Break(text, s => s.Length, 42, 2).SelectMany(l => l.Split(' ')));
        }
        return seen;
    }

    [Fact]
    public void Long_final_after_a_short_draft_shows_every_word()
    {
        Push(1, "eins", "10");
        After(0);
        Push(1, "eins", Count(70), true);
        Assert.Superset(Count(70).Split(' ').ToHashSet(), Seen(15));
    }

    [Fact]
    public void Long_final_that_comes_late_shows_every_word_above()
    {
        Push(1, "eins", "");
        After(0);
        Push(2, "zwei", "");
        After(1);
        Assert.Equal("zwei", After(0.1).Original);
        Push(1, "eins", Count(50), true);
        Push(2, "zwei drei", "two");
        Assert.Superset(Count(50).Split(' ').ToHashSet(), Seen(12));
    }

    [Fact]
    public void Middle_of_a_long_sentence_comes_back_after_a_shorter_draft()
    {
        Push(1, "eins", Count(75));                     // three parts
        After(0);
        After(0.6);
        Push(1, "eins zwei", "10 11 12");
        After(0.1);
        After(0.6);
        Push(1, "eins zwei drei", Count(75), true);
        Assert.Superset(Count(75).Split(' ').Skip(28).ToHashSet(), Seen(15));
    }

    [Fact]
    public void Original_goes_on_when_the_draft_gets_shorter_than_its_first_part()
    {
        Push(1, "eins", Count(40));
        After(0);
        Assert.NotEmpty(Above(After(0.6)));
        Push(1, "eins zwei", "10 11 12");
        var frame = After(0.1);
        Assert.Equal(("eins zwei", "", true), (frame.Original, frame.Translation, frame.Visible));
    }

    [Fact]
    public void Sentences_that_come_late_above_keep_their_order()
    {
        Push(1, "eins", "");
        After(0);
        Push(2, "zwei", "");
        After(1.1);
        Push(3, "drei", "");
        Assert.Equal("drei", After(1.1).Original);
        Push(1, "eins", Count(110), true);              // four parts
        After(0.1);
        Push(2, "zwei", "two", true);
        bool two = false;
        for (double t = 0; t < 20; t += 0.1)
        {
            string above = Above(After(0.1));
            two |= above.Contains("two");
            if (two) Assert.DoesNotMatch("(^|/ )[0-9]+( [0-9]+)*$", above);       // nothing of the first one below or after it
        }
        Assert.True(two);
    }

    [Fact]
    public void Draft_that_grew_long_while_it_waited_begins_at_the_beginning()
    {
        _options.EarlierLines = 0;
        Push(1, "eins", new string('a', 84), true);
        After(0);
        Push(2, "zwei", Count(10));
        After(1);
        Push(2, "zwei drei", Count(40));
        Assert.StartsWith("a", After(1.9).Translation);
        var frame = After(0.2);
        Assert.StartsWith("10 11", frame.Translation);
        Assert.True(frame.Translation.Length <= 84);
        // The final changes the start, which can still be seen, and the end, which is still to come.
        Push(2, "zwei drei vier.", "AA " + Count(41)[3..] + " end.", true);
        Assert.StartsWith("AA 11", After(0).Translation);
        Assert.Contains("end.", Seen(8));
    }

    [Fact]
    public void Two_sentences_are_not_read_at_the_same_time()
    {
        Push(1, "eins", new string('a', 40), true);
        After(0);
        Push(2, "zwei", new string('b', 40), true);
        After(0.5);
        Push(3, "drei", new string('c', 84), true);
        Assert.Equal(3, After(0.5).Id);
        Push(4, "vier", "four");                        // needs the place of both
        Assert.Equal(3, After(2.9).Id);                 // 80 characters take 4 seconds
        Assert.Equal(4, After(0.2).Id);
    }

    [Fact]
    public void Draft_that_was_hidden_does_not_come_back_above()
    {
        Push(1, "eins", "one half");
        After(0);
        Assert.False(After(7.1).Visible);
        After(2);
        Push(2, "zwei", "two");
        var frame = After(0);
        Assert.Equal(("two", ""), (frame.Translation, Above(frame)));
        Push(1, "eins", "one whole.", true);
        Assert.Equal("one whole.", Above(After(0.1)));
    }

    [Fact]
    public void Without_room_above_the_sentence_keeps_its_place_until_it_is_read()
    {
        _options.EarlierLines = 0;
        Push(1, "eins", new string('a', 50), true);
        After(0);
        Push(2, "zwei drei", "two");
        Assert.Equal("eins", After(2.4).Original);
        var frame = After(0.2);
        Assert.Equal(("zwei drei", ""), (frame.Original, Above(frame)));
    }

    [Fact]
    public void Nothing_stays_above_when_the_room_goes()
    {
        Push(1, "eins", new string('a', 80), true);
        After(0);
        Push(2, "zwei", "two");
        Assert.NotEmpty(After(0.6).Earlier);
        _options.EarlierLines = 0;
        Assert.Empty(After(0).Earlier);
    }

    [Fact]
    public void Short_last_sentence_does_not_take_the_one_above_with_it()
    {
        string first = new('a', 84);
        Push(1, "eins", first, true);
        After(0);
        Push(2, "zwei", "two", true);
        After(0.5);
        Assert.Equal(first, Above(After(3.6)));     // 84 characters take 4.2 seconds, "two" alone would be gone after 2.5
        Assert.False(After(0.3).Visible);
    }

    [Fact]
    public void When_behind_every_sentence_is_shown_but_shorter()
    {
        for (int i = 1; i <= 8; i++) Push(i, "o" + i, "t" + i, true);
        var seen = new List<string>();
        double seconds = 0;
        for (; seen.Count < 8; seconds += 0.05)
            if (After(0.05).Translation is var t && seen.LastOrDefault() != t) seen.Add(t);
        Assert.Equal(Enumerable.Range(1, 8).Select(i => "t" + i), seen);
        Assert.InRange(seconds, 2, 5);
    }

    [Fact]
    public void Missing_final_is_given_up_after_a_while()
    {
        Push(1, "eins", "on");
        After(0);
        Push(2, "zwei", "");
        Assert.Equal("on", Above(After(1)));
        Assert.Equal("on", Above(After(4.9)));
        Assert.Equal("", Above(After(0.2)));
        Push(1, "eins", "too late", true);
        Assert.Equal("", Above(After(0.1)));
    }

    [Fact]
    public void Draft_without_news_hides_after_seven_seconds_and_comes_back()
    {
        Push(1, "eins", "one");
        After(0);
        Push(1, "eins", "one"); // no news
        Assert.True(After(6.9).Visible);
        Assert.False(After(0.2).Visible);
        Push(1, "eins zwei", "one");
        Assert.True(After(0).Visible);
    }

    [Fact]
    public void Withdrawn_draft_disappears_at_once()
    {
        Push(1, "Untertitel", "Sub");
        After(0);
        Push(1, "", "", true);
        Assert.Equal(PresenterFrame.Hidden, After(0));
    }

    [Fact]
    public void Same_language_shows_the_text_once_and_original_can_be_off()
    {
        Push(1, "Hello", "Hello", true);
        Assert.Equal(("", "Hello", true, false), Live(After(0)));
        _presenter.Clear();
        _options.ShowOriginal = false;
        Push(1, "Hallo", "");
        Assert.False(After(0).Visible);
        Push(1, "Hallo du", "Hello");
        Assert.True(After(0).Visible);
    }

    [Fact]
    public void Clear_allows_the_same_ids_again()
    {
        Push(1, "alt", "old", true);
        After(0);
        _presenter.Clear();
        Assert.False(After(0).Visible);
        Push(1, "neu", "new");
        Assert.Equal("new", After(0).Translation);
    }

    [Fact]
    public void Originals_keep_pace_while_the_translator_is_stuck()
    {
        for (int id = 1; id <= 20; id++)
        {
            Push(id, "s" + id, "");
            for (int i = 0; i < 30; i++)
            {
                var frame = After(0.1);
                Assert.True(frame.Visible);
                Assert.InRange(id - int.Parse(frame.Original[1..]), 0, 1);
            }
        }
        for (int id = 1; id <= 20; id++) Push(id, "s" + id, "t" + id, true); // it works again
        Assert.Equal("t20", After(0).Translation);
    }

    [Fact]
    public void Sentence_after_a_long_silence_does_not_wait_for_a_missing_translation()
    {
        Push(1, "eins", "");
        After(0);
        Assert.False(After(7.5).Visible);
        Push(2, "zwei", "");
        Assert.Equal("zwei", After(0).Original);
    }

    [Fact]
    public void Originals_follow_each_other_when_translations_fail()
    {
        Push(1, new string('x', 80), "", true);
        After(0);
        Push(2, "zwei", ""); // no translation to wait for, only reading time
        Assert.Equal("", After(3.9).Translation);
        Assert.Equal("zwei", After(0.2).Original);
    }

    [Fact]
    public void Withdrawn_draft_does_not_shorten_the_sentence_before_it()
    {
        Push(1, "eins", new string('a', 60), true);
        After(0);
        Push(2, "Untertitel", "");
        Push(2, "", "", true);
        Assert.Equal("eins", After(3.9).Original);
        Assert.False(After(0.2).Visible);
    }
}
