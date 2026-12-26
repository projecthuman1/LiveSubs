using LiveSubs.App.ViewModels;
using LiveSubs.Engines.Updates;

namespace LiveSubs.App.Tests;

internal sealed class FakeUpdates : IUpdateSource
{
    public static UpdateInfo Version(string version, string notes = "") => new(new(version), notes, $"LiveSubs-Setup-{version}.exe", 10, "");

    public UpdateInfo? Newest { get; set; }
    public Exception? Fails { get; set; }
    public TaskCompletionSource? Waits { get; set; }
    public int Looked { get; private set; }

    public async Task<UpdateInfo?> NewestAsync(CancellationToken ct)
    {
        Looked++;
        if (Waits is not null) await Waits.Task;
        return Fails is null ? Newest : throw Fails;
    }

    public async Task<string> DownloadAsync(UpdateInfo update, string folder, IProgress<double>? progress, CancellationToken ct)
    {
        progress?.Report(0.456);
        if (Waits is not null) await Waits.Task.WaitAsync(ct);
        return Fails is null ? Path.Combine(folder, update.FileName) : throw Fails;
    }
}

public class UpdateTests
{
    private readonly FakeUpdates _source = new() { Newest = FakeUpdates.Version("0.4.0") };
    private readonly string _folder = Path.Combine(AppContext.BaseDirectory, "data", Guid.NewGuid().ToString());
    private readonly List<string> _installed = [];

