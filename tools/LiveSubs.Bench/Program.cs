// Developer tool.  record <seconds> <file.wav>          saves what the PC plays now (16 kHz mono)
//                  words <file.wav> <from s> <to s>     one plain decode, for comparing
//                  run <file.wav> [from] [to] [show]    replays it in real time through the whole chain, silently
//                      [nospeakers]                     without finding out who speaks, to see what that costs
//                  trace <folder> <file.wav>...         the same for German to English, and saves what went to the display (.trace)
//                  replay <file.trace>...               what a reader gets of that, old presenter against new, without engines;
//                                                       also made-up quick dialogue ("stall": the translator hangs for 12 s). show:talk:new prints that screen
//                  speed <file.wav> ... [setting=value] compares settings on a clock of its own, see SpeedTest.cs
using System.Diagnostics;
using System.Text;
using LiveSubs.Core;
using LiveSubs.Core.Live;
using LiveSubs.Core.Pipeline;
using LiveSubs.Core.Speakers;
using LiveSubs.Engines.Audio;
using LiveSubs.Engines.Speech;
using LiveSubs.Engines.Translate;

Console.OutputEncoding = Encoding.UTF8;
var models = Environment.GetEnvironmentVariable("LIVESUBS_MODELS") ?? throw new InvalidOperationException("Set LIVESUBS_MODELS to the model folder.");
var native = Environment.GetEnvironmentVariable("LIVESUBS_NATIVE") ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\..\..\..\third_party"));

var threads = int.Parse(Environment.GetEnvironmentVariable("LIVESUBS_THREADS") ?? "2");

if (args is ["record", var seconds, var file]) await Record(int.Parse(seconds), file);
else if (args is ["speed", "cost", var sound]) await SpeedTest.Measure(sound, models);
else if (args is ["speed", ..]) await SpeedTest.Run(args[1..], models, native);
else if (args is ["run", ..]) await Run(args[1], args.ElementAtOrDefault(2) ?? "de", args.ElementAtOrDefault(3) ?? "en", args.Contains("show"), !args.Contains("nospeakers"));
else if (args is ["trace", ..]) await Traces.Record(models, native, threads, args[1], args[2..]);
else if (args is ["replay", ..]) Replay.Run(args[1..]);
else if (args is ["calm", ..]) Replay.Calm(args[1..]);
else if (args is ["steady", var texts, var first, var many, .. var ways])
{
    await using var translator = new LlamaTranslator(Path.Combine(native, "llama"), Path.Combine(models, "hy-mt3", "Hy-MT3-1.8B-Q4_K_M.gguf"));
    await translator.LoadAsync(default);
    await Steady.Run(texts, int.Parse(first), int.Parse(many), translator, ways);
}
else if (args is ["words", var clip, var a, var b])
{
    // What the engine hears in one stretch, decoded at once: to tell engine mistakes from cutting mistakes.
    await using var engine = new ParakeetEngine(Path.Combine(models, "parakeet-ultra"), threads);
    await engine.LoadAsync(default);
    var samples = new List<float>();
    await foreach (var c in new WavFileSource(clip, realTime: false).ReadAsync(default)) samples.AddRange(c.Samples16k);
    var part = samples.Skip((int)(double.Parse(a) * 16000)).Take((int)((double.Parse(b) - double.Parse(a)) * 16000)).ToArray();
    foreach (var w in await engine.DecodeAsync(part, TimeSpan.FromSeconds(double.Parse(a)), "de", default)) Console.Write($"{w.Text}({w.Start.TotalSeconds:0.0}) ");
    using var vad = new SileroVad(Path.Combine(native, "assets", "silero_vad.onnx"));
    Console.Write("\nvoice from/to: ");
    var was = false;
    for (int i = 0; i + IVad.FrameSize <= samples.Count; i += IVad.FrameSize)
    {
        bool voice = vad.Accept(samples.GetRange(i, IVad.FrameSize).ToArray());
        double t = i / 16000.0;
        if (voice != was && t >= double.Parse(a) && t <= double.Parse(b)) Console.Write(voice ? $"{t:0.0}-" : $"{t:0.0}  ");
        was = voice;
    }
    Console.WriteLine();
}
else Console.WriteLine("words <file.wav> <from s> <to s> | record <seconds> <file.wav> | run <file.wav> [from] [to] [show] [nospeakers] | speed <file.wav> ... [setting=value ...] | trace <folder> <file.wav>... | replay <file.trace>... [show:<name>:<old|new|top>]");

