using System.Text;

namespace LiveSubs.Engines.Storage;

/// <summary>Writes the whole text next to the target first and then swaps it in, so a crash or a full disk
/// never leaves half a file behind.</summary>
internal static class AtomicFile
{
    public static void Write(string path, string text, bool bom = false)
    {
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                using (var writer = new StreamWriter(stream, new UTF8Encoding(bom), leaveOpen: true)) writer.Write(text);
                stream.Flush(flushToDisk: true);
            }
            Retry(() => File.Move(temp, path, overwrite: true));
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    /// <summary>Virus scanners and sync tools hold files open for a moment, so a first failure is often not a real one.</summary>
    /// <param name="attempts">5 wait 0.3 s in total, 12 wait 2 s.</param>
    public static void Retry(Action action, int attempts = 5)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception e) when (attempt < attempts && e is not (FileNotFoundException or DirectoryNotFoundException)
                                      && e is (IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(30 * attempt);
            }
        }
    }
}
