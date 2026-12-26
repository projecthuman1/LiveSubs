using LiveSubs.App.Services;
using LiveSubs.Core;
using LiveSubs.Engines.Translate;

namespace LiveSubs.App.Tests;

/// <summary>Counts what is created, loaded and disposed.</summary>
internal sealed class FakeParts : IEngineParts
{
    public bool HasGpu { get; init; } = true;
    public HashSet<string> Installed { get; } = ["speech", "translation"];
    /// <summary>For tests with more than one folder.</summary>
    public Dictionary<string, HashSet<string>> InstalledIn { get; } = [];
    public List<string> Log { get; } = [];
    public List<FakeRun> Runs { get; } = [];
    public Exception? SpeechFails { get; set; }
    public TaskCompletionSource? SpeechLoads { get; set; }
    /// <summary>Its Dispose waits for this.</summary>
    public TaskCompletionSource? SpeechStuck { get; set; }
    public Exception? CardFails { get; set; }
    public TaskCompletionSource? CardLoads { get; set; }
    /// <summary>The loaded translators have broken down and must be started again.</summary>
    public int Breakdowns { get; set; }
    /// <summary>With this the processor can really take over; otherwise tests do as if with TookOver.</summary>
    public bool CanFallBack { get; init; }
    public Action? TookOver { get; private set; }

    public void Note(string what) { lock (Log) Log.Add(what); }
    public int Count(string what) { lock (Log) return Log.Count(l => l == what); }

    public IModelStore Store(string root) => new FakeStore(root, InstalledIn.GetValueOrDefault(root, Installed));

    public Task<IReadOnlyList<ModelPack>> PacksAsync(EnginePlan plan, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ModelPack>>([new("speech", "Speech", "", [new("", "s", 600)]), new("translation", "Translation", "", [new("", "t", 400)])]);

    public ISpeechEngine Speech(EnginePlan plan, IModelStore store) => new FakeSpeech(this, plan.Speech.ToString());
    public ITranslator Translator(EnginePlan plan, IModelStore store, IReadOnlyList<ModelPack> packs) => new FakeTranslator(this, plan.Translate.ToString());
    public ITranslator WithFallback(ITranslator first, EnginePlan plan, IModelStore store, Action tookOver)
    {
        TookOver = tookOver;
        if (!CanFallBack) return first;
        var both = new FallbackTranslator(first, _ => Task.FromResult<ITranslator?>(new FakeTranslator(this, "Processor")));
        both.Switched += tookOver;
        return both;
    }
    public string NameOf(AudioSourceSpec source) => source.Target ?? "All sound";

    public ILiveRun Run(EngineWish wish, EnginePlan plan, ISpeechEngine speech, ITranslator? translator)
    {
        var run = new FakeRun(wish, plan) { Translator = translator };
        lock (Log) Runs.Add(run);
        return run;
    }
}

internal sealed class FakeStore(string root, HashSet<string> installed) : IModelStore
{
    public Exception? Fails { get; set; }
    public TaskCompletionSource? Waits { get; set; }
    public string Root => root;
    public string FolderOf(ModelPack pack) => Path.Combine(root, pack.Id);
    public bool IsInstalled(ModelPack pack) => installed.Contains(pack.Id);
    public async Task InstallAsync(ModelPack pack, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        if (Fails is not null) throw Fails;
        if (Waits is not null) await Waits.Task.WaitAsync(ct);
        installed.Add(pack.Id);
    }
    public void Delete(ModelPack pack) => installed.Remove(pack.Id);
}

internal sealed class FakeSpeech(FakeParts parts, string name) : ISpeechEngine
{
    public string Name => name;
    public IReadOnlySet<string> Languages => Core.Languages.Parakeet;
    public async Task LoadAsync(CancellationToken ct)
    {
        if (parts.SpeechLoads is { } wait) await wait.Task.WaitAsync(ct);
        if (parts.SpeechFails is { } e) throw e;
        parts.Note("load " + name);
    }
    public Task<IReadOnlyList<Word>> DecodeAsync(ReadOnlyMemory<float> window, TimeSpan windowStart, string? lang, CancellationToken ct) => Task.FromResult<IReadOnlyList<Word>>([]);
    public async ValueTask DisposeAsync()
    {
        parts.Note("dispose " + name);
        if (parts.SpeechStuck is { } wait) await wait.Task;
    }
}

internal sealed class FakeTranslator(FakeParts parts, string name) : ITranslator
{
    public string Name => name;
    private int _loadedAfter = -1;
    /// <summary>Like the real ones: does nothing when it is loaded and works.</summary>
    public async Task LoadAsync(CancellationToken ct)
    {
        if (_loadedAfter == parts.Breakdowns) return;
        if (name == "GraphicsCard")
        {
            if (parts.CardLoads is { } wait) await wait.Task.WaitAsync(ct);
            if (parts.CardFails is { } e) { parts.Note("no " + name); throw e; }
        }
        parts.Note("load " + name);
        _loadedAfter = parts.Breakdowns;
    }
    public bool GoesOn => name == "GraphicsCard";
    public bool Supports(string? from, string to) => true;
    public Task<string> TranslateAsync(TranslationRequest r, CancellationToken ct) => Task.FromResult(r.Text);
    public ValueTask DisposeAsync() { parts.Note("dispose " + name); return default; }
}

internal sealed class FakeRun(EngineWish wish, EnginePlan plan) : ILiveRun
{
    private readonly TaskCompletionSource _ends = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public EngineWish Wish => wish;
    public EnginePlan Plan => plan;
    public ITranslator? Translator { get; init; }
    public bool Disposed { get; private set; }
    public event Action<SubtitleLine>? LineChanged;
    public event Action<(long Sentence, int Speaker)>? SpeakerFound;
    public event Action<string>? Problem;
    public string? SoundProblem { get; private set; }
    public string? TranslationProblem { get; private set; }
    public event Action? ProblemEnded;
    public float Level => 0.5f;

