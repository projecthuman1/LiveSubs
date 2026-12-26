using System.Globalization;
using LiveSubs.App.Controls;
using LiveSubs.App.Services;
using LiveSubs.Core;
using LiveSubs.Engines.Audio;

namespace LiveSubs.App.ViewModels;

/// <summary>What the pickers offer, and how a choice is written into the settings.</summary>
public static class Choices
{
    /// <summary>Picker key for "detect any language", which is From = auto with the engine that knows them all.</summary>
    public const string AnyLanguage = "auto-any";

    public static IReadOnlyList<PickerItem> From { get; } =
    [
        new(Languages.Auto, "Automatic", "Finds out by itself. 25 European languages"),
        new(AnyLanguage, "Automatic, any language", "Also Japanese, Arabic and so on. A bit slower"),
        .. Languages.All.Where(l => l.CanListen && l.CanTranslate).Select(Item),
    ];

    public static IReadOnlyList<PickerItem> To { get; } = [.. Languages.All.Where(l => l.CanTranslate).Select(Item)];

    public static string FromKey(AppSettings s) => s is { From: Languages.Auto, Speech: SpeechChoice.Whisper } ? AnyLanguage : s.From;

    public static void SetFrom(AppSettings s, string key)
    {
        if (key == AnyLanguage) (s.From, s.Speech) = (Languages.Auto, SpeechChoice.Whisper);
        else
        {
            // Coming from "any language" the slower engine is no longer asked for.
            if (FromKey(s) == AnyLanguage) s.Speech = SpeechChoice.Auto;
            s.From = key;
        }
    }

    private static PickerItem Item(Language l)
    {
        string own;
        try { own = CultureInfo.GetCultureInfo(l.Code).NativeName; }
        catch (CultureNotFoundException) { own = ""; }
        return new(l.Code, l.EnglishName, Words: $"{own} {l.Code}");
    }

    // ---------- Sound ----------

    public static string SoundKey(AudioSourceSpec s) => s.Kind switch
    {
        AudioSourceKind.OneApp => "app:" + s.Target,
        AudioSourceKind.OneDevice => "device:" + s.Target,
        _ => "all",
    };

    public static void SetSound(AppSettings s, string key)
    {
        (s.SourceKind, s.SourceTarget) = key.Split(':', 2) switch
        {
            ["app", var exe] => (AudioSourceKind.OneApp, exe),
            ["device", var id] => (AudioSourceKind.OneDevice, id),
            _ => (AudioSourceKind.AllSound, (string?)null),
        };
    }

    /// <summary>The chosen one is always in the list, even when the app is not playing or the device is unplugged.</summary>
    public static IReadOnlyList<PickerItem> Sounds(AudioSourceSpec chosen, IReadOnlyList<SoundApp> apps, IReadOnlyList<SoundDevice> devices)
    {
        const string appGroup = "Only one app", deviceGroup = "Only one output";
        var list = new List<PickerItem> { new("all", SoundNames.AllSound, "Everything this PC plays", "") };
        list.AddRange(apps.Select(a => new PickerItem("app:" + a.Exe, a.Title, null, appGroup, a.Exe)));
        var key = SoundKey(chosen);
        if (chosen.Kind == AudioSourceKind.OneApp && !list.Any(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase)))
            list.Add(new(key, SoundNames.OfExe(chosen.Target!), "Not playing now", appGroup));
        list.AddRange(devices.Select(d => new PickerItem("device:" + d.Id, d.Name, d.IsDefault ? "In use now" : null, deviceGroup)));
        if (chosen.Kind == AudioSourceKind.OneDevice && list.All(i => i.Key != key))
            list.Add(new(key, "Another output", "Not connected now", deviceGroup));
        return list;
    }
}
