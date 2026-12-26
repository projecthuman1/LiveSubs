using System.IO;
using System.Net.Http;
using LiveSubs.Core;
using LiveSubs.Engines.Models;
using LiveSubs.Engines.Translate;
using LiveSubs.Engines.Updates;

namespace LiveSubs.App.Services;

/// <summary>A problem whose message is written for the user.</summary>
public sealed class PlainProblem(string message) : Exception(message)
{
    /// <summary>Everyday words for anything that can go wrong. Details belong in the log.</summary>
    public static string TextOf(Exception e) => e switch
    {
        PlainProblem or ModelStoreException or TranslatorException or SpeechException or UpdateException => e.Message,
        AggregateException { InnerException: { } inner } => TextOf(inner),
        HttpRequestException or TimeoutException => "Could not reach the download server. Check your internet connection and try again.",
        IOException { HResult: unchecked((int)0x80070070) or unchecked((int)0x80070027) } => "The disk is full. Free some space or choose another folder.",
        UnauthorizedAccessException => "LiveSubs is not allowed to write to this folder. Choose another folder.",
        FileNotFoundException or DirectoryNotFoundException => "A file LiveSubs needs is missing. Press Start again to repair it.",
        _ => "Something went wrong. The log file in Settings has the details.",
    };
}
