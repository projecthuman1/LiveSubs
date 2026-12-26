using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace LiveSubs.App.Services;

internal static class Links
{
    /// <summary>Tests put something else here, so that no browser opens.</summary>
    public static Action<string> Opener { get; set; } = target => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();

    /// <summary>Opens a page, folder or file with the program Windows has for it.</summary>
    public static void Open(string target)
    {
        try { Opener(target); }
        catch (Exception x) when (x is Win32Exception or FileNotFoundException) { Log.Error("Could not open " + target, x); }
    }
}
