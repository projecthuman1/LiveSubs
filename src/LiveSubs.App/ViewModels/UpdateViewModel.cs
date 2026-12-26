using System.IO;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveSubs.App.Services;
using LiveSubs.Engines.Updates;

namespace LiveSubs.App.ViewModels;

public enum UpdateStep { Nothing, Checking, Newest, Found, Downloading, Installing }

/// <summary>Looks for a new version, downloads it and hands it over. The bar in the main window and the row in Settings both show
/// this one object. Use it on the UI thread only.</summary>
public sealed partial class UpdateViewModel : ObservableObject, IDisposable
{
    private readonly IUpdateSource _source;
    private readonly Version _current;
    private readonly string _folder;
    private CancellationTokenSource? _download;
    private bool _later;            // the bar was closed
    private bool _justUpdated;
    private bool _lookAgain;        // the download failed, perhaps because that version was taken back
    private string _problem = "";
    private int _percent;

    /// <param name="folder">Only for updates; other files in it are deleted.</param>
    public UpdateViewModel(IUpdateSource source, Version current, string folder)
    {
        (_source, _current, _folder) = (source, new(current.Major, current.Minor, current.Build), folder);
    }

    /// <summary>Asks before the installation. Set by the main window.</summary>
    public Func<UpdateInfo, bool>? Confirm { get; set; }
    /// <summary>Starts the installer and closes LiveSubs. Throws when that does not work. Set by App.</summary>
    public Action<string>? Install { get; set; }

    /// <summary>Why this copy cannot be updated, if so. Set by App.</summary>
    public string? WhyNot { get; set; }

    public UpdateStep Step { get; private set; }
    public UpdateInfo? Found { get; private set; }

    /// <summary>How it stands, in one line.</summary>
    public string Text => _problem.Length > 0 ? _problem : Step switch
    {
        UpdateStep.Checking => "Looking for a new version…",
        UpdateStep.Newest => $"You have the newest version, {_current}",
        UpdateStep.Found => $"Version {Found!.Version} is ready for you",
        UpdateStep.Downloading => $"Downloading version {Found!.Version}, {_percent} %",
        UpdateStep.Installing => $"Installing version {Found!.Version}. LiveSubs closes and comes back by itself",
        _ => $"You have version {_current}",
    };
    public string Button => Step switch
    {
        UpdateStep.Downloading => "Cancel",
        _ when _problem.Length > 0 => "Try again",
        _ when Found is not null => "Update",
        _ => "Check now",
    };
    public bool CanPress => Step is not (UpdateStep.Checking or UpdateStep.Installing);

    /// <summary>The main window says something only when there is an update, never that there is none.</summary>
    public bool HasBar => _justUpdated || Found is not null && !_later;
    public string BarText => _justUpdated ? $"LiveSubs was updated to version {_current}" : Text;
    public bool HasBarButton => !_justUpdated;
    public bool CanClose => _justUpdated || Step == UpdateStep.Found;

    /// <summary>This start comes right after an update.</summary>
    public void SayUpdated() => Set(() => _justUpdated = true);

    [RelayCommand]
    private void Close() => Set(() => { if (_justUpdated) _justUpdated = false; else _later = true; });

    /// <summary>The one button: looks, updates or cancels, whatever comes next.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task Press() => Step switch
    {
        UpdateStep.Checking or UpdateStep.Installing => Task.CompletedTask,
        UpdateStep.Downloading => Cancel(),
        _ when _lookAgain => TryAgainAsync(),
        _ when Found is not null => UpdateAsync(),
        _ => CheckAsync(),
    };

    private async Task TryAgainAsync()
    {
        await CheckAsync();
        if (Step == UpdateStep.Found && !_lookAgain) await UpdateAsync();
    }

