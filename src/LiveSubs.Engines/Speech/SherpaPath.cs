using System.Runtime.InteropServices;
using System.Text;

namespace LiveSubs.Engines.Speech;

/// <summary>sherpa-onnx reads paths as UTF-8, but its .NET wrapper hands them over in the Windows code page, so a folder
/// like C:\Users\Jürgen would not be found. This returns a string whose code page bytes are the UTF-8 bytes of the path.</summary>
internal static class SherpaPath
{
    public static string Of(string path)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path)) throw new FileNotFoundException($"A model file is missing: {path}", path);
        if (Ascii(path)) return path;
        if (Disguise(path) is { } same) return same;
        var buffer = new char[1024];
        uint n = GetShortPathName(path, buffer, (uint)buffer.Length);
        string shortPath = new(buffer, 0, (int)Math.Min(n, (uint)buffer.Length));
        if (n > 0 && n < buffer.Length && Ascii(shortPath)) return shortPath;
        throw new IOException("The model folder has letters that the speech engine can't read. Choose a folder with plain letters.");
    }

    static bool Ascii(string s) => s.All(char.IsAscii);

    static string? Disguise(string path)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(path);
        string text = FromCodePage(utf8);
        IntPtr p = Marshal.StringToHGlobalAnsi(text);
        try
        {
            for (int i = 0; i < utf8.Length; i++)
                if (Marshal.ReadByte(p, i) != utf8[i]) return null;     // not every code page can carry every byte
            return Marshal.ReadByte(p, utf8.Length) == 0 ? text : null;
        }
        finally { Marshal.FreeHGlobal(p); }
    }

    static string FromCodePage(byte[] bytes)
    {
        IntPtr p = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, p, bytes.Length);
            return Marshal.PtrToStringAnsi(p, bytes.Length);
        }
        finally { Marshal.FreeHGlobal(p); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetShortPathNameW")]
    static extern uint GetShortPathName(string path, [Out] char[] shortPath, uint length);
}
