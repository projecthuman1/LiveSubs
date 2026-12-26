using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using LiveSubs.Core;

namespace LiveSubs.Engines.Translate;

/// <summary>Hy-MT3 on the graphics card, through a hidden llama-server.exe.</summary>
public sealed class LlamaTranslator(string llamaFolder, string ggufFile) : ITranslator
{
    // The very first start on a PC takes long: the graphics driver builds its programs once and keeps them on disk.
    private static readonly TimeSpan LoadLimit = TimeSpan.FromMinutes(5);
    // Clearly shorter than the pipeline waits for a finished sentence (15 s). Otherwise the pipeline always gives up first,
    // and a server that hangs is never noticed here and never started again.
    private static readonly TimeSpan RequestLimit = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan CrashWindow = TimeSpan.FromMinutes(10);

    // The driver builds a separate program for several ranges of prompt sizes, each stalling the first request that needs it
    // (measured: 1-20 s on the first start ever, 1-2 s later). So every small size is used once, then wider steps
    // up to the longest prompt we send.
    private static readonly int[] WarmUpSizes =
        [.. Enumerable.Range(1, 40), 48, 56, 63, 64, 65, 72, 80, 96, 112, 127, 128, 129, 150, 176, 200, 224, 255, 256, 257, 300, 400, 500];

    private readonly CancellationTokenSource _closing = new();
    private readonly Lock _lock = new();
    private Task<LlamaServer>? _server;
    private DateTime _lastRestart;

    public string Name => "Hy-MT3 (graphics card)";
    public bool GoesOn => true;

    /// <summary>For tests: the running llama-server.exe.</summary>
    internal int? ServerProcessId => _server is { IsCompletedSuccessfully: true } s ? s.Result.ProcessId : null;

    /// <summary>True when a real graphics card with enough free memory is there. Takes about half a second.</summary>
    public static bool HasUsableGpu(string llamaFolder)
    {
        try
        {
            var devices = Task.Run(() => LlamaDevices.ListAsync(llamaFolder, CancellationToken.None)).GetAwaiter().GetResult();
            return LlamaDevices.Best(devices, LlamaDevices.NeededMiB) is not null;
        }
        catch (Exception e) when (e is Win32Exception or OperationCanceledException or IOException)
        {
            return false; // the program is missing, blocked or hangs in the driver
        }
    }

    public bool Supports(string? from, string to) =>
        LanguageNames.Find(to) is not null && (from is null || LanguageNames.Find(from) is not null);

    public async Task LoadAsync(CancellationToken ct)
    {
        Task<LlamaServer> start;
        lock (_lock)
        {
            if (_server is null or { IsFaulted: true } or { IsCanceled: true })
            {
                _lastRestart = default;     // the user pressed Start: a new chance
                _server = StartAsync(null);
            }
            start = _server;
        }
        // Only this caller stops waiting. The start itself goes on for the next one; DisposeAsync ends it.
        await start.WaitAsync(ct).ConfigureAwait(false);
    }

    public async Task<string> TranslateAsync(TranslationRequest r, CancellationToken ct)
    {
        var text = r.Text.Trim();
        if (text.Length == 0 || (r.From is not null && LanguageNames.Same(r.From, r.To))) return text;
        var language = LanguageNames.Find(r.To) ?? throw new TranslatorException($"This translator does not know the language \"{r.To}\".");
        return await AskAsync(new Question(HyMtPrompt.Plain(text, language), r.Keep), ct).ConfigureAwait(false);
    }

    /// <param name="Keep">The first words of the answer.</param>
    private sealed record Question(string Prompt, string Keep = "");

    private async Task<string> AskAsync(Question question, CancellationToken ct)
    {
        var current = _server ?? throw new InvalidOperationException("Call LoadAsync first.");
        var server = await current.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await SendInTimeAsync(server, question, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or IOException or OperationCanceledException)
        {
            // Crashed, or stuck for so long that it will not come back by itself.
            server = await Restart(current, server, e).WaitAsync(ct).ConfigureAwait(false);
            return await SendInTimeAsync(server, question, ct).ConfigureAwait(false);
        }
    }

    private static async Task<string> SendInTimeAsync(LlamaServer server, Question question, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(RequestLimit);
        return await SendAsync(server, question, limit.Token).ConfigureAwait(false);
    }

