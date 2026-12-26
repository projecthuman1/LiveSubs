using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("LiveSubs.Tests")]

namespace LiveSubs.Core.Pipeline;

/// <summary>Decides what to translate next and which lines to send out. No threads and no clock of its own: the pipeline
/// calls it from one thread and carries out the jobs, one at a time.</summary>
internal sealed class TranslationPlanner(PipelineOptions options, Action<SubtitleLine> emit, Action<string> problem, Action? isBack = null,
    Action<long, int>? lateSpeaker = null, Func<bool>? translatorGoesOn = null)
{
    internal const string TranslationProblem = "Translation is not working right now. The original text is still shown.";
    private const int GoodFinalsToRecover = 5;
    private const int MostWordsBehind = 3;
    private const int FarApart = 6;             // words between two drafts, usually it is two
    private const int LastHeard = 2;            // so many words at the end of the original are often heard differently a moment later

    internal sealed class Sentence(long id)
    {
        public long Id => id;
        public string Text = "";
        public TimeSpan Start, End;
        public bool Finished;
        public bool Settled;                // all words are fixed: the speaker made a pause
        public int LinesSent;
        public string Shown = "";           // draft translation on screen, last words hidden
        public string ShownFor = "";        // the original it was made from
        public string AskedText = "";       // newest text sent out as a draft, and when
        public TimeSpan? AskedAt;
        public string TranslatedText = "";  // newest text with a translation, and that whole translation
        public string Translation = "";
        public int Speaker;
    }

    internal sealed record Job(Sentence Sentence, TranslationRequest Request);

    private readonly Queue<Sentence> _finals = new();
    private readonly HashSet<long> _finished = [];
    private Sentence? _open;
    private Job? _running;
    private bool _problemRaised;
    private int _goodFinals;
    private volatile string? _trouble; // read by other threads

    /// <summary>What is wrong with the translation, or null. From the first failure until the next good final.</summary>
    public string? Trouble => _trouble;

    /// <summary>True while a finished sentence has not been sent out.</summary>
    public bool HasFinals => _finals.Count > 0;

    /// <summary>The running draft is for a sentence that has since finished with other words: nobody needs it.</summary>
    public bool RunningIsUseless => _running is { Request.IsFinal: false } job && job.Sentence.Finished
        && job.Request.Text != job.Sentence.Text;

    public void Caption(CaptionUpdate update)
    {
        if (_finished.Contains(update.SentenceId)) return;
        // A sentence that never got its final still belongs in the history.
        if (_open is not null && _open.Id != update.SentenceId) FinishOpen();

        string text = update.Text.Trim();
        if (text.Length == 0 && !update.IsFinal) return;
        var s = _open ??= new Sentence(update.SentenceId);
        bool changed = text != s.Text;
        (s.Text, s.Start, s.End, s.Settled) = (text, update.Start, update.End, update.Tail.Length == 0);
        if (update.IsFinal) Finish(s, changed);
        else if (changed) Send(s, options.SameLanguage ? text : s.Shown, isFinal: false);
        else if (s.Settled && s.TranslatedText == text) Show(s, s.Translation);
    }

    /// <summary>Somebody found out who is speaking. That never holds up a line, so it can come after the final one.</summary>
    public void Speaker(long sentence, int speaker)
    {
        var s = _open?.Id == sentence ? _open : _finals.FirstOrDefault(f => f.Id == sentence);
        if (s is null)
        {
            if (_finished.Contains(sentence)) lateSpeaker?.Invoke(sentence, speaker);
            return;
        }
        if (s.Speaker == speaker) return;
        s.Speaker = speaker;
        if (s.LinesSent > 0) Send(s, options.SameLanguage ? s.Text : s.Shown, isFinal: false);
    }

    /// <summary>No more captions will come: what is still open is finished as it stands.</summary>
    public void FinishOpen()
    {
        if (_open is not null) Finish(_open, changed: false);
    }

    private void Finish(Sentence s, bool changed)
    {
        _open = null;
        s.Finished = true;
        _finished.Add(s.Id);
        if (s.Text.Length == 0)
        {
            if (s.LinesSent == 0) return; // nothing was ever shown, so there is nothing to take back
            (s.TranslatedText, s.Translation) = ("", "");
        }

        if (options.SameLanguage) { Send(s, s.Text, isFinal: true); return; }
        if (changed && s.Text.Length > 0) Send(s, s.Shown, isFinal: false); // the original does not wait for the translation
        _finals.Enqueue(s);
    }

    /// <summary>The next job, or null when one is running or nothing is due. wakeAt: ask again then, even without news.</summary>
    public Job? Next(TimeSpan now, out TimeSpan? wakeAt)
    {
        wakeAt = null;
        if (_running is not null || options.SameLanguage) return null;
        while (_finals.TryPeek(out var s))
        {
            // The last draft may already have had exactly these words.
            if (s.Text != s.TranslatedText) return _running = JobFor(s);
            _finals.Dequeue();
            if (s.Text.Length > 0) GoodFinal();
            Send(s, s.Translation, isFinal: true);
        }

        if (_open is null || _open.Text == _open.AskedText) return null;
        if (_open.AskedAt + options.Interval is { } due && now < due) { wakeAt = due; return null; }
        _open.AskedText = _open.Text;
        _open.AskedAt = now;
        return _running = JobFor(_open);
    }

    private Job JobFor(Sentence s) =>
        new(s, new TranslationRequest(s.Text, options.KnownFrom, options.To, s.Finished)         {
            // With the verb at the end, the end of a sentence decides how its translation begins.
            Keep = translatorGoesOn?.Invoke() == true && !Languages.VerbComesLast(options.KnownFrom, s.Text) && !Languages.VerbComesLast(options.To, "")
                ? StillRight(s) : ""
        });

    /// <summary>The start of the translation on screen, as far as the original is still the same. Mostly the speaker only said more:
    /// then it is all but the last words.</summary>
    private string StillRight(Sentence s)
    {
        List<string> before = WordMatch.Words(s.ShownFor), now = WordMatch.Words(s.Text);
        int same = before.Zip(now).TakeWhile(w => WordMatch.Same(w.First, w.Second)).Count();
        if (same == 0) return "";
        var shown = TextUnits.Split(s.Shown);
        // The words of the two languages are in about the same places.
        bool cut = same == now.Count && now.Count < before.Count;
        int right = !cut && same >= before.Count - LastHeard ? shown.Count : shown.Count * same / before.Count;
        return right == 0 ? "" : TextUnits.HideLast(s.Shown[..shown[right - 1].End], s.Finished ? options.OpenAtEnd : options.OpenWords);
    }

    /// <summary>translation is null when the job failed or was given up; broken says that the user should know.</summary>
    public void Done(Job job, string? translation, bool broken)
    {
        _running = null;
        translation = translation?.Trim();
        if (broken) RaiseProblem();
        var s = job.Sentence;
        (string beforeText, string before) = (s.TranslatedText, s.Translation);
        if (translation is not null && (!s.Finished || job.Request.Text == s.Text))
            (s.TranslatedText, s.Translation) = (job.Request.Text, translation);

        if (job.Request.IsFinal)
        {
            _finals.Dequeue();
            if (translation is not null) GoodFinal();
            Send(s, s.Translation, isFinal: true); // after a failure the best draft is better than nothing
        }
        else if (translation is not null && !s.Finished)
        {
            bool whole = s.Settled && job.Request.Text == s.Text; // nothing is left that could change it
            Show(s, whole ? translation : Draft(s, beforeText, before, job.Request.Keep.Length > 0));
        }
    }

    private void Show(Sentence s, string translation)
    {
        if (translation == s.Shown) return;
        (s.Shown, s.ShownFor) = (translation, s.TranslatedText);
        Send(s, translation, isFinal: false);
    }

    /// <summary>All of its words are at the start of the text. "can" is not at the start of "can't".</summary>
    private static bool HasAllOf(string text, string shown)
    {
        List<string> words = WordMatch.Words(text), there = WordMatch.Words(shown);
        return words.Count >= there.Count && there.Zip(words).All(w => WordMatch.Same(w.First, w.Second));
    }

    private static bool Begins(string text, string start) => Plain(text).StartsWith(Plain(start), StringComparison.OrdinalIgnoreCase);
    // The translator writes the same word now with the one, now with the other.
    private static string Plain(string text) => text.Replace('’', '\'');

    /// <summary>The end of a draft often changes with the next words, German verbs above all. So a word is shown once two drafts
    /// in a row have it in the same place. The first draft of a sentence has nothing to agree with; its last words stay hidden.
    /// Some sentences are put differently in every draft: then the newest one is shown in the same way, so the text never stands
    /// still for long while the speaker goes on. The same when drafts come seldom, as on a slow PC: waiting for two would hold back
    /// most of the sentence.</summary>
    /// <param name="wentOn">The translator went on from the words on the screen. Then new ones after them need no second draft; only to
    /// change what is there, two have to agree.</param>
    private string Draft(Sentence s, string beforeText, string before, bool wentOn)
    {
        // One word less when there is nothing on screen yet: the sentence should not begin later.
        string newest = TextUnits.HideLast(s.Translation, options.HiddenWords - (s.Shown.Length == 0 ? 1 : 0));
        if (before.Length == 0 || (wentOn && HasAllOf(newest, s.Shown))) return newest;
        int agreed = 0;
        foreach (var (a, b) in TextUnits.Split(s.Translation).Zip(TextUnits.Split(before)))
        {
            if (a != b || Plain(s.Translation[agreed..a.End]) != Plain(before[agreed..a.End])) break;
            agreed = a.End;
        }
        // What is on screen stays until two drafts agree on something else, or the original is too far ahead.
        bool farApart = TextUnits.Words(s.TranslatedText) - TextUnits.Words(beforeText) >= FarApart;
        // Only a few words that agree must not take the place of a long line: it would shrink and grow again.
        if (!OnScreen(s.Translation[..agreed])) return (farApart || agreed < s.Shown.Length) && newest.Length > agreed ? newest : s.Translation[..agreed];
        bool behind = TextUnits.Words(s.TranslatedText) - TextUnits.Words(s.ShownFor) >= MostWordsBehind;
        return behind && !OnScreen(newest) ? newest : s.Shown;

        bool OnScreen(string text) => Begins(s.Shown, text);
    }

    /// <summary>Time is up: sends every waiting final with the best translation there is.</summary>
    public void GiveUp()
    {
        while (_finals.TryDequeue(out var s)) Send(s, s.Translation, isFinal: true);
    }

    private void GoodFinal()
    {
        if (++_goodFinals >= GoodFinalsToRecover) _problemRaised = false;
        if (_trouble is null) return;
        _trouble = null;
        isBack?.Invoke();
    }

    private void RaiseProblem()
    {
        _goodFinals = 0;
        _trouble = TranslationProblem;
        if (_problemRaised) return;
        _problemRaised = true;
        problem(TranslationProblem);
    }

    private void Send(Sentence s, string translation, bool isFinal) =>
        emit(new SubtitleLine(s.Id, ++s.LinesSent, s.Text, translation, isFinal, s.Start, s.End) { Speaker = s.Speaker });
}
