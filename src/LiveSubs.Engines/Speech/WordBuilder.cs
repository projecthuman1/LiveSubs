using System.Text;
using LiveSubs.Core;

namespace LiveSubs.Engines.Speech;

/// <summary>A token as the model wrote it. A leading space means a new word starts. Times are seconds in the window.</summary>
internal readonly record struct SpeechPiece(string Text, double Start, double End);

/// <summary>Joins model tokens into words. Every word has at least one letter or digit; punctuation sticks to its word.</summary>
internal static class WordBuilder
{
    const string Closing = ".,!?;:…)]}";
    // Chinese and Japanese have no spaces, so there a "word" is everything up to one of these.
    const string ClauseEnd = "。、，！？；：";

    public static IReadOnlyList<Word> Build(IEnumerable<SpeechPiece> pieces, TimeSpan offset)
    {
        var words = new List<Word>();
        var text = new StringBuilder();
        double start = 0, end = 0;
        bool spaceBefore = true;
        string prefix = "";

        void Flush()
        {
            if (text.Length == 0) return;
            string w = text.ToString();
            text.Clear();
            if (w.Any(char.IsLetterOrDigit))
                words.Add(new Word(prefix + w, offset + TimeSpan.FromSeconds(start), offset + TimeSpan.FromSeconds(Math.Max(start, end))));
            else if (w.All(c => char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.OpenPunctuation
                         or System.Globalization.UnicodeCategory.InitialQuotePunctuation) || w is "\"" or "'")
            {
                prefix += w;            // an opening quote written on its own belongs to the next word
                return;
            }
            else if (words.Count > 0)   // a dash or % on its own: keep it, but not as a word
                words[^1] = words[^1] with { Text = words[^1].Text + " " + w };
            prefix = "";
        }

        foreach (var p in pieces)
        {
            string raw = p.Text.Replace('\u2581', ' ');
            string body = raw.Trim();
            if (body.Length == 0) { spaceBefore |= raw.Length > 0; continue; }
            bool starts = spaceBefore || char.IsWhiteSpace(raw[0]);
            spaceBefore = char.IsWhiteSpace(raw[^1]);

            bool closes = body.All(c => Closing.Contains(c) || ClauseEnd.Contains(c));
            if (!closes && (starts || (text.Length > 0 && ClauseEnd.Contains(text[^1])))) Flush();
            if (text.Length == 0) { start = p.Start; end = p.End; }
            text.Append(body);
            // Punctuation is often timed late, in the pause after the word, so it does not make the word longer.
            if (body.Any(char.IsLetterOrDigit)) end = Math.Max(end, p.End);
        }
        Flush();
        return words;
    }
}
