namespace LiveSubs.Engines.Models;

internal static class AtomicFile
{
    /// <summary>Writes next to the file and then swaps, so a crash never leaves half a file.</summary>
    public static void Write(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temp = file + ".new";
        File.WriteAllText(temp, text);
        File.Move(temp, file, overwrite: true);
    }
}
