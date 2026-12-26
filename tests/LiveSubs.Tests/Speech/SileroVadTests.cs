using System.Diagnostics;
using LiveSubs.Core;
using LiveSubs.Engines.Speech;
using Xunit;
using Xunit.Abstractions;
using static LiveSubs.Tests.Speech.SpeechTestData;

namespace LiveSubs.Tests.Speech;

[Collection("Models")]
public class SileroVadTests(ITestOutputHelper log)
{
    static List<bool> Run(SileroVad vad, float[] audio)
    {
        var answers = new List<bool>();
        for (int i = 0; i + IVad.FrameSize <= audio.Length; i += IVad.FrameSize) answers.Add(vad.Accept(audio.AsSpan(i, IVad.FrameSize)));
        return answers;
    }

    [ModelFact(nameof(Vad), nameof(Fleurs))]
    public void Tells_speech_from_silence_and_noise()
    {
        using var vad = new SileroVad(Vad);
        var speech = Clips(5).SelectMany(c => c.Samples).ToArray();
        double inSpeech = Run(vad, speech).Average(b => b ? 1.0 : 0);
        var after = Run(vad, new float[32000]);
        vad.Reset();
        double inNoise = Run(vad, Noise(160000, 0.05f)).Average(b => b ? 1.0 : 0);
        log.WriteLine($"speech {inSpeech:P0}, noise {inNoise:P0}, silent {after.LastIndexOf(true) + 1} frames after the end");
        Assert.True(inSpeech > 0.6);
        Assert.True(inNoise < 0.05);
        Assert.True(after.LastIndexOf(true) < 16);
        Assert.Throws<ArgumentException>(() => vad.Accept(new float[100]));
    }

    [ModelFact(nameof(Vad))]
    public void Works_in_a_folder_with_foreign_letters()
    {
        foreach (string name in new[] { "Jürgen Ünal", "Łukasz 日本" })
        {
            string folder = Path.Combine(AppContext.BaseDirectory, "folders", name);
            Directory.CreateDirectory(folder);
            File.Copy(Vad, Path.Combine(folder, "vad.onnx"), true);
            using (var vad = new SileroVad(Path.Combine(folder, "vad.onnx"))) vad.Accept(new float[IVad.FrameSize]);
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Says_when_the_file_is_damaged()
    {
        string file = Path.Combine(AppContext.BaseDirectory, "damaged vad.onnx");
        File.WriteAllText(file, "this is not a model");
        Assert.Throws<SpeechException>(() => new SileroVad(file));
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }

    /// <summary>Of this process, without what .NET manages itself.</summary>
    static long NativeMemory()
    {
        GC.Collect();
        return Process.GetCurrentProcess().PrivateMemorySize64 - GC.GetGCMemoryInfo().TotalCommittedBytes;
    }

    [ModelFact(nameof(Vad), nameof(Fleurs))]
    public void Memory_stays_the_same_when_nobody_pauses()
    {
        using var vad = new SileroVad(Vad);
        // Two seconds without a pause, over and over: 20 minutes, 77 MB of sound.
        var speech = Clips(1).First().Samples[(9 * 16000)..(11 * 16000)];
        double talking = Run(vad, speech).Concat(Run(vad, speech)).TakeLast(30).Average(b => b ? 1.0 : 0);
        // Other models that were just closed still give back or take memory, so look twice: a leak grows both times.
        var grown = new List<double>();
        for (int half = 0; half < 2; half++)
        {
            long before = NativeMemory();
            for (int i = 0; i < 300; i++) Run(vad, speech);
            grown.Add((NativeMemory() - before) / 1e6);
        }
        log.WriteLine($"speech {talking:P0}, memory {grown[0]:+0.0;-0.0} and {grown[1]:+0.0;-0.0} MB");
        Assert.True(talking > 0.9);
        Assert.True(grown.Min() < 15);
    }
}
