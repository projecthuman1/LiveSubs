// The presenter as it was before earlier sentences stayed above the live one. Only for comparing in 'replay'.
using LiveSubs.Core;

sealed class OldOptions
{
    /// <summary>Without it a sentence appears only once some of its translation is there. May change while running.</summary>
    public bool ShowOriginal { get; set; } = true;

    // Tunables. The defaults follow DESIGN.md.
    public TimeSpan MinShow { get; init; } = TimeSpan.FromSeconds(1);
    public double ReadingCharsPerSecond { get; init; } = 20;
    /// <summary>Only this much of a long sentence fits on screen at once (2 lines of 42), so only this much needs reading.</summary>
    public int CharsOnScreen { get; init; } = 84;
    public TimeSpan HoldAfterSpeech { get; init; } = TimeSpan.FromSeconds(2.5);
    public TimeSpan MaxWithoutNews { get; init; } = TimeSpan.FromSeconds(7);
    /// <summary>How long the next sentence waits for the final translation of the one on screen.</summary>
    public TimeSpan MaxFinalWait { get; init; } = TimeSpan.FromSeconds(5);
}

/// <summary>What to draw. Original is empty when it is the same as Translation (no translation needed). Growing: the
/// sentence is still being spoken, so its left edge should stay in place.</summary>
sealed record OldFrame(string Original, string Translation, bool Visible, bool Growing)
{
    public static OldFrame Hidden { get; } = new("", "", false, false);
}

/// <summary>Decides which sentence is on screen now. Sentences are shown in order and none is skipped; when several wait,
/// each stays for a shorter time. Push and Tick may come from different threads. Call Tick about 10-20 times a second.</summary>
sealed class OldPresenter(OldOptions options, Func<TimeSpan> clock)
{
    private static readonly TimeSpan ShortestShow = TimeSpan.FromSeconds(0.3);

    private sealed class Item(SubtitleLine line, TimeSpan now)
    {
        public SubtitleLine Line = line;
        public TimeSpan Arrived = now, News = now;
        public TimeSpan? Shown;    // first moment on screen
        public TimeSpan? Readable; // first moment on screen with a translation, or finished without one
    }

    private readonly object _lock = new();
    private readonly List<Item> _items = [];            // the first one is on screen, the others wait
    private readonly HashSet<long> _leftUnfinished = [];  // gone from the screen before their final came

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
            var item = _items.Find(i => i.Line.SentenceId == line.SentenceId);
            if (item is null) { _items.Add(new Item(line, now)); return; }
            if (item.Line.IsFinal) return;
            if (line.IsFinal || line.Original != item.Line.Original || line.Translation != item.Line.Translation) item.News = now;
            item.Line = line;
        }
    }

    /// <summary>Forgets everything. Call it when a new pipeline starts: sentence ids begin again.</summary>
    public void Clear()
    {
        lock (_lock) { _items.Clear(); _leftUnfinished.Clear(); }
    }

    public OldFrame Tick()
    {
        lock (_lock)
        {
            var now = clock();
            while (_items.Count > 0 && MayLeave(_items[0], now))
            {
                if (!_items[0].Line.IsFinal) _leftUnfinished.Add(_items[0].Line.SentenceId);
                _items.RemoveAt(0);
            }
            if (_items.Count == 0) return OldFrame.Hidden;

            var item = _items[0];
            if (!HasText(item)) return OldFrame.Hidden;
            item.Shown ??= now;
            if (item.Line.IsFinal || item.Line.Translation.Length > 0) item.Readable ??= now;
            if (!item.Line.IsFinal && now - Latest(item.News, item.Shown.Value) >= options.MaxWithoutNews) return OldFrame.Hidden;
            string original = item.Line.Original == item.Line.Translation ? "" : item.Line.Original;
            return new OldFrame(original, item.Line.Translation, true, !item.Line.IsFinal);
        }
    }

    private bool HasText(Item item) =>
        item.Line.Translation.Length > 0 || (options.ShowOriginal && item.Line.Original.Length > 0);

    private bool MayLeave(Item item, TimeSpan now)
    {
        bool final = item.Line.IsFinal;
        if (final && !HasText(item)) return true;
        // Shown is null for an item that never was on screen: its time starts now.
        var since = now - Latest(item.News, item.Shown ?? now);

        if (!final)
        {
            // Its final translation is on the way, but while the translator is in trouble the originals must keep pace.
            if (_items.Find(i => i != item && HasText(i)) is not { } next) return false;
            // Finals come in order: with an older one still missing, waiting for this one makes no sense.
            bool longWait = _leftUnfinished.Count > 0 || now - next.Arrived >= options.MaxFinalWait || since >= options.MaxWithoutNews;
            return longWait && (since >= options.MinShow || !HasText(item));
        }

        int chars = Math.Min(options.CharsOnScreen, Math.Max(item.Line.Translation.Length, options.ShowOriginal ? item.Line.Original.Length : 0));
        var reading = TimeSpan.FromSeconds(chars / options.ReadingCharsPerSecond);
        bool read = since >= options.MinShow && now - (item.Readable ?? now) >= reading;

        // The next sentence is worth switching to once it has as much to offer as this one: until it has a translation,
        // the one here can still be read.
        int later = _items.Count(i => i != item && HasText(i)), finals = _items.Count(i => i != item && HasText(i) && i.Line.IsFinal);
        bool ready = finals > 0 || _items.Exists(i => i != item && HasText(i)
            && (item.Line.Translation.Length == 0 || i.Line.Translation.Length > 0));
        if (later > 1) return read || (ready && since >= Latest(ShortestShow, options.MinShow / Math.Max(1, finals)));
        if (ready) return read;

        var stay = Latest(options.HoldAfterSpeech, options.MinShow + reading);
        // Somebody is speaking and there is nothing of it to show yet: an empty screen in between would only blink.
        bool goesOn = later == 0 && _items.Exists(i => i != item && !i.Line.IsFinal);
        return since >= (stay < options.MaxWithoutNews && !goesOn ? stay : options.MaxWithoutNews);
    }

    private static TimeSpan Latest(TimeSpan a, TimeSpan b) => a > b ? a : b;
}
