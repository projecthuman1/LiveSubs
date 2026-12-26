using System.Runtime.InteropServices;

namespace LiveSubs.App.Overlay;

/// <summary>Thai, Lao, Khmer and Burmese are written without spaces but may only be broken between words, which takes a
/// word list. Windows has one in its ICU library, so breaks that landed inside a word are moved to its start (or its end).</summary>
public static class WholeWords
{
    /// <param name="lines">The end of the text, cut into lines.</param>
    public static IReadOnlyList<string> Keep(string text, IReadOnlyList<string> lines, Func<string, double> measure, double maxWidth)
    {
        if (!text.Any(NeedsWordList)) return lines;
        var starts = new int[lines.Count + 1];
        starts[^1] = text.Length;
        for (int i = lines.Count - 1; i >= 0; i--)
        {
            int at = starts[i + 1] - lines[i].Length;
            while (at >= 0 && string.CompareOrdinal(text, at, lines[i], 0, lines[i].Length) != 0) at--;
            if (at < 0) return lines;
            starts[i] = at;
        }

        bool moved = false;
        for (int i = lines.Count - 1; i >= 0; i--)
        {
            int cut = starts[i];
            if (cut == 0 || !NeedsWordList(text[cut]) || !NeedsWordList(text[cut - 1])) continue;
            var (start, end) = WordAround(text, cut);
            if (start == cut) continue;
            if ((i == 0 || start > starts[i - 1]) && measure(text[start..starts[i + 1]].Trim()) <= maxWidth) starts[i] = start;
            else if (end < starts[i + 1] && (i == 0 || measure(text[starts[i - 1]..end].Trim()) <= maxWidth)) starts[i] = end;
            moved |= starts[i] != cut;
        }
        return moved ? lines.Select((_, i) => text[starts[i]..starts[i + 1]].Trim()).ToList() : lines;
    }

    private static bool NeedsWordList(char c) => c is >= '\u0E00' and <= '\u0EFF' or >= '\u1000' and <= '\u109F' or >= '\u1780' and <= '\u17FF';

    /// <summary>The allowed breaks around a place in the text; both are the place itself when it is allowed.</summary>
    private static (int Start, int End) WordAround(string text, int at)
    {
        // ICU reads the text later as well, so it must not move until the iterator is closed.
        var pinned = GCHandle.Alloc(text, GCHandleType.Pinned);
        IntPtr breaks = IntPtr.Zero;
        try
        {
            int status = 0;
            breaks = ubrk_open(UBRK_LINE, "en", pinned.AddrOfPinnedObject(), text.Length, ref status);
            if (status > 0 || ubrk_isBoundary(breaks, at) != 0) return (at, at);
            return (Math.Max(0, ubrk_preceding(breaks, at)), ubrk_following(breaks, at) is > 0 and var end ? end : text.Length);
        }
        finally
        {
            if (breaks != IntPtr.Zero) ubrk_close(breaks);
            pinned.Free();
        }
    }

    private const int UBRK_LINE = 2;

    // Part of Windows since version 1903.
    [DllImport("icu.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr ubrk_open(int type, [MarshalAs(UnmanagedType.LPStr)] string locale, IntPtr text, int length, ref int status);
    [DllImport("icu.dll", CallingConvention = CallingConvention.Cdecl)] private static extern byte ubrk_isBoundary(IntPtr breaks, int at);
    [DllImport("icu.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int ubrk_preceding(IntPtr breaks, int at);
    [DllImport("icu.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int ubrk_following(IntPtr breaks, int at);
    [DllImport("icu.dll", CallingConvention = CallingConvention.Cdecl)] private static extern void ubrk_close(IntPtr breaks);
}
