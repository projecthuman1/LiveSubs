using LiveSubs.App.Services;
using LiveSubs.Core;
using LiveSubs.Engines.Translate;

namespace LiveSubs.App.Tests;

public class EngineHostTests
{
    private readonly FakeParts _parts = new();
    private readonly FakeHistory _history = new();
    private readonly AppSettings _settings = new() { ModelFolder = @"C:\models" };
    private readonly List<SubtitleLine> _lines = [];
    private readonly List<(SubtitleLine Line, HistoryLine Saved)> _finished = [];
    private bool _save = true;
    private bool _wantsDownload = true;
    private int _asked;

    private EngineHost Host(FakeParts? parts = null, double cardRestMinutes = 10)
    {
        var host = new EngineHost(_history, parts ?? _parts, () => _save, (needed, _) =>
        {
            _asked++;
            if (_wantsDownload) foreach (var p in needed.Missing) needed.Store.InstallAsync(p, null, default).Wait();
            return Task.FromResult(_wantsDownload);
        }) { CardRest = TimeSpan.FromMinutes(cardRestMinutes), LetGoTime = TimeSpan.FromMilliseconds(200) };
        host.LineChanged += l => { lock (_lines) _lines.Add(l); };
        host.LineFinished += (l, s) => { lock (_finished) _finished.Add((l, s)); };
        return host;
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(10);
        Assert.True(done());
    }

    [Fact]
    public async Task Start_after_stop_does_not_load_again()
    {
        await using var host = Host();
        await host.StartAsync(_settings);
        Assert.Equal(HostState.Listening, host.State);
        await host.StopAsync();
        Assert.Equal(HostState.Stopped, host.State);
        Assert.True(_parts.Runs[0].Disposed);
        await host.StartAsync(_settings);

        Assert.Equal(HostState.Listening, host.State);
        Assert.Equal(2, _parts.Runs.Count);
        Assert.Equal(1, _parts.Count("load Parakeet"));
        Assert.Equal(1, _parts.Count("load GraphicsCard"));
    }

    [Fact]
    public async Task The_run_knows_that_its_translator_goes_on()
    {
        foreach (var parts in new[] { new FakeParts(), new FakeParts { CanFallBack = true } })
        {
            await using var host = Host(parts);
            await host.StartAsync(_settings);
            Assert.True(parts.Runs[0].Translator!.GoesOn);
        }
    }

    [Fact]
    public async Task Who_speaks_is_saved_also_when_it_is_known_after_the_line()
    {
        await using var host = Host();
        List<(long, int)> found = [];
        List<HistoryLine> corrected = [];
        host.SpeakerFound += (s, n) => { lock (found) found.Add((s, n)); };
        host.LineCorrected += l => { lock (corrected) corrected.Add(l); };
        await host.StartAsync(_settings);
        Assert.True(_parts.Runs[0].Wish.Speakers);
        _parts.Runs[0].Say(1, "Eins.", "One.", true, speaker: 1);
        await host.StopAsync();
        await host.StartAsync(_settings);
        _parts.Runs[1].Say(1, "Zwei.", "Two.", true);       // counts from 1 again, for the rest of the app it is number 2
        _parts.Runs[1].Find(1, 2);
        await Until(() => { lock (corrected) return corrected.Count == 1; });
        Assert.Equal([(2L, 2)], found);
        Assert.Equal([("Eins.", 1), ("Zwei.", 2)], _history.Lines.Select(l => (l.Original, l.Speaker)));
        Assert.Equal(_history.Lines[1], corrected[0]);

        _history.Broken = true;
        _parts.Runs[1].Say(2, "Drei.", "Three.", true);
        _parts.Runs[1].Find(2, 1);
        await Until(() => { lock (corrected) return corrected.Count == 2; });
        Assert.Equal((1, true), (corrected[1].Speaker, corrected[1].Id < 0));
    }

    [Fact]
    public async Task Switching_the_speaker_colours_off_ends_the_work_for_them()
    {
        await using var host = Host();
        await host.StartAsync(_settings);
        _settings.SpeakerColors = false;
        await host.ApplyAsync(_settings);
        Assert.False(_parts.Runs[^1].Wish.Speakers);
        Assert.Equal(2, _parts.Runs.Count);
        Assert.Equal(1, _parts.Count("load Parakeet"));
    }

    [Fact]
    public async Task Trouble_with_the_sound_is_told_until_it_is_over()
    {
        await using var host = Host();
        await host.StartAsync(_settings);
        _parts.Runs[0].LoseSound("vlc.exe is not open.");
        Assert.True(host.HasNotice);
        Assert.Equal("vlc.exe is not open.", host.Status);
        _parts.Runs[0].SoundReturns();
        Assert.False(host.HasNotice);
        Assert.Equal("Listening", host.Status);
    }

