using System.IO;
using LiveSubs.Core;
using LiveSubs.Core.Live;
using LiveSubs.Core.Pipeline;
using LiveSubs.Core.Speakers;
using LiveSubs.Engines.Audio;
using LiveSubs.Engines.Models;
using LiveSubs.Engines.Speech;
using LiveSubs.Engines.Translate;

namespace LiveSubs.App.Services;

/// <summary>One stretch of listening, from Start to Stop or to a change of language or sound source.</summary>
public interface ILiveRun : IAsyncDisposable
{
    event Action<SubtitleLine>? LineChanged;
    /// <summary>The speaker of a sentence whose final line is already out.</summary>
    event Action<(long Sentence, int Speaker)>? SpeakerFound;
    /// <summary>SoundProblem or TranslationProblem has just begun.</summary>
    event Action<string>? Problem;
    /// <summary>What is wrong with the sound source right now, or null.</summary>
    string? SoundProblem { get; }
    /// <summary>What is wrong with the translation right now, or null.</summary>
    string? TranslationProblem { get; }
    /// <summary>One of the two is over.</summary>
    event Action? ProblemEnded;
    float Level { get; }
    /// <summary>Runs until cancelled.</summary>
    Task RunAsync(CancellationToken ct);
}

/// <summary>Creates what EngineHost puts together. Separate so the host can be tested without models or sound.</summary>
public interface IEngineParts
{
    /// <summary>May take a second, or 20 when the driver hangs. No can become yes later, when a game has ended.</summary>
    bool HasGpu { get; }
    IModelStore Store(string root);
    /// <summary>Everything that must be on disk for this plan. May ask the internet which files a language pair has.</summary>
    Task<IReadOnlyList<ModelPack>> PacksAsync(EnginePlan plan, CancellationToken ct);
    ISpeechEngine Speech(EnginePlan plan, IModelStore store);
    /// <summary>Not for TranslateKind.None. packs = the answer of PacksAsync.</summary>
    ITranslator Translator(EnginePlan plan, IModelStore store, IReadOnlyList<ModelPack> packs);
    /// <summary>Wraps the graphics card translator so that the processor takes over when it fails.</summary>
    /// <param name="tookOver">The processor has taken over and first is no longer used. Called on a background thread.</param>
    ITranslator WithFallback(ITranslator first, EnginePlan plan, IModelStore store, Action tookOver);
    /// <summary>For the list of past sessions: "All sound", "Google Chrome", "Headphones".</summary>
    string NameOf(AudioSourceSpec source);
    ILiveRun Run(EngineWish wish, EnginePlan plan, ISpeechEngine speech, ITranslator? translator);
}

public sealed class EngineParts : IEngineParts
{
    private static readonly string LlamaFolder = Path.Combine(AppContext.BaseDirectory, "llama");
    private static readonly string VadFile = Path.Combine(AppContext.BaseDirectory, "assets", "silero_vad.onnx");
    private static readonly string VoiceFile = Path.Combine(AppContext.BaseDirectory, "assets", "voice-prints.onnx");
    private readonly CardCheck _card = new(() => LlamaTranslator.HasUsableGpu(LlamaFolder));

    public bool HasGpu => _card.IsThere;

    private static readonly string ListCache = Path.Combine(AppPaths.Data, "cache");

    public IModelStore Store(string root) =>
        new ModelStore(root, new() { Renew = (pack, ct) => ModelCatalog.RenewAsync(pack, ListCache, ct) });

    public async Task<IReadOnlyList<ModelPack>> PacksAsync(EnginePlan plan, CancellationToken ct)
    {
        var speech = plan.Speech == SpeechKind.Parakeet ? ModelCatalog.ParakeetUltra : ModelCatalog.WhisperTurbo;
        return plan.Translate switch
        {
            TranslateKind.None => [speech],
            TranslateKind.GraphicsCard => [speech, ModelCatalog.HyMt3],
            _ => [speech, .. await MozillaPacksAsync(plan.From!, plan.To, ct)
                ?? throw new PlainProblem("This pair of languages needs a graphics card for the translation. Please choose other languages.")],
        };
    }

    public ISpeechEngine Speech(EnginePlan plan, IModelStore store) => plan.Speech == SpeechKind.Parakeet
        ? new ParakeetEngine(store.FolderOf(ModelCatalog.ParakeetUltra))
        : new WhisperEngine(FirstFile(store, ModelCatalog.WhisperTurbo));

    public ITranslator Translator(EnginePlan plan, IModelStore store, IReadOnlyList<ModelPack> packs) => plan.Translate switch
    {
        TranslateKind.GraphicsCard => new LlamaTranslator(LlamaFolder, FirstFile(store, ModelCatalog.HyMt3)),
        _ => Bergamot(plan, store, [.. packs.Where(p => p.Id.StartsWith("mozilla-", StringComparison.Ordinal))]),
    };

    public ITranslator WithFallback(ITranslator first, EnginePlan plan, IModelStore store, Action tookOver)
    {
        var both = new FallbackTranslator(first, async ct =>
        {
            if (plan.From is null || await MozillaPacksAsync(plan.From, plan.To, ct) is not { } packs) return null;
            foreach (var pack in packs) await store.InstallAsync(pack, null, ct);   // about 25 MB each
            return Bergamot(plan, store, packs);
        });
        both.Switched += tookOver;
        both.Failed += e => Log.Error("A translator failed", e);
        return both;
    }

