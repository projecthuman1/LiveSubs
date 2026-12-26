namespace LiveSubs.Core.Pipeline;

public sealed class PresenterOptions
{
    /// <summary>Without it a sentence appears only once some of its translation is there. May change while running.</summary>
    public bool ShowOriginal { get; set; } = true;
    /// <summary>Room for earlier sentences above the live one, in lines. 0 when the screen has no room there: then a finished
    /// sentence keeps its place until it is read. May change while running.</summary>
    public int EarlierLines { get; set; } = 2;
    /// <summary>All lines of a translation, given the lines it had before. Only the last two of them are drawn.</summary>
    public Func<string, IReadOnlyList<string>, IReadOnlyList<string>> Break { get; set; } = (text, before) => LineBreaker.Break(text, t => t.Length, 42, 99, before);

    // Tunables. The defaults follow DESIGN.md.
    public TimeSpan MinShow { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>Quick but possible. A sentence that had this much time may go when its place is needed.</summary>
    public double ReadingCharsPerSecond { get; init; } = 20;
    /// <summary>Comfortable. An earlier sentence stays this long when nothing needs its place.</summary>
    public double RelaxedCharsPerSecond { get; init; } = 14;
    /// <summary>Only this much of a long sentence fits on screen at once (2 lines of 42), so only this much needs reading.</summary>
    public int CharsOnScreen { get; init; } = 84;
    public TimeSpan HoldAfterSpeech { get; init; } = TimeSpan.FromSeconds(2.5);
    public TimeSpan MaxWithoutNews { get; init; } = TimeSpan.FromSeconds(7);
    /// <summary>How long the next sentence waits for the final translation of the live one, which then is corrected above.</summary>
    public TimeSpan FinalWait { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>How long an earlier sentence waits for its final translation before it is given up.</summary>
    public TimeSpan MaxFinalWait { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>How long a translation waits at most because the sentences on screen are not read yet.</summary>
    public TimeSpan MaxHold { get; init; } = TimeSpan.FromSeconds(3);
}

/// <summary>A sentence that made way for the next one but can still be read.</summary>
public sealed record EarlierSentence(long Id, string Text)
{
    /// <summary>As in SubtitleLine.</summary>
    public int Speaker { get; init; }
}

/// <summary>What to draw. Original is empty when it is the same as Translation (no translation needed). Growing: more of the
/// sentence will come, so its left edge should stay in place.</summary>
public sealed record PresenterFrame(string Original, string Translation, bool Visible, bool Growing)
{
    public static PresenterFrame Hidden { get; } = new("", "", false, false);
    /// <summary>Which sentence Original and Translation belong to. The later parts of a long sentence have ids below zero.</summary>
    public long Id { get; init; }
    /// <summary>Who says it, as in SubtitleLine.</summary>
    public int Speaker { get; init; }
    /// <summary>Goes above the rest, the oldest first.</summary>
    public IReadOnlyList<EarlierSentence> Earlier { get; init; } = [];
}

/// <summary>Decides what is on screen now. The newest sentence is live at the bottom. When the next one has something to show,
/// the one before moves up and stays above it until there was time to read it. Sentences come in order and none is skipped;
/// when several wait, each stays for a shorter time. Push and Tick may come from different threads. Call Tick about 10-20
/// times a second.</summary>
public sealed class SubtitlePresenter(PresenterOptions options, Func<TimeSpan> clock)
{
    private const int MaxLines = 2;      // of one sentence
    private static readonly TimeSpan ShortestShow = TimeSpan.FromSeconds(0.3);

    /// <summary>A sentence, or a part of one that has too many new words to be shown at once.</summary>
    private sealed class Item
    {
        private readonly int _from;     // its first word, and the first one that is not in it any more
        private int? _to;
        private SubtitleLine _sentence;
        public SubtitleLine Line { get; private set; }      // only its own part of the translation
        public bool IsLast => _to is null;
        /// <summary>The whole sentence is finished. A part of it already counts as final when another one follows.</summary>
        public bool SentenceIsFinal => _sentence.IsFinal;
        public long Id => _from == 0 ? Line.SentenceId : -(Line.SentenceId * 1000 + _from);

        public TimeSpan Arrived, News;
        public TimeSpan? Translated;    // first moment with a translation
        public TimeSpan? Shown;         // first moment on screen
        public TimeSpan MovedUp;
        public bool Asleep;             // was hidden before it moved up: not drawn until there is news

        // What there was time to read, from the moment the text could be seen. Words that change have to be read again.
        public string Text = "";
        public IReadOnlyList<string> AllLines = [];
        public double Read;             // characters
        public TimeSpan Changed;
        public int Lines => Math.Min(MaxLines, AllLines.Count);

        public Item(SubtitleLine sentence, TimeSpan now, int from = 0, int? to = null)
        {
            (_from, _to, _sentence) = (from, to, sentence);
            Line = Part();
            Arrived = News = now;
            if (Line.Translation.Length > 0) Translated = now;
        }

        public void Update(SubtitleLine sentence, TimeSpan now)
        {
            var before = Line;
            _sentence = sentence;
            Line = Part();
            if (Line.Translation.Length > 0) Translated ??= now;
            if (Line.IsFinal != before.IsFinal || Line.Original != before.Original || Line.Translation != before.Translation) (News, Asleep) = (now, false);
        }

        /// <summary>No news: there is nothing new to read.</summary>
        public void SetSpeaker(int speaker) => (_sentence, Line) = (_sentence with { Speaker = speaker }, Line with { Speaker = speaker });

        /// <summary>Keeps this many words. The others become an item of their own.</summary>
        public Item Split(int words, TimeSpan now)
        {
            var rest = new Item(_sentence, now, _from + words, _to);
            _to = _from + words;
            Line = Part();
            return rest;
        }

        private SubtitleLine Part()
        {
            if (_from == 0 && _to is null) return _sentence;
            var words = TextUnits.Split(_sentence.Translation);
            int to = Math.Min(words.Count, _to ?? words.Count);
            string text = _from < to ? _sentence.Translation[words[_from].Start..words[to - 1].End] : "";
            // All but the last part are complete as they are.
            return _sentence with
            {
                Translation = text, IsFinal = _sentence.IsFinal || !IsLast,
                // Without words while the speaker goes on: a draft got shorter, so the original goes on alone.
                Original = (text == "" && _sentence.IsFinal) || _sentence.Original == _sentence.Translation ? text : _sentence.Original
            };
        }
    }

    private readonly object _lock = new();
    private readonly List<Item> _earlier = [];              // above the live one, the oldest first
    private readonly List<Item> _items = [];                // the first one is live, the others wait
    private readonly HashSet<long> _leftUnfinished = [];    // gone from the screen before their final came
    private TimeSpan _counted;                              // reading time is counted up to here

    public void Push(SubtitleLine line)
    {
        lock (_lock)
        {
            var now = clock();
            if (_leftUnfinished.Contains(line.SentenceId))
            {
                if (line.IsFinal) _leftUnfinished.Remove(line.SentenceId);
                return;
            }
            var parts = _earlier.Concat(_items).Where(i => i.Line.SentenceId == line.SentenceId).ToList();
            if (parts.Count == 0) { _items.Add(new Item(line, now)); return; }
            if (parts[^1] is { IsLast: true, Line.IsFinal: true }) return;
            foreach (var item in parts) item.Update(line, now);
        }
    }

    /// <summary>The speaker of a sentence became known after its last line.</summary>
    public void SetSpeaker(long sentence, int speaker)
    {
        lock (_lock)
            foreach (var item in _earlier.Concat(_items).Where(i => i.Line.SentenceId == sentence)) item.SetSpeaker(speaker);
    }

    /// <summary>Forgets everything. Call it when a new pipeline starts: sentence ids begin again.</summary>
    public void Clear()
    {
        lock (_lock) { _earlier.Clear(); _items.Clear(); _leftUnfinished.Clear(); }
    }

    public PresenterFrame Tick()
    {
        lock (_lock)
        {
            var now = clock();
            CountReading(now);
            LookEarlier(now);
            ClearEarlier(now);
            while (_items.Count > 0)
            {
                if (HasText(_items[0])) LookLive(_items[0], now);
                if (!Advance(_items[0], now)) break;
            }

            var earlier = _earlier.Where(i => i.Lines > 0).Select(i => new EarlierSentence(i.Id, i.Text) { Speaker = i.Line.Speaker }).ToArray();
            if (_items.Count > 0 && _items[0] is var live && HasText(live) && !IsStale(live, now))
            {
                string original = live.Line.Original == live.Line.Translation ? "" : live.Line.Original;
                return new PresenterFrame(original, live.Line.Translation, true, !live.Line.IsFinal || !live.IsLast)
                    { Id = live.Id, Speaker = live.Line.Speaker, Earlier = earlier };
            }
            return earlier.Length == 0 ? PresenterFrame.Hidden : new PresenterFrame("", "", true, false) { Earlier = earlier };
        }
    }

    private bool HasText(Item item) =>
        item.Line.Translation.Length > 0 || (options.ShowOriginal && item.Line.Original.Length > 0);

    /// <summary>Hidden, because nothing was heard of it for long. New words bring it back.</summary>
    private bool IsStale(Item live, TimeSpan now) =>
        !live.Line.IsFinal && now - Latest(live.News, live.Shown ?? now) >= options.MaxWithoutNews;

    // ---------- Reading ----------

    /// <summary>The translation; the original when there is none in the end, because then it is all there is.</summary>
    private string TextOf(Item item) => item.Asleep ? ""
        : item.Line.Translation.Length > 0 || !item.Line.IsFinal || !options.ShowOriginal ? item.Line.Translation : item.Line.Original;

    private IReadOnlyList<string> LinesOf(Item item, string text)
    {
        var lines = options.Break(text, item.AllLines);
        // Finished, and it fits when the lines are filled better.
        return lines.Count > MaxLines && item.Line.IsFinal && options.Break(text, []) is { Count: <= MaxLines } better ? better : lines;
    }

    /// <summary>One pair of eyes: the oldest sentence is read to its end before the next.</summary>
    private void CountReading(TimeSpan now)
    {
        double could = (now - _counted).TotalSeconds * options.ReadingCharsPerSecond;
        _counted = now;
        foreach (var item in _earlier.Concat(_items.Take(1)))
        {
            double read = Math.Min(could, item.Text.Length - item.Read);
            (item.Read, could) = (item.Read + read, could - read);
        }
    }

    /// <summary>Takes over the new text. When some of its new words would not be among the last two lines, the rest becomes
    /// an item of its own that follows.</summary>
    private void Look(List<Item> list, Item item, TimeSpan now)
    {
        string text = TextOf(item);
        if (text == item.Text) return;
        var lines = LinesOf(item, text);
        int seen = Words(item.Text), words = 0, first = 0;      // first line with a word that nobody saw
        while (first < lines.Count && words + Words(lines[first]) <= seen) words += Words(lines[first++]);
        if (first < lines.Count - MaxLines && item.Line.Translation.Length > 0)
        {
            lines = lines.Take(first + MaxLines).ToList();
            list.Insert(list.IndexOf(item) + 1, item.Split(lines.Sum(Words), now));
            text = TextOf(item);
        }
        item.Read = Math.Max(Math.Min(item.Read, SameStart(item.Text, text)), text.Length - options.CharsOnScreen);
        (item.Text, item.AllLines, item.Changed) = (text, lines, now);
    }

    private static int Words(string text) => TextUnits.Split(text).Count;

    private void LookEarlier(TimeSpan now)
    {
        bool blocked = false;       // one that has to wait comes before the others that wait
        foreach (var item in _earlier.ToArray())
        {
            // A translation that comes late appears above the live sentence, but not at the cost of one that is still read.
            if (Waits(item) && (blocked || !MakeRoom(Math.Min(MaxLines, LinesOf(item, TextOf(item)).Count), late: now - (item.Translated ?? item.News) >= options.MaxHold)))
            {
                blocked = true;
                continue;
            }
            int count = _earlier.Count;
            Look(_earlier, item, now);
            blocked |= _earlier.Count > count;      // the rest of it comes next
        }
    }

    /// <summary>An earlier one that is not drawn yet, though it has something to show.</summary>
    private bool Waits(Item earlier) => earlier.Lines == 0 && TextOf(earlier).Length > 0;

    private void LookLive(Item live, TimeSpan now)
    {
        if (live.Shown is null) live.Shown = live.Changed = now;
        int before = live.Lines;
        Look(_items, live, now);
        // The live sentence needs another line. Rather than push the earlier ones up, let go of what has been read.
        if (before > 0 && live.Lines > before)
            while (_earlier.Count > 0 && Stood(_earlier[0], now, options.ReadingCharsPerSecond) && now - _earlier[0].MovedUp >= ShortestShow) _earlier.RemoveAt(0);
    }

    /// <summary>Characters up to the first word that differs.</summary>
    private static int SameStart(string a, string b)
    {
        int same = a.AsSpan().CommonPrefixLength(b);
        if (same == a.Length || same == b.Length) return same;
        while (same > 0 && !char.IsWhiteSpace(b[same - 1])) same--;
        return same;
    }

    private bool IsRead(Item item) => item.Line.IsFinal && !Waits(item) && item.Read >= item.Text.Length;

    /// <summary>The words as they are now were there long enough to read all of them at this speed.</summary>
    private bool Stood(Item item, TimeSpan now, double speed) => IsRead(item)
        && now - item.Changed >= TimeSpan.FromSeconds(Math.Min(options.CharsOnScreen, item.Text.Length) / speed);

    // ---------- Moving on ----------

    /// <summary>Lets go of earlier sentences whose time is over. Only the top one may go: a gap would make the others jump.</summary>
    private void ClearEarlier(TimeSpan now)
    {
        for (int i = 0; i < _earlier.Count;)
        {
            var item = _earlier[i];
            bool givenUp = !item.Line.IsFinal && now - item.MovedUp >= options.MaxFinalWait;
            if (givenUp || (item.SentenceIsFinal && TextOf(item).Length == 0) || (Stood(item, now, options.RelaxedCharsPerSecond) && now - item.MovedUp >= options.MinShow)) Drop(item);
            else if (item.Lines > 0) break;
            else i++;       // nothing to see yet, its translation is late
        }
        // A correction can need more room than there is.
        while (_earlier.Sum(i => i.Lines) > options.EarlierLines && (options.EarlierLines == 0 || _earlier.Count(i => i.Lines > 0) > 1))
            Drop(_earlier.First(i => i.Lines > 0));
    }

    /// <summary>Lets go of the oldest sentences until this many lines are free. Only when it is late also of those not read yet;
    /// otherwise false, and all stay.</summary>
    private bool MakeRoom(int lines, bool late)
    {
        int tooMany = _earlier.Sum(i => i.Lines) + lines - options.EarlierLines;
        var leaving = new List<Item>();
        foreach (var item in _earlier.Where(i => i.Lines > 0))
        {
            if (tooMany <= 0) break;
            if (!IsRead(item) && !late) return false;
            leaving.Add(item);
            tooMany -= item.Lines;
        }
        leaving.ForEach(Drop);
        return true;
    }

    private void Drop(Item item)
    {
        if (!item.Line.IsFinal) _leftUnfinished.Add(item.Line.SentenceId);
        _earlier.Remove(item);
    }

    /// <summary>Moves on to the next sentence when it is time. False when the live one stays.</summary>
    private bool Advance(Item live, TimeSpan now)
    {
        bool final = live.Line.IsFinal;
        if (live.SentenceIsFinal && !HasText(live)) { _items.RemoveAt(0); return true; }      // taken back

        int at = _items.FindIndex(1, HasText);
        var next = at < 0 ? null : _items[at];
        if (next is null && !final) return false;

        // The next one is worth it once it has as much to offer as this one: until it has a translation, this one can still be read.
        bool ready = next is not null && (next.Line.Translation.Length > 0 || (final
            ? next.Line.IsFinal || live.Line.Translation.Length == 0
            : IsStale(live, now) || now - next.Arrived >= (options.EarlierLines > 0 ? options.FinalWait : options.MaxFinalWait)));
        if (!ready)
        {
            if (!final || !_earlier.TrueForAll(IsRead)) return false;
            // Shown is null for an item that never was on screen: its time starts now.
            var since = now - Latest(live.News, live.Shown ?? now);
            var stay = Latest(options.HoldAfterSpeech, options.MinShow
                + TimeSpan.FromSeconds(Math.Min(options.CharsOnScreen, live.Text.Length) / options.ReadingCharsPerSecond));
            // Somebody is speaking and there is nothing of it to show yet: an empty screen in between would only blink.
            bool goesOn = next is null && _items.Exists(i => i != live && !i.Line.IsFinal);
            if (since < (stay < options.MaxWithoutNews && !goesOn ? stay : options.MaxWithoutNews)) return false;
            _earlier.Clear();
            _items.RemoveAt(0);
            return true;
        }

        int waiting = _items.Skip(1).Count(i => HasText(i) && i.Line.IsFinal);
        var step = Latest(ShortestShow, options.MinShow / Math.Max(2, waiting));
        if (live.Shown is { } shown && now - shown < step) return false;
        // Counted from the moment there was a translation to show, or the delay would add up when many wait.
        bool late = _items.Skip(1).Any(i => now - (i.Translated ?? i.Arrived) >= options.MaxHold);

        if (options.EarlierLines == 0)
        {
            if (live.Lines > 0 && !IsRead(live) && !late) return false;
            foreach (var item in _items.Take(at)) if (!item.Line.IsFinal) _leftUnfinished.Add(item.Line.SentenceId);
        }
        else
        {
            if (Stood(live, now, options.RelaxedCharsPerSecond) && _earlier.TrueForAll(IsRead)) _earlier.Clear();       // nothing needs to stay
            else
            {
                // The order has to stay: one that still waits for its place above goes first.
                if (!late && _earlier.Exists(Waits)) return false;
                bool stale = IsStale(live, now);
                if (!MakeRoom(stale ? 0 : live.Lines, late)) return false;
                foreach (var item in _earlier.Where(Waits).ToArray()) Drop(item);
                MoveUp(live, now);
                if (stale) (live.Asleep, live.Text, live.AllLines, live.Read) = (true, "", [], 0);
            }
            // Those between have no text yet and wait above for their translation.
            foreach (var item in _items.Take(at).Skip(1)) if (!item.Line.IsFinal) MoveUp(item, now);
        }
        _items.RemoveRange(0, at);
        return true;
    }

    private void MoveUp(Item item, TimeSpan now)
    {
        item.MovedUp = now;
        _earlier.Add(item);
    }

    private static TimeSpan Latest(TimeSpan a, TimeSpan b) => a > b ? a : b;
}
