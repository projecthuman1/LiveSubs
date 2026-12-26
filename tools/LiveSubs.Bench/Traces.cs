using System.Diagnostics;
using System.Globalization;
using LiveSubs.Core;
using LiveSubs.Core.Live;
using LiveSubs.Core.Pipeline;
using LiveSubs.Engines.Audio;
using LiveSubs.Engines.Speech;
using LiveSubs.Engines.Translate;

/// <summary>A line and when it reached the display, in seconds from the start of the sound.</summary>
sealed record Event(double At, SubtitleLine Line);

/// <summary>What the pipeline sent to the display, kept in a file so it can be shown again and again without the engines.</summary>
static class Traces
{
    public static async Task Record(string models, string native, int threads, string folder, string[] clips)
    {
        await using var speech = new ParakeetEngine(Path.Combine(models, "parakeet-ultra"), threads);
        await using var translator = new LlamaTranslator(Path.Combine(native, "llama"), Path.Combine(models, "hy-mt3", "Hy-MT3-1.8B-Q4_K_M.gguf"));
        await Task.WhenAll(speech.LoadAsync(default), translator.LoadAsync(default));
        foreach (var clip in clips)
        {
            await using var source = new WavFileSource(clip, realTime: true);
            using var vad = new SileroVad(Path.Combine(native, "assets", "silero_vad.onnx"));
            var segmenter = new LiveSegmenter(speech, vad, new LiveSegmenterOptions { Language = "de" });
            await using var pipeline = new SubtitlePipeline(source, segmenter, translator, new PipelineOptions { From = "de", To = "en" });
            var events = new List<Event>();
            var clock = Stopwatch.StartNew();
            pipeline.LineChanged += line => events.Add(new Event(clock.Elapsed.TotalSeconds, line));
            await pipeline.RunAsync(default);
            var file = Path.Combine(folder, Path.GetFileNameWithoutExtension(clip) + ".trace");
            Write(file, events);
            Console.WriteLine($"{file}: {events.Count} lines, {events.Count(e => e.Line.IsFinal)} sentences");
        }
    }

    public static void Write(string file, IEnumerable<Event> events)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllLines(file, events.Select(e => string.Join('\t', [N(e.At), $"{e.Line.SentenceId}", $"{e.Line.Revision}", e.Line.IsFinal ? "final" : "draft",
            N(e.Line.Start.TotalSeconds), N(e.Line.End.TotalSeconds), e.Line.Original.ReplaceLineEndings(" "), e.Line.Translation.ReplaceLineEndings(" ")])));
        static string N(double v) => v.ToString("0.000", CultureInfo.InvariantCulture);
    }

    public static List<Event> Read(string file) => File.ReadLines(file).Select(row => row.Split('\t')).Select(p => new Event(D(p[0]),
        new SubtitleLine(long.Parse(p[1]), int.Parse(p[2]), p[6], p[7], p[3] == "final", TimeSpan.FromSeconds(D(p[4])), TimeSpan.FromSeconds(D(p[5]))))).ToList();

    private static double D(string v) => double.Parse(v, CultureInfo.InvariantCulture);
}
