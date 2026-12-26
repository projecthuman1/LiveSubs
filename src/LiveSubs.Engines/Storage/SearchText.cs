using System.Globalization;
using System.Text;

namespace LiveSubs.Engines.Storage;

/// <summary>How history search compares text: "Straße" = "strasse", "Müller" = "muller".</summary>
internal static class SearchText
{
    /// <summary>Lower case without accents. Only the marks used on Latin, Greek and Cyrillic letters are dropped;
    /// the marks of Japanese, Arabic or Indian scripts change the word and stay.</summary>
    public static string Fold(string text)
    {
        var clean = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())   // also replaces broken surrogates, which Normalize would refuse
            clean.Append(Rune.IsControl(rune) ? " " : rune.ToString());
        var folded = new StringBuilder(clean.Length);
        foreach (var c in clean.ToString().Normalize(NormalizationForm.FormKD))
            if (c is < '\u0300' or > '\u036F') folded.Append(c);
        return folded.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant().Replace("ß", "ss");
    }

    public static string[] Terms(string query) => Fold(query).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>FTS5 query that wants every term as the start of a word, or null when the index cannot answer:
    /// no letters at all, or a script that does not put spaces between words. Each term is quoted, so nothing typed
    /// is ever read as FTS5 syntax.</summary>
    public static string? IndexQuery(string[] terms)
    {
        var words = terms.Where(t => t.EnumerateRunes().Any(IsLetterOrNumber)).ToArray();
        if (words.Length == 0 || words.Any(w => w.EnumerateRunes().Any(IsUnspaced))) return null;
        return string.Join(" AND ", words.Select(w => $"\"{w.Replace("\"", "\"\"")}\"*"));
    }

    private static bool IsLetterOrNumber(Rune r) => Rune.IsLetter(r) || Rune.IsNumber(r);

    /// <summary>Thai to Tibetan, Burmese, Khmer, and everything from the Chinese, Japanese and Korean blocks on.</summary>
    private static bool IsUnspaced(Rune r) => r.Value is >= 0x0E00 and <= 0x0FFF or >= 0x1000 and <= 0x109F or >= 0x1100 and <= 0x11FF
        or >= 0x1780 and <= 0x17FF || SubtitleText.IsWide(r);
}
