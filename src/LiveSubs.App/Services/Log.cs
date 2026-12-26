using System.IO;
using LiveSubs.Core;

namespace LiveSubs.App.Services;

/// <summary>A small log for finding problems. Two files at most, about 1 MB together. Never write what was said into it.</summary>
public static class Log
{
    private const long MaxBytes = 512 * 1024;
    private static readonly Lock Gate = new();

    /// <summary>Another file than the usual one, for tests.</summary>
    public static string File { get; set; } = AppPaths.LogFile;

    public static void Info(string text) => Write("info ", text);
    public static void Error(string what, Exception e) => Write("ERROR", $"{what}{Environment.NewLine}{e}");

    private static void Write(string level, string text)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(File)!);
                if (new FileInfo(File) is { Exists: true, Length: > MaxBytes }) System.IO.File.Move(File, OldFile, overwrite: true);
                System.IO.File.AppendAllText(File, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {text}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a log must never cause a problem itself */ }
        }
    }

    public static string OldFile => Path.ChangeExtension(File, ".old.txt");
}
