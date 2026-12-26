using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using LiveSubs.Core;

namespace LiveSubs.Engines.Models;

public sealed record ModelStoreOptions
{
    public HttpClient? Http { get; init; }
    /// <summary>Free bytes on the drive of a folder, null when unknown.</summary>
    public Func<string, long?> FreeSpace { get; init; } = DriveSpace;
    /// <summary>Tries without any new byte before giving up. The wait doubles each time.</summary>
    public int Attempts { get; init; } = 5;
    public TimeSpan FirstWait { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>A connection that sends nothing for this long counts as broken.</summary>
    public TimeSpan Stall { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Asked for a new list of files when the server does not have the ones in the pack any more. Null when there is none.</summary>
    public Func<ModelPack, CancellationToken, Task<ModelPack?>>? Renew { get; init; }

    static long? DriveSpace(string folder)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>Downloads models into root\pack id. A half file is name.part and is continued later. When a file is checked it is
/// noted in installed.json, so later starts need no hashing.</summary>
public sealed class ModelStore(string root, ModelStoreOptions? options = null) : IModelStore
{
    const string MarkerName = "installed.json";
    const long SpareBytes = 100_000_000;

    internal static readonly HttpClient SharedHttp = CreateHttp();

    readonly ModelStoreOptions _options = options ?? new();
    readonly HttpClient _http = options?.Http ?? SharedHttp;
    readonly ConcurrentDictionary<string, SemaphoreSlim> _busy = new();

    sealed record Checked(string Version, long Length);

    /// <summary>Worth trying again. The message is for the user in case trying again does not help.</summary>
    sealed class TransferException(string message, Exception? inner = null) : Exception(message, inner);

    static HttpClient CreateHttp()
    {
        // No automatic unpacking: sizes and hashes are of the bytes as sent.
        var http = new HttpClient(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(15), AutomaticDecompression = DecompressionMethods.None })
        { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LiveSubs");
        return http;
    }

    public string Root { get; } = root;
    public string FolderOf(ModelPack pack) => Path.Combine(Root, pack.Id);

    public bool IsInstalled(ModelPack pack)
    {
        string folder = FolderOf(pack);
        var marker = ReadMarker(folder);
        return pack.Files.All(f => IsChecked(marker, folder, f));
    }

    public async Task InstallAsync(ModelPack pack, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var busy = _busy.GetOrAdd(pack.Id, _ => new SemaphoreSlim(1, 1));
        await busy.WaitAsync(ct).ConfigureAwait(false);
        // Hashing and unpacking are blocking work, so stay away from the caller's (window) thread.
        try
        {
            try { await Task.Run(() => InstallCoreAsync(pack, progress, ct), ct).ConfigureAwait(false); }
            catch (ModelStoreException e) when (e.FilesChanged && _options.Renew is not null)
            {
                if (await _options.Renew(pack, ct).ConfigureAwait(false) is not { } renewed || renewed.Files.SequenceEqual(pack.Files)) throw;
                DeleteFiles(pack);      // files of two versions do not work together
                await Task.Run(() => InstallCoreAsync(renewed, progress, ct), ct).ConfigureAwait(false);
            }
        }
        catch (TransferException e) { throw new ModelStoreException(e.Message, e); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw Explain(e, FolderOf(pack)); }
        finally { busy.Release(); }
    }

    async Task InstallCoreAsync(ModelPack pack, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        string folder = FolderOf(pack);
        Directory.CreateDirectory(folder);
        var marker = ReadMarker(folder);
        var missing = new List<ModelFile>();
        foreach (var file in pack.Files)
        {
            if (IsChecked(marker, folder, file)) continue;
            if (await IsGoodAsync(Path.Combine(folder, file.FileName), file, ct).ConfigureAwait(false)) Note(marker, folder, file);
            else missing.Add(file);
        }

        CheckSpace(folder, missing);
        var meter = new Meter(pack, pack.Bytes - missing.Sum(f => f.Bytes), progress);
        foreach (var file in missing)
        {
            await DownloadAsync(folder, file, meter, ct).ConfigureAwait(false);
            Note(marker, folder, file);
            meter.FileDone(file.Bytes);
        }
        meter.Report();
    }

    public void Delete(ModelPack pack)
    {
        var busy = _busy.GetOrAdd(pack.Id, _ => new SemaphoreSlim(1, 1));
        if (!busy.Wait(0)) throw new ModelStoreException("This is still downloading. Stop the download first.");
        try { DeleteFiles(pack); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ModelStoreException("Can't delete the files because they are in use. Stop the subtitles and try again.", e);
        }
        finally { busy.Release(); }
    }

    void DeleteFiles(ModelPack pack)
    {
        string folder = FolderOf(pack);
        if (!Directory.Exists(folder)) return;
        // The marker goes first: if a file is in use and stays, the pack still counts as not installed.
        File.Delete(Path.Combine(folder, MarkerName));
        foreach (var file in pack.Files)
            foreach (string name in new[] { file.FileName, file.FileName + ".part", file.FileName + ".unpacked" })
                File.Delete(Path.Combine(folder, name));
        if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }

    // ---------- Marker ----------

    static Dictionary<string, Checked> ReadMarker(string folder)
    {
        string file = Path.Combine(folder, MarkerName);
        try { return File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, Checked>>(File.ReadAllText(file)) ?? [] : []; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return []; }
    }

    static bool IsChecked(Dictionary<string, Checked> marker, string folder, ModelFile file)
    {
        var info = new FileInfo(Path.Combine(folder, file.FileName));
        return marker.TryGetValue(file.FileName, out var c) && c.Version == VersionOf(file) && info.Exists && info.Length == c.Length;
    }

    static void Note(Dictionary<string, Checked> marker, string folder, ModelFile file)
    {
        marker[file.FileName] = new Checked(VersionOf(file), new FileInfo(Path.Combine(folder, file.FileName)).Length);
        AtomicFile.Write(Path.Combine(folder, MarkerName), JsonSerializer.Serialize(marker));
    }

    static string VersionOf(ModelFile file) => file.Sha256 ?? file.Url;

    // ---------- Checks ----------

    /// <summary>For a file that is there already. An unpacked file can't be checked, because size and hash are of the packed one.</summary>
    static async Task<bool> IsGoodAsync(string path, ModelFile file, CancellationToken ct) =>
        !file.Gunzip && File.Exists(path) && await MatchesAsync(path, file, ct).ConfigureAwait(false);

    static async Task<bool> MatchesAsync(string path, ModelFile file, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan | FileOptions.Asynchronous);
        if (stream.Length != file.Bytes) return false;
        if (file.Sha256 is null) return true;
        byte[] hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash) == file.Sha256.ToLowerInvariant();
    }

    void CheckSpace(string folder, List<ModelFile> missing)
    {
        if (missing.Count == 0) return;
        // Unpacked model files are 1.4 to 2 times as big as the packed ones.
        long need = missing.Sum(f => f.Bytes - Math.Min(f.Bytes, LengthOf(PartOf(folder, f))) + (f.Gunzip ? 2 * f.Bytes : 0));
        if (_options.FreeSpace(folder) is { } free && free < need + SpareBytes)
            throw NoSpace(folder, $" {Size(need + SpareBytes)} needed, {Size(free)} free.");
    }

    static ModelStoreException NoSpace(string folder, string detail, Exception? inner = null) =>
        new($"Not enough space on drive {Path.GetPathRoot(Path.GetFullPath(folder))?.TrimEnd('\\')}.{detail}", inner);

    static string Size(long bytes) => bytes >= 1_000_000_000
        ? FormattableString.Invariant($"{bytes / 1e9:0.0} GB")
        : FormattableString.Invariant($"{Math.Ceiling(bytes / 1e6):0} MB");

    static ModelStoreException Explain(Exception e, string folder)
    {
        const int diskFull = unchecked((int)0x80070070), handleDiskFull = unchecked((int)0x80070027);
        return e.HResult is diskFull or handleDiskFull
            ? NoSpace(folder, "", e)
            : new ModelStoreException($"Can't save to {folder}. Another program may be using it, or the folder is protected.", e);
    }

    // ---------- Download ----------

    static string PartOf(string folder, ModelFile file) => Path.Combine(folder, file.FileName + ".part");
    static long LengthOf(string path) => new FileInfo(path) is { Exists: true } f ? f.Length : 0;

    async Task DownloadAsync(string folder, ModelFile file, Meter meter, CancellationToken ct)
    {
        string part = PartOf(folder, file);
        int failures = 0;
        bool wasDamaged = false;
        while (true)
        {
            long before = LengthOf(part);
            try
            {
                await FetchAsync(file, part, meter, ct).ConfigureAwait(false);
            }
            catch (TransferException)
            {
                failures = LengthOf(part) > before ? 1 : failures + 1;
                if (failures >= _options.Attempts) throw;
                await Task.Delay(_options.FirstWait * Math.Pow(2, failures - 1), ct).ConfigureAwait(false);
                continue;
            }
            if (await FinishAsync(part, Path.Combine(folder, file.FileName), file, ct).ConfigureAwait(false)) return;
            // Perhaps an old .part of another version: start over once.
            File.Delete(part);
            if (wasDamaged) throw new ModelStoreException($"The downloaded file {file.FileName} is damaged. Try again later.");
            wasDamaged = true;
        }
    }

    async Task FetchAsync(ModelFile file, string part, Meter meter, CancellationToken ct)
    {
        await using var output = new FileStream(part, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read, 1 << 17, FileOptions.Asynchronous);
        if (output.Length > file.Bytes) output.SetLength(0);
        long have = output.Length;
        meter.Set(have, received: 0);
        if (have == file.Bytes) return;

        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, file.Url);
        if (have > 0) request.Headers.Range = new RangeHeaderValue(have, null);
        using var response = await OnlineAsync(() => _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token), stall, ct).ConfigureAwait(false);

