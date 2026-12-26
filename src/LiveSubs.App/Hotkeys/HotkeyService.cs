using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using LiveSubs.Core;

namespace LiveSubs.App.Hotkeys;

public enum HotkeyAction { Lock, ShowHide, StartStop }

/// <summary>Off = left empty. Taken = another program (or another action here) already uses it.</summary>
public enum HotkeyState { Off, Working, Taken, NotValid }

/// <summary>Keys that work in every program. Create and use it on the UI thread.</summary>
public sealed class HotkeyService : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_NOREPEAT = 0x4000;
    private static readonly IntPtr HWND_MESSAGE = -3;

    // Never shown: it only has to be there to receive the key message.
    private readonly HwndSource _window = new(new HwndSourceParameters("LiveSubs hotkeys") { ParentWindow = HWND_MESSAGE, WindowStyle = 0 });
    private readonly Dictionary<HotkeyAction, (string Text, HotkeyState State)> _states = [];

    public event Action<HotkeyAction>? Pressed;

    public HotkeyService() => _window.AddHook(OnMessage);

    public HotkeyState StateOf(HotkeyAction action) => _states.TryGetValue(action, out var s) ? s.State : HotkeyState.Off;

    /// <summary>What to press, or empty while it does not work.</summary>
    public string KeysOf(HotkeyAction action) => _states.TryGetValue(action, out var s) && s.State == HotkeyState.Working ? s.Text : "";

    /// <summary>Wanted, but in use by another program or twice here.</summary>
    public IReadOnlyList<string> TakenKeys => [.. _states.Values.Where(s => s.State == HotkeyState.Taken).Select(s => s.Text).Distinct()];

    /// <summary>Registers the three keys from the settings again. Returns those that do not work.</summary>
    public IReadOnlyList<HotkeyAction> Apply(AppSettings settings)
    {
        (HotkeyAction Action, string Text)[] wanted =
            [(HotkeyAction.Lock, settings.HotkeyLock), (HotkeyAction.ShowHide, settings.HotkeyShowHide), (HotkeyAction.StartStop, settings.HotkeyStartStop)];
        // Free the changed ones first, so two actions can swap their keys.
        foreach (var (action, text) in wanted)
            if (_states.TryGetValue(action, out var old) && old.Text != text) Release(action);
        foreach (var (action, text) in wanted) Set(action, text);
        return wanted.Where(w => StateOf(w.Action) is HotkeyState.Taken or HotkeyState.NotValid).Select(w => w.Action).ToList();
    }

    /// <summary>Changes one key. An empty text turns it off.</summary>
    public HotkeyState Set(HotkeyAction action, string? text)
    {
        text = text?.Trim() ?? "";
        if (_states.TryGetValue(action, out var old) && old.Text == text && old.State == HotkeyState.Working) return old.State;
        Release(action);
        var state = text.Length == 0 ? HotkeyState.Off
            : !Hotkey.TryParse(text, out var key) ? HotkeyState.NotValid
            // ModifierKeys has the same values as the MOD_ constants.
            : RegisterHotKey(_window.Handle, (int)action, (uint)key.Modifiers | MOD_NOREPEAT, (uint)KeyInterop.VirtualKeyFromKey(key.Key))
                ? HotkeyState.Working : HotkeyState.Taken;
        _states[action] = (text, state);
        return state;
    }

    public void Dispose()
    {
        foreach (var action in _states.Keys.ToList()) Release(action);
        _window.Dispose();
    }

    private void Release(HotkeyAction action)
    {
        if (_states.Remove(action, out var old) && old.State == HotkeyState.Working) UnregisterHotKey(_window.Handle, (int)action);
    }

    private IntPtr OnMessage(IntPtr window, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        if (message != WM_HOTKEY) return IntPtr.Zero;
        handled = true;
        Pressed?.Invoke((HotkeyAction)(int)w);
        return IntPtr.Zero;
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
}