    /// <param name="quietly">Nobody asked for it, so a failure is only written into the log.</param>
    public async Task CheckAsync(bool quietly = false)
    {
        if (!CanPress || Step == UpdateStep.Downloading) return;
        var before = Step;
        Set(() => { _problem = ""; if (!quietly) Step = UpdateStep.Checking; });
        try
        {
            // Off this thread: even to find and start a program can take a moment, and the subtitles must not wait for that.
            var newest = await Task.Run(() => { CleanUp(); return _source.NewestAsync(CancellationToken.None); });
            // A quiet look can take a while. By now somebody may have pressed the button.
            if (Step != (quietly ? before : UpdateStep.Checking)) return;
            Set(() =>
            {
                _lookAgain = false;
                if (newest?.Version != Found?.Version) _later = false;
                Found = newest is not null && newest.Version > _current ? newest : null;
                Step = Found is null ? UpdateStep.Newest : UpdateStep.Found;
                if (Found is not null) _justUpdated = false;
            });
        }
        catch (Exception e)
        {
            Log.Error("Could not look for updates", e);
            if (!quietly) Set(() => { Step = before; _problem = PlainProblem.TextOf(e); });
        }
    }

    private async Task UpdateAsync()
    {
        var update = Found!;
        if (WhyNot is not null)
        {
            Set(() => _problem = WhyNot);
            return;
        }
        if (Confirm?.Invoke(update) == false) return;
        if (Step != UpdateStep.Found || Found != update) return;     // the question lets other clicks and the daily look through
        using var stop = _download = new CancellationTokenSource();
        Set(() => { _problem = ""; _percent = 0; _later = false; Step = UpdateStep.Downloading; });
        try
        {
            var progress = new Progress<double>(p => { if (Step == UpdateStep.Downloading && (int)(p * 100) != _percent) Set(() => _percent = (int)(p * 100)); });
            var setup = await Task.Run(() => { CleanUp(); return _source.DownloadAsync(update, _folder, progress, stop.Token); });
            stop.Token.ThrowIfCancellationRequested();
            Set(() => Step = UpdateStep.Installing);
            (Install ?? throw new InvalidOperationException("Nobody installs updates."))(setup);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { Set(() => Step = UpdateStep.Found); }
        catch (Exception e)
        {
            Log.Error("Could not update", e);
            Set(() => { Step = UpdateStep.Found; _later = false; _lookAgain = true; _problem = PlainProblem.TextOf(e); });
        }
        finally { _download = null; }
    }

    private Task Cancel()
    {
        _download?.Cancel();
        return Task.CompletedTask;
    }

    /// <summary>Installers that have done their work. Right after an update the last one may still be closing; it goes the next time.</summary>
    public void CleanUp()
    {
        if (!Directory.Exists(_folder)) return;
        foreach (var file in Directory.EnumerateFiles(_folder, "LiveSubs-Setup-*"))
        {
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* next time */ }
        }
    }

    /// <summary>The notes without the signs that only make sense on a web page, and not longer than a question may be.</summary>
    public static string PlainNotes(string notes)
    {
        const int most = 700;
        var text = Links().Replace(notes.ReplaceLineEndings("\n"), "$1");
        text = Marks().Replace(text, "");
        text = Bullets().Replace(text, "• ");
        text = EmptyLines().Replace(text, "\n\n").Trim();
        if (text.Length <= most) return text;
        var end = text.LastIndexOfAny([' ', '\n'], most);
        return text[..(end > 0 ? end : most)].TrimEnd() + " …";
    }

    private void Set(Action change)
    {
        change();
        OnPropertyChanged(string.Empty);
    }

    public void Dispose() => _download?.Cancel();

    [GeneratedRegex(@"\[([^\]\n]+)\]\([^)\n]+\)")] private static partial Regex Links();
    [GeneratedRegex(@"^#{1,6} +|\*\*|`", RegexOptions.Multiline)] private static partial Regex Marks();
    [GeneratedRegex(@"^[ \t]*[-*] +", RegexOptions.Multiline)] private static partial Regex Bullets();
    [GeneratedRegex(@"\n{3,}")] private static partial Regex EmptyLines();
}
