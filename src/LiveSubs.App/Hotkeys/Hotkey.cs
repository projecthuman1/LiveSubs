using System.Windows.Input;

namespace LiveSubs.App.Hotkeys;

/// <summary>A key with Ctrl, Shift, Alt or Win, written like "Ctrl+Shift+F9".</summary>
public readonly record struct Hotkey(ModifierKeys Modifiers, Key Key)
{
    // Only where the WPF name is not what is printed on the key.
    private static readonly Dictionary<string, Key> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Esc"] = Key.Escape, ["Enter"] = Key.Return, ["Backspace"] = Key.Back, ["Del"] = Key.Delete, ["Ins"] = Key.Insert,
        ["PageUp"] = Key.PageUp, ["PageDown"] = Key.PageDown, ["CapsLock"] = Key.CapsLock, ["PrintScreen"] = Key.PrintScreen,
        ["Plus"] = Key.OemPlus, ["Minus"] = Key.OemMinus, ["Comma"] = Key.OemComma, ["Period"] = Key.OemPeriod,
    };

    /// <summary>False when the text is empty, unknown, or a plain key that is needed for typing.</summary>
    public static bool TryParse(string? text, out Hotkey hotkey)
    {
        hotkey = default;
        var parts = (text ?? "").Split('+', StringSplitOptions.TrimEntries);
        var modifiers = ModifierKeys.None;
        foreach (var part in parts[..^1])
        {
            ModifierKeys? one = part.ToLowerInvariant() switch
            {
                "ctrl" or "control" or "strg" => ModifierKeys.Control,
                "shift" => ModifierKeys.Shift,
                "alt" => ModifierKeys.Alt,
                "win" or "windows" => ModifierKeys.Windows,
                _ => null,
            };
            if (one is null) return false;
            modifiers |= one.Value;
        }
        if (ParseKey(parts[^1]) is not { } key) return false;
        hotkey = new Hotkey(modifiers, key);
        return hotkey.IsUsable;
    }

    /// <summary>Shift alone still types, so other keys need Ctrl, Alt or Win. F-keys may stand alone.</summary>
    public bool IsUsable => !IsModifier(Key) && Key != Key.None
        && (Key is >= Key.F1 and <= Key.F24 || (Modifiers & ~ModifierKeys.Shift) != 0);

    private static Key? ParseKey(string name)
    {
        if (name.Length == 1 && char.IsAsciiDigit(name[0])) return Key.D0 + (name[0] - '0');
        if (Names.TryGetValue(name, out var key)) return key;
        // Enum.TryParse would also accept plain numbers.
        return name.Length > 0 && char.IsLetter(name[0]) && Enum.TryParse(name, true, out key) ? key : null;
    }

    private static bool IsModifier(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
        or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.System;

    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        var key = Key;
        parts.Add(key is >= Key.D0 and <= Key.D9 ? ((char)('0' + (key - Key.D0))).ToString()
            : Names.FirstOrDefault(n => n.Value == key).Key ?? key.ToString());
        return string.Join("+", parts);
    }
}
