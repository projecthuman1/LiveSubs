using System.Text;
using System.Text.RegularExpressions;

namespace LiveSubs.Core.Live;

/// <summary>Rules about words and sentences that need no state.</summary>
public static partial class TextFilters
{
    /// <summary>Lower case without punctuation, for comparing words. Signs such as % stay.</summary>
    public static string Normalize(string word)
    {
        var text = new StringBuilder(word.Length);
        foreach (var c in word)
            if (!char.IsPunctuation(c) || c == '%') { if (!char.IsWhiteSpace(c)) text.Append(char.ToLowerInvariant(c)); }
        return text.ToString();
    }

    public static bool Same(Word a, Word b) => Normalize(a.Text) == Normalize(b.Text);

    // ---------- Sentence ends ----------

    // Left out on purpose because they also end sentences as normal words: "Art.", "No.", "Max.", "Min.", "Abs."
    static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "bzw", "usw", "usf", "etc", "ca", "evtl", "ggf", "inkl", "exkl", "zzgl", "sog", "vgl", "bspw", "allg", "geb", "gest",
        "Dr", "Prof", "Dipl", "Ing", "Hr", "Fr", "Hrsg", "Nr", "St", "Str", "Tel", "Jh", "Mio", "Mrd", "Std",
        "Mr", "Mrs", "Ms", "Jr", "Sr", "vs", "Inc", "Ltd", "Corp", "Co", "approx", "dept", "Gen", "Sen", "Lt", "Sgt",
        "al", "Mme", "Mlle", "Sra", "Srta", "Sig", "Dott", "núm", "nº",
    };

    /// <summary>True if the sentence ends with this word. Next is the word after it.</summary>
    public static bool EndsSentence(string word, string next)
    {
        var w = word.TrimEnd('"', '\'', '”', '“', '’', '»', '«', ')', ']');
        if (w.Length == 0) return false;
        if (w[^1] is '。' or '？' or '！') return true;
        if (w[^1] is not ('.' or '?' or '!' or '…')) return false;

        // A small letter goes on with the sentence: »"Was?" fragte er«, "Ludwig XIV. war".
        var first = next.FirstOrDefault(char.IsLetterOrDigit);
        if (char.IsLower(first)) return false;
        if (w[^1] != '.' || w.EndsWith("..", StringComparison.Ordinal)) return true;

        var stem = w[..^1].TrimStart('"', '\'', '„', '“', '”', '»', '«', '(', '[');
        if (stem.Length == 1 && char.IsLetter(stem[0])) return false;   // "z. B.", "J. Bach"
        if (DottedLetters().IsMatch(stem)) return false;                // "z.B.", "U.S."
        if (Ordinal().IsMatch(stem)) return false;                      // "3. Oktober", "II. Weltkrieg"; "2015." does end
        return !Abbreviations.Contains(stem);
    }

    [GeneratedRegex(@"^\p{L}(\.\p{L})+$")] private static partial Regex DottedLetters();
    [GeneratedRegex(@"^(\d{1,2}|[IVX]{2,})$")] private static partial Regex Ordinal();

    public static bool EndsClause(string word) => word.TrimEnd('"', '”', '“', '«', '»', ')') is [.., ',' or ';' or ':' or '、' or '，'];

    // ---------- Loops ----------

    /// <summary>Engines sometimes get stuck and repeat themselves. Runs of 2-6 words said three times or more are kept once;
    /// a single word is kept three times, because people do say "nein, nein, nein".
    /// Before = the fixed words just before these, so a loop is also seen across the seam.</summary>
    public static List<Word> CollapseLoops(IReadOnlyList<Word> before, IReadOnlyList<Word> words)
    {
        var fixedCount = before.Count;
        var all = new List<Word>(before.Concat(words));
        var keys = all.ConvertAll(w => Normalize(w.Text));
        for (var size = 1; size <= 6; size++)
        {
            var keep = size == 1 ? 3 : 1;
            for (var start = 0; start + size * 3 <= all.Count; start++)
            {
                var times = 1;
                while (start + size * (times + 1) <= all.Count && SameRun(keys, start, start + size * times, size)) times++;
                if (times < 3 || times <= keep) continue;
                var from = Math.Max(start + size * keep, fixedCount);   // fixed words cannot be taken back
                var to = start + size * times;
                if (to <= from) continue;
                all.RemoveRange(from, to - from);
                keys.RemoveRange(from, to - from);
            }
        }
        return all.GetRange(fixedCount, all.Count - fixedCount);
    }

    static bool SameRun(List<string> keys, int a, int b, int size)
    {
        for (var i = 0; i < size; i++) if (keys[a + i] != keys[b + i]) return false;
        return true;
    }

    /// <summary>More than 8 words a second: nobody talks like that.</summary>
    public static bool TooFast(IReadOnlyList<Word> words)
    {
        if (words.Count == 0) return false;
        var seconds = Math.Max(1, (words[^1].End - words[0].Start).TotalSeconds);
        return words.Count / seconds > 8;
    }

    // ---------- Made-up phrases ----------

    /// <summary>Removes lines Whisper learned from video subtitles and writes over music or silence.
    /// Alone = nothing else was said; only then are phrases removed that people also really say.</summary>
    public static List<Word> RemovePhantoms(IReadOnlyList<Word> words, bool alone)
    {
        var text = new StringBuilder();
        var starts = new List<int>(words.Count);
        foreach (var w in words)
        {
            if (text.Length > 0) text.Append(' ');
            starts.Add(text.Length);
            text.Append(w.Text);
        }
        var all = text.ToString();
        if (alone && OnlyThanks().IsMatch(all)) return [];
        var hits = Phantoms().Matches(all);
        return words.Where((w, i) => !hits.Any(h => starts[i] < h.Index + h.Length && starts[i] + w.Text.Length > h.Index)).ToList();
    }

    [GeneratedRegex(@"\bUntertitel(ung)?\b[^.!?]{0,40}\b(Amara\.org([- ]Community)?|(ZDF|ARD|WDR|SWR|NDR|BR|funk)\b([^.!?]{0,20}\b(funk|\d{4})\b)?|Stephanie Geiges)[.!]?" +
        @"|\bCopyright (WDR|SWR|NDR|ZDF|ARD)( \d{4})?[.!]?|\b(SWR|WDR|NDR) (19|20)\d\d[.!]?$" +
        @"|\b(Subtitles|Captions|Sous-titres|Subtítulos|Sottotitoli)\b[^.!?]{0,60}\bAmara\.org( community)?[.!]?", RegexOptions.IgnoreCase)]
    private static partial Regex Phantoms();

    [GeneratedRegex(@"^\W*(Vielen Dank( (fürs|für das|für Ihr|für die) (Zuschauen|Zusehen|Zuhören|Aufmerksamkeit))?|Danke fürs (Zuschauen|Zusehen)|Bis zum nächsten Mal|Thank you( (so|very) much)?( for watching)?|Thanks for watching|Please subscribe|Merci d'avoir regardé( cette vidéo)?|Gracias por ver( el v[ií]deo)?)\W*$", RegexOptions.IgnoreCase)]
    private static partial Regex OnlyThanks();
}
