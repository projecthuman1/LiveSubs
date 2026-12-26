using System.IO;
using LiveSubs.Core;
using LiveSubs.Engines.Audio;

namespace LiveSubs.App.Services;

/// <summary>Words for a sound source.</summary>
public static class SoundNames
{
    public const string AllSound = "All sound";

    /// <summary>Asks Windows for the name, so not for the UI thread.</summary>
    public static string Of(AudioSourceSpec source) => source.Kind switch
    {
        AudioSourceKind.OneApp when source.Target is { } exe =>
            SoundSources.Apps().FirstOrDefault(a => a.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase))?.Title ?? OfExe(exe),
        AudioSourceKind.OneDevice when source.Target is { } id => SoundSources.Devices().FirstOrDefault(d => d.Id == id)?.Name ?? "Another device",
        _ => AllSound,
    };

    /// <summary>"chrome.exe" becomes "Chrome".</summary>
    public static string OfExe(string exe)
    {
        var name = Path.GetFileNameWithoutExtension(exe);
        return name.Length == 0 ? exe : char.ToUpperInvariant(name[0]) + name[1..];
    }
}
