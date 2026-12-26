using System.Net.Http;
using System.Windows.Media;
using LiveSubs.App.Overlay;
using LiveSubs.App.Services;
using LiveSubs.App.ViewModels;
using LiveSubs.Core;
using LiveSubs.Engines.Audio;

namespace LiveSubs.App.Tests;

public class ViewModelTests
{
    private readonly FakeHistory _history = new();

    private static SubtitleLine Line(long id, string de, string en, bool final = false) => new(id, 1, de, en, final, default, default);
    private static HistoryLine Saved(long id, long session, string de, string en) => new(id, session, DateTimeOffset.Now, default, default, de, en);

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(10);
        Assert.True(done());
    }

    [Fact]
    public void Now_grows_in_place_and_drops_what_was_no_speech()
    {
        var vm = new HistoryViewModel(_history, () => null);
        Assert.True(vm.IsEmpty);
        vm.OnLine(Line(1, "Guten", ""));
        vm.OnLine(Line(1, "Guten Abend", "Good"));
        vm.OnLine(Line(2, "Hm", ""));
        var first = vm.Now[0];
        Assert.Equal(("Guten Abend", "Good", true), (first.Original, first.Translation, first.IsOpen));

        vm.OnLine(Line(1, "Guten Abend.", "Good evening.", true));
        vm.OnFinished(Line(1, "Guten Abend.", "Good evening.", true), Saved(7, 3, "Guten Abend.", "Good evening."));
        vm.OnLine(Line(2, "", "", true));
        Assert.Same(first, Assert.Single(vm.Now));
        Assert.Equal((false, 3L), (first.IsOpen, first.SessionId));
        Assert.Equal("Guten Abend." + Environment.NewLine + "Good evening.", first.CopyText);
    }

    [Fact]
    public void Lines_show_who_said_them()
    {
        var colours = new SpeakerColours(Colors.White, Colors.LightGray);
        var vm = new HistoryViewModel(_history, () => null, () => colours);
        vm.OnLine(Line(1, "Hallo", "Hello"));
        var row = vm.Now[0];
        Assert.Equal((null, null), (row.Mark, row.SpeakerName));
        vm.OnLine(Line(1, "Hallo", "Hello") with { Speaker = 2 });
        Assert.Equal("Speaker 2", row.SpeakerName);
        var second = Assert.IsType<SolidColorBrush>(row.Mark).Color;
        vm.OnFinished(Line(1, "Hallo.", "Hello.", true) with { Speaker = 2 }, Saved(5, 1, "Hallo.", "Hello.") with { Speaker = 2 });
        Assert.Contains("Speaker 2", row.Spoken);
        vm.OnCorrected(Saved(5, 1, "Hallo.", "Hello.") with { Speaker = 3 });
        Assert.Equal("Speaker 3", row.SpeakerName);
        Assert.NotEqual(second, ((SolidColorBrush)row.Mark!).Color);
        vm.OnCorrected(Saved(99, 1, "Weg.", "Gone.") with { Speaker = 3 });

        // Rows that are there already follow the settings.
        var changed = new List<string?>();
        row.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        var third = ((SolidColorBrush)row.Mark!).Color;
        vm.OnSettings();
        Assert.Empty(changed);
        colours = colours with { Translation = colours.OfTranslation(3) };
        vm.OnSettings();
        Assert.Equal(["Mark"], changed);
        Assert.NotEqual(third, ((SolidColorBrush)row.Mark!).Color);
    }

    [Fact]
    public async Task Search_shows_newest_first_and_a_click_on_a_session_ends_it()
    {
        for (var s = 0; s < 2; s++)
        {
            var id = await _history.StartSessionAsync("de", "en", "All sound");
            for (var i = 0; i < 1200; i++) await _history.AppendAsync(id, Line(i, $"Zug {s} {i}", "train", true));
        }
        var vm = new HistoryViewModel(_history, () => null);
        await vm.RefreshSessionsAsync();
        Assert.Equal(3, vm.Sessions.Count);

        vm.Query = "Zug";
        await Until(() => vm.Title == "Search");
        Assert.Equal(2400, vm.Rows.Count);   // more than one page
        Assert.Equal("Zug 1 1199", vm.Rows[0].Original);
        Assert.Null(vm.Marked);
        Assert.False(vm.CanUseAll);

        HistoryRow? shown = null;
        vm.Shown += r => shown = r;
        vm.ShowInSession(vm.Rows[2399]);
        await Until(() => shown is not null);
        Assert.Equal(("", "Zug 0 0", 1200), (vm.Query, shown!.Original, vm.Rows.Count));
        Assert.Same(vm.Sessions[2], vm.Marked);

        await vm.DeleteShownAsync();
        await Until(() => vm.IsNow);
        Assert.Equal(2, vm.Sessions.Count);
        Assert.Equal(1200, _history.Lines.Count);
    }

    [Fact]
    public async Task Clearing_now_keeps_the_sentence_that_is_being_said()
    {
        var id = await _history.StartSessionAsync("de", "en", "All sound");
        var saved = await _history.AppendAsync(id, Line(1, "a", "b", true));
        var vm = new HistoryViewModel(_history, () => id);
        vm.OnLine(Line(1, "a", "b"));
        vm.OnFinished(Line(1, "a", "b", true), saved);
        vm.OnLine(Line(2, "c", "d"));
        await vm.RefreshSessionsAsync();
        Assert.Single(vm.Sessions);   // the running session is under Now, not in the list
        await vm.DeleteShownAsync();
        Assert.Equal("c", Assert.Single(vm.Now).Original);
        Assert.Empty(_history.Lines);
    }

    [Fact]
    public async Task A_search_with_too_many_hits_keeps_the_newest_and_says_so()
    {
        var id = await _history.StartSessionAsync("de", "en", "All sound");
        for (var i = 0; i < HistoryViewModel.MaxRows + 500; i++) await _history.AppendAsync(id, Line(i, $"Zug {i}", "train", true));
        var vm = new HistoryViewModel(_history, () => null);
        vm.OnFinished(Line(1, "Zug nicht gespeichert", "train", true), new(-1, 0, DateTimeOffset.Now, default, default, "Zug nicht gespeichert", "train"));
        await _history.AppendAsync(id, Line(9, "Zug danach", "train", true));

        vm.Query = "Zug";
        await Until(() => vm.Title == "Search");
        Assert.Equal(["Zug danach", "Zug nicht gespeichert", $"Zug {HistoryViewModel.MaxRows + 499}"], vm.Rows.Take(3).Select(r => r.Original));
        Assert.StartsWith("The newest 20,00", vm.Note);
    }

    [Fact]
    public async Task A_deleted_session_is_gone_from_now_too()
    {
        long? running = null;
        var vm = new HistoryViewModel(_history, () => running);
        async Task Say(long session, string text) => vm.OnFinished(Line(1, text, text, true), await _history.AppendAsync(session, Line(1, text, text, true)));
        var first = await _history.StartSessionAsync("de", "en", "All sound");
        await Say(first, "old");
        await _history.EndSessionAsync(first);
        running = await _history.StartSessionAsync("de", "en", "All sound");
        await Say(running.Value, "new");
        await vm.RefreshSessionsAsync();

        vm.Selected = vm.Sessions[1];
        await vm.DeleteShownAsync();
        await Until(() => vm.IsNow);
        Assert.Equal("new", Assert.Single(vm.Now).Original);
    }

    [Fact]
    public void Any_language_means_the_engine_that_knows_all()
    {
        var s = new AppSettings();
        Choices.SetFrom(s, Choices.AnyLanguage);
        Assert.Equal(("auto", SpeechChoice.Whisper, Choices.AnyLanguage), (s.From, s.Speech, Choices.FromKey(s)));
        Choices.SetFrom(s, "de");
        Assert.Equal(("de", SpeechChoice.Auto), (s.From, s.Speech));
        s.Speech = SpeechChoice.Whisper;   // chosen in Settings: stays
        Choices.SetFrom(s, "fr");
        Assert.Equal(SpeechChoice.Whisper, s.Speech);
    }

    [Fact]
    public void Sound_choices_keep_an_app_that_is_closed()
    {
        var s = new AppSettings();
        Choices.SetSound(s, "app:vlc.exe");
        Assert.Equal(new AudioSourceSpec(AudioSourceKind.OneApp, "vlc.exe"), s.Source);
        var list = Choices.Sounds(s.Source, [new SoundApp("chrome.exe", "Google Chrome")], [new SoundDevice("{x}:1", "Speakers", true)]);
        Assert.Equal(["All sound", "Google Chrome", "Vlc", "Speakers"], list.Select(i => i.Title));
        Assert.Contains(list, i => i.Key == Choices.SoundKey(s.Source));
        Choices.SetSound(s, list[3].Key);
        Assert.Equal("{x}:1", s.SourceTarget);
    }

    [Fact]
    public async Task Download_can_be_paused_go_on_and_fail()
    {
        HashSet<string> installed = ["speech"];
        var store = new FakeStore(@"C:\models", installed) { Waits = new TaskCompletionSource() };
        ModelPack[] packs = [new("speech", "Speech", "", [new("", "s", 600_000_000)]), new("translation", "Translation", "", [new("", "t", 400_000_000)])];
        using var vm = new SetupViewModel(_ => Task.FromResult(new NeededFiles(null!, store, packs)), _ => 5_000_000_000);
        await vm.LookAsync();
        Assert.Equal(("Download 400 MB", "5.0 GB free"), (vm.GoText, vm.Space));
        Assert.Equal(["Ready", "400 MB"], vm.Files.Select(f => f.State));

        var download = vm.DownloadAsync();
        Assert.Equal("Pause", vm.GoText);
        vm.Pause();
        await download;
        Assert.Equal((false, false, "Go on"), (vm.IsDownloading, vm.IsReady, vm.GoText));

        store.Fails = new UnauthorizedAccessException();
        await vm.DownloadAsync();
        Assert.Equal("Try again", vm.GoText);
        Assert.Contains("not allowed", vm.Problem);

        (store.Fails, store.Waits) = (null, null);
        await vm.DownloadAsync();
        Assert.Equal((true, "", "Start using LiveSubs"), (vm.IsReady, vm.Problem, vm.GoText));
    }

    [Fact]
    public async Task Looking_for_the_files_can_be_tried_again()
    {
        var store = new FakeStore(@"C:\models", ["a"]);
        ModelPack[] packs = [new("a", "A", "", [new("", "a", 5)])];
        var isOnline = false;
        using var vm = new SetupViewModel(_ => isOnline ? Task.FromResult(new NeededFiles(null!, store, packs)) : throw new HttpRequestException(), _ => 5);
        await vm.LookAsync();
        Assert.Equal((true, "Try again"), (vm.CanGo, vm.GoText));
        isOnline = true;
        await vm.DownloadAsync();   // what the button does
        Assert.Equal((true, true, ""), (vm.CanGo, vm.IsReady, vm.Problem));
    }

    [Theory]
    [InlineData(2, true, "Start using LiveSubs")]
    [InlineData(1, false, "Download 400 MB")]
    public async Task Files_that_are_there_already_are_checked_without_asking(int there, bool ready, string button)
    {
        var folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "data", Guid.NewGuid().ToString())).FullName;
        ModelPack[] packs = [new("speech", "Speech", "", [new("", "s", 600)]), new("translation", "Translation", "", [new("", "t", 400_000_000)])];
        foreach (var p in packs.Take(there))
        {
            Directory.CreateDirectory(Path.Combine(folder, p.Id));
            using var file = File.Create(Path.Combine(folder, p.Id, p.Files[0].FileName));
            file.SetLength(p.Bytes);
        }
        var store = new FakeStore(folder, []) { Waits = new TaskCompletionSource() };
        using var vm = new SetupViewModel(_ => Task.FromResult(new NeededFiles(null!, store, packs)), _ => 5_000_000_000);
        var look = vm.LookAsync();
        Assert.Equal(("Checking the files that are already here…", "Already here", "Pause"), (vm.ProgressText, vm.Files[0].State, vm.GoText));
        store.Waits.SetResult();
        await look;
        Assert.Equal((ready, button), (vm.IsReady, vm.GoText));
        Assert.Equal(["speech", "translation"], packs.Where(store.IsInstalled).Select(p => p.Id).Concat(ready ? [] : ["translation"]));
        Directory.Delete(folder, true);
    }

    [Fact]
    public async Task Too_little_space_is_said_before_downloading()
    {
        ModelPack[] packs = [new("a", "A", "", [new("", "a", 2_000_000_000)])];
        using var vm = new SetupViewModel(_ => Task.FromResult(new NeededFiles(null!, new FakeStore(@"C:\models", []), packs)), _ => 1_000_000_000);
        await vm.LookAsync();
        Assert.StartsWith("Not enough space. 2.0 GB", vm.Problem);
    }

    [Fact]
    public void Days_are_words()
    {
        var now = new DateTimeOffset(2026, 12, 25, 20, 0, 0, TimeSpan.FromHours(1));
        Assert.Equal(["Today", "Yesterday", "Saturday", "18 December", "24 December 2025"],
            new[] { 0, 1, 6, 7, 366 }.Select(d => HistoryViewModel.DayOf(now.AddDays(-d), now)));
    }
}