    [Fact]
    public async Task Trouble_with_the_translation_is_told_until_it_is_over()
    {
        await using var host = Host();
        await host.StartAsync(_settings);
        _parts.Runs[0].LoseTranslation("No translation.");
        _parts.Runs[0].LoseSound("vlc.exe is not open.");
        Assert.Equal("vlc.exe is not open.", host.Status);
        _parts.Runs[0].SoundReturns();
        Assert.Equal((true, "No translation."), (host.HasNotice, host.Status));
        _parts.Runs[0].TranslationReturns();
        Assert.Equal((false, "Listening"), (host.HasNotice, host.Status));
    }

    [Fact]
    public async Task Start_after_stop_revives_a_translator_that_broke_down()
    {
        await using var host = Host();
        await host.StartAsync(_settings);
        _parts.Breakdowns++;
        await host.StopAsync();
        await host.StartAsync(_settings);
        Assert.Equal(2, _parts.Count("load GraphicsCard"));
        Assert.Equal(0, _parts.Count("dispose GraphicsCard"));
    }

    [Fact]
    public async Task A_load_that_ends_as_cancelled_is_not_taken_for_a_no_to_the_download()
    {
        _parts.CardFails = new OperationCanceledException();
        await using var host = Host();
        await host.StartAsync(_settings);
        Assert.Equal(HostState.Problem, host.State);
    }

    [Fact]
    public async Task When_the_processor_takes_over_the_card_is_freed_and_left_alone_for_a_while()
    {
        await using var host = Host();
        await host.StartAsync(_settings);
        _parts.TookOver!();
        await Until(() => _parts.Count("dispose GraphicsCard") == 1);
        Assert.Equal(HostState.Listening, host.State);
        _settings.Pace = SubtitlePace.Steady;
        await host.ApplyAsync(_settings);
        Assert.Equal(TranslateKind.Processor, _parts.Runs[1].Plan.Translate);
        _settings.From = "auto";    // needs the card
        await host.ApplyAsync(_settings);
        Assert.Equal(TranslateKind.GraphicsCard, _parts.Runs[2].Plan.Translate);
        (_settings.From, _settings.Translate) = ("de", TranslateChoice.GraphicsCard);   // the user insists
        await host.ApplyAsync(_settings);
        Assert.Equal(TranslateKind.GraphicsCard, _parts.Runs[3].Plan.Translate);
        Assert.Equal(2, _parts.Count("load GraphicsCard"));     // the freed one is never used again
    }

    [Fact]
    public async Task The_card_gets_another_chance_later()
    {
        await using var host = Host(cardRestMinutes: 0);
        await host.StartAsync(_settings);
        _parts.TookOver!();
        await host.StopAsync();
        await host.StartAsync(_settings);
        Assert.Equal(TranslateKind.GraphicsCard, _parts.Runs[1].Plan.Translate);
        Assert.Equal((2, 1), (_parts.Count("load GraphicsCard"), _parts.Count("dispose GraphicsCard")));
    }

    [Fact]
    public async Task A_card_that_cannot_start_is_tried_once_and_then_the_processor_takes_over()
    {
        var parts = new FakeParts { CanFallBack = true, CardFails = new TranslatorException("no") };
        await using var host = Host(parts);
        await host.StartAsync(_settings);
        Assert.Equal(HostState.Listening, host.State);
        await Until(() => parts.Count("dispose GraphicsCard") == 1);
        await host.StopAsync();
        await host.StartAsync(_settings);
        Assert.Equal(HostState.Listening, host.State);
        Assert.Equal(1, parts.Count("no GraphicsCard"));
    }

