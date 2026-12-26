using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace LiveSubs.Tests.Audio;

/// <summary>A second process that plays a sound. The test program doubles as the player: started as LiveSubs.Tests.exe with
/// LIVESUBS_TEST_PLAY set, it plays that file and ends before any test code runs.</summary>
internal static class Player
{
    public const string Exe = "LiveSubs.Tests.exe";
    private const string FileVariable = "LIVESUBS_TEST_PLAY", DelayVariable = "LIVESUBS_TEST_DELAY";

    [ModuleInitializer]
    internal static void PlayInsteadOfTesting()
    {
        if (Environment.GetEnvironmentVariable(FileVariable) is not { } file) return;
        Thread.Sleep(int.Parse(Environment.GetEnvironmentVariable(DelayVariable)!));
        using (var enumerator = new MMDeviceEnumerator())
        using (var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
        using (var reader = new WaveFileReader(file))
        using (var player = new WasapiPlayerBuilder().WithDevice(device).WithSharedMode().Build())
        using (var done = new ManualResetEventSlim())
        {
            player.PlaybackStopped += (_, _) => done.Set();
            player.Init(reader);
            player.Play();
            done.Wait(TimeSpan.FromSeconds(30));
        }
        Environment.Exit(0);
    }

    /// <param name="ownChild">False starts it through a shell that ends at once, so it does not belong to our process tree.</param>
    public static async Task PlayAsync(string file, bool ownChild = false, int delay = 0)
    {
        string exe = Path.Combine(AppContext.BaseDirectory, Exe);
        var start = ownChild
            ? new ProcessStartInfo(exe)
            : new ProcessStartInfo("cmd.exe", $"/c start \"\" /b \"{exe}\"");
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.Environment[FileVariable] = file;
        start.Environment[DelayVariable] = delay.ToString();
        start.Environment["DOTNET_ROOT"] = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync();
        if (ownChild && process.ExitCode != 0) throw new InvalidOperationException("The player failed.");
    }

    public static async Task WaitUntilEndedAsync()
    {
        for (int i = 0; i < 200 && Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Exe)).Length > 0; i++)
            await Task.Delay(100);
    }
}
