using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using LiveSubs.App.Services;
using LiveSubs.Core;

namespace LiveSubs.App.ViewModels;

/// <summary>One download in the list.</summary>
public sealed partial class SetupFile(ModelPack pack, bool ready, bool here) : ObservableObject
{
    public ModelPack Pack => pack;
    public string Title => pack.Title;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(State))] private bool _isReady = ready;
    /// <summary>Already in the folder, for example copied there by hand, but not checked yet.</summary>
    public bool IsUnchecked => here && !IsReady;
    public string State => IsReady ? "Ready" : here ? "Already here" : Words.Size(pack.Bytes);

    /// <summary>What a screen reader says.</summary>
    public override string ToString() => $"{Title}, {State}";

    /// <summary>True when all files are there with the right size. Whether they are good only the store can tell.</summary>
    public static bool IsIn(IModelStore store, ModelPack pack) =>
        // Of an unpacked file nobody knows the right size.
        pack.Files.All(f => !f.Gunzip && new FileInfo(Path.Combine(store.FolderOf(pack), f.FileName)) is { Exists: true } i && i.Length == f.Bytes);
}

/// <summary>Finds out which files are missing and gets them.</summary>
public sealed partial class SetupViewModel(Func<CancellationToken, Task<NeededFiles>> find, Func<string, long?> freeSpace) : ObservableObject, IDisposable
{
    private CancellationTokenSource _work = new();
    private IModelStore? _store;

    [ObservableProperty] private IReadOnlyList<SetupFile> _files = [];
    /// <summary>Finding out what is needed.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanGo), nameof(GoText))] private bool _isLooking;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanGo), nameof(GoText), nameof(IsIdle))] private bool _isDownloading;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanGo), nameof(GoText))] private bool _isReady;
    [ObservableProperty] private string _problem = "";
    [ObservableProperty] private string _folder = "";
    [ObservableProperty] private string _space = "";
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _progressText = "";

    public bool IsIdle => !IsDownloading;
    public bool CanGo => !IsLooking && (IsReady || IsDownloading || Files.Count > 0 || Problem.Length > 0);
    public string GoText => IsReady ? "Start using LiveSubs"
        : IsDownloading ? "Pause"
        : Problem.Length > 0 ? "Try again"
        : IsLooking || Files.Count == 0 ? "Download"
        : ProgressText.Length > 0 ? "Go on"
        : $"Download {Words.Size(MissingBytes)}";

    private long MissingBytes => Files.Where(f => f is { IsReady: false, IsUnchecked: false }).Sum(f => f.Pack.Bytes);

    partial void OnProblemChanged(string value)
    {
        OnPropertyChanged(nameof(GoText));
        OnPropertyChanged(nameof(CanGo));
    }

    /// <summary>Call at the start and after every change of language or folder. Files that are there already are checked right
    /// away; only a download waits for the user.</summary>
    public async Task LookAsync()
    {
        var ct = Renew();
        (IsLooking, IsReady, Problem, ProgressText, Progress) = (true, false, "", "", 0);
        try { Show(await find(ct)); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception e)
        {
            if (e is not PlainProblem) Log.Error("Could not find out which files are needed", e);
            (Files, Problem) = ([], PlainProblem.TextOf(e));
        }
        IsLooking = false;
        if (Problem.Length == 0 && Files.Any(f => f.IsUnchecked)) await GetAsync([.. Files.Where(f => f.IsUnchecked)]);
    }

    private void Show(NeededFiles needed)
    {
        _store = needed.Store;
        Files = [.. needed.Packs.Select(p => new SetupFile(p, !needed.Missing.Contains(p), needed.Missing.Contains(p) && SetupFile.IsIn(needed.Store, p)))];
        IsReady = needed.Missing.Count == 0;
        Folder = needed.Store.Root;
        var free = freeSpace(needed.Store.Root);
        Space = free is { } f ? $"{Words.Size(f)} free" : "";
        if (free < MissingBytes) Problem = $"Not enough space. {Words.Size(MissingBytes)} is needed. Choose another folder or free some space.";
        OnPropertyChanged(nameof(GoText));
    }

    /// <summary>What is already there is kept, so it goes on where it stopped.</summary>
    public async Task DownloadAsync()
    {
        // After a problem with finding the files there is no list yet.
        if (_store is null || Files.Count == 0) { await LookAsync(); return; }
        await GetAsync([.. Files.Where(f => !f.IsReady)]);
    }

    private async Task GetAsync(IReadOnlyList<SetupFile> files)
    {
        var (ct, store) = (Renew(), _store!);
        (IsDownloading, Problem) = (true, "");
        // Checking reads a gigabyte or two and says nothing before a file is done.
        ProgressText = files.All(f => f.IsUnchecked) ? "Checking the files that are already here…" : ProgressText.Replace("Paused. ", "");
        var total = files.Sum(f => f.Pack.Bytes);
        var before = 0L;
        try
        {
            foreach (var file in files)
            {
                var done = before;
                var progress = new Progress<DownloadProgress>(p => { if (!ct.IsCancellationRequested && IsDownloading) ShowProgress(done + p.Done, total, p.BytesPerSecond); });
                await store.InstallAsync(file.Pack, progress, ct);
                file.IsReady = true;
                before += file.Pack.Bytes;
            }
            IsReady = Files.All(f => f.IsReady);
            (Progress, ProgressText) = IsReady ? (1, "Everything is ready.") : (0, "");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { ProgressText = "Paused. " + ProgressText.Split(',')[0]; }
        catch (Exception e)
        {
            Log.Error("Download failed", e);
            Problem = PlainProblem.TextOf(e);
        }
        IsDownloading = false;
    }

    public void Pause() => _work.Cancel();

    private void ShowProgress(long done, long total, double speed)
    {
        Progress = total == 0 ? 1 : (double)done / total;
        ProgressText = $"{Words.Size(done)} of {Words.Size(total)}"
            + (speed > 0 ? $", {Words.Size((long)speed)} per second, {Words.TimeLeft((total - done) / speed)}" : "");
    }

    private CancellationToken Renew()
    {
        _work.Cancel();
        _work = new CancellationTokenSource();
        return _work.Token;
    }

    public void Dispose() => _work.Cancel();

    /// <summary>Free bytes on the drive of a folder that may not exist yet.</summary>
    public static long? FreeSpace(string folder)
    {
        try { return Path.GetPathRoot(Path.GetFullPath(folder)) is { } root ? new DriveInfo(root).AvailableFreeSpace : null; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }
}
