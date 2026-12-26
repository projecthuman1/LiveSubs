using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace LiveSubs.Engines.Audio;

/// <summary>Exe is what AudioSourceSpec.Target takes, for example "chrome.exe"; Title is for the user, "Google Chrome".</summary>
public sealed record SoundApp(string Exe, string Title);
public sealed record SoundDevice(string Id, string Name, bool IsDefault);

/// <summary>What there is to listen to. Asks Windows each time (some ten milliseconds), so call it off the UI thread.</summary>
public static class SoundSources
{
    /// <summary>Apps that have sound open now, those that are playing first. Without LiveSubs itself.</summary>
    public static IReadOnlyList<SoundApp> Apps()
    {
        var tree = ProcessTree.Now();
        return [.. Sessions()
            .Where(s => !tree.WithParents(s.Pid).Contains(Environment.ProcessId))
            .Select(s => (s.Pid, s.Playing, Exe: tree.AppOf(s.Pid)))
            .Where(s => s.Exe is not null)
            .GroupBy(s => s.Exe!, StringComparer.OrdinalIgnoreCase)
            .Select(g => (App: new SoundApp(g.Key, TitleOf(g.Key, tree, g.First().Pid)), Playing: g.Any(s => s.Playing)))
            .OrderByDescending(a => a.Playing).ThenBy(a => a.App.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(a => a.App)];
    }

    /// <summary>Speakers, headphones and other outputs that are ready to use, the default one first.</summary>
    public static IReadOnlyList<SoundDevice> Devices()
    {
        using var enumerator = new MMDeviceEnumerator();
        string? defaultId = null;
        if (enumerator.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out var defaultDevice))
            using (defaultDevice) defaultId = defaultDevice!.ID;

        var found = new List<SoundDevice>();
        using var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
        foreach (var device in devices)
            using (device) found.Add(new SoundDevice(device.ID, device.FriendlyName, device.ID == defaultId));
        return [.. found.OrderByDescending(d => d.IsDefault).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Every program that has sound open on any output.</summary>
    internal static List<(int Pid, bool Playing)> Sessions()
    {
        var found = new List<(int, bool)>();
        using var enumerator = new MMDeviceEnumerator();
        using var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
        foreach (var device in devices)
        {
            using (device)
            {
                try
                {
                    using var manager = device.AudioSessionManager;
                    var sessions = manager.Sessions;
                    for (int i = 0; i < sessions.Count; i++)
                    {
                        using var session = sessions[i];
                        if (session.IsSystemSoundsSession || session.State == AudioSessionState.AudioSessionStateExpired) continue;
                        found.Add(((int)session.GetProcessID, session.State == AudioSessionState.AudioSessionStateActive));
                    }
                }
                catch (Exception) { /* this device went away while we looked; the others still count */ }
            }
        }
        return found;
    }

    private static string TitleOf(string exe, ProcessTree tree, int pid)
    {
        int owner = tree.WithParents(pid).First(p => string.Equals(tree.ExeOf(p), exe, StringComparison.OrdinalIgnoreCase));
        try
        {
            if (ProcessTree.PathOf(owner) is { } path && FileVersionInfo.GetVersionInfo(path).FileDescription is { } title
                && !string.IsNullOrWhiteSpace(title))
                return title.Trim();
        }
        catch (Exception) { /* no version information: the exe name will do */ }
        return Path.GetFileNameWithoutExtension(exe);
    }
}