        long? total;
        switch (response.StatusCode)
        {
            case HttpStatusCode.PartialContent when response.Content.Headers.ContentRange?.From == have:
                total = response.Content.Headers.ContentRange.Length;
                break;
            case HttpStatusCode.OK:         // the server does not continue files: from the start
                have = 0;
                total = response.Content.Headers.ContentLength;
                break;
            case HttpStatusCode.PartialContent or HttpStatusCode.RequestedRangeNotSatisfiable:
                output.SetLength(0);
                throw new TransferException("The download server gave a wrong answer. Try again later.");
            case HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError:
                throw new TransferException("The download server is busy. Try again later.");
            default:
                throw new ModelStoreException($"The download server does not have {file.FileName} any more ({(int)response.StatusCode}). Look for a newer LiveSubs.") { FilesChanged = true };
        }
        if (total is { } t && t != file.Bytes)
            throw new ModelStoreException("The download server sent a different file. Check that your internet works, or look for a newer LiveSubs.") { FilesChanged = true };

        output.SetLength(have);
        output.Position = have;
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[1 << 17];
        while (have < file.Bytes)
        {
            int n = await OnlineAsync(() => input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, file.Bytes - have)), stall.Token).AsTask(), stall, ct).ConfigureAwait(false);
            if (n == 0) throw new TransferException("The download stopped early. Try again, it continues where it stopped.");
            await output.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
            have += n;
            meter.Set(have, n);
        }
    }

    /// <summary>Runs one network step with the stall limit and tells network trouble apart from disk trouble.</summary>
    async Task<T> OnlineAsync<T>(Func<Task<T>> step, CancellationTokenSource stall, CancellationToken ct)
    {
        const string lost = "The connection was lost. Try again, it continues where it stopped.";
        stall.CancelAfter(_options.Stall);
        try { return await step().ConfigureAwait(false); }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested) { throw new TransferException(lost, e); }
        catch (HttpRequestException e) when (e.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError)
        {
            throw new TransferException("No internet connection. Check it and try again.", e);
        }
        catch (Exception e) when (e is HttpRequestException or IOException) { throw new TransferException(lost, e); }
        finally { if (!stall.IsCancellationRequested) stall.CancelAfter(Timeout.InfiniteTimeSpan); }
    }

    /// <summary>Checks the complete .part and gives it its real name. False when it is damaged.</summary>
    static async Task<bool> FinishAsync(string part, string final, ModelFile file, CancellationToken ct)
    {
        if (!await MatchesAsync(part, file, ct).ConfigureAwait(false)) return false;
        if (!file.Gunzip)
        {
            File.Move(part, final, overwrite: true);
            return true;
        }
        string unpacked = final + ".unpacked";
        try
        {
            await using var input = new GZipStream(File.OpenRead(part), CompressionMode.Decompress);
            await using var output = File.Create(unpacked);
            await input.CopyToAsync(output, ct).ConfigureAwait(false);     // also checks the CRC inside the .gz
        }
        catch (InvalidDataException) { File.Delete(unpacked); return false; }
        File.Move(unpacked, final, overwrite: true);
        File.Delete(part);
        return true;
    }

    /// <summary>Adds up progress over all files and reports it a few times per second.</summary>
    sealed class Meter(ModelPack pack, long done, IProgress<DownloadProgress>? progress)
    {
        readonly Stopwatch _sinceReport = Stopwatch.StartNew();
        long _current, _received;
        double _speed;

        public void Set(long current, int received)
        {
            _current = current;
            _received += received;
            double seconds = _sinceReport.Elapsed.TotalSeconds;
            if (received > 0 && seconds < 0.25) return;
            if (received > 0)
            {
                double now = _received / seconds;
                _speed = _speed == 0 ? now : 0.8 * _speed + 0.2 * now;
            }
            _received = 0;
            _sinceReport.Restart();
            Report();
        }

        public void FileDone(long bytes) { done += bytes; _current = 0; }

        public void Report() => progress?.Report(new DownloadProgress(pack.Id, done + _current, pack.Bytes, _speed));
    }
}
