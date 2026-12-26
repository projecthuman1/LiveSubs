using System.Diagnostics;
using LiveSubs.Core;
using LiveSubs.Engines.Audio;
using Xunit;
using Xunit.Abstractions;

namespace LiveSubs.Tests.Audio;

/// <summary>Plays short quiet speech on the real sound device, so it only runs when asked: LIVESUBS_SOUND_TESTS=1.</summary>
internal sealed class SoundFactAttribute : FactAttribute
{
    public SoundFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("LIVESUBS_SOUND_TESTS") != "1") Skip = "Plays sound. Set LIVESUBS_SOUND_TESTS=1 to run.";
        else if (!File.Exists(Path.Combine(AppContext.BaseDirectory, Player.Exe))) Skip = "Build with -p:UseAppHost=true to get the player.";
    }
}

/// <summary>Opens the real sound device but plays nothing.</summary>
internal sealed class DeviceFactAttribute : FactAttribute
{
    public DeviceFactAttribute()
    {
        try { if (SoundSources.Devices().Count > 0) return; }
        catch (Exception) { /* no sound service either */ }
        Skip = "Needs a speaker or headphone.";
    }
}

public sealed class LoopbackSourceTests(ITestOutputHelper log) : IDisposable
{
    private static readonly string Clips = Path.Combine(TestFiles.Clips, "dev");
    private const float Volume = 0.08f;
    private readonly string _quietClip = Path.Combine(AppContext.BaseDirectory, $"quiet-{Guid.NewGuid():N}.wav");

    public void Dispose() => File.Delete(_quietClip);

    [SoundFact]
    public async Task All_sound_hears_another_program()
    {
        var clip = await MakeQuietClipAsync();
        var heard = await RecordAsync(new(AudioSourceKind.AllSound), PlayToTheEndAsync);
        AssertHeard(clip, heard, 0.98);
    }

    [SoundFact]
    public async Task All_sound_leaves_out_our_own_programs()
    {
        var clip = await MakeQuietClipAsync();
        var heard = await RecordAsync(new(AudioSourceKind.AllSound), () => Player.PlayAsync(_quietClip, ownChild: true));
        var (match, _) = Signal.Find(clip, heard);
        log.WriteLine($"match {match:0.000}");
        Assert.True(match < 0.3);
    }

    [SoundFact]
    public async Task One_device_hears_what_it_plays()
    {
        var clip = await MakeQuietClipAsync();
        var device = SoundSources.Devices()[0];
        Assert.True(device.IsDefault);
        var heard = await RecordAsync(new(AudioSourceKind.OneDevice, device.Id), PlayToTheEndAsync);
        AssertHeard(clip, heard, 0.98);
    }

    [SoundFact]
    public async Task One_app_waits_for_the_app_and_finds_it_again_after_a_restart()
    {
        var clip = await MakeQuietClipAsync();
        await Player.WaitUntilEndedAsync();
        var problems = new List<string>();
        var heard = await RecordAsync(new(AudioSourceKind.OneApp, Player.Exe), async () =>
        {
            await Task.Delay(1500);
            await Player.PlayAsync(_quietClip, delay: 2000);
            await Task.Delay(4000);
            Assert.Contains(SoundSources.Apps(), a => a.Exe == Player.Exe && a.Title.Length > 0);
            await Player.WaitUntilEndedAsync();
            await Task.Delay(1500);
            await Player.PlayAsync(_quietClip, delay: 2000);
            await Player.WaitUntilEndedAsync();
            await Task.Delay(300);
        }, problems);

        int first = AssertHeard(clip, heard, 0.98);
        heard.AsSpan(first, clip.Length).Clear();
        AssertHeard(clip, heard, 0.98);
        Assert.InRange(problems.Count, 2, 3);       // the end of the second player may be noticed too
        Assert.All(problems, p => Assert.Equal("LiveSubs.Tests.exe is not open. Waiting for it to start.", p));
    }

    [DeviceFact]
    public async Task One_app_is_tried_again_after_all_sound_had_to_stand_in()
    {
        int tries = 0;
        await using var source = new LoopbackSource(new(AudioSourceKind.OneApp, "explorer.exe"))
        {
            TryAppAgain = TimeSpan.FromMilliseconds(300),
            OpenApp = (app, output) => ++tries <= 2 ? throw new InvalidOperationException("not now")
                : Capture.OpenProcessAsync(app, NAudio.CoreAudioApi.ProcessLoopbackMode.IncludeTargetProcessTree, output),
        };
        var events = new List<string>();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        source.Faulted += events.Add;
        source.Recovered += () => { events.Add("fine"); stop.CancelAfter(1000); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { await foreach (var _ in source.ReadAsync(stop.Token)) { } });
        Assert.Equal(["Could not listen to explorer.exe alone. Listening to all sound instead.", "fine"], events);
        Assert.Equal(3, tries);     // and then it stays
    }