    public void LoseSound(string text) { SoundProblem = text; Problem?.Invoke(text); }
    public void SoundReturns() { SoundProblem = null; ProblemEnded?.Invoke(); }
    public void Say(long id, string original, string translation, bool final, int speaker = 0) =>
        LineChanged?.Invoke(new(id, 1, original, translation, final, default, default) { Speaker = speaker });
    public void Find(long sentence, int speaker) => SpeakerFound?.Invoke((sentence, speaker));
    public void LoseTranslation(string text) { TranslationProblem = text; Problem?.Invoke(text); }
    public void TranslationReturns() { TranslationProblem = null; ProblemEnded?.Invoke(); }
    public void Break(Exception e) => _ends.TrySetException(e);

    public async Task RunAsync(CancellationToken ct)
    {
        using var stop = ct.Register(() => _ends.TrySetResult());
        await _ends.Task;
    }
    public ValueTask DisposeAsync() { Disposed = true; return default; }
}

internal sealed class FakeHistory : IHistoryStore
{
    public List<SessionInfo> Sessions { get; } = [];
    public List<HistoryLine> Lines { get; } = [];
    public bool Broken { get; set; }
    private long _id;

    public Task<long> StartSessionAsync(string from, string to, string source)
    {
        Sessions.Insert(0, new(++_id, DateTimeOffset.Now, null, from, to, source, 0));
        return Task.FromResult(_id);
    }
    public Task EndSessionAsync(long session)
    {
        var i = Sessions.FindIndex(s => s.Id == session);
        if (i >= 0) Sessions[i] = Sessions[i] with { Ended = DateTimeOffset.Now };
        return Task.CompletedTask;
    }
    public Task<HistoryLine> AppendAsync(long session, SubtitleLine line)
    {
        if (Broken) throw new IOException("disk");
        var i = Sessions.FindIndex(s => s.Id == session);
        if (i < 0) throw new InvalidOperationException("no such session");
        Sessions[i] = Sessions[i] with { LineCount = Sessions[i].LineCount + 1 };
        var saved = new HistoryLine(++_id, session, DateTimeOffset.Now, line.Start, line.End, line.Original, line.Translation) { Speaker = line.Speaker };
        Lines.Add(saved);
        return Task.FromResult(saved);
    }
    public Task SetSpeakerAsync(long line, int speaker)
    {
        if (Broken) throw new IOException("disk");
        var i = Lines.FindIndex(l => l.Id == line);
        if (i >= 0) Lines[i] = Lines[i] with { Speaker = speaker };
        return Task.CompletedTask;
    }
    public Task<IReadOnlyList<SessionInfo>> SessionsAsync() => Task.FromResult<IReadOnlyList<SessionInfo>>([.. Sessions]);
    public Task<IReadOnlyList<HistoryLine>> SearchAsync(string? query, long? session, int skip, int take)
    {
        var found = Lines.Where(l => (session is null || l.SessionId == session) && (string.IsNullOrEmpty(query) || l.Original.Contains(query) || l.Translation.Contains(query)));
        return Task.FromResult<IReadOnlyList<HistoryLine>>([.. (string.IsNullOrEmpty(query) ? found : found.Reverse()).Skip(skip).Take(take)]);
    }
    public Task ExportAsync(long session, ExportFormat format, ExportText text, string path) => Task.CompletedTask;
    public Task DeleteSessionAsync(long session) { Sessions.RemoveAll(s => s.Id == session); Lines.RemoveAll(l => l.SessionId == session); return Task.CompletedTask; }
    public Task DeleteAllAsync() { Sessions.Clear(); Lines.Clear(); return Task.CompletedTask; }
    public void Dispose() { }
}
