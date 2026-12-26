namespace LiveSubs.Core.Live;

/// <summary>Takes one decode after another, decides which words are fixed and where sentences end, and sends the updates.
/// Knows nothing about audio.</summary>
internal sealed class SentenceBuilder(LiveSegmenterOptions options, bool removePhantoms, Action<CaptionUpdate> emit)
{
    const int SeamWords = 5;
    const int SwallowedWords = 2, SwallowedWindow = 3;      // fewer that disappear again were a wrong guess
    static readonly TimeSpan SwallowedTime = TimeSpan.FromSeconds(0.8), TimesShift = TimeSpan.FromSeconds(0.08);
    static readonly TimeSpan LastWordWait = TimeSpan.FromSeconds(1.5);
    // Music and singing can pass as speech for minutes, with no words coming out.
    static readonly TimeSpan WordlessEnd = TimeSpan.FromSeconds(3), WordlessSkip = TimeSpan.FromSeconds(8), WordlessKeep = TimeSpan.FromSeconds(3);

    readonly List<Word> _open = [];     // fixed words of the open sentence
    readonly List<Word> _seam = [];     // last fixed words of this utterance, also from finished sentences
    List<Word> _tail = [];              // the rest of the last decode
    TimeSpan _heardUntil;               // where the window of the last decode ended
    List<TimeSpan> _stops = [];         // fixed words behind which the last decode had a full stop
    bool _lastWasEmpty;

    long _id = 1;
    CaptionUpdate? _shown;              // last update of the open sentence, null when not started

    /// <summary>Everything before this is done.</summary>
    public TimeSpan FixedUntil { get; private set; }

    /// <summary>Where the open sentence begins, or where the next one can begin.</summary>
    public TimeSpan SentenceStart => _open.Count > 0 ? _open[0].Start : FixedUntil;

    /// <summary>Speech starts again. False if it goes on with the open sentence.</summary>
    public bool BeginUtterance(TimeSpan start)
    {
        Pause(start);
        if (_open.Count > 0) return false;
        _seam.Clear();
        FixedUntil = start;
        return true;
    }

    /// <summary>Nobody speaks. Ends a sentence that was left open if that lasts too long.</summary>
    public void Pause(TimeSpan now)
    {
        if (_open.Count > 0 && now - FixedUntil > options.JoinPause) Close(_open.Count);
    }

    /// <summary>A decode while the speaker goes on. Until = end of the decoded window.
    /// Pause = the window ends with a short silence, so no word is cut off. False if the result was nonsense and was not used.</summary>
    public bool Grow(IReadOnlyList<Word> decoded, TimeSpan until, bool pause = false)
    {
        var words = NewWords(decoded);
        if (TextFilters.TooFast(words)) return false;

        // One empty decode in the middle of speech is usually a slip; do not make the subtitle blink for it.
        var slip = words.Count == 0 && (IsSwallowed(words) || (!pause && _tail.Count > 0 && !_lastWasEmpty));
        _lastWasEmpty = words.Count == 0;
        if (slip) return true;

        // Engines like to put a full stop after the last word, wherever the audio ends. It is real when two decodes in a row heard it
        // and nothing for a while after it. Else the last word waits for a next word or a longer pause.
        var last = words.Count - 1;
        var stop = last >= 0 && last < _tail.Count && TextFilters.Same(words[last], _tail[last]) && Stops(words[last]) && Stops(_tail[last])
            && _tail[last].End <= _heardUntil - options.StopHeard && words[last].End <= until - options.StopWait;
        _heardUntil = until;
        var count = 0;
        while (count < words.Count && (Agreed(count) || words[count].End <= until - options.FixAnyway)) count++;
        count = Math.Max(count, UpToSureEnd(words, until));
        stop &= count == words.Count;
        Fix(words, count);
        Cut();
        if (stop && _open.Count > 0) Close(_open.Count);
        if (_tail.Count == 0 && _open.Count > 0 && until - FixedUntil > WordlessEnd) Close(_open.Count);

        // Long speech without any words (singing): do not decode the same stretch again and again.
        var firstWord = _tail.Count > 0 ? _tail[0].Start : until;
        if (firstWord - FixedUntil > WordlessSkip) SkipTo(firstWord - WordlessKeep);
        Show();
        return true;

        bool Agreed(int i) => i < _tail.Count && TextFilters.Same(words[i], _tail[i])
            && (i < last ? pause || words[i].End <= until - options.HoldBack : stop || words[i].End <= until - LastWordWait);
    }