static async Task Record(int seconds, string file)
{
    await using var source = new LoopbackSource(new AudioSourceSpec(AudioSourceKind.AllSound));
    source.Faulted += Console.WriteLine;
    using var end = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
    var all = new List<float>();
    try { await foreach (var chunk in source.ReadAsync(end.Token)) all.AddRange(chunk.Samples16k); }
    catch (OperationCanceledException) { }
    using var w = new BinaryWriter(File.Create(file));
    w.Write("RIFF"u8); w.Write(36 + all.Count * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
    w.Write(16000); w.Write(32000); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(all.Count * 2);
    foreach (var s in all) w.Write((short)(Math.Clamp(s, -1, 1) * 32767));
    Console.WriteLine($"{all.Count / 16000.0:0.0} s, peak {all.Select(Math.Abs).DefaultIfEmpty().Max():0.000}");
}

async Task Run(string wav, string from, string to, bool show, bool who)
{
    await using var speech = new ParakeetEngine(Path.Combine(models, "parakeet-ultra"), threads);
    await using var translator = new LlamaTranslator(Path.Combine(native, "llama"), Path.Combine(models, "hy-mt3", "Hy-MT3-1.8B-Q4_K_M.gguf"));
    var loading = Stopwatch.StartNew();
    await Task.WhenAll(speech.LoadAsync(default), translator.LoadAsync(default));
    Console.WriteLine($"loaded in {loading.Elapsed.TotalSeconds:0.0} s");

    await using var source = new WavFileSource(wav, realTime: true);
    using var vad = new SileroVad(Path.Combine(native, "assets", "silero_vad.onnx"));
    var segmenter = new LiveSegmenter(show ? new Traced(speech) : speech, vad, new LiveSegmenterOptions { Language = from });
    segmenter.DecodeFailed += e => Console.WriteLine("decode failed: " + e.Message);
    using var speakers = who ? new SpeakerListener(() => new VoicePrints(Path.Combine(native, "assets", "voice-prints.onnx"))) : null;
    if (speakers is not null) speakers.Failed += e => Console.WriteLine("speakers failed: " + e.Message);
    await using var pipeline = new SubtitlePipeline(source, segmenter, translator, new PipelineOptions { From = from, To = to }, speakers);
    int late = 0;
    pipeline.SpeakerFound += found => { late++; Console.WriteLine($"    (speaker {found.Speaker} for sentence {found.Sentence}, after its final line)"); };

    var clock = Stopwatch.StartNew();
    var cpu = Process.GetCurrentProcess().TotalProcessorTime;
    var first = new Dictionary<long, double>();
    // What a viewer notices: how old the newest translated word is, and how long the text stands still.
    List<double> behind = [], still = [];
    var (shown, shownAt) = ("", 0.0);
    List<double> firstDelay = [], finalDelay = [];
    pipeline.Problem += p => Console.WriteLine("problem: " + p);
    pipeline.LineChanged += line =>
    {
        double now = clock.Elapsed.TotalSeconds;
        if (line.Translation.Length > 0 && line.Translation != shown)
        {
            behind.Add(now - line.End.TotalSeconds);
            if (shownAt > 0) still.Add(now - shownAt);
            (shown, shownAt) = (line.Translation, now);
        }
        if (line.Translation.Length > 0 && first.TryAdd(line.SentenceId, now)) firstDelay.Add(now - line.Start.TotalSeconds);
        if (show && !line.IsFinal) Console.WriteLine($"   {now,6:0.0}  {line.Original}  =>  {line.Translation}");
        if (!line.IsFinal || line.Original.Length == 0) return;
        finalDelay.Add(now - line.End.TotalSeconds);
        Console.WriteLine($"[{line.Start.TotalSeconds,6:0.0}-{line.End.TotalSeconds,6:0.0}] first +{first.GetValueOrDefault(line.SentenceId) - line.Start.TotalSeconds:0.0} final +{now - line.End.TotalSeconds:0.0}\n    {line.Speaker}: {line.Original}\n    {line.Translation}");
    };
    await pipeline.RunAsync(default);
    Console.WriteLine($"on screen: {Middle(behind)} behind the voice; new text every: {Middle(still)}, longest {still.DefaultIfEmpty().Max():0.0} s");
    var used = (Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalSeconds / clock.Elapsed.TotalSeconds;
    Console.WriteLine($"sentence by sentence: appears after its start: {Middle(firstDelay)}; finished after it ends: {Middle(finalDelay)}; {used:0.00} cores");
    Process.GetCurrentProcess().Refresh();
    Console.WriteLine($"average: first {firstDelay.Average():0.000} s, finished {finalDelay.Average():0.000} s; memory {Process.GetCurrentProcess().PrivateMemorySize64 / 1e6:0} MB; {late} speakers known only after the final line");
}

static string Middle(List<double> v)
{
    if (v.Count == 0) return "-";
    v.Sort();
    return $"median {v[v.Count / 2]:0.0} s, 90% {v[(int)(v.Count * 0.9)]:0.0} s";
}

/// <summary>Prints every decode: the part of the sound, how long it took and what came out.</summary>
sealed class Traced(ISpeechEngine inner) : ISpeechEngine
{
    public string Name => inner.Name;
    public IReadOnlySet<string> Languages => inner.Languages;
    public Task LoadAsync(CancellationToken ct) => inner.LoadAsync(ct);
    public ValueTask DisposeAsync() => inner.DisposeAsync();

    public async Task<IReadOnlyList<Word>> DecodeAsync(ReadOnlyMemory<float> window, TimeSpan start, string? lang, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        var words = await inner.DecodeAsync(window, start, lang, ct);
        Console.WriteLine($"      decode {start.TotalSeconds:0.0}-{start.TotalSeconds + window.Length / 16000.0:0.0} took {clock.ElapsedMilliseconds} ms: {string.Join(" ", words.Select(w => w.Text))}");
        return words;
    }
}