    private static async Task<string> SendAsync(LlamaServer server, Question question, CancellationToken ct)
    {
        var said = new[] { new { role = "user", content = question.Prompt } };
        // An answer that has begun already: the server goes on with it and gives back all of it.
        if (question.Keep.Length > 0) said = [.. said, new { role = "assistant", content = question.Keep }];
        // Cancelling closes the connection, and the server then stops writing at once.
        var reply = await server.PostAsync("/v1/chat/completions", new
        {
            messages = said,
            temperature = 0, repeat_penalty = 1.05, max_tokens = 200, cache_prompt = true,
        }, ct).ConfigureAwait(false);
        var answer = reply.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
        return string.Join(' ', answer.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>One new start for everybody who was waiting on the broken server. A second crash soon after is given up on.</summary>
    private Task<LlamaServer> Restart(Task<LlamaServer> brokenTask, LlamaServer broken, Exception cause)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_server is null, this);
            if (_server != brokenTask) return _server; // another request was faster
            if (DateTime.UtcNow - _lastRestart < CrashWindow)
                return _server = GiveUpAsync(broken, cause);
            _lastRestart = DateTime.UtcNow;
            return _server = StartAsync(broken);
        }
    }

    private static async Task<LlamaServer> GiveUpAsync(LlamaServer broken, Exception cause)
    {
        var reason = broken.HasExited ? broken.LastError : "it did not answer";
        var log = broken.LogText;
        await broken.DisposeAsync().ConfigureAwait(false);
        throw new TranslatorException($"The translator stopped twice: {reason}", cause) { Details = log };
    }

    private async Task<LlamaServer> StartAsync(LlamaServer? replaces)
    {
        if (replaces is not null) await replaces.DisposeAsync().ConfigureAwait(false);
        if (!File.Exists(ggufFile)) throw new TranslatorException("The translation model is missing. Please download it again.");
        if (!File.Exists(Path.Combine(llamaFolder, LlamaDevices.ServerExe)))
            throw new TranslatorException("The translation program is missing. Please install LiveSubs again.");

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        limit.CancelAfter(LoadLimit);
        try
        {
            var device = LlamaDevices.ForStart(await LlamaDevices.ListAsync(llamaFolder, limit.Token).ConfigureAwait(false))
                ?? throw new TranslatorException("No graphics card was found that can translate.");
            var server = await LlamaServer.StartAsync(llamaFolder, ggufFile, device.Id, limit.Token).ConfigureAwait(false);
            try
            {
                await WarmUpAsync(server, limit.Token).ConfigureAwait(false);
                return server;
            }
            catch
            {
                await server.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        catch (OperationCanceledException) when (!_closing.IsCancellationRequested)
        {
            throw new TranslatorException("The translator took too long to start.");
        }
        catch (Exception e) when (e is HttpRequestException or IOException or Win32Exception)
        {
            throw new TranslatorException($"The translator could not start: {e.Message}", e);
        }
    }

    private static async Task WarmUpAsync(LlamaServer server, CancellationToken ct)
    {
        var filler = string.Join(' ', Enumerable.Range(1, 60).Select(i => $"Number {i} is a line about the weather and the long way home."));
        var reply = await server.PostAsync("/tokenize", new { content = filler }, ct).ConfigureAwait(false);
        var tokens = reply.GetProperty("tokens").EnumerateArray().Select(t => t.GetInt32()).ToArray();

        // The server only computes what differs from the last prompt. A fixed start plus n other tokens gives exactly size n.
        var start = tokens[..20];
        foreach (var size in WarmUpSizes)
        {
            var from = 20 + size * 7 % 200;
            await server.PostAsync("/completion",
                new { prompt = start.Concat(tokens.Skip(from).Take(size)), n_predict = 2, temperature = 0, cache_prompt = true }, ct).ConfigureAwait(false);
        }
        // Then the real thing. No limit of its own: on the first start ever one request can take 20 s.
        await SendAsync(server, new(HyMtPrompt.Plain("Guten Tag, wie geht es Ihnen heute?", "English")), ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await _closing.CancelAsync().ConfigureAwait(false);
        Task<LlamaServer>? last;
        lock (_lock) (last, _server) = (_server, null);
        if (last is null) return;
        try { await (await last.ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false); }
        catch (Exception e) { Debug.WriteLine(e.Message); } // it never started, or was given up on: nothing is left running
    }
}