    /// <summary>Number of words up to a sentence end that the last decode heard at the same moment, with the next sentence behind it.
    /// More sound will not make the words before it clearer, so they are fixed even where the two decodes differ.</summary>
    int UpToSureEnd(List<Word> words, TimeSpan until)
    {
        for (var i = words.Count - 2; i >= 0 && _tail.Count > 1; i--)
            if (EndsAt(words, i) && words[i].End <= until - options.StopWait * 2
                && Enumerable.Range(0, _tail.Count - 1).Any(k => EndsAt(_tail, k) && (_tail[k].End - words[i].End).Duration() < options.HoldBack)) return i + 1;
        return 0;
    }

    /// <summary>Nothing more will come out of the audio up to this time: keep the last guess and go on behind it.</summary>
    public void GiveUp(TimeSpan time)
    {
        Fix(_tail, _tail.Count);
        SkipTo(time);
        Cut();
        Show();
    }

    /// <summary>The last decode before a silence: everything is fixed, and the sentence ends unless it clearly goes on.
    /// Decoded is null when that decode failed or was not needed; then the last guess is used.</summary>
    public void Finish(IReadOnlyList<Word>? decoded)
    {
        var words = decoded is null ? _tail : NewWords(decoded);
        if (TextFilters.TooFast(words) || IsSwallowed(words)) words = _tail;
        Fix(words, words.Count);
        Cut();
        if (_open.Count > 0 && options.JoinPause > TimeSpan.Zero && !TextFilters.EndsSentence(_open[^1].Text, "")) Show();
        else if (_open.Count > 0 || _shown is not null) Close(_open.Count);
        _lastWasEmpty = false;
    }

    /// <summary>Nothing came out, though the last decode heard several words there. For Whisper that rather means they were made up.</summary>
    bool IsSwallowed(List<Word> words) => words.Count == 0 && _tail.Count >= SwallowedWindow && !_lastWasEmpty && !removePhantoms;

    void SkipTo(TimeSpan time)
    {
        if (time <= FixedUntil) return;
        _seam.Clear();
        FixedUntil = time;
    }

    /// <summary>The words that come after the fixed ones. The window also covers fixed words, and their times shift a little from
    /// decode to decode, so the seam is found by text first and only then by time.</summary>
    List<Word> NewWords(IReadOnlyList<Word> decoded)
    {
        var words = decoded.Where(w => TextFilters.Normalize(w.Text).Length > 0).ToList();
        if (_seam.Count > 0 && words.Count > 0 && words[0].Start > FixedUntil)
        {
            // The window also held fixed words, but the engine swallowed its whole beginning. Parakeet does that now and then.
            // What the last decode had there is still the best guess.
            words.InsertRange(0, _tail.TakeWhile(w => (w.Start + w.End) / 2 < words[0].Start).ToList());
        }
        else
        {
            var seam = FindSeam(words);
            FindMissedStops(words, seam);
            words.RemoveRange(0, seam);
        }
        if (removePhantoms) words = TextFilters.RemovePhantoms(words, alone: _open.Count == 0);
        else words = FillHoles(words);
        return TextFilters.CollapseLoops(_open.Count > 18 ? _open.GetRange(_open.Count - 18, 18) : _open, words);
    }

    /// <summary>When people talk over each other Parakeet sometimes leaves out a sentence in the middle that it had before. A hole where
    /// the last decode had some words gets them back.</summary>
    List<Word> FillHoles(List<Word> words)
    {
        var filled = new List<Word>();
        var from = FixedUntil;
        foreach (var word in words)
        {
            var missing = word.Start - from < SwallowedTime ? [] : _tail.Where(w => w.Start >= from - TimesShift && w.End <= word.Start + TimesShift).ToList();
            // The same word next to the hole: only the times have shifted.
            if (missing.Count >= SwallowedWords && !TextFilters.Same(missing[^1], word) && !(filled.Count > 0 && TextFilters.Same(missing[0], filled[^1])))
                filled.AddRange(missing);
            filled.Add(word);
            from = word.End;
        }
        return filled;
    }

    int FindSeam(List<Word> words)
    {
        for (var run = Math.Min(SeamWords, _seam.Count); run > 0; run--)
        {
            // A single small word is often repeated nearby, so it has to be close to where it was.
            var best = TimeSpan.FromMilliseconds(run == 1 ? 300 : 600);
            var end = -1;
            for (var i = run; i <= words.Count; i++)
            {
                var off = (words[i - 1].End - _seam[^1].End).Duration();
                if (off > best || !Matches(words, i - run, run)) continue;
                best = off;
                end = i;
            }
            if (end >= 0) return end;
        }
        var n = 0;
        while (n < words.Count && (words[n].End <= FixedUntil + TimeSpan.FromMilliseconds(80)
                                   || (words[n].Start + words[n].End) / 2 < FixedUntil)) n++;
        return n;
    }

