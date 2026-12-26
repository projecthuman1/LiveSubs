using System.Text;
using LiveSubs.Core;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace LiveSubs.Engines.Speech;

/// <summary>Whisper on the graphics card (Vulkan), or on the processor when that does not work or useGpu is false.</summary>
public sealed class WhisperEngine(string modelFile, bool useGpu = true) : ISpeechEngine
{
    const int SampleRate = 16000;
    const int MinSamples = SampleRate / 10;
    const int PaddedSamples = SampleRate * 11 / 10;     // Whisper refuses less than a second
    const float Silence = 0.001f;                       // below this peak there is nothing to hear, but Whisper would still "hear" thanks

    readonly bool _hasDtw = Path.GetFileName(modelFile).Contains("large-v3-turbo", StringComparison.OrdinalIgnoreCase);
    readonly DecodeGate _gate = new(nameof(WhisperEngine));
    WhisperFactory? _factory;
    WhisperProcessor? _processor;
    string _language = "";

    public string Name => "Whisper";
    /// <summary>Known after LoadAsync.</summary>
    public bool UsesGpu { get; private set; }

    public IReadOnlySet<string> Languages { get; } = new HashSet<string>((
        "en zh de es ru ko fr ja pt tr pl ca nl ar sv it id hi fi vi he uk el ms cs ro da hu ta no th ur hr bg lt la mi ml cy sk te " +
        "fa lv bn sr az sl kn et mk br eu is hy ne mn bs kk sq sw gl mr pa si km sn yo so af oc ka be tg sd gu am yi lo uz fo ht ps " +
        "tk nn mt sa lb my bo tl mg as tt haw ln ha ba jw su").Split(' '));

