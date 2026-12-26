using LiveSubs.Engines.Audio;
using Xunit;

namespace LiveSubs.Tests.Audio;

public class ProcessTreeTests
{
    private readonly ProcessTree _tree = new(new()
    {
        [10] = (4, "explorer.exe"),
        [20] = (10, "chrome.exe"), [21] = (20, "chrome.exe"), [22] = (21, "chrome.exe"),
        [30] = (999, "Chrome.exe"),
        [40] = (10, "ms-teams.exe"), [41] = (40, "msedgewebview2.exe"), [42] = (41, "msedgewebview2.exe"),
        [50] = (51, "a.exe"), [51] = (50, "a.exe"),
    });

    [Fact] public void Finds_the_topmost_process_of_each_copy() => Assert.Equal([20, 30], _tree.Roots("chrome.exe"));
    [Fact] public void An_app_that_is_not_open_has_none() => Assert.Empty(_tree.Roots("vlc.exe"));
    [Fact] public void Reused_process_numbers_do_not_hang() => Assert.NotEmpty(_tree.Roots("a.exe"));
    [Fact] public void Sound_of_a_web_component_belongs_to_the_app_around_it() => Assert.Equal("ms-teams.exe", _tree.AppOf(42));

    [Fact]
    public void Sees_the_real_processes()
    {
        var now = ProcessTree.Now();
        Assert.Equal(Path.GetFileName(Environment.ProcessPath), now.ExeOf(Environment.ProcessId), ignoreCase: true);
        Assert.Equal(Environment.ProcessPath, ProcessTree.PathOf(Environment.ProcessId), ignoreCase: true);
        Assert.True(now.WithParents(Environment.ProcessId).Count() > 1);
    }
}