    private UpdateViewModel New(string current = "0.3.0.0") => new(_source, new(current), _folder) { Confirm = _ => true, Install = _installed.Add };

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 300 && !done(); i++) await Task.Delay(10);
        Assert.True(done());
    }

    [Fact]
    public async Task One_button_finds_downloads_and_installs()
    {
        var vm = New();
        Assert.Equal(("You have version 0.3.0", "Check now", false), (vm.Text, vm.Button, vm.HasBar));
        await vm.PressCommand.ExecuteAsync(null);
        Assert.Equal(("Version 0.4.0 is ready for you", "Update", true), (vm.BarText, vm.Button, vm.HasBar));

        _source.Waits = new();
        var update = vm.PressCommand.ExecuteAsync(null);
        await Until(() => vm.Text == "Downloading version 0.4.0, 45 %");
        Assert.Equal(("Cancel", false), (vm.Button, vm.CanClose));
        _source.Waits.SetResult();
        await update;
        Assert.Equal([Path.Combine(_folder, "LiveSubs-Setup-0.4.0.exe")], _installed);
        Assert.Equal((UpdateStep.Installing, false), (vm.Step, vm.CanPress));
        await vm.PressCommand.ExecuteAsync(null);
        await vm.CheckAsync(quietly: true);
        Assert.Equal((1, 1), (_installed.Count, _source.Looked));
    }

    [Theory]
    [InlineData("0.4.0.0")]     // the assembly has four numbers, the page three
    [InlineData("0.5.0.0")]
    public async Task The_same_or_an_older_version_is_no_update(string current)
    {
        var vm = New(current);
        await vm.CheckAsync();
        Assert.Equal((UpdateStep.Newest, "Check now", false), (vm.Step, vm.Button, vm.HasBar));
        Assert.StartsWith("You have the newest version", vm.Text);
        _source.Newest = null;
        await vm.CheckAsync();
        Assert.Equal(UpdateStep.Newest, vm.Step);
    }

    [Fact]
    public async Task Nothing_happens_without_a_yes()
    {
        var vm = New();
        vm.Confirm = _ => false;
        await vm.CheckAsync();
        await vm.PressCommand.ExecuteAsync(null);
        Assert.Empty(_installed);
        Assert.Equal("Update", vm.Button);
    }

    [Fact]
    public async Task Cancelling_goes_back_and_it_works_the_next_time()
    {
        var vm = New();
        await vm.CheckAsync();
        _source.Waits = new();
        var update = vm.PressCommand.ExecuteAsync(null);
        await Until(() => vm.Step == UpdateStep.Downloading);
        await vm.PressCommand.ExecuteAsync(null);
        await update;
        Assert.Equal(("Version 0.4.0 is ready for you", "Update"), (vm.Text, vm.Button));
        Assert.Empty(_installed);
        _source.Waits = null;
        await vm.PressCommand.ExecuteAsync(null);
        Assert.Single(_installed);
    }

    [Fact]
    public async Task A_failed_look_is_told_only_when_somebody_asked()
    {
        var vm = New();
        _source.Fails = new UpdateException("No GitHub.");
        await vm.CheckAsync(quietly: true);
        Assert.Equal(("You have version 0.3.0", false), (vm.Text, vm.HasBar));
        await vm.CheckAsync();
        Assert.Equal(("No GitHub.", "Try again", false), (vm.Text, vm.Button, vm.HasBar));
        _source.Fails = null;
        await vm.PressCommand.ExecuteAsync(null);
        Assert.Equal("Update", vm.Button);
    }

    [Fact]
    public async Task A_failed_download_or_installer_can_be_tried_again()
    {
        var vm = New();
        await vm.CheckAsync();
        _source.Fails = new UpdateException("Broken.");
        await vm.PressCommand.ExecuteAsync(null);
        Assert.Equal(("Broken.", "Try again", true), (vm.BarText, vm.Button, vm.HasBar));
        _source.Fails = null;
        vm.Install = _ => throw new System.ComponentModel.Win32Exception(5);
        await vm.PressCommand.ExecuteAsync(null);
        Assert.Equal((true, "Try again", true), (vm.CanPress, vm.Button, vm.HasBar));
        vm.Install = _installed.Add;
        await vm.PressCommand.ExecuteAsync(null);
        Assert.Single(_installed);
    }

    [Fact]
    public async Task Trying_again_looks_again_because_the_version_may_be_gone()
    {
        var vm = New();
        await vm.CheckAsync();
        _source.Fails = new UpdateException("Broken.");
        await vm.PressCommand.ExecuteAsync(null);
        (_source.Fails, _source.Newest) = (null, null);
        await vm.PressCommand.ExecuteAsync(null);
        Assert.Equal((UpdateStep.Newest, false, 0), (vm.Step, vm.HasBar, _installed.Count));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0.5.0")]
    public async Task Another_version_during_the_question_needs_a_new_question(string? newer)
    {
        var vm = New();
        await vm.CheckAsync();
        vm.Confirm = _ =>
        {
            // As the daily look does while the window with the question is open.
            _source.Newest = newer is null ? null : FakeUpdates.Version(newer);
            vm.CheckAsync(quietly: true).Wait(2000);
            return true;
        };
        await vm.PressCommand.ExecuteAsync(null);
        Assert.Empty(_installed);
        Assert.Contains(newer ?? "0.3.0", vm.Text);
    }

    [Fact]
    public async Task Progress_is_in_the_main_window_also_after_not_now()
    {
        var vm = New();
        await vm.CheckAsync();
        vm.CloseCommand.Execute(null);
        _source.Waits = new();
        var update = vm.PressCommand.ExecuteAsync(null);
        await Until(() => vm.Step == UpdateStep.Downloading);
        Assert.True(vm.HasBar);
        _source.Waits.SetResult();
        await update;
    }

    [Fact]
    public async Task Without_anybody_to_install_it_is_a_problem_and_not_a_standstill()
    {
        var vm = New();
        vm.Install = null;
        await vm.CheckAsync();
        await vm.PressCommand.ExecuteAsync(null);
        Assert.Equal((true, "Try again"), (vm.CanPress, vm.Button));
    }

    [Fact]
    public async Task Not_now_lasts_until_there_is_another_version()
    {
        var vm = New();
        await vm.CheckAsync(quietly: true);
        vm.CloseCommand.Execute(null);
        await vm.CheckAsync(quietly: true);
        Assert.Equal((false, "Update"), (vm.HasBar, vm.Button));   // still there in Settings
        _source.Newest = FakeUpdates.Version("0.5.0");
        await vm.CheckAsync(quietly: true);
        Assert.True(vm.HasBar);
    }

    [Fact]
    public async Task Pressing_during_a_quiet_look_is_not_undone_by_it()
    {
        var vm = New();
        await vm.CheckAsync();
        _source.Waits = new();
        var quiet = vm.CheckAsync(quietly: true);
        var update = vm.PressCommand.ExecuteAsync(null);
        await Until(() => vm.Step == UpdateStep.Downloading);
        _source.Newest = null;
        _source.Waits.SetResult();
        await quiet;
        await update;
        Assert.Single(_installed);
    }

    [Fact]
    public async Task After_an_update_it_says_so_once()
    {
        var vm = New("0.4.0.0");
        vm.SayUpdated();
        await vm.CheckAsync(quietly: true);
        Assert.Equal(("LiveSubs was updated to version 0.4.0", true, false, true), (vm.BarText, vm.HasBar, vm.HasBarButton, vm.CanClose));
        vm.CloseCommand.Execute(null);
        Assert.False(vm.HasBar);
        _source.Newest = FakeUpdates.Version("0.5.0");
        await vm.CheckAsync(quietly: true);
        Assert.True(vm.HasBar);     // closing the first message was not a "not now"
    }

    [Fact]
    public async Task A_copy_without_installer_says_why_before_downloading()
    {
        var vm = New();
        vm.WhyNot = "Not installed.";
        await vm.CheckAsync();
        await vm.PressCommand.ExecuteAsync(null);
        Assert.Equal("Not installed.", vm.Text);
        Assert.Empty(_installed);
    }

    [Fact]
    public void Old_installers_go_and_other_files_stay()
    {
        Directory.CreateDirectory(_folder);
        foreach (var name in new[] { "LiveSubs-Setup-0.2.0.exe", "LiveSubs-Setup-0.3.0.exe.part", "install.log" }) File.WriteAllText(Path.Combine(_folder, name), "x");
        New().CleanUp();
        Assert.Equal(["install.log"], Directory.GetFiles(_folder).Select(Path.GetFileName));
        Directory.Delete(_folder, true);
    }

    [Fact]
    public void Notes_are_readable_without_a_web_page()
    {
        Assert.Equal("New\n\n• Updates from inside the app\n• See this page, by_name", UpdateViewModel.PlainNotes("## New\r\n\r\n\r\n\r\n- **Updates** from `inside` the app\r\n* See [this page](https://x.y), by_name\r\n"));
        var cut = UpdateViewModel.PlainNotes(string.Join(' ', Enumerable.Repeat("word", 400)));
        Assert.InRange(cut.Length, 600, 710);
        Assert.EndsWith("word …", cut);
    }
}
