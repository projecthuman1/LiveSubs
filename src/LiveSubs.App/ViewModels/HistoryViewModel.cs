using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using LiveSubs.App.Overlay;
using CommunityToolkit.Mvvm.ComponentModel;
using LiveSubs.Core;
using LiveSubs.Engines.Storage;

namespace LiveSubs.App.ViewModels;

/// <summary>An entry in the list of sessions. Info is null for "Now", the lines since the app was opened.</summary>
public sealed record SessionItem(string Title, string Note, SessionInfo? Info)
{
    public override string ToString() => $"{Title}. {Note}";
}

/// <summary>Everything that was said: now, in a past session, or found by searching.</summary>
public sealed partial class HistoryViewModel : ObservableObject
{
    private const int Page = 1000;
    /// <summary>More than anyone reads; keeps a search for "e" in years of history from filling the memory.</summary>
    internal const int MaxRows = 20_000;

    private readonly IHistoryStore _history;
    private readonly Func<long?> _currentSession;
    private readonly Func<SpeakerColours>? _colours;
    private SpeakerColours? _marked;    // the colours the rows have now
    private readonly SessionItem _nowItem = new("Now", "What is being said", null);
    private int _loading;

    [ObservableProperty] private IReadOnlyList<SessionItem> _sessions;
    [ObservableProperty] private SessionItem _selected;
    [ObservableProperty] private string _query = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsNow))] private IReadOnlyList<HistoryRow> _rows;
    [ObservableProperty] private string _title = "Now";
    [ObservableProperty] private string _note = "";
    [ObservableProperty] private bool _isEmpty = true;
    [ObservableProperty] private string _emptyTitle = "";
    [ObservableProperty] private string _emptyText = "";
    /// <summary>Copy all, export and delete make sense for a whole session, not for search results.</summary>
    [ObservableProperty] private bool _canUseAll;

    /// <param name="colours">The colours of the speakers on the screen; the usual ones when not given.</param>
    public HistoryViewModel(IHistoryStore history, Func<long?> currentSession, Func<SpeakerColours>? colours = null)
    {
        (_history, _currentSession, _colours) = (history, currentSession, colours);
        _marked = colours?.Invoke();
        _sessions = [_nowItem];
        _selected = _nowItem;
        _rows = Now;
        ShowNow();
    }

    public ObservableCollection<HistoryRow> Now { get; } = [];
    public bool IsNow => ReferenceEquals(Rows, Now);

    /// <summary>For what the empty "Now" page says.</summary>
    public bool IsListening { get; set { field = value; if (IsNow) UpdateNow(); } }

    /// <summary>Raised after Rows shows something else, with the line to scroll to (null = the end for Now, else the start).</summary>
    public event Action<HistoryRow?>? Shown;

    // ---------- Now ----------

    public void OnLine(SubtitleLine line)
    {
        var row = FindOpen(line.SentenceId);
        if (line.IsFinal && line.Original.Length + line.Translation.Length == 0)
        {
            if (row is not null) Now.Remove(row);   // it was not speech after all
        }
        else if (row is null) Now.Add(HistoryRow.Live(line, _colours));
        else (row.Original, row.Translation, row.Speaker) = (line.Original, line.Translation, line.Speaker);
        if (IsNow) UpdateNow();
    }

    public void OnFinished(SubtitleLine line, HistoryLine saved)
    {
        var row = FindOpen(line.SentenceId);
        if (row is null) Now.Add(row = HistoryRow.Live(line, _colours));
        row.Finish(saved);
        if (IsNow) UpdateNow();
    }

    /// <summary>It became known who said it. Always one of the newest lines.</summary>
    public void OnCorrected(HistoryLine line) => Now.LastOrDefault(r => r.Saved?.Id == line.Id)?.Finish(line);

    /// <summary>Settings were changed, perhaps the colours of the subtitles. The marks follow.</summary>
    public void OnSettings()
    {
        var colours = _colours?.Invoke();
        if (colours == _marked) return;
        _marked = colours;
        foreach (var row in Now) row.OnColoursChanged();
        if (!IsNow) foreach (var row in Rows) row.OnColoursChanged();
    }

    /// <summary>Open sentences are always among the last few.</summary>
    private HistoryRow? FindOpen(long sentence)
    {
        for (var i = Now.Count - 1; i >= 0 && i >= Now.Count - 20; i--)
            if (Now[i].IsOpen && Now[i].SentenceId == sentence) return Now[i];
        return null;
    }

    // ---------- What is shown ----------

    partial void OnSelectedChanged(SessionItem value)
    {
        OnPropertyChanged(nameof(Marked));
        _ = ShowAsync(null);
    }

    partial void OnQueryChanged(string value)
    {
        OnPropertyChanged(nameof(Marked));
        _ = ShowAsync(null, value.Trim().Length > 0 ? 250 : 0);
    }

    /// <summary>The marked entry in the list of sessions. None while searching, because a search looks everywhere; clicking one ends the search.</summary>
    public SessionItem? Marked
    {
        get => Query.Trim().Length > 0 ? null : Selected;
        set
        {
            if (value is null || value == Marked) return;   // the list control says null while its entries are replaced
            Open(value, null);
        }
    }


    /// <summary>Opens the session a search result is from, at that line.</summary>
    public void ShowInSession(HistoryRow row) => Open(Sessions.FirstOrDefault(s => s.Info?.Id == row.SessionId) ?? _nowItem, row.Saved?.Id);

    private void Open(SessionItem item, long? line)
    {
#pragma warning disable MVVMTK0034 // both change at once, and only one load is wanted
        (_query, _selected) = ("", item);
#pragma warning restore MVVMTK0034
        OnPropertyChanged(nameof(Query));
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(Marked));
        _ = ShowAsync(line);
    }

    private async Task ShowAsync(long? scrollTo, int delay = 0)
    {
        var ticket = ++_loading;   // a later call makes this one stop
        if (delay > 0) await Task.Delay(delay);
        if (ticket != _loading) return;

        var query = Query.Trim();
        var info = Selected.Info;
        if (query.Length == 0 && info is null)
        {
            ShowNow();
            Shown?.Invoke(scrollTo is null ? null : Now.FirstOrDefault(r => r.Saved?.Id == scrollTo));
            return;
        }

        var rows = new List<HistoryRow>();
        for (var skip = 0; skip < MaxRows; skip += Page)
        {
            var page = await _history.SearchAsync(query, query.Length > 0 ? null : info!.Id, skip, Page);
            if (ticket != _loading) return;
            rows.AddRange(page.Select(l => HistoryRow.Past(l, withDate: query.Length > 0, _colours)));
            if (page.Count < Page) break;
        }

        var isCut = rows.Count >= MaxRows;
        // Lines that are only here, because the history is switched off, should be found too. The newest come first.
        if (query.Length > 0)
            rows = [.. Now.Reverse().Where(r => r.Saved is { Id: < 0 } && $"{r.Original} {r.Translation}".Contains(query, StringComparison.CurrentCultureIgnoreCase))
                .Concat(rows).OrderByDescending(r => r.At)];
        Rows = rows;
        IsEmpty = rows.Count == 0;
        CanUseAll = query.Length == 0 && rows.Count > 0;
        if (query.Length > 0)
        {
            (Title, Note) = ("Search", $"{(isCut ? "The newest " : "")}{Count(rows.Count)} with “{query}”");
            (EmptyTitle, EmptyText) = ("Nothing found", "Try another word, or only the start of it.");
        }
        else
        {
            (Title, Note) = (Selected.Title, Selected.Note);
            (EmptyTitle, EmptyText) = ("Nothing here", "This session has no lines.");
        }
        Shown?.Invoke(scrollTo is null ? null : rows.FirstOrDefault(r => r.Saved?.Id == scrollTo));
    }

    private void ShowNow()
    {
        Rows = Now;
        Title = "Now";
        UpdateNow();
    }

    private void UpdateNow()
    {
        IsEmpty = Now.Count == 0;
        CanUseAll = Now.Any(r => !r.IsOpen);
        Note = Now.Count == 0 ? "" : Count(Now.Count);
        (EmptyTitle, EmptyText) = IsListening
            ? ("Listening", "As soon as someone speaks, it shows up here.")
            : ("Nothing yet", "Press Start and play a video. Everything that is said is written down here, so you can read it again later.");
    }

    // ---------- Sessions ----------

    public async Task RefreshSessionsAsync()
    {
        var current = _currentSession();
        var list = new List<SessionItem> { _nowItem };
        list.AddRange((await _history.SessionsAsync()).Where(s => s.LineCount > 0 && s.Id != current).Select(Item));
        Sessions = list;
        // The list control forgets its choice when the list is replaced.
        var keep = list.FirstOrDefault(s => s.Info?.Id == Selected.Info?.Id) ?? _nowItem;
        if (keep.Info?.Id != Selected.Info?.Id) Selected = keep;
        else
        {
#pragma warning disable MVVMTK0034 // the same session, so nothing to load again
            _selected = keep;
#pragma warning restore MVVMTK0034
            OnPropertyChanged(nameof(Selected));
            OnPropertyChanged(nameof(Marked));
        }
    }

    private static SessionItem Item(SessionInfo s) => new(
        $"{DayOf(s.Started, DateTimeOffset.Now)}, {s.Started:HH:mm}", $"{Languages.NameOf(s.From)} to {Languages.NameOf(s.To)}, {Count(s.LineCount)}", s);

    public static string DayOf(DateTimeOffset day, DateTimeOffset now) => (now.Date - day.Date).Days switch
    {
        0 => "Today",
        1 => "Yesterday",
        < 7 and > 1 => day.ToString("dddd", Words.English),
        _ => day.ToString(day.Year == now.Year ? "d MMMM" : "d MMMM yyyy", Words.English),
    };

    private static string Count(int lines) => lines == 1 ? "1 line" : lines.ToString("N0", Words.English) + " lines";

    // ---------- Copy, export, delete ----------

    /// <summary>Text for the clipboard; several lines get a time each.</summary>
    public static string TextOf(IReadOnlyList<HistoryRow> rows)
    {
        if (rows.Count == 1) return rows[0].CopyText;
        var text = new StringBuilder();
        foreach (var r in rows) text.Append(r.When.Replace("\n", ", ")).AppendLine().AppendLine(r.CopyText).AppendLine();
        return text.ToString().TrimEnd();
    }

    public async Task ExportAsync(ExportFormat format, ExportText text, string path)
    {
        if (!IsNow)
        {
            await _history.ExportAsync(Selected.Info!.Id, format, text, path);
            return;
        }
        // "Now" can hold several sessions, or lines that were never saved, so it is written from what is on the page.
        HistoryLine[] lines = [.. Now.Select(r => r.Saved).OfType<HistoryLine>()];
        var info = Sessions.FirstOrDefault(s => s.Info?.Id == lines[0].SessionId)?.Info
            ?? (await _history.SessionsAsync()).FirstOrDefault(s => s.Id == lines[0].SessionId)
            ?? new SessionInfo(0, lines[0].At, lines[^1].At, "", "", "", lines.Length);
        await Task.Run(() => File.WriteAllText(path, HistoryExport.Create(info, lines, format, text), new UTF8Encoding(format == ExportFormat.Csv)));
    }

    /// <summary>Deletes what is shown now, a past session or everything under Now.</summary>
    public async Task DeleteShownAsync()
    {
        if (Selected.Info is { } info)
        {
            await _history.DeleteSessionAsync(info.Id);
            // One from earlier today can still be under Now as well.
            for (var i = Now.Count - 1; i >= 0; i--) if (!Now[i].IsOpen && Now[i].SessionId == info.Id) Now.RemoveAt(i);
        }
        else
        {
            foreach (var id in Now.Select(r => r.SessionId).Where(id => id > 0).Distinct().ToList()) await _history.DeleteSessionAsync(id);
            for (var i = Now.Count - 1; i >= 0; i--) if (!Now[i].IsOpen) Now.RemoveAt(i);
        }
        await RefreshSessionsAsync();
        if (Selected.Info is null) await ShowAsync(null);
    }

    public async Task DeleteAllAsync()
    {
        await _history.DeleteAllAsync();
        for (var i = Now.Count - 1; i >= 0; i--) if (!Now[i].IsOpen) Now.RemoveAt(i);
        await RefreshSessionsAsync();
        await ShowAsync(null);
    }
}
