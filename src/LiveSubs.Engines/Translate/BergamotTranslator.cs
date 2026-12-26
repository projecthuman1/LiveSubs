using BergamotTranslatorSharp;
using LiveSubs.Core;

namespace LiveSubs.Engines.Translate;

/// <summary>Mozilla's small Firefox models on the processor. One language pair per folder; with a second folder the text goes
/// through English. Knows no context.</summary>
public sealed class BergamotTranslator(string modelFolder, string? pivotFolder, string from, string to) : ITranslator
{
    private readonly SemaphoreSlim _oneAtATime = new(1, 1); // the native service is not made for parallel calls
    private BlockingService? _service;
    private bool _disposed;

    public string Name => "Firefox translation (processor)";

    /// <summary>These models cannot detect the language, so automatic is not supported.</summary>
    public bool GoesOn => false;
    public bool Supports(string? sourceLanguage, string targetLanguage) =>
        sourceLanguage is not null && LanguageNames.Same(sourceLanguage, from) && LanguageNames.Same(targetLanguage, to);

    public async Task LoadAsync(CancellationToken ct)
    {
        await _oneAtATime.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_service is not null) return;
            string[] folders = pivotFolder is null ? [modelFolder] : [modelFolder, pivotFolder];
            _service = await Task.Run(() =>
            {
                var service = new BlockingService([.. folders.Select(BergamotConfig.Write)]);
                service.Translate("Hallo."); // the first call is slower
                return service;
            }, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not (OperationCanceledException or TranslatorException or ObjectDisposedException))
        {
            throw new TranslatorException($"The translation model could not be opened: {e.Message}", e);
        }
        finally { _oneAtATime.Release(); }
    }

    public async Task<string> TranslateAsync(TranslationRequest r, CancellationToken ct)
    {
        var text = r.Text.Trim();
        if (text.Length == 0) return text;
        // From null: trust the pair this was made for.
        if (!Supports(r.From ?? from, r.To)) throw new TranslatorException($"This translator only does {from} to {to}.");

        await _oneAtATime.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var service = _service ?? throw new InvalidOperationException("Call LoadAsync first.");
            return (await Task.Run(() => service.Translate(text), ct).ConfigureAwait(false)).Trim();
        }
        finally { _oneAtATime.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        // Waits for a running translation: freeing the native object under it would crash the app.
        await _oneAtATime.WaitAsync().ConfigureAwait(false);
        _disposed = true;
        _service?.Dispose();
        _service = null;
        _oneAtATime.Release();
    }
}
