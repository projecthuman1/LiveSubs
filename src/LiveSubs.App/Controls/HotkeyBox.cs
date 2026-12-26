using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using LiveSubs.App.Hotkeys;

namespace LiveSubs.App.Controls;

/// <summary>Shows a shortcut. Click it, then press the new keys. Esc keeps the old ones, Backspace switches the shortcut off.</summary>
public sealed class HotkeyBox : Button
{
    public static readonly DependencyProperty KeysProperty = DependencyProperty.Register(nameof(Keys), typeof(string), typeof(HotkeyBox),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((HotkeyBox)d).ShowKeys()));
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(HotkeyBox),
        new PropertyMetadata("", (d, _) => ((HotkeyBox)d).ShowKeys()));

    private bool _recording;

    public HotkeyBox()
    {
        SetResourceReference(StyleProperty, "DefaultButtonStyle");
        MinWidth = 180;
        MinHeight = 34;
        ToolTip = "Click, then press the new keys. Backspace switches it off.";
        ShowKeys();
    }

    /// <summary>For example "Ctrl+Shift+F9"; empty = off.</summary>
    public string Keys { get => (string)GetValue(KeysProperty); set => SetValue(KeysProperty, value); }
    /// <summary>What the shortcut does, for screen readers.</summary>
    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    /// <summary>True when it starts to wait for keys, false when it is done. The old shortcuts must rest in between.</summary>
    public event Action<bool>? Recording;

    protected override void OnClick()
    {
        base.OnClick();
        if (!_recording) Record(true);
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        if (_recording) Record(false);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (!_recording) { base.OnPreviewKeyDown(e); return; }
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;   // with Alt held, WPF reports the key there
        var modifiers = Keyboard.Modifiers;
        if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin)) modifiers |= ModifierKeys.Windows;

        if (modifiers == ModifierKeys.None && key == Key.Escape) Record(false);
        else if (modifiers == ModifierKeys.None && key is Key.Back or Key.Delete) Take("");
        else if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) Show("Now press another key");
        else if (new Hotkey(modifiers, key) is { IsUsable: true } hotkey) Take(hotkey.ToString());
        else Show("Hold Ctrl or Alt too");
    }

    private void Take(string keys)
    {
        SetCurrentValue(KeysProperty, keys);
        Record(false);
    }

    private void Record(bool on)
    {
        _recording = on;
        SetResourceReference(StyleProperty, on ? "AccentButtonStyle" : "DefaultButtonStyle");
        if (on) Show("Press the keys"); else ShowKeys();
        Recording?.Invoke(on);
    }

    private void ShowKeys() => Show(Keys.Length > 0 ? Keys : "Off");

    private void Show(string text)
    {
        Content = text;
        AutomationProperties.SetName(this, $"{Label}: {text}");
    }
}
