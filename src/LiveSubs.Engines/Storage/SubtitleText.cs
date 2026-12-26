using System.Globalization;
using System.Text;

namespace LiveSubs.Engines.Storage;

/// <summary>Splits text into even pieces at word borders, for subtitle files.</summary>
internal static class SubtitleText
{
    /// <summary>A piece that must stay together. Space tells whether a space stood before it.</summary>
    private readonly record struct Atom(string Text, bool Space, int Width);

    public static bool IsWide(Rune r) => r.Value is >= 0x2E80 and <= 0xA4CF or >= 0xAC00 and <= 0xD7A3 or >= 0xF900 and <= 0xFAFF
        or >= 0xFF00 and <= 0xFF60 or >= 0x20000 and <= 0x3FFFF;

    /// <summary>One line, single spaces.</summary>
    public static string Clean(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>As few lines as fit in maxWidth, about equally long, so no single word is left alone on the last line.</summary>
    public static IReadOnlyList<string> Wrap(string text, int maxWidth)
    {
        var atoms = Atoms(text, maxWidth);
        for (var count = Math.Max(1, (int)Math.Ceiling(WidthOf(atoms) / (double)maxWidth)); ; count++)
        {
            var lines = Split(atoms, count).Where(l => l.Count > 0).ToList();
            if (lines.All(l => WidthOf(l) <= maxWidth)) return [.. lines.Select(Join)];
        }
    }

    /// <summary>Exactly count pieces of about the same length. Pieces are empty when there are not enough words.</summary>
    public static IReadOnlyList<string> Split(string text, int count) => [.. Split(Atoms(text, int.MaxValue), count).Select(Join)];

    private static List<List<Atom>> Split(List<Atom> atoms, int count)
    {
        var total = WidthOf(atoms);
        var pieces = Enumerable.Range(0, count).Select(_ => new List<Atom>()).ToList();
        var done = 0;
        foreach (var atom in atoms)
        {
            // The piece in which the middle of this word falls.
            var middle = done + atom.Width / 2.0;
            pieces[Math.Min(count - 1, (int)(middle * count / total))].Add(atom);
            done += atom.Width + (atom.Space ? 1 : 0);
        }
        return pieces;
    }

    private static List<Atom> Atoms(string text, int maxWidth)
    {
        var atoms = new List<Atom>();
        foreach (var word in Clean(text).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var part = new StringBuilder();
            var width = 0;
            var space = atoms.Count > 0;
            void Close()
            {
                if (part.Length == 0) return;
                atoms.Add(new Atom(part.ToString(), space, width));
                part.Clear();
                width = 0;
                space = false;
            }
            var elements = StringInfo.GetTextElementEnumerator(word);
            while (elements.MoveNext())
            {
                var element = elements.GetTextElement();
                var first = Rune.TryGetRuneAt(element, 0, out var rune) ? rune : Rune.ReplacementChar;
                var elementWidth = IsWide(first) ? 2 : 1;
                // Chinese and Japanese may break anywhere except before punctuation; other words only when too long.
                if ((IsWide(first) && !Rune.IsPunctuation(first)) || width + elementWidth > maxWidth) Close();
                part.Append(element);
                width += elementWidth;
            }
            Close();
        }
        return atoms;
    }

    private static int WidthOf(List<Atom> atoms) => atoms.Select((a, i) => a.Width + (a.Space && i > 0 ? 1 : 0)).Sum();

    private static string Join(List<Atom> atoms) => string.Concat(atoms.Select((a, i) => a.Space && i > 0 ? " " + a.Text : a.Text));
}
