namespace LiveSubs.Engines.Models;

/// <summary>The message is plain English and can be shown to the user as it is.</summary>
public sealed class ModelStoreException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>The server has other files than the pack says, so trying the same pack again is of no use.</summary>
    internal bool FilesChanged { get; init; }
}
