using LiveSubs.Core;
using SherpaOnnx;

namespace LiveSubs.Engines.Speech;

/// <summary>Parakeet TDT on the processor through sherpa-onnx. Finds the language by itself; lang is not used.</summary>
public sealed class ParakeetEngine(string modelFolder, int threads = 2) : ISpeechEngine
{
    const int SampleRate = 16000;
    const int MinSamples = SampleRate / 10;     // less than this holds no word

    readonly DecodeGate _gate = new(nameof(ParakeetEngine));
    OfflineRecognizer? _recognizer;

    public string Name => "Parakeet";

    public IReadOnlySet<string> Languages { get; } = new HashSet<string>
    {
        "bg", "hr", "cs", "da", "nl", "en", "et", "fi", "fr", "de", "el", "hu", "it",
        "lv", "lt", "mt", "pl", "pt", "ro", "sk", "sl", "es", "sv", "ru", "uk"
    };

    public Task LoadAsync(CancellationToken ct) => _gate.RunAsync(() =>
    {
        _recognizer ??= Create();
        return true;
    }, ct);

    OfflineRecognizer Create()
    {
        string File(string name) => SherpaPath.Of(Path.Combine(modelFolder, name));
        var config = new OfflineRecognizerConfig();
        config.ModelConfig.Transducer.Encoder = File("encoder.int8.onnx");
        config.ModelConfig.Transducer.Decoder = File("decoder.int8.onnx");
        config.ModelConfig.Transducer.Joiner = File("joiner.int8.onnx");
        config.ModelConfig.Tokens = File("tokens.txt");
        config.ModelConfig.ModelType = "nemo_transducer";
        config.ModelConfig.NumThreads = threads;
        config.DecodingMethod = "greedy_search";
        // Every line is a piece of a word and its number. sherpa-onnx ends the whole program when that is not so.
        if (!System.IO.File.ReadLines(Path.Combine(modelFolder, "tokens.txt")).All(l => int.TryParse(l.AsSpan(l.LastIndexOf(' ') + 1), out _)))
            throw Damaged();
        var recognizer = new OfflineRecognizer(config);
        if (SherpaHandle.IsOpen(recognizer)) return recognizer;
        recognizer.Dispose();
        throw Damaged();
    }

    SpeechException Damaged() => new("The speech model could not be opened. Close some other programs and try again. "
        + $"If that does not help, delete this folder and press Start to download it again: {modelFolder}");

    public async Task<IReadOnlyList<Word>> DecodeAsync(ReadOnlyMemory<float> window, TimeSpan windowStart, string? lang, CancellationToken ct)
    {
        if (window.Length < MinSamples) return [];
        float[] samples = window.ToArray();     // the caller may reuse its buffer once we return
        return await _gate.RunAsync(() => Decode(samples, windowStart), ct).ConfigureAwait(false);
    }

    IReadOnlyList<Word> Decode(float[] samples, TimeSpan windowStart)
    {
        var recognizer = _recognizer ?? throw new InvalidOperationException("Call LoadAsync first.");
        using var stream = recognizer.CreateStream();
        stream.AcceptWaveform(SampleRate, samples);
        recognizer.Decode(stream);
        var result = stream.Result;
        return WordBuilder.Build(Pieces(result.Tokens ?? [], result.Timestamps ?? [], result.Durations ?? [],
            samples.Length / (double)SampleRate), windowStart);
    }

    internal static IEnumerable<SpeechPiece> Pieces(string[] tokens, float[] starts, float[] durations, double length)
    {
        const double frame = 0.08;
        for (int i = 0; i < tokens.Length && i < starts.Length; i++)
        {
            if (tokens[i] == "<unk>") continue;
            double duration = i < durations.Length ? durations[i] : frame;
            yield return new SpeechPiece(tokens[i], starts[i], Math.Min(length, starts[i] + Math.Max(frame, duration)));
        }
    }

    public ValueTask DisposeAsync() => new(_gate.CloseAsync(() =>
    {
        _recognizer?.Dispose();
        _recognizer = null;
    }));
}
