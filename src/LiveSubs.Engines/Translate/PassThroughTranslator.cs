using LiveSubs.Core;

namespace LiveSubs.Engines.Translate;

/// <summary>For the same language on both sides: the text is shown as it is.</summary>
public sealed class PassThroughTranslator : ITranslator
{
    public string Name => "No translation";
    public Task LoadAsync(CancellationToken ct) => Task.CompletedTask;
    public bool GoesOn => false;
    public bool Supports(string? from, string to) => from is not null && LanguageNames.Same(from, to);
    public Task<string> TranslateAsync(TranslationRequest r, CancellationToken ct) => Task.FromResult(r.Text);
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