    [Fact]
    public async Task A_speech_failure_does_not_wait_for_the_translator()
    {
        _parts.CardLoads = new TaskCompletionSource();
        _parts.SpeechFails = new SpeechException("Out of order.");
        await using var host = Host();
        await host.StartAsync(_settings).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal((HostState.Problem, "Out of order."), (host.State, host.Status));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task After_a_failed_run_the_speech_engine_is_loaded_afresh(bool stuck)
    {
        if (stuck) _parts.SpeechStuck = new TaskCompletionSource();
        await using var host = Host();
        await host.StartAsync(_settings);
        _parts.Runs[0].Break(new SpeechException("The speech recognition stopped working."));
        await Until(() => host.State == HostState.Problem);
        Assert.Equal("The speech recognition stopped working.", host.Status);
        await host.StartAsync(_settings).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(HostState.Listening, host.State);
        Assert.Equal((2, 1), (_parts.Count("load Parakeet"), _parts.Count("dispose Parakeet")));
    }

    [Fact]
    public void A_missing_graphics_card_is_looked_for_again()
    {
        var looks = 0;
        var there = false;
        bool Look() { looks++; return there; }
        var patient = new CardCheck(Look);
        Assert.False(patient.IsThere);
        Assert.False(patient.IsThere);
        Assert.Equal(1, looks);     // not again right away
        var card = new CardCheck(Look) { AskAgainAfter = TimeSpan.Zero };
        Assert.False(card.IsThere);
        there = true;
        Assert.True(card.IsThere);
        there = false;
        Assert.True(card.IsThere);  // a good one is remembered
    }

    [Fact]
    public async Task New_language_or_sound_restarts_only_the_run()
    {
        await using var host = Host();
        await host.StartAsync(_settings);
        _settings.From = "fr";
        await host.ApplyAsync(_settings);
        _settings.SourceKind = AudioSourceKind.OneApp;
        _settings.SourceTarget = "vlc.exe";
        await host.ApplyAsync(_settings);

        Assert.Equal(["de", "fr", "fr"], _parts.Runs.Select(r => r.Plan.From));
        Assert.Equal("vlc.exe", _parts.Runs[2].Wish.Source.Target);
        Assert.Equal([true, true, false], _parts.Runs.Select(r => r.Disposed));
        Assert.Equal(2, _parts.Log.Count);   // both engines, once
    }

    [Fact]
    public async Task Another_speech_engine_replaces_the_old_one_but_keeps_the_translator()
    {
        await using var host = Host();
        await host.StartAsync(_settings);
        _settings.From = "ja";
        await host.ApplyAsync(_settings);
        Assert.Equal(1, _parts.Count("dispose Parakeet"));
        Assert.Equal(1, _parts.Count("load Whisper"));
        Assert.Equal(1, _parts.Count("load GraphicsCard"));
        Assert.Equal(0, _parts.Count("dispose GraphicsCard"));
    }

    [Fact]
    public async Task Settings_that_do_not_matter_change_nothing()
    {
        await using var host = Host();
        await host.ApplyAsync(_settings);   // stopped: must not start
        Assert.Empty(_parts.Runs);
        await host.StartAsync(_settings);
        _settings.SizePercent = 7;
        _settings.Locked = true;
        await host.ApplyAsync(_settings);
        Assert.Single(_parts.Runs);
    }

    [Fact]
    public async Task Stop_while_loading_ends_at_once()
    {
        _parts.SpeechLoads = new TaskCompletionSource();
        await using var host = Host();
        var starting = host.StartAsync(_settings);
        Assert.Equal(HostState.Preparing, host.State);
        await host.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));
        await starting;
        Assert.Equal(HostState.Stopped, host.State);
        Assert.Empty(_parts.Runs);
    }

    [Fact]
    public async Task Pressing_the_button_wildly_ends_in_the_last_wish()
    {
        await using var host = Host();
        var all = new List<Task>();
        for (var i = 0; i < 20; i++) all.Add(i % 2 == 0 ? host.StartAsync(_settings) : host.StopAsync());
        all.Add(host.StartAsync(_settings));
        await Task.WhenAll(all);
        Assert.Equal(HostState.Listening, host.State);
        Assert.Equal(1, _parts.Runs.Count(r => !r.Disposed));
    }

    [Fact]
    public async Task Failure_while_loading_is_told_and_can_be_tried_again()
    {
        _parts.SpeechFails = new PlainProblem("Out of order.");
        await using var host = Host();
        await host.StartAsync(_settings);
        Assert.Equal((HostState.Problem, "Out of order."), (host.State, host.Status));
        await host.ApplyAsync(_settings);   // something unimportant changed: the message stays
        Assert.Equal(HostState.Problem, host.State);
        _settings.From = "fr";
        await host.ApplyAsync(_settings);
        Assert.Equal(HostState.Stopped, host.State);
        _parts.SpeechFails = null;
        await host.StartAsync(_settings);
        Assert.Equal(HostState.Listening, host.State);
    }

    [Fact]
    public async Task Failure_while_running_keeps_the_sentence_and_stays_visible()
    {
        await using var host = Host();
        await host.StartAsync(_settings);
        _parts.Runs[0].Say(1, "Ein halber", "Half a", false);
        _parts.Runs[0].Break(new PlainProblem("The sound is gone."));
        await Until(() => _parts.Runs[0].Disposed && _finished.Count == 1);
        Assert.Equal((HostState.Problem, "The sound is gone."), (host.State, host.Status));
        Assert.Equal("Ein halber", _finished[0].Saved.Original);
    }

    [Fact]
    public async Task Missing_files_are_asked_for_and_no_means_stopped()
    {
        _parts.Installed.Remove("translation");
        _wantsDownload = false;
        await using var host = Host();
        await host.StartAsync(_settings);
        Assert.Equal((HostState.Stopped, 1), (host.State, _asked));
        _wantsDownload = true;
        await host.StartAsync(_settings);
        Assert.Equal((HostState.Listening, 2), (host.State, _asked));
    }

    [Fact]
    public async Task Sentence_numbers_go_on_after_a_restart()
    {
        await using var host = Host();
        await host.StartAsync(_settings);
        _parts.Runs[0].Say(1, "a", "a", true);
        _parts.Runs[0].Say(2, "b", "b", true);
        _settings.To = "fr";
        await host.ApplyAsync(_settings);
        _parts.Runs[1].Say(1, "c", "c", true);
        Assert.Equal([1, 2, 3], _lines.Select(l => l.SentenceId));
    }

    [Fact]
    public async Task Sessions_follow_the_languages_and_survive_stop_and_start()
    {
        await using var host = Host();
        await host.StartAsync(_settings);
        _parts.Runs[0].Say(1, "a", "a", true);
        await host.StopAsync();
        await host.StartAsync(_settings);
        _parts.Runs[1].Say(1, "b", "b", true);
        _settings.To = "fr";
        await host.ApplyAsync(_settings);
        _parts.Runs[2].Say(1, "c", "c", true);
        await Until(() => _finished.Count == 3);
        Assert.Equal([("fr", 1), ("en", 2)], _history.Sessions.Select(s => (s.To, s.LineCount)));
        Assert.NotNull(_history.Sessions[1].Ended);
    }

    [Fact]
    public async Task A_deleted_session_is_replaced()
    {
        await using var host = Host();
        await host.StartAsync(_settings);
        _parts.Runs[0].Say(1, "a", "a", true);
        await Until(() => _finished.Count == 1);
        await _history.DeleteAllAsync();
        _parts.Runs[0].Say(2, "b", "b", true);
        await Until(() => _finished.Count == 2);
        Assert.Equal("b", Assert.Single(_history.Lines).Original);
    }

    [Fact]
    public async Task Without_history_or_with_a_broken_one_lines_still_arrive()
    {
        await using var host = Host();
        _save = false;
        await host.StartAsync(_settings);
        _parts.Runs[0].Say(1, "a", "a", true);
        await Until(() => _finished.Count == 1);
        Assert.Empty(_history.Sessions);
        (_save, _history.Broken) = (true, true);
        _parts.Runs[0].Say(2, "b", "b", true);
        await Until(() => _finished.Count == 2);
        Assert.All(_finished, f => Assert.True(f.Saved.Id < 0));
        Assert.True(host.HasNotice);
        Assert.Equal(HostState.Listening, host.State);
    }

    [Fact]
    public async Task Dispose_frees_the_engines()
    {
        var host = Host();
        await host.StartAsync(_settings);
        await host.DisposeAsync();
        Assert.Equal(1, _parts.Count("dispose Parakeet"));
        Assert.Equal(1, _parts.Count("dispose GraphicsCard"));
    }

    [Theory]
    [InlineData("de", "en", true, SpeechKind.Parakeet, TranslateKind.GraphicsCard)]
    [InlineData("de", "en", false, SpeechKind.Parakeet, TranslateKind.Processor)]
    [InlineData("ja", "en", true, SpeechKind.Whisper, TranslateKind.GraphicsCard)]
    [InlineData("auto", "en", true, SpeechKind.Parakeet, TranslateKind.GraphicsCard)]
    [InlineData("en", "en", false, SpeechKind.Parakeet, TranslateKind.None)]
    public void Auto_picks(string from, string to, bool gpu, SpeechKind speech, TranslateKind translate)
    {
        var plan = EnginePlan.For(EngineWish.Of(new AppSettings { From = from, To = to }), gpu);
        Assert.Equal((speech, translate), (plan.Speech, plan.Translate));
    }

    [Fact]
    public void Choices_of_the_user_win_where_they_can()
    {
        EnginePlan Plan(AppSettings s) => EnginePlan.For(EngineWish.Of(s), hasGpu: true);
        Assert.Equal(SpeechKind.Whisper, Plan(new() { Speech = SpeechChoice.Whisper }).Speech);
        Assert.Equal(SpeechKind.Whisper, Plan(new() { From = "ja", Speech = SpeechChoice.Parakeet }).Speech);
        Assert.Equal(TranslateKind.Processor, Plan(new() { Translate = TranslateChoice.Processor }).Translate);
        Assert.Throws<PlainProblem>(() => Plan(new() { From = "auto", Translate = TranslateChoice.Processor }));
    }
}
