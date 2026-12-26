namespace LiveSubs.Engines.Translate;

/// <summary>A translator failed. The message is written for the user.</summary>
public sealed class TranslatorException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>What the translation program wrote, for the log file. Not for the screen.</summary>
    public string? Details { get; init; }
}
