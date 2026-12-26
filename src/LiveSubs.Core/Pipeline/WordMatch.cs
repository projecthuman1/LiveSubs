namespace LiveSubs.Core.Pipeline;

/// <summary>Finds the words that two versions of a sentence have in common.</summary>
public static class WordMatch
{
    /// <summary>Upper case, punctuation at the ends and the kind of apostrophe do not make another word.</summary>
    public static bool Same(string a, string b) => Bare(a).Equals(Bare(b), StringComparison.OrdinalIgnoreCase);

    private static string Bare(string word)
    {
        int start = 0, end = word.Length;
        while (start < end && IsMark(word[start])) start++;
        while (end > start && IsMark(word[end - 1])) end--;
        return (start == end ? word : word[start..end]).Replace('’', '\'');      // only punctuation: that is the word
        static bool IsMark(char c) => char.IsPunctuation(c);
    }

    /// <summary>The longest row of words that both have in the same order, as pairs of positions.</summary>
    public static List<(int A, int B)> Common(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var pairs = new List<(int, int)>();
        // Most texts only grew: the same start needs no table.
        int start = 0;
        while (start < a.Count && start < b.Count && Same(a[start], b[start])) pairs.Add((start, start++));
        int n = a.Count - start, m = b.Count - start;
        if (n == 0 || m == 0) return pairs;

        var length = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
            for (int j = m - 1; j >= 0; j--)
                length[i, j] = Same(a[start + i], b[start + j]) ? length[i + 1, j + 1] + 1 : Math.Max(length[i + 1, j], length[i, j + 1]);
        for (int i = 0, j = 0; i < n && j < m;)
            if (Same(a[start + i], b[start + j])) pairs.Add((start + i++, start + j++));
            else if (length[i + 1, j] >= length[i, j + 1]) i++;
            else j++;
        return pairs;
    }

    /// <summary>For a line of text that may have lost its start: when the end of the one is the start of the other, those words belong
    /// together, also when one of them was there before ("and ... and we waited"). Otherwise as Common.</summary>
    public static List<(int A, int B)> CommonOrScrolled(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var common = Common(a, b);
        // Words that are still where they were did not scroll: then one that turns up again by chance is not enough.
        int least = common.Count > 0 && common[^1].A == common[^1].B ? common.Count + 1 : common.Count;
        for (int size = Math.Min(a.Count, b.Count); size > 0 && size >= least; size--)
            if (Enumerable.Range(0, size).All(i => Same(a[a.Count - size + i], b[i])))
                return [.. Enumerable.Range(0, size).Select(i => (a.Count - size + i, i))];
        return common;
    }

    public static List<string> Words(string text) => [.. TextUnits.Split(text).Select(u => text[u.Start..u.End])];
}
