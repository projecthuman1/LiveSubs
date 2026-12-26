namespace LiveSubs.Core;

/// <summary>The speech recognition failed. The message is written for the user.</summary>
public sealed class SpeechException(string message, Exception? inner = null) : Exception(message, inner);