    /// <summary>Whether a sentence ends often gets clear only after more words, when the word before is fixed already. A full stop
    /// that two decodes in a row put behind a fixed word is taken over; the words themselves stay as they are.</summary>
    void FindMissedStops(List<Word> words, int seam)
    {
        List<TimeSpan> stops = [];
        for (var back = 1; back <= Math.Min(seam, _open.Count) && TextFilters.Same(words[seam - back], _open[^back]); back++)
        {
            var (word, next) = (words[seam - back], seam - back + 1 < words.Count ? words[seam - back + 1] : null);
            if (next is null || !TextFilters.EndsSentence(word.Text, next.Text)) continue;
            stops.Add(_open[^back].Start);
            if (!_stops.Contains(_open[^back].Start)) continue;
            _open[^back] = _open[^back] with { Text = word.Text };
            if (back > 1) _open[^(back - 1)] = _open[^(back - 1)] with { Text = next.Text };     // its capital letter
        }
        _stops = stops;
    }

    bool Matches(List<Word> words, int at, int run)
    {
        for (var i = 0; i < run; i++) if (!TextFilters.Same(words[at + i], _seam[_seam.Count - run + i])) return false;
        return true;
    }

    void Fix(List<Word> words, int count)
    {
        var done = words.GetRange(0, count);
        _tail = words.GetRange(count, words.Count - count);
        if (count == 0) return;
        _open.AddRange(done);
        _seam.AddRange(done);
        if (_seam.Count > SeamWords) _seam.RemoveRange(0, _seam.Count - SeamWords);
        if (done[^1].End > FixedUntil) FixedUntil = done[^1].End;
    }

    // ---------- Sentence ends ----------

    void Cut()
    {
        while (true)
        {
            var stop = FullStop();
            if (stop > 0) { Close(stop); continue; }

            var last = _tail.Count > 0 ? _tail[^1] : _open.Count > 0 ? _open[^1] : null;
            if (last is null) return;
            var length = last.End - (_open.Count > 0 ? _open[0] : _tail[0]).Start;
            if (length > options.CutAtComma && LastComma() is > 0 and var comma) Close(comma);
            else if (length > options.CutAtGap && LongestGap() is > 0 and var gap) Close(gap);
            else if (length > options.CutAtWord && _open.Count > 0) Close(_open.Count);
            else return;
        }
    }

    /// <summary>Number of words up to and including the first full stop with something after it, or 0.</summary>
    int FullStop()
    {
        for (var i = 0; i < _open.Count; i++)
        {
            var next = i + 1 < _open.Count ? _open[i + 1] : _tail.FirstOrDefault();
            if (next is not null && TextFilters.EndsSentence(_open[i].Text, next.Text)) return i + 1;
        }
        return 0;
    }

    int LastComma()
    {
        var comma = _open.FindLastIndex(w => TextFilters.EndsClause(w.Text));
        return comma >= 0 && LongEnough(comma) ? comma + 1 : 0;
    }

    /// <summary>Number of words before the longest pause between two words, or 0.</summary>
    int LongestGap()
    {
        var (cut, longest) = (0, options.MinGap);
        for (var i = 0; i + 1 < _open.Count; i++)
        {
            var gap = _open[i + 1].Start - _open[i].End;
            if (gap >= longest && LongEnough(i)) (cut, longest) = (i + 1, gap);
        }
        return cut;
    }

    static bool EndsAt(List<Word> words, int i) => TextFilters.EndsSentence(words[i].Text, words[i + 1].Text);

    static bool Stops(Word word) => TextFilters.EndsSentence(word.Text, "");

    bool LongEnough(int lastWord) => _open[lastWord].End - _open[0].Start >= options.MinPiece;

    // ---------- Updates ----------

    void Close(int count)
    {
        var start = count > 0 ? _open[0].Start : _shown!.Start;
        var end = count > 0 ? _open[count - 1].End : _shown!.End;
        emit(new CaptionUpdate(_id, (_shown?.Revision ?? -1) + 1, Join(_open.Take(count)), "", true, start, end));
        _open.RemoveRange(0, count);
        _id++;
        _shown = null;
    }

    void Show()
    {
        var (fixedText, tail) = (Join(_open), Join(_tail));
        if (_shown is null ? fixedText.Length + tail.Length == 0 : _shown.Committed == fixedText && _shown.Tail == tail) return;
        var first = _open.FirstOrDefault() ?? _tail.FirstOrDefault();
        var last = _tail.LastOrDefault() ?? _open.LastOrDefault();
        _shown = new CaptionUpdate(_id, (_shown?.Revision ?? -1) + 1, fixedText, tail, false,
            first?.Start ?? _shown!.Start, last?.End ?? _shown!.End);
        emit(_shown);
    }

    static string Join(IEnumerable<Word> words) => string.Join(' ', words.Select(w => w.Text.Trim()));
}