    [SoundFact]
    public async Task Silence_gives_zeros_in_real_time_and_a_missing_device_is_told_once()
    {
        var problems = new List<string>();
        var clock = Stopwatch.StartNew();
        var heard = await RecordAsync(new(AudioSourceKind.OneDevice, "{0.0.0.00000000}.{00000000-0000-0000-0000-000000000000}"), () => Task.Delay(4000), problems);
        double seconds = heard.Length / 16000.0;
        log.WriteLine($"{seconds:0.00} s of zeros in {clock.Elapsed.TotalSeconds:0.00} s");
        Assert.InRange(seconds, 3.6, 4.05);
        Assert.All(heard, s => Assert.Equal(0, s));
        Assert.Equal(["This speaker or headphone is not connected. Waiting for it."], problems);
    }

    [SoundFact]
    public async Task Starting_and_stopping_again_and_again_leaves_nothing_behind()
    {
        var kinds = new AudioSourceSpec[]
        {
            new(AudioSourceKind.AllSound), new(AudioSourceKind.OneDevice, SoundSources.Devices()[0].Id), new(AudioSourceKind.OneApp, "explorer.exe"),
        };
        async Task Cycle(int i)
        {
            await using var source = new LoopbackSource(kinds[i % kinds.Length]);
            using var stop = new CancellationTokenSource();
            int chunks = 0;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await foreach (var _ in source.ReadAsync(stop.Token))
                    if (++chunks == 10) stop.Cancel();
            });
            SoundSources.Apps();
        }
        (int Handles, int Threads, long Megabytes) Count()
        {
            for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            using var me = Process.GetCurrentProcess();
            return (me.HandleCount, me.Threads.Count, me.PrivateMemorySize64 >> 20);
        }

        for (int i = 0; i < 6; i++) await Cycle(i);
        var before = Count();
        for (int i = 0; i < 21; i++) await Cycle(i);
        var after = Count();
        log.WriteLine($"before {before}, after {after}");
        Assert.InRange(after.Handles - before.Handles, -1000, 20);
        Assert.InRange(after.Threads - before.Threads, -100, 5);
    }

    /// <summary>Five seconds of German speech, turned down. Returns the same samples for comparing.</summary>
    private async Task<float[]> MakeQuietClipAsync()
    {
        var samples = new List<float>();
        await foreach (var chunk in new WavFileSource(Directory.GetFiles(Clips, "*.wav").Order().First(), realTime: false).ReadAsync(default))
            samples.AddRange(chunk.Samples16k);
        float gain = Volume / samples.Max(Math.Abs);
        var clip = samples.Skip(8000).Take(5 * 16000).Select(s => s * gain).ToArray();
        using var writer = new NAudio.Wave.WaveFileWriter(_quietClip, NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        writer.WriteSamples(clip, 0, clip.Length);
        return clip;
    }

    private async Task PlayToTheEndAsync()
    {
        await Player.PlayAsync(_quietClip);
        await Player.WaitUntilEndedAsync();
        await Task.Delay(300);      // the source is up to 0.2 s behind
    }

    /// <summary>Records while the given work runs, and checks the clock of the chunks on the way.</summary>
    private async Task<float[]> RecordAsync(AudioSourceSpec spec, Func<Task> play, List<string>? problems = null)
    {
        await using var source = new LoopbackSource(spec);
        source.Faulted += p => { log.WriteLine("problem: " + p); problems?.Add(p); };
        source.Recovered += () => log.WriteLine("recovered");
        var heard = new List<float>();
        var clock = Stopwatch.StartNew();
        double latest = 0, highest = 0;
        var playing = Task.Run(play);
        await foreach (var chunk in source.ReadAsync(default))
        {
            Assert.Equal((double)heard.Count / 16000, chunk.Start.TotalSeconds, 6);
            heard.AddRange(chunk.Samples16k);
            latest = Math.Max(latest, clock.Elapsed.TotalSeconds - heard.Count / 16000.0);
            highest = Math.Max(highest, source.Level);
            if (playing.IsCompleted) break;
        }
        await playing;
        log.WriteLine($"{spec.Kind}: {heard.Count / 16000.0:0.00} s in {clock.Elapsed.TotalSeconds:0.00} s, at most {latest * 1000:0} ms behind, level up to {highest:0.000}");
        return [.. heard];
    }

    private int AssertHeard(float[] clip, float[] heard, double wanted)
    {
        var (match, at) = Signal.Find(clip, heard);
        double loudness = at < 0 ? 0 : Math.Sqrt(heard.Skip(at).Take(clip.Length).Sum(x => x * x) / clip.Sum(x => x * x));
        log.WriteLine($"match {match:0.0000} at {at / 16000.0:0.00} s, loudness x{loudness:0.00}");
        Assert.True(match > wanted, $"match {match:0.000}");
        return at;
    }
}