    public ILiveRun Run(EngineWish wish, EnginePlan plan, ISpeechEngine speech, ITranslator? translator) => new LiveRun(wish, plan, speech, translator);

    public string NameOf(AudioSourceSpec source) => SoundNames.Of(source);

    private static BergamotTranslator Bergamot(EnginePlan plan, IModelStore store, IReadOnlyList<ModelPack> packs) =>
        new(store.FolderOf(packs[0]), packs.Count > 1 ? store.FolderOf(packs[1]) : null, plan.From!, plan.To);

    /// <summary>One pack, or two when the way leads through English. Null when there is no way.</summary>
    private static async Task<IReadOnlyList<ModelPack>?> MozillaPacksAsync(string from, string to, CancellationToken ct)
    {
        if (await ModelCatalog.MozillaPackAsync(from, to, ListCache, ct) is { } direct) return [direct];
        if (from == "en" || to == "en") return null;
        return await ModelCatalog.MozillaPackAsync(from, "en", ListCache, ct) is { } first
            && await ModelCatalog.MozillaPackAsync("en", to, ListCache, ct) is { } second ? [first, second] : null;
    }

    private static string FirstFile(IModelStore store, ModelPack pack) => Path.Combine(store.FolderOf(pack), pack.Files[0].FileName);

    private sealed class LiveRun : ILiveRun
    {
        private readonly LoopbackSource _source;
        private readonly SileroVad _vad = new(VadFile);
        private readonly SpeakerListener? _speakers;
        private readonly SubtitlePipeline _pipeline;

        public LiveRun(EngineWish wish, EnginePlan plan, ISpeechEngine speech, ITranslator? translator)
        {
            _source = new LoopbackSource(wish.Source);
            var segmenter = new LiveSegmenter(speech, _vad, new LiveSegmenterOptions { Language = plan.From });
            segmenter.DecodeFailed += e => Log.Error("A stretch of speech could not be read", e);
            _source.Faulted += text => SoundProblem = text;     // before the pipeline passes it on
            _source.Recovered += () => { SoundProblem = null; ProblemEnded?.Invoke(); };
            if (wish.Speakers) _speakers = new SpeakerListener(() => new VoicePrints(VoiceFile));
            if (_speakers is not null) _speakers.Failed += e => Log.Error("The speakers cannot be told apart", e);
            _pipeline = new SubtitlePipeline(_source, segmenter, translator, new PipelineOptions { From = plan.From, To = plan.To, Pace = wish.Pace }, _speakers);
            _pipeline.LineChanged += line => LineChanged?.Invoke(line);
            _pipeline.SpeakerFound += found => SpeakerFound?.Invoke(found);
            _pipeline.Problem += text => Problem?.Invoke(text);
            _pipeline.TranslationIsBack += () => ProblemEnded?.Invoke();
        }

        public event Action<SubtitleLine>? LineChanged;
        public event Action<(long Sentence, int Speaker)>? SpeakerFound;
        public event Action<string>? Problem;
        public string? SoundProblem { get; private set; }
        public string? TranslationProblem => _pipeline.TranslationTrouble;
        public event Action? ProblemEnded;
        public float Level => _source.Level;
        public Task RunAsync(CancellationToken ct) => _pipeline.RunAsync(ct);

        public async ValueTask DisposeAsync()
        {
            await _pipeline.DisposeAsync();
            _speakers?.Dispose();
            await _source.DisposeAsync();
            _vad.Dispose();
        }
    }
}

/// <summary>Remembers a good graphics card for good, but not a bad answer: it can be about a moment when a game had filled the
/// card. Asks again after half a minute, no sooner, because a driver that hangs costs 20 s each time.</summary>
internal sealed class CardCheck(Func<bool> look)
{
    private readonly Lock _sync = new();
    private bool _found;
    private long? _lookedAt;

    internal TimeSpan AskAgainAfter { get; init; } = TimeSpan.FromSeconds(30);

    public bool IsThere
    {
        get
        {
            lock (_sync)
            {
                if (_found || (_lookedAt is { } at && Environment.TickCount64 - at < AskAgainAfter.TotalMilliseconds)) return _found;
                _found = look();
                _lookedAt = Environment.TickCount64;
                return _found;
            }
        }
    }
}

/// <summary>Lets several runs use one loaded translator: ignores Dispose; only ReleaseAsync really ends it.</summary>
internal sealed class SharedTranslator(ITranslator inner) : ITranslator
{
    private volatile bool _givenUp;

    /// <summary>The processor took over from it; the next run needs a new one.</summary>
    public bool GivenUp { get => _givenUp; set => _givenUp = value; }
    public string Name => inner.Name;
    /// <summary>Does nothing when it is loaded and works, and starts it again when it has broken down since.</summary>
    public Task LoadAsync(CancellationToken ct) => inner.LoadAsync(ct);
    public bool GoesOn => inner.GoesOn;
    public bool Supports(string? from, string to) => inner.Supports(from, to);
    public Task<string> TranslateAsync(TranslationRequest r, CancellationToken ct) => inner.TranslateAsync(r, ct);
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    public ValueTask ReleaseAsync() => inner.DisposeAsync();
}
