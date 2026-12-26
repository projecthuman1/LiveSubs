using LiveSubs.Core;

namespace LiveSubs.App.Services;

public enum HostState { Stopped, Preparing, Listening, Problem }

/// <summary>The files a choice of languages needs.</summary>
public sealed record NeededFiles(EnginePlan Plan, IModelStore Store, IReadOnlyList<ModelPack> Packs)
{
    public IReadOnlyList<ModelPack> Missing { get; } = [.. Packs.Where(p => !Store.IsInstalled(p))];
}

/// <summary>Runs the pipeline the settings ask for and saves the finished lines. Engines are loaded once and kept, so Start
/// after Stop and a change of language or sound source are quick. All events may come from any thread.</summary>
/// <param name="download">Gets files that are missing; false when the user does not want to.</param>
public sealed class EngineHost(IHistoryStore history, IEngineParts parts, Func<bool> saveHistory, Func<NeededFiles, CancellationToken, Task<bool>> download) : IAsyncDisposable
{
    private static readonly TimeSpan SameSession = TimeSpan.FromMinutes(30);
    private const string GettingReady = "Getting ready. The very first start can take a minute or two.";
    private static readonly TimeSpan NoticeTime = TimeSpan.FromSeconds(15);
    /// <summary>A stuck speech engine never lets go of its files, and nobody can wait for that.</summary>
    internal TimeSpan LetGoTime { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The user said no to the download.</summary>
    private sealed class DownloadDeclined : Exception;

    // What is asked for. Every new wish cancels the work for the one before it.
    private readonly Lock _sync = new();
    private EngineWish? _wish, _failed;
    private CancellationTokenSource _wishEnds = new();

    // What is there. Only touched by whoever holds _turn.
    private readonly SemaphoreSlim _turn = new(1);
    private EngineWish? _running;
    private ILiveRun? _run;
    private Task _runTask = Task.CompletedTask;
    private CancellationToken _runEnds;
    private ITranslator? _fallback;
    private (string Key, ISpeechEngine Engine)? _speech;
    private (string Key, SharedTranslator Engine)? _translator;
    private volatile bool _speechIsSuspect;     // the last run ended with an error, which may have come from the engine

    // After the processor took over, the card is left alone for a while: it would be too slow or fail again. Not for good,
    // because the game that filled it may have ended.
    private long _cardRestsUntil;
    internal TimeSpan CardRest { get; init; } = TimeSpan.FromMinutes(10);

    // Lines. The pipeline counts sentences from 1 each time; the rest of the app sees numbers that only go up.
    private readonly Lock _lineSync = new();
    private readonly SortedDictionary<long, SubtitleLine> _open = [];
    private long _lastId;
    private long _idOffset;
    private Task _saving = Task.CompletedTask;
    private readonly Queue<(long Sentence, HistoryLine Line)> _justSaved = [];  // only touched by the saving tasks, one after another
    private long _unsavedId;
    private (string From, string To, string Source)? _sessionKey;
    private string _sourceName = "";
    private DateTime _sessionUsed;

    private (string Text, DateTime At)? _notice;
    private string _status = "Ready";

    public HostState State { get; private set; }
    /// <summary>One plain sentence about what is going on.</summary>
    public string Status => Notice ?? _status;
    /// <summary>True while Status is a warning about a run that goes on.</summary>
    public bool HasNotice => Notice is not null;
    /// <summary>Trouble with the sound or the translation is told as long as it lasts, everything else for a moment.</summary>
    private string? Notice => State != HostState.Listening ? null
        : _run?.SoundProblem ?? _run?.TranslationProblem ?? (_notice is { } n && DateTime.UtcNow - n.At < NoticeTime ? n.Text : null);
    public float Level => _run?.Level ?? 0;
    /// <summary>The session new lines are saved to, if there is one.</summary>
    public long? SessionId { get; private set; }

    public event Action? StateChanged;
    /// <summary>A sentence is new or has changed.</summary>
    public event Action<SubtitleLine>? LineChanged;
    /// <summary>A sentence is finished. Id is negative when the history is switched off.</summary>
    public event Action<SubtitleLine, HistoryLine>? LineFinished;
    /// <summary>It became known who said a sentence that is finished already.</summary>
    public event Action<long, int>? SpeakerFound;
    /// <summary>The same for a line that LineFinished gave out before, once it is saved.</summary>
    public event Action<HistoryLine>? LineCorrected;

    public Task StartAsync(AppSettings settings) => AskAsync(EngineWish.Of(settings));
    public Task StopAsync() => AskAsync(null);
    /// <summary>Call after any change of settings. Does nothing when stopped or when nothing important changed.</summary>
    public Task ApplyAsync(AppSettings settings)
    {
        var wish = EngineWish.Of(settings);
        lock (_sync)
        {
            if (_wish is null)
            {
                // The user did something about the problem, so the message is no longer true.
                if (State == HostState.Problem && wish != _failed) Set(HostState.Stopped, "Ready");
                return Task.CompletedTask;
            }
        }
        return AskAsync(wish);
    }

    public async Task<NeededFiles> NeededAsync(EngineWish wish, CancellationToken ct)
    {
        // Finding the graphics card and looking at files can take a moment, so not on the caller's thread.
        var plan = await Task.Run(() => EnginePlan.For(wish, parts.HasGpu), ct).ConfigureAwait(false);
        if (plan is { Translate: TranslateKind.GraphicsCard, From: not null } && wish.Translate == TranslateChoice.Auto
            && Environment.TickCount64 < Volatile.Read(ref _cardRestsUntil))
        {
            // Only when everything for the processor is there already. Otherwise the card gets another try.
            try
            {
                if (await FilesAsync(plan with { Translate = TranslateKind.Processor }).ConfigureAwait(false) is { Missing.Count: 0 } ready) return ready;
            }
            catch (Exception e) when (!ct.IsCancellationRequested) { Log.Info("Not without the graphics card: " + e.Message); }
        }
        return await FilesAsync(plan).ConfigureAwait(false);

        async Task<NeededFiles> FilesAsync(EnginePlan plan)
        {
            var packs = await parts.PacksAsync(plan, ct).ConfigureAwait(false);
            return await Task.Run(() => new NeededFiles(plan, parts.Store(wish.ModelRoot), packs), ct).ConfigureAwait(false);
        }
    }

    private Task AskAsync(EngineWish? wish)
    {
        lock (_sync)
        {
            if (_wish == wish) return Task.CompletedTask;
            _wish = wish;
            _wishEnds.Cancel();
            _wishEnds = new CancellationTokenSource();
        }
        if (wish is null) Set(HostState.Stopped, "Ready");   // at once, although the engines may need a moment to let go
        else Set(HostState.Preparing, GettingReady);
        return Task.Run(SettleAsync);
    }

    /// <summary>Makes what runs match what was asked for last. Safe to call too often.</summary>
    private async Task SettleAsync()
    {
        await _turn.WaitAsync().ConfigureAwait(false);
        try
        {
            EngineWish? wish;
            CancellationToken ct;
            lock (_sync) (wish, ct) = (_wish, _wishEnds.Token);
            // A call before this one already did the work.
            if (wish is not null && wish == _running && !_runEnds.IsCancellationRequested && !_runTask.IsCompleted) { Set(HostState.Listening, "Listening"); return; }

            await EndRunAsync().ConfigureAwait(false);
            if (wish is null)
            {
                if (State != HostState.Problem) Set(HostState.Stopped, "Ready");
                return;
            }
            try
            {
                await BeginRunAsync(wish, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                Set(HostState.Listening, "Listening");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { /* the newer wish is next in line */ }
            catch (DownloadDeclined)
            {
                lock (_sync) if (_wish == wish) _wish = null;
                Set(HostState.Stopped, "Ready");
            }
            catch (Exception e) { Fail(wish, e); await EndRunAsync().ConfigureAwait(false); }
        }
        finally { _turn.Release(); }
    }

    private async Task BeginRunAsync(EngineWish wish, CancellationToken ct)
    {
        var needed = await NeededAsync(wish, ct).ConfigureAwait(false);
        if (needed.Missing.Count > 0)
        {
            Set(HostState.Preparing, "Some files are needed first.");
            if (!await download(needed, ct).ConfigureAwait(false)) throw new DownloadDeclined();
            Set(HostState.Preparing, GettingReady);
        }
        var (plan, store) = (needed.Plan, needed.Store);

        // Loading both engines side by side saves seconds.
        using (var both = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            var translatorLoads = LoadTranslatorAsync(plan, store, needed.Packs, both.Token);
            try { await LoadSpeechAsync(plan, store, ct).ConfigureAwait(false); }
            catch
            {
                // Told at once: the translator can take minutes. Its start goes on for the next try.
                both.Cancel();
                await translatorLoads.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                throw;
            }
            await translatorLoads.ConfigureAwait(false);
        }
        var translator = _fallback ?? (plan.Translate == TranslateKind.None ? null : _translator!.Value.Engine);

        _sourceName = await Task.Run(() => parts.NameOf(wish.Source), ct).ConfigureAwait(false);
        lock (_lineSync) _idOffset = _lastId;
        _notice = null;
        var run = parts.Run(wish, plan, _speech!.Value.Engine, translator);
        run.LineChanged += OnLine;
        run.SpeakerFound += OnSpeaker;
        run.Problem += OnProblem;
        run.ProblemEnded += OnProblemEnded;
        (_run, _running, _runEnds) = (run, wish, ct);
        _runTask = Task.Run(() => WatchAsync(run, wish, ct), CancellationToken.None);
        Log.Info($"Listening: {plan}, {wish.Source.Kind}, {wish.Pace}");
    }

    private async Task LoadSpeechAsync(EnginePlan plan, IModelStore store, CancellationToken ct)
    {
        var key = $"{plan.Speech}|{store.Root}";
        if (_speech?.Key == key) return;
        if (_speech is { } old) { _speech = null; await old.Engine.DisposeAsync().ConfigureAwait(false); }
        var engine = parts.Speech(plan, store);
        try { await engine.LoadAsync(ct).ConfigureAwait(false); }
        catch { await engine.DisposeAsync().ConfigureAwait(false); throw; }
        _speech = (key, engine);
    }

    /// <summary>Leaves the loaded translator in _translator, and for the graphics card also the one that can change over in _fallback.</summary>
    private async Task LoadTranslatorAsync(EnginePlan plan, IModelStore store, IReadOnlyList<ModelPack> packs, CancellationToken ct)
    {
        if (plan.Translate == TranslateKind.None) return;   // a loaded one stays for later
        // The graphics card translator knows all languages, the processor one only a single pair.
        var key = plan.Translate == TranslateKind.Processor ? $"{plan}|{store.Root}" : $"{plan.Translate}|{store.Root}";
        if (_translator?.Key != key || _translator.Value.Engine.GivenUp)
        {
            if (_translator is { } old) { _translator = null; await old.Engine.ReleaseAsync().ConfigureAwait(false); }
            _translator = (key, new SharedTranslator(parts.Translator(plan, store, packs)));
        }
        var engine = _translator.Value.Engine;
        if (plan.Translate == TranslateKind.GraphicsCard) _fallback = parts.WithFallback(engine, plan, store, () => GiveUpCard(engine));
        await (_fallback ?? engine).LoadAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The processor has taken over: gives the memory of the graphics card back.</summary>
    private void GiveUpCard(SharedTranslator engine)
    {
        Log.Info("The processor translates from now on.");
        engine.GivenUp = true;
        Volatile.Write(ref _cardRestsUntil, Environment.TickCount64 + (long)CardRest.TotalMilliseconds);
        // Not awaited: this can happen during a start, which has the turn and waits for us.
        _ = Task.Run(async () =>
        {
            await _turn.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_translator?.Engine != engine) return;
                _translator = null;
                await engine.ReleaseAsync().ConfigureAwait(false);
            }
            catch (Exception e) { Log.Error("While giving back the graphics card", e); }
            finally { _turn.Release(); }
        });
    }

    private async Task WatchAsync(ILiveRun run, EngineWish wish, CancellationToken ct)
    {
        try
        {
            await run.RunAsync(ct).ConfigureAwait(false);
            if (!ct.IsCancellationRequested) throw new InvalidOperationException("The pipeline ended by itself.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) when (ct.IsCancellationRequested) { Log.Error("While stopping", e); }
        catch (Exception e)
        {
            _speechIsSuspect = true;
            Fail(wish, e);
            _ = Task.Run(SettleAsync);   // cleans up; it waits for this task, so not awaited here
        }
    }

    private void Fail(EngineWish wish, Exception e)
    {
        if (e is not PlainProblem) Log.Error("Listening failed", e);
        lock (_sync)
        {
            if (_wish != wish) return;   // the user already wants something else
            (_wish, _failed) = (null, wish);
        }
        Set(HostState.Problem, PlainProblem.TextOf(e));
    }

    private async Task EndRunAsync()
    {
        if (_run is { } run)
        {
            await _runTask.ConfigureAwait(false);
            await EndQuietlyAsync(run).ConfigureAwait(false);
            run.LineChanged -= OnLine;
            run.SpeakerFound -= OnSpeaker;
            run.Problem -= OnProblem;
            run.ProblemEnded -= OnProblemEnded;
            // Stopped in the middle of a sentence: keep what is there.
            SubtitleLine[] rest;
            lock (_lineSync) rest = [.. _open.Values];
            foreach (var line in rest) Finish(line with { IsFinal = true });
            (_run, _running) = (null, null);
        }
        if (_speechIsSuspect)
        {
            _speechIsSuspect = false;
            await FreeSpeechAsync().ConfigureAwait(false);   // the next Start loads a fresh one
        }
        if (_fallback is { } fallback)   // also there when the run never began
        {
            _fallback = null;
            await EndQuietlyAsync(fallback).ConfigureAwait(false);
        }
    }

    private async Task FreeSpeechAsync()
    {
        if (_speech is not { } speech) return;
        _speech = null;
        var freeing = EndQuietlyAsync(speech.Engine);
        if (await Task.WhenAny(freeing, Task.Delay(LetGoTime)).ConfigureAwait(false) != freeing) Log.Info("The speech engine is stuck and was left behind.");
    }

    private static async Task EndQuietlyAsync(IAsyncDisposable thing)
    {
        try { await thing.DisposeAsync().ConfigureAwait(false); }
        catch (Exception e) { Log.Error("While stopping", e); }
    }

    private void OnNotice(string text)
    {
        Log.Info("Notice: " + text);
        _notice = (text, DateTime.UtcNow);
        StateChanged?.Invoke();
    }

    /// <summary>The run itself knows how long it lasts, see Notice.</summary>
    private void OnProblem(string text)
    {
        Log.Info("Problem: " + text);
        StateChanged?.Invoke();
    }

    private void OnProblemEnded() => StateChanged?.Invoke();

    private void OnLine(SubtitleLine line)
    {
        lock (_lineSync)
        {
            line = line with { SentenceId = line.SentenceId + _idOffset };
            _lastId = Math.Max(_lastId, line.SentenceId);
            if (!line.IsFinal) _open[line.SentenceId] = line;
        }
        if (line.IsFinal) Finish(line);
        else LineChanged?.Invoke(line);
    }

    private void OnSpeaker((long Sentence, int Speaker) found)
    {
        long sentence;
        lock (_lineSync)
        {
            sentence = found.Sentence + _idOffset;
            _saving = CorrectAsync(_saving, sentence, found.Speaker);
        }
        SpeakerFound?.Invoke(sentence, found.Speaker);
    }

    private async Task CorrectAsync(Task before, long sentence, int speaker)
    {
        await before.ConfigureAwait(false);
        if (_justSaved.FirstOrDefault(s => s.Sentence == sentence).Line is not { } line) return;
        try { if (line.Id > 0) await history.SetSpeakerAsync(line.Id, speaker).ConfigureAwait(false); }
        catch (Exception e) { Log.Error("Could not save who said a line", e); }
        LineCorrected?.Invoke(line with { Speaker = speaker });
    }

    private void Finish(SubtitleLine line)
    {
        LineChanged?.Invoke(line);
        lock (_lineSync)
        {
            _open.Remove(line.SentenceId);
            if (line.Original.Length + line.Translation.Length > 0 && _running is { } wish) _saving = SaveAsync(_saving, line, (wish.From, wish.To, _sourceName));
        }
    }

    /// <summary>One after another, so the history keeps the order of speech.</summary>
    private async Task SaveAsync(Task before, SubtitleLine line, (string From, string To, string Source) key)
    {
        await before.ConfigureAwait(false);
        HistoryLine? saved = null;
        if (saveHistory())
        {
            try
            {
                try { saved = await AppendAsync().ConfigureAwait(false); }
                catch (InvalidOperationException) { SessionId = null; saved = await AppendAsync().ConfigureAwait(false); }   // the user deleted the session
            }
            catch (Exception e)
            {
                Log.Error("Could not save a line", e);
                OnNotice("The history cannot be saved right now. The subtitles go on.");
            }
        }
        saved ??= new HistoryLine(--_unsavedId, 0, DateTimeOffset.Now, line.Start, line.End, line.Original, line.Translation) { Speaker = line.Speaker };
        _justSaved.Enqueue((line.SentenceId, saved));
        if (_justSaved.Count > 10) _justSaved.Dequeue();
        LineFinished?.Invoke(line, saved);

        async Task<HistoryLine> AppendAsync()
        {
            if (SessionId is null || _sessionKey != key || DateTime.UtcNow - _sessionUsed > SameSession)
            {
                await EndSessionAsync().ConfigureAwait(false);
                SessionId = await history.StartSessionAsync(key.From, key.To, key.Source).ConfigureAwait(false);
                _sessionKey = key;
            }
            _sessionUsed = DateTime.UtcNow;
            return await history.AppendAsync(SessionId.Value, line).ConfigureAwait(false);
        }
    }

    private async Task EndSessionAsync()
    {
        if (SessionId is not { } id) return;
        SessionId = null;
        await history.EndSessionAsync(id).ConfigureAwait(false);
    }

    private void Set(HostState state, string status)
    {
        (State, _status) = (state, status);
        StateChanged?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        await _turn.WaitAsync().ConfigureAwait(false);
        try
        {
            await FreeSpeechAsync().ConfigureAwait(false);
            if (_translator is { } translator) await translator.Engine.ReleaseAsync().ConfigureAwait(false);
            _translator = null;
            Task saving;
            lock (_lineSync) saving = _saving;
            await saving.ConfigureAwait(false);
            await EndSessionAsync().ConfigureAwait(false);
        }
        finally { _turn.Release(); }
    }
}
