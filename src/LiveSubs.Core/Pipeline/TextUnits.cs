using System.Globalization;
using System.Text;

namespace LiveSubs.Core.Pipeline;

/// <summary>Splits text into the smallest pieces that may be separated: words, or single characters in scripts written
/// without spaces (Chinese, Japanese, Thai...). Punctuation stays with its word.</summary>
internal static class TextUnits
{
    internal readonly record struct Unit(int Start, int End, bool Unspaced);

    // Must not begin a line: closing punctuation, small kana, the long vowel mark.
    private const string Closers = "、。，．！？：；）」』】〉》”’…ー々ぁぃぅぇぉっゃゅょァィゥェォッャュョ,.!?:;)]}%»";
    private const string Openers = "（「『【〈《“‘([{«";

    public static List<Unit> Split(string text)
    {
        var units = new List<Unit>();
        var elements = StringInfo.GetTextElementEnumerator(text);
        bool newWord = true, afterOpener = false;
        while (elements.MoveNext())
        {
            int start = elements.ElementIndex;
            string element = elements.GetTextElement();
            if (char.IsWhiteSpace(element[0])) { newWord = true; afterOpener = false; continue; }

            bool unspaced = IsUnspaced(element);
            bool opener = Openers.Contains(element[0]);
            bool glued = !newWord && (afterOpener || Closers.Contains(element[0])
                || (!unspaced && !units[^1].Unspaced && !(opener && element[0] > 0xFF)));
            if (glued) units[^1] = units[^1] with { End = start + element.Length, Unspaced = units[^1].Unspaced || unspaced };
            else units.Add(new Unit(start, start + element.Length, unspaced));
            afterOpener = opener;
            newWord = false;
        }
        return units;
    }

    /// <summary>Number of words. Two characters count as one word in scripts without spaces.</summary>
    public static double Words(string text) => Split(text).Sum(u => u.Unspaced ? 0.5 : 1);

    /// <summary>Text without its last words. Two characters count as one word in scripts without spaces.</summary>
    public static string HideLast(string text, int words)
    {
        var units = Split(text);
        double hidden = 0;
        int keep = units.Count;
        while (keep > 0 && hidden < words) hidden += units[--keep].Unspaced ? 0.5 : 1;
        return keep == 0 ? "" : text[..units[keep - 1].End];
    }

    private static bool IsUnspaced(string element)
    {
        Rune.DecodeFromUtf16(element, out var rune, out _);
        return rune.Value is >= 0x0E00 and <= 0x0FFF            // Thai, Lao, Tibetan
            or >= 0x1000 and <= 0x109F or >= 0x1780 and <= 0x17FF   // Burmese, Khmer
            or >= 0x3040 and <= 0x30FF or >= 0x3400 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF // kana, Chinese characters
            or >= 0x20000 and <= 0x3FFFF;
    }
}