    public Task LoadAsync(CancellationToken ct) => _gate.RunAsync(() =>
    {
        if (_processor is not null) return true;
        if (!File.Exists(modelFile)) throw new FileNotFoundException($"A model file is missing: {modelFile}", modelFile);
        RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu, RuntimeLibrary.CpuNoAvx];
        try { Open(useGpu); }
        catch (Exception) when (useGpu) { Close(); Open(gpu: false); }    // for example too little graphics memory
        UsesGpu = UsesGpu && RuntimeOptions.LoadedLibrary == RuntimeLibrary.Vulkan;
        return true;
    }, ct);

    void Open(bool gpu)
    {
        _factory = WhisperFactory.FromPath(modelFile, new WhisperFactoryOptions
        {
            UseGpu = gpu,
            // Takes the word times from the model's attention (DTW). The plain token times are up to 1.6 s wrong after a pause.
            // It needs to know the model, and rules out the slightly faster flash attention.
            UseDtwTimeStamps = _hasDtw,
            HeadsPreset = _hasDtw ? WhisperAlignmentHeadsPreset.LargeV3Turbo : WhisperAlignmentHeadsPreset.None,
        });
        var builder = _factory.CreateBuilder()
            .WithLanguage("en")
            .WithThreads(Math.Clamp(Environment.ProcessorCount / 2, 2, 6))
            .WithNoContext()
            .WithTemperature(0)
            .WithTemperatureInc(0)      // no second tries with random picks: they cost time and invent text
            .WithTokenTimestamps()
            .WithProbabilities();
        // Do not use WithSuppressRegex here: it tests every token of the vocabulary each step and makes decoding 4 x slower.
        builder.WithGreedySamplingStrategy(g => g.WithBestOf(1));
        _processor = builder.Build();
        _language = "en";
        UsesGpu = gpu;
        if (gpu) Decode(new float[SampleRate], TimeSpan.Zero, "en", CancellationToken.None);     // the first run is slow because the driver builds its programs
    }

    public async Task<IReadOnlyList<Word>> DecodeAsync(ReadOnlyMemory<float> window, TimeSpan windowStart, string? lang, CancellationToken ct)
    {
        if (window.Length < MinSamples || !window.Span.ContainsAnyExceptInRange(-Silence, Silence)) return [];
        var samples = new float[Math.Max(window.Length, PaddedSamples)];
        window.CopyTo(samples);
        return await _gate.RunAsync(() => Decode(samples, windowStart, lang ?? "auto", ct), ct).ConfigureAwait(false);
    }

    IReadOnlyList<Word> Decode(float[] samples, TimeSpan windowStart, string language, CancellationToken ct)
    {
        var processor = _processor ?? throw new InvalidOperationException("Call LoadAsync first.");
        if (language != _language) processor.ChangeLanguage(_language = language);
        var words = new List<Word>();
        processor.ProcessWithUtf8Handler(samples, segment =>
        {
            var tokens = Read(segment, out double sureness);
            if (tokens.Count > 0 && !IsInvented(segment.NoSpeechProbability, sureness))
                words.AddRange(WordBuilder.Build(WithoutNotes(_hasDtw ? FromMoments(tokens) : tokens), windowStart));
        }, ct);
        return words;
    }

    /// <summary>The text tokens. With DTW, Start and End are both the one moment that DTW gives.</summary>
    List<SpeechPiece> Read(Utf8SegmentData segment, out double averageLogProbability)
    {
        var pieces = new List<SpeechPiece>();
        var decoder = Encoding.UTF8.GetDecoder();   // one letter can be spread over several tokens
        double? start = null;
        double logSum = 0;
        int counted = 0;
        for (int i = 0; i < segment.TokenCount; i++)
        {
            var token = segment.GetToken(i);
            var utf8 = token.TextUtf8;
            if (utf8.StartsWith("[_"u8) || utf8.StartsWith("<|"u8)) continue;   // control tokens
            logSum += token.ProbabilityLog;
            counted++;
            start ??= (_hasDtw ? token.DtwTimestamp : token.Start) / 100.0;
            var chars = new char[utf8.Length + 1];
            int n = decoder.GetChars(utf8, chars, flush: false);
            if (n == 0) continue;
            pieces.Add(new SpeechPiece(new string(chars, 0, n), start.Value, _hasDtw ? start.Value : token.End / 100.0));
            start = null;
        }
        averageLogProbability = counted == 0 ? 0 : logSum / counted;
        return pieces;
    }

    /// <summary>DTW gives the moment a token is heard, a little after it began. Makes that a start and an end.</summary>
    internal static IEnumerable<SpeechPiece> FromMoments(IReadOnlyList<SpeechPiece> tokens)
    {
        const double lead = 0.15, longest = 0.4;
        for (int i = 0; i < tokens.Count; i++)
        {
            double at = Math.Max(0, tokens[i].Start), before = i == 0 ? 0 : tokens[i - 1].Start;
            double next = i + 1 < tokens.Count ? tokens[i + 1].Start - lead : double.MaxValue;
            yield return tokens[i] with { Start = Math.Min(at, Math.Max(before, at - lead)), End = Math.Clamp(next, at, at + longest) };
        }
    }

    /// <summary>Leaves out notes such as "[Musik]", "(Applaus)", "*seufzt*" and music signs.</summary>
    internal static IEnumerable<SpeechPiece> WithoutNotes(IEnumerable<SpeechPiece> tokens)
    {
        char closing = '\0';
        foreach (var token in tokens)
        {
            var kept = new StringBuilder();
            foreach (char c in token.Text)
            {
                if (closing != '\0') { if (c == closing) closing = '\0'; }
                else if (c is '[' or '(' or '*') closing = c switch { '[' => ']', '(' => ')', _ => '*' };
                else if (c is not ('♪' or '♫' or '♬')) kept.Append(c);
            }
            if (kept.Length > 0) yield return token with { Text = kept.ToString() };
        }
    }

    /// <summary>Whisper writes text even for music and noise, but is unsure then: about -1 to -4, real speech is above -0.3.
    /// The turbo model always says 0 for "no speech", so that alone would not help.</summary>
    internal static bool IsInvented(double noSpeech, double averageLogProbability) =>
        averageLogProbability < (noSpeech > 0.6 ? -0.5 : -1.0);

    void Close()
    {
        _processor?.Dispose();
        _factory?.Dispose();
        _processor = null;
        _factory = null;
    }

    public ValueTask DisposeAsync() => new(_gate.CloseAsync(Close));
}
