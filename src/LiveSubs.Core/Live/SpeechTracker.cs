namespace LiveSubs.Core.Live;

/// <summary>A stretch of speech between two silences. End is null while it goes on.</summary>
internal sealed class Utterance(TimeSpan start, TimeSpan speechStart)
{
    public TimeSpan Start { get; } = start;
    public TimeSpan SpeechStart { get; } = speechStart;
    /// <summary>Where the voice was last heard.</summary>
    public TimeSpan SpeechEnd { get; set; } = speechStart;
    public TimeSpan? End { get; set; }
}

/// <summary>Turns speech yes/no per frame into utterances, and remembers where there was speech.</summary>
internal sealed class SpeechTracker(LiveSegmenterOptions options)
{
    /// <summary>A shorter dip does not restart the count towards MinSpeech.</summary>
    static readonly TimeSpan Dip = TimeSpan.FromMilliseconds(100);

    readonly List<(TimeSpan Start, TimeSpan End)> _runs = [];
    Utterance? _open;
    TimeSpan _candidate, _voiced, _lastSpeech, _lastEnd;

    /// <summary>Oldest first; the consumer removes the ones it has finished.</summary>
    public Queue<Utterance> Utterances { get; } = new();

    public void Add(bool speech, TimeSpan start, TimeSpan end)
    {
        if (speech)
        {
            if (_runs.Count > 0 && _runs[^1].End == start) _runs[^1] = (_runs[^1].Start, end);
            else _runs.Add((start, end));

            if (_open is null)
            {
                if (_voiced == TimeSpan.Zero) _candidate = start;
                _voiced += end - start;
                if (_voiced >= options.MinSpeech)
                {
                    var from = _candidate - options.PreRoll;
                    Utterances.Enqueue(_open = new Utterance(from > _lastEnd ? from : _lastEnd, _candidate));
                }
            }
            _lastSpeech = end;
            if (_open is not null) _open.SpeechEnd = end;
        }
        else if (_open is null)
        {
            if (end - _lastSpeech > Dip) _voiced = TimeSpan.Zero;
        }
        else if (end - _lastSpeech >= options.EndSilence) EndUtterance(_lastSpeech + options.EndSilence);
    }

    public void EndUtterance(TimeSpan at)
    {
        if (_open is null) return;
        _open.End = _lastEnd = at;
        _open = null;
        _voiced = TimeSpan.Zero;
    }

    /// <summary>How much speech there was between two times.</summary>
    public TimeSpan SpeechIn(TimeSpan from, TimeSpan to)
    {
        var sum = TimeSpan.Zero;
        foreach (var (start, end) in _runs)
        {
            var part = (end < to ? end : to) - (start > from ? start : from);
            if (part > TimeSpan.Zero) sum += part;
        }
        return sum;
    }

    public void Forget(TimeSpan before)
    {
        var n = 0;
        while (n < _runs.Count && _runs[n].End <= before) n++;
        if (n > 0) _runs.RemoveRange(0, n);
    }
}
