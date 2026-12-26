using System.Runtime.CompilerServices;
using LiveSubs.Core;
using LiveSubs.Core.Live;
using Xunit;

namespace LiveSubs.Tests.Live;

public class LiveSegmenterTests
{
    static readonly string[] Lexicon = "der die das Haus Hund geht läuft schnell sehr heute morgen über unter Baum Straße kommt sieht wir ihr alle nie wieder grün Wasser".Split(' ');

    /// <summary>Sentences back to back without a single pause, now and then with a word said twice.</summary>
    internal static Speech NonStop(double seconds, int seed, int maxWords = 14)
    {
        var random = new Random(seed);
        var speech = new Speech().Pause(0.5);
        while (speech.Now < seconds)
        {
            var words = Enumerable.Range(0, random.Next(3, maxWords)).Select(_ => Lexicon[random.Next(Lexicon.Length)]).ToList();
            if (random.Next(4) == 0) words.Insert(1, words[0]);
            words[0] = char.ToUpper(words[0][0]) + words[0][1..];
            words[^1] += ".";
            speech.Say(string.Join(' ', words), 0.15 + random.NextDouble() * 0.35);
        }
        return speech;
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 0.05)]
    [InlineData(3, 0.05)]
    [InlineData(4, 0.05)]
    public async Task Minutes_without_a_pause_lose_and_double_nothing(int seed, double jitter)
    {
        var speech = NonStop(150, seed);
        var bench = await new Bench(speech, new(speech) { Jitter = jitter }).RunAsync();
        Assert.Equal(speech.Text, bench.FinalText);
        Assert.Equal(speech.Words.Count(w => w.Text.EndsWith('.')), bench.Finals.Count());
        Assert.All(bench.Updates, u => Assert.True(u.At - u.Update.Start.TotalSeconds < 12, "a sentence came late"));
    }

    [Fact]
    public async Task Updates_come_right_after_the_words()
    {
        var speech = NonStop(60, 5);
        var bench = await new Bench(speech, new(speech)).RunAsync();
        var delays = bench.Updates.Where(u => !u.Update.IsFinal && u.Update.Tail.Length > 0).Select(u => u.At - u.Update.End.TotalSeconds);
        Assert.All(delays, d => Assert.InRange(d, -0.01, 0.8));
        Assert.InRange(bench.Updates[0].At, 1, 2);
    }

    [Fact]
    public async Task A_word_is_fixed_only_when_two_decodes_agree()
    {
        var speech = new Speech().Pause(0.5).Say("eins zwei drei vier fünf sechs sieben acht neun.");
        // The third word is heard differently until the fifth decode.
        var engine = new FakeEngine(speech)
        {
            Change = (n, _, _, words) => { if (n < 5 && words.Count > 2) words[2] = words[2] with { Text = "falsch" + n }; return words; },
        };
        var bench = await new Bench(speech, engine).RunAsync();
        Assert.Equal(speech.Text, bench.FinalText);
        Assert.Contains(bench.Updates, u => u.Update.Committed == "eins zwei" && u.Update.Tail.StartsWith("falsch"));
        Assert.DoesNotContain(bench.Updates, u => u.Update.Committed.Contains("falsch"));
        Assert.Equal("", bench.Updates[0].Update.Committed);
    }

    [Fact]
    public async Task Abbreviations_and_dates_do_not_end_a_sentence()
    {
        const string first = "Am 3. Oktober kam Dr. Meier z. B. nach Bonn usw. und blieb.", second = "Dann ging er heim.";
        var speech = new Speech().Pause(0.5).Say(first + " " + second, 0.3);
        var bench = await new Bench(speech, new(speech)).RunAsync();
        Assert.Equal([first, second], bench.Finals);
    }

    [Fact]
    public async Task Long_sentence_is_cut_at_the_last_comma()
    {
        var speech = new Speech().Pause(0.5).Say("a1 a2 a3 a4 a5 a6, b1 b2 b3 b4 b5 b6, c1 c2 c3 c4 c5 c6 c7 c8 c9 d1 d2 d3 d4");
        var bench = await new Bench(speech, new(speech)).RunAsync();
        Assert.Equal(speech.Text + ".", bench.FinalText);
        Assert.Equal("a1 a2 a3 a4 a5 a6, b1 b2 b3 b4 b5 b6,", bench.Finals.First());
    }

    [Fact]
    public async Task Without_a_comma_the_cut_is_in_the_longest_pause()
    {
        var speech = new Speech().Pause(0.5).Say("a1 a2 a3 a4 a5 a6 a7 a8 a9 b1").Pause(0.2).Say("b2 b3 b4 b5 b6").Pause(0.4)
            .Say("b7 b8 b9 c1 c2 c3 c4 c5 c6 c7 c8 c9 d1 d2 d3 d4 d5 d6");
        var bench = await new Bench(speech, new(speech)).RunAsync();
        Assert.Equal(speech.Text + ".", bench.FinalText);
        Assert.EndsWith("b5 b6", bench.Finals.First());
    }

    [Fact]
    public async Task Without_any_pause_the_cut_is_at_the_last_fixed_word()
    {
        var speech = new Speech().Pause(0.5).Say(string.Join(' ', Enumerable.Range(100, 120).Select(i => "w" + i)), 0.35);
        var bench = await new Bench(speech, new(speech)).RunAsync();
        Assert.Equal(speech.Text + ".", bench.FinalText);
        Assert.All(bench.Updates.Where(u => u.Update.IsFinal).SkipLast(1), u => Assert.InRange((u.Update.End - u.Update.Start).TotalSeconds, 11, 15));
    }

    [Fact]
    public async Task Words_that_never_agree_are_fixed_after_4_seconds()
    {
        var speech = new Speech().Pause(0.5).Say(string.Join(' ', Enumerable.Range(100, 80).Select(i => "w" + i)), 0.4);
        var engine = new FakeEngine(speech) { Change = (n, _, _, words) => words.ConvertAll(w => w with { Text = w.Text.TrimEnd('.') + "x" + n }) };
        var bench = await new Bench(speech, engine).RunAsync();
        Assert.Equal(speech.Words.Select(w => w.Text), bench.FinalText.Split(' ').Select(w => w[..4]));
        Assert.All(bench.Updates, u => Assert.InRange(u.Update.Tail.Split(' ').Length, 0, 11));
    }

    [Fact]
    public async Task Silence_ends_the_sentence_with_one_padded_decode()
    {
        var speech = new Speech().Pause(0.5).Say("eins zwei drei vier fünf").Pause(1.5).Say("sechs sieben acht");
        var engine = new FakeEngine(speech);
        var bench = await new Bench(speech, engine).RunAsync();
        Assert.Equal(["eins zwei drei vier fünf.", "sechs sieben acht."], bench.Finals);
        var first = bench.Updates.First(u => u.Update.IsFinal);
        Assert.InRange(first.At - 2.5, 0.6, 0.75);
        // It begins soon after the voice stops, long before the sentence ends, and nothing is decoded a second time.
        var padded = Assert.Single(engine.Decodes, d => d.To.TotalSeconds < 4 && Padded(d.Samples));
        Assert.InRange(padded.To.TotalSeconds, 2.5 + 0.15 + 0.3, 2.5 + 0.25 + 0.3);
        Assert.DoesNotContain(engine.Decodes, d => d.To > padded.To && d.To.TotalSeconds < 4);

        static bool Padded(float[] s) => s[^4800..].All(x => x == 0) && s[^4801] != 0;
    }

    [Theory]
    [InlineData(1.1, new[] { "Dann kam ein Mann namens Aristarch." })]
    [InlineData(2.0, new[] { "Dann kam ein Mann namens", "Aristarch." })]
    public async Task A_short_pause_in_the_middle_of_a_sentence_does_not_end_it(double pause, string[] expected)
    {
        var speech = new Speech().Pause(0.5).Say("Dann kam ein Mann namens").Pause(pause).Say("Aristarch.").Pause(2);
        // Real engines leave out the full stop when the voice stays up.
        var engine = new FakeEngine(speech) { Change = (_, _, _, words) => words.ConvertAll(w => w.Text == "namens." ? w with { Text = "namens" } : w) };
        var bench = await new Bench(speech, engine).RunAsync();
        Assert.Equal(expected, bench.Finals);
        Assert.Contains(bench.Updates, u => u.Update.Committed.EndsWith("namens") && u.At < 2.5 + 0.8);
    }

    [Fact]
    public async Task A_sentence_ends_also_when_music_hides_the_silence()
    {
        var speech = new Speech().Pause(0.5).Say("Das war alles für heute.").Pause(6).Say("Bis morgen.").Pause(1);
        var bench = await new Bench(speech, new(speech), new FakeVad(speech, _ => true)).RunAsync();
        Assert.Equal(["Das war alles für heute.", "Bis morgen."], bench.Finals);
        Assert.InRange(bench.Updates.First(u => u.Update.IsFinal).At - speech.Words[4].End.TotalSeconds, 0.8, 1.8);
    }

    [Fact]
    public async Task A_full_stop_that_comes_out_later_still_ends_the_sentence()
    {
        var speech = new Speech().Pause(0.5).Say("Wir schneiden das raus. Nein, ich dachte, wir haben hier Kultur und noch viel mehr als das.", 0.3);
        // At first the engine hears one long sentence. A full stop in a single decode does not count.
        var engine = new FakeEngine(speech)
        {
            Change = (n, _, _, words) => n is 3 or > 4 ? words : words.ConvertAll(w => w.Text == "raus." ? w with { Text = "raus," } : w),
        };
        var bench = await new Bench(speech, engine).RunAsync();
        Assert.Equal(["Wir schneiden das raus.", "Nein, ich dachte, wir haben hier Kultur und noch viel mehr als das."], bench.Finals);
        Assert.Contains(bench.Updates, u => u.Update.Committed.StartsWith("Wir schneiden das raus, Nein,"));
    }

    [Fact]
    public async Task Unclear_words_do_not_hold_up_a_sentence_after_the_next_one_began()
    {
        var speech = new Speech().Pause(0.5).Say("Ist das jetzt hier nur anders? Ich habe es Ihnen gerade erklärt und sage es noch einmal für alle.", 0.35);
        var engine = new FakeEngine(speech) { Change = (n, _, _, words) => words.ConvertAll(w => w.Text == "anders?" ? w with { Text = $"wort{n}?" } : w) };
        var bench = await new Bench(speech, engine).RunAsync();
        Assert.Equal(2, bench.Finals.Count());
        Assert.InRange(bench.Updates.First(u => u.Update.IsFinal).At - speech.Words[5].End.TotalSeconds, 0.5, 2.2);
    }

    [Theory]
    [InlineData(0.2)] [InlineData(0.3)] [InlineData(0.45)]
    public async Task Short_pauses_lose_and_double_nothing(double pause)
    {
        var speech = new Speech().Pause(0.5);
        foreach (var part in new[] { "Eins Zwei", "Drei Vier Fünf", "Sechs", "Sieben Acht Neun Zehn", "Elf Zwölf." }) speech.Say(part).Pause(pause);
        // The fake engine puts a full stop behind the last word in every pause, as real ones like to do.
        var bench = await new Bench(speech, new(speech) { Jitter = 0.05 }).RunAsync();
        Assert.Equal(speech.Words.Select(w => TextFilters.Normalize(w.Text)), bench.FinalText.Split(' ').Select(TextFilters.Normalize));
        Assert.Single(bench.Finals);
    }

    [Fact]
    public async Task A_short_last_word_is_not_lost_when_decodes_take_long()
    {
        for (var start = 0.5; start < 1.5; start += 0.1)
        {
            var speech = new Speech().Pause(start).Say("wir gehen jetzt alle zusammen nach Hause").Say("nein.", 0.25).Pause(2);
            // Real engines can swallow a word at the very end of the window.
            var engine = new FakeEngine(speech)
            {
                Change = (_, _, to, words) => words.Where(w => !w.Text.StartsWith("ne") || w.End < to - TimeSpan.FromSeconds(0.15)).ToList(),
            };
            var bench = await new Bench(speech, engine) { DecodeTime = 0.4 }.RunAsync();
            Assert.EndsWith("nein.", bench.FinalText);
        }
    }

    [Fact]
    public async Task A_softly_spoken_last_word_is_not_lost_when_the_voice_detector_misses_it()
    {
        for (var start = 0.5; start < 1.5; start += 0.1)
        {
            var speech = new Speech().Pause(start).Say("weil er das Buch schon herausgebracht").Pause(0.15).SaySoftly("hat.", 0.44).Pause(2);
            var bench = await new Bench(speech, new(speech)) { DecodeTime = 0.2 }.RunAsync();
            Assert.EndsWith("hat.", bench.FinalText);
        }
    }

    [Fact]
    public async Task A_short_answer_is_not_lost_and_a_click_is_ignored()
    {
        var speech = new Speech().Pause(2).Say("Ja.", 0.35).Pause(2);
        var engine = new FakeEngine(speech);
        var bench = await new Bench(speech, engine, new FakeVad(speech, t => t is > 0.5 and < 0.6)).RunAsync();
        Assert.Equal(["Ja."], bench.Finals);
        Assert.Single(engine.Decodes);
    }

    [Fact]
    public async Task End_of_audio_ends_the_sentence()
    {
        var speech = new Speech().Pause(0.5).Say("eins zwei drei vier fünf sechs");
        var bench = await new Bench(speech, new(speech)).RunAsync(tail: 0);
        Assert.Equal("eins zwei drei vier fünf sechs.", bench.FinalText);
    }

    [Fact]
    public async Task Skipped_words_are_found_by_a_closer_look()
    {
        var speech = new Speech().Pause(0.5).Say("a1 a2 a3 a4 a5 a6 a7 a8 a9 b1 b2 b3 b4 b5 b6 b7 b8 b9 c1 c2");
        var from = speech.Words[5].Start;
        var to = speech.Words[10].End;
        var engine = new FakeEngine(speech)
        {
            // Swallows a6..b2 unless the window is only a little wider than that.
            Change = (_, a, b, words) => b - a < TimeSpan.FromSeconds(4) && a > TimeSpan.FromSeconds(1) ? words
                : words.Where(w => w.End <= from || w.Start >= to).ToList(),
        };
        var bench = await new Bench(speech, engine).RunAsync();
        Assert.Equal(speech.Text + ".", bench.FinalText);
        Assert.Single(engine.Decodes, d => d.To - d.From < TimeSpan.FromSeconds(4) && d.From > TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Words_survive_when_the_engine_swallows_the_start_of_the_window()
    {
        var speech = new Speech().Pause(0.5).Say("eins zwei drei vier fünf sechs sieben. Dann kam noch einer und ging wieder.", 0.3);
        var engine = new FakeEngine(speech)
        {
            // As seen with Parakeet: for some decodes nothing before "Dann" comes out, not even words it had before.
            Change = (_, _, to, words) => to.TotalSeconds is > 3.2 and < 5 ? words.Where(w => w.Start.TotalSeconds > 2.55).ToList() : words,
        };
        var bench = await new Bench(speech, engine).RunAsync();
        Assert.Equal(["eins zwei drei vier fünf sechs sieben.", "Dann kam noch einer und ging wieder."], bench.Finals);
    }

    [Fact]
    public async Task Words_survive_when_the_engine_swallows_a_sentence_in_the_middle_of_the_window()
    {
        // As it happened when people talked over each other: "Wir haben hier Kultur. als Betreiber dort."
        for (var from = 4.6; from < 5.4; from += 0.2)
        {
            var speech = new Speech().Pause(0.5).Say("Nein, wir haben hier Kultur.", 0.3).Pause(0.1).Say("Wir haben ja einen privaten als Betreiber dort.", 0.3);
            var engine = new FakeEngine(speech)
            {
                // Every decode hears the first words of the new sentence a little differently, so none of them is fixed.
                Change = (n, _, to, words) => to.TotalSeconds > from ? words.Where(w => w.Start.TotalSeconds is < 1.9 or > 3.5).ToList()
                    : words.Select((w, i) => w.Text == "Wir" ? w with { Text = "Wir" + n } : w).ToList(),
            };
            var bench = await new Bench(speech, engine).RunAsync();
            Assert.Contains("haben ja einen privaten als Betreiber dort.", bench.FinalText);
        }
    }

    [Fact]
    public async Task Words_survive_when_the_last_decode_hears_nothing()
    {
        var speech = new Speech().Pause(0.5).Say("eins zwei drei vier fünf sechs sieben acht neun zehn elf zwölf", 0.15).Pause(3);
        var engine = new FakeEngine(speech) { Change = (n, _, _, words) => n < 2 ? words : [] };
        var bench = await new Bench(speech, engine).RunAsync();
        Assert.StartsWith("eins zwei drei vier fünf sechs sieben acht neun", bench.FinalText);
    }

    [Fact]
    public async Task A_loop_is_shown_once()
    {
        var speech = new Speech().Pause(0.5).Say("wir gehen jetzt nach Hause").Pause(3);
        var engine = new FakeEngine(speech)
        {
            Change = (n, _, to, words) => n < 2 ? words : Enumerable.Range(0, 4).SelectMany(_ => words)
                .Select((w, i) => new Word(w.Text.TrimEnd('.'), TimeSpan.FromSeconds(i * 0.15), TimeSpan.FromSeconds(0.1 + i * 0.15))).ToList(),
        };
        var bench = await new Bench(speech, engine).RunAsync();
        Assert.Equal("wir gehen jetzt nach Hause", bench.FinalText);
    }

    [Fact]
    public async Task Failing_decodes_are_skipped()
    {
        var speech = NonStop(60, 6);
        var engine = new FakeEngine(speech) { Before = (n, _) => n % 3 == 1 ? throw new InvalidOperationException("no") : Task.CompletedTask };
        var bench = new Bench(speech, engine);
        var failures = 0;
        bench.Segmenter.DecodeFailed += _ => failures++;
        await bench.RunAsync();
        Assert.True(failures > 10);
        Assert.StartsWith(string.Join(' ', speech.Words.SkipLast(5).Select(w => w.Text)), bench.FinalText);
    }

    [Fact]
    public async Task If_the_last_decode_fails_the_last_guess_stays()
    {
        var speech = new Speech().Pause(0.5).Say("eins zwei drei vier fünf sechs");
        var engine = new FakeEngine(speech) { Change = (_, _, to, words) => to.TotalSeconds > 3.4 ? throw new InvalidOperationException("no") : words };
        var bench = await new Bench(speech, engine).RunAsync();
        Assert.StartsWith("eins zwei drei vier", bench.FinalText);
    }

    [Fact]
    public async Task An_engine_that_always_fails_ends_the_run()
    {
        var speech = NonStop(70, 7);
        var engine = new FakeEngine(speech) { Before = (_, _) => throw new InvalidOperationException("no") };
        var bench = new Bench(speech, engine);
        var e = await Assert.ThrowsAsync<SpeechException>(() => bench.RunAsync());
        Assert.Equal("no", e.InnerException!.Message);
        Assert.Equal(5, engine.Decodes.Count);
        Assert.True(bench.AudioClosed);
    }

    [Fact]
    public async Task An_engine_that_hangs_ends_the_run()
    {
        var speech = NonStop(70, 7);
        var engine = new FakeEngine(speech) { Before = (n, ct) => n == 3 ? Task.Delay(-1, ct) : Task.CompletedTask };
        var bench = new Bench(speech, engine, options: new() { DecodeLimit = TimeSpan.FromMilliseconds(300) });
        await Assert.ThrowsAsync<SpeechException>(() => bench.RunAsync()).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(4, engine.Decodes.Count);
        Assert.NotEmpty(bench.Updates);
    }

    [Fact]
    public async Task Vanished_text_ends_with_an_empty_final()
    {
        var speech = new Speech().Pause(0.5).Say("Untertitel Untertitel").Pause(1);
        var engine = new FakeEngine(speech) { Change = (n, _, _, words) => n == 0 ? words : [] };
        var bench = await new Bench(speech, engine, new FakeVad(speech, t => t is > 0.5 and < 3)).RunAsync();
        Assert.Equal([""], bench.Finals);
        Assert.True(bench.Updates.Count >= 2);
    }

    [Fact]
    public async Task Made_up_lines_are_removed_only_for_Whisper()
    {
        var speech = new Speech().Pause(0.5).Say("Vielen Dank fürs Zuschauen");
        Assert.Equal("", (await new Bench(speech, new(speech) { Name = "Whisper turbo" }).RunAsync()).FinalText);
        Assert.Equal("Vielen Dank fürs Zuschauen.", (await new Bench(speech, new(speech) { Name = "Parakeet" }).RunAsync()).FinalText);
    }

    [Fact]
    public async Task Minutes_of_music_do_not_stop_it()
    {
        var speech = new Speech().Pause(0.5).Say("Jetzt kommt Musik.").Pause(100).Say("Das war schön.").Pause(1);
        var engine = new FakeEngine(speech);
        var bench = await new Bench(speech, engine, new FakeVad(speech, t => t is > 1 and < 103)).RunAsync();
        Assert.Equal(["Jetzt kommt Musik.", "Das war schön."], bench.Finals);
        Assert.True(bench.Updates.First(u => u.Update.IsFinal).At < 8);
        Assert.All(engine.Decodes, d => Assert.True((d.To - d.From).TotalSeconds < 13));
    }

    [Fact]
    public async Task Audio_is_read_while_a_decode_runs_and_old_audio_is_skipped()
    {
        var speech = NonStop(100, 8);
        var free = new TaskCompletionSource();
        var engine = new FakeEngine(speech) { Before = (n, _) => n == 3 ? free.Task : Task.CompletedTask };
        var bench = new Bench(speech, engine) { WaitForEngine = false };
        var run = bench.RunAsync();
        while (bench.Heard < 60) await Task.Delay(5);      // 50 s of audio arrive during one decode
        free.SetResult();
        await run;
        Assert.True(bench.Updates.Count > 5);
        Assert.All(engine.Decodes, d => Assert.True((d.To - d.From).TotalSeconds <= 24.31));
    }

    [Fact]
    public async Task A_file_can_be_read_at_full_speed_without_losing_words()
    {
        var speech = NonStop(120, 9);
        var engine = new FakeEngine(speech) { Before = (_, ct) => Task.Delay(5, ct) };
        var bench = await new Bench(speech, engine, options: new() { SkipWhenBehind = false }) { WaitForEngine = false }.RunAsync();
        Assert.Equal(speech.Text, bench.FinalText);
    }

    [Fact]
    public async Task Cancelling_stops_at_once_and_waits_for_the_engine()
    {
        var speech = NonStop(60, 10);
        using var cancel = new CancellationTokenSource();
        var engine = new FakeEngine(speech) { Before = async (n, ct) => { if (n == 4) { cancel.Cancel(); await Task.Delay(100, CancellationToken.None); ct.ThrowIfCancellationRequested(); } } };
        var bench = new Bench(speech, engine);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => bench.RunAsync(ct: cancel.Token));
        Assert.False(engine.Busy);
        Assert.True(bench.AudioClosed);
        Assert.Equal(5, engine.Decodes.Count);
    }

    [Fact]
    public async Task Leaving_the_loop_closes_everything_and_it_can_run_again()
    {
        var speech = NonStop(20, 11);
        var engine = new FakeEngine(speech);
        var bench = new Bench(speech, engine);
        await foreach (var _ in bench.Segmenter.RunAsync(bench.Audio(20), default)) break;
        Assert.False(engine.Busy);
        Assert.True(bench.AudioClosed);
        await bench.RunAsync();
        Assert.Equal(speech.Text, bench.FinalText);
    }

    [Fact]
    public async Task An_audio_error_is_passed_on_after_the_sentence_has_ended()
    {
        var speech = new Speech().Pause(0.5).Say("eins zwei drei vier fünf sechs");
        var engine = new FakeEngine(speech);
        var bench = new Bench(speech, engine);
        var last = "";
        var error = await Assert.ThrowsAsync<IOException>(async () =>
        {
            await foreach (var u in bench.Segmenter.RunAsync(Broken(), default)) last = u.IsFinal ? u.Committed : "";
        });
        Assert.Equal("gone", error.Message);
        Assert.Equal("eins zwei drei vier fünf sechs.", last);

        async IAsyncEnumerable<AudioChunk> Broken([EnumeratorCancellation] CancellationToken ct = default)
        {
            await foreach (var chunk in bench.Audio(speech.Now, ct)) yield return chunk;
            throw new IOException("gone");
        }
    }

    [Fact]
    public async Task Holes_and_a_restarted_clock_in_the_audio_are_survived()
    {
        // The second sentence comes after a hole of 100 s, then the clock starts at 0 again.
        var speech = new Speech().Pause(0.5).Say("eins zwei drei vier.").Pause(100).Say("fünf sechs sieben acht.").Pause(2).Say("neun zehn elf zwölf.").Pause(2);
        var engine = new FakeEngine(speech);
        // The fake speech detector counts frames, so it needs to know about the hole.
        var vad = new FakeVad(new Speech().Pause(0.5).Say("a a a a").Pause(0.9).Say("b b b b").Pause(2).Say("c c c c"));
        var bench = new Bench(speech, engine, vad);
        await bench.RunAsync(Audio());
        Assert.Equal(["eins zwei drei vier.", "fünf sechs sieben acht.", "neun zehn elf zwölf."], bench.Finals);
        Assert.Equal(102.1, bench.Updates.Where(u => u.Update.IsFinal).ElementAt(1).Update.Start.TotalSeconds, 0.05);

        async IAsyncEnumerable<AudioChunk> Audio([EnumeratorCancellation] CancellationToken ct = default)
        {
            for (var t = 0.0; t < speech.Now; t += 0.1)
            {
                if (t is > 2.5 and < 101.6) continue;
                await bench.Breathe(ct);
                yield return new(Bench.Samples(1600), TimeSpan.FromSeconds(t < 105 ? t : t - 105));
            }
        }
    }
}
