using System.Windows.Input;
using LiveSubs.App.Hotkeys;
using LiveSubs.Core;
using Xunit;

namespace LiveSubs.Tests.Overlay;

public class HotkeyTests
{
    [Theory]
    [InlineData("Ctrl+Shift+F9", ModifierKeys.Control | ModifierKeys.Shift, Key.F9)]
    [InlineData(" ctrl + alt + 1 ", ModifierKeys.Control | ModifierKeys.Alt, Key.D1)]
    [InlineData("F8", ModifierKeys.None, Key.F8)]
    [InlineData("Win+PageUp", ModifierKeys.Windows, Key.PageUp)]
    [InlineData("Alt+Enter", ModifierKeys.Alt, Key.Return)]
    public void Reads_and_writes_the_same_key(string text, ModifierKeys modifiers, Key key)
    {
        Assert.True(Hotkey.TryParse(text, out var hotkey));
        Assert.Equal(new Hotkey(modifiers, key), hotkey);
        Assert.True(Hotkey.TryParse(hotkey.ToString(), out var again));
        Assert.Equal(hotkey, again);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Shift")]
    [InlineData("Ctrl+LeftShift")]
    [InlineData("Ctrl+123")]
    [InlineData("Hyper+F9")]
    [InlineData("A")]           // needed for typing
    [InlineData("Shift+A")]
    public void Refuses_what_cannot_work(string? text) => Assert.False(Hotkey.TryParse(text, out _));

    [Fact]
    public void Defaults_are_valid_and_written_the_usual_way()
    {
        var s = new AppSettings();
        foreach (var text in new[] { s.HotkeyLock, s.HotkeyShowHide, s.HotkeyStartStop })
        {
            Assert.True(Hotkey.TryParse(text, out var hotkey));
            Assert.Equal(text, hotkey.ToString());
        }
    }
}
