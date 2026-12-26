using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using LiveSubs.Core;
using LiveSubs.Engines.Models;
using Xunit;

namespace LiveSubs.Tests.Models;

public sealed class ModelStoreTests : IDisposable
{
    readonly ModelServer _server = new();
    readonly string _root = Path.Combine(AppContext.BaseDirectory, "store-" + Guid.NewGuid().ToString("N"));
    readonly byte[] _big = RandomNumberGenerator.GetBytes(3_000_000);
    readonly byte[] _small = RandomNumberGenerator.GetBytes(1000);

    public ModelStoreTests()
    {
        _server.Files["big.bin"] = _big;
        _server.Files["small.bin"] = _small;
    }

    public void Dispose()
    {
        _server.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    ModelStore Store(ModelStoreOptions? options = null) =>
        new(_root, (options ?? new()) with { FirstWait = TimeSpan.FromMilliseconds(5) });
    static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));
    ModelFile File_(string name, byte[] content, bool hash = true, bool gunzip = false) =>
        new(_server.Url + name, gunzip ? name[..^3] : name, content.Length, hash ? Sha(content) : null, gunzip);
    ModelPack Pack(params ModelFile[] files) => new("pack", "Test", "MIT", files);
    ModelPack Both => Pack(File_("big.bin", _big), File_("small.bin", _small));
    string PathOf(string name) => Path.Combine(_root, "pack", name);
    sealed class Reports : List<DownloadProgress>, IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress p) => Add(p);
    }

    [Fact]
    public async Task Downloads_checks_and_remembers()
    {
        var store = Store();
        var reports = new Reports();
        Assert.False(store.IsInstalled(Both));
        await store.InstallAsync(Both, reports, default);

        Assert.Equal(_big, File.ReadAllBytes(PathOf("big.bin")));
        Assert.Equal(["big.bin", "installed.json", "small.bin"], Directory.GetFiles(PathOf("")).Select(Path.GetFileName).Order());
        Assert.Equal((Both.Bytes, Both.Bytes), (reports[^1].Done, reports[^1].Total));
        Assert.Equal(reports.OrderBy(r => r.Done), reports);

        Assert.True(Store().IsInstalled(Both));     // a new start of the app
        await Store().InstallAsync(Both, null, default);
        Assert.Equal(2, _server.Requests.Count);
    }

    [Fact]
    public async Task Continues_after_lost_connections()
    {
        foreach (int n in new[] { 700_000, 800_000, 100_000 }) _server.CutAfter.Enqueue(n);
        await Store().InstallAsync(Pack(File_("big.bin", _big)), null, default);
        Assert.Equal(_big, File.ReadAllBytes(PathOf("big.bin")));
        Assert.True(_server.Requests.Count >= 4);
        Assert.All(_server.Requests.Skip(1), r => Assert.NotEqual("big.bin 0", r));
    }

    [Fact]
    public async Task Continues_after_cancel_and_restart()
    {
        _server.Hang = true;
        using var cancel = new CancellationTokenSource(1000);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Store().InstallAsync(Both, null, cancel.Token));
        long half = new FileInfo(PathOf("big.bin.part")).Length;
        Assert.InRange(half, 1, _big.Length - 1);
        Assert.False(Store().IsInstalled(Both));

        _server.Hang = false;
        await Store().InstallAsync(Both, null, default);
        Assert.Contains($"big.bin {half}", _server.Requests);
        Assert.Equal(_big, File.ReadAllBytes(PathOf("big.bin")));
    }

    [Fact]
    public async Task Starts_over_when_the_server_cannot_continue()
    {
        _server.CutAfter.Enqueue(500_000);
        _server.IgnoreRange = true;
        await Store().InstallAsync(Pack(File_("big.bin", _big)), null, default);
        Assert.Equal(_big, File.ReadAllBytes(PathOf("big.bin")));
    }

    [Fact]
    public async Task Replaces_a_wrong_half_file()
    {
        Directory.CreateDirectory(PathOf(""));
        File.WriteAllBytes(PathOf("big.bin.part"), new byte[1000]);
        await Store().InstallAsync(Pack(File_("big.bin", _big)), null, default);
        Assert.Equal(["big.bin 1000", "big.bin 0"], _server.Requests);
        Assert.Equal(_big, File.ReadAllBytes(PathOf("big.bin")));
    }

    [Fact]
    public async Task Refuses_a_damaged_file()
    {
        var file = File_("big.bin", _big) with { Sha256 = Sha(_small) };
        var e = await Assert.ThrowsAsync<ModelStoreException>(() => Store().InstallAsync(Pack(file), null, default));
        Assert.Equal("The downloaded file big.bin is damaged. Try again later.", e.Message);
        Assert.Empty(Directory.GetFiles(PathOf("")));
        Assert.Equal(2, _server.Requests.Count);
    }

    [Fact]
    public async Task Refuses_a_file_of_another_size()
    {
        var e = await Assert.ThrowsAsync<ModelStoreException>(() => Store().InstallAsync(Pack(File_("big.bin", _big) with { Bytes = 5 }), null, default));
        Assert.Contains("a different file", e.Message);
    }

    [Fact]
    public async Task Retries_a_busy_server_but_not_a_missing_file()
    {
        _server.Errors.Enqueue(HttpStatusCode.ServiceUnavailable);
        _server.Errors.Enqueue(HttpStatusCode.TooManyRequests);
        await Store().InstallAsync(Pack(File_("small.bin", _small)), null, default);
        Assert.Equal(3, _server.Requests.Count);

        var gone = Pack(File_("gone.bin", _small));
        var e = await Assert.ThrowsAsync<ModelStoreException>(() => Store().InstallAsync(gone, null, default));
        Assert.Contains("404", e.Message);
        Assert.Equal(4, _server.Requests.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Asks_for_a_new_list_when_the_server_has_other_files(bool gone)
    {
        // The first file still downloads, the second one was replaced by a new version under another name.
        var other = gone ? File_("gone.bin", _small) : File_("small.bin", _small) with { FileName = "gone.bin", Bytes = 5 };
        var old = Pack(File_("big.bin", _big, hash: false), other);
        _server.Files["new.bin"] = _small;
        var renewed = Pack(File_("new.bin", _small, hash: false));
        var store = Store(new() { Renew = (p, _) => Task.FromResult<ModelPack?>(p == old ? renewed : null) });

        await store.InstallAsync(old, null, default);
        Assert.True(store.IsInstalled(renewed));
        Assert.Equal(["installed.json", "new.bin"], Directory.GetFiles(PathOf("")).Select(Path.GetFileName).Order());

        // The same list again: say so instead of going round in circles.
        var same = Store(new() { Renew = (_, _) => Task.FromResult<ModelPack?>(Pack([.. old.Files])) });
        await Assert.ThrowsAsync<ModelStoreException>(() => same.InstallAsync(old, null, default));
    }

    [Fact]
    public async Task Gives_up_on_a_silent_server()
    {
        _server.Hang = true;
        var store = Store(new() { Stall = TimeSpan.FromMilliseconds(200), Attempts = 2 });
        _server.IgnoreRange = true;
        var e = await Assert.ThrowsAsync<ModelStoreException>(() => store.InstallAsync(Pack(File_("big.bin", _big)), null, default));
        Assert.StartsWith("The connection was lost.", e.Message);
    }

    [Fact]
    public async Task Says_when_there_is_no_internet()
    {
        var file = new ModelFile("http://127.0.0.1:1/x.bin", "x.bin", 10);
        var e = await Assert.ThrowsAsync<ModelStoreException>(() => Store(new() { Attempts = 2 }).InstallAsync(Pack(file), null, default));
        Assert.Equal("No internet connection. Check it and try again.", e.Message);
    }

    [Fact]
    public async Task Checks_free_space_first()
    {
        var file = File_("big.bin", _big) with { Bytes = 2_500_000_000 };
        var e = await Assert.ThrowsAsync<ModelStoreException>(() => Store(new() { FreeSpace = _ => 1_000_000_000 }).InstallAsync(Pack(file), null, default));
        Assert.Equal($"Not enough space on drive {Path.GetPathRoot(_root)![..2]}. 2.6 GB needed, 1.0 GB free.", e.Message);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Adopts_good_files_and_replaces_bad_ones()
    {
        Directory.CreateDirectory(PathOf(""));
        File.WriteAllBytes(PathOf("big.bin"), _big);
        File.WriteAllBytes(PathOf("small.bin"), new byte[1000]);
        Assert.False(Store().IsInstalled(Both));
        await Store().InstallAsync(Both, null, default);
        Assert.Equal(["small.bin 0"], _server.Requests);
        Assert.Equal(_small, File.ReadAllBytes(PathOf("small.bin")));

        File.WriteAllBytes(PathOf("small.bin"), new byte[10]);      // cut off later
        Assert.False(Store().IsInstalled(Both));
    }

    [Fact]
    public async Task Unpacks_gz_files_and_notices_damage()
    {
        using var zipped = new MemoryStream();
        using (var gz = new GZipStream(zipped, CompressionLevel.Fastest, true)) gz.Write(_big);
        byte[] good = zipped.ToArray(), bad = zipped.ToArray();
        bad[bad.Length / 2] ^= 0xff;
        _server.Files["model.bin.gz"] = bad;
        var pack = Pack(File_("model.bin.gz", good, hash: false, gunzip: true));
        await Assert.ThrowsAsync<ModelStoreException>(() => Store().InstallAsync(pack, null, default));
        Assert.Empty(Directory.GetFiles(PathOf("")));

        _server.Files["model.bin.gz"] = good;
        await Store().InstallAsync(pack, null, default);
        Assert.Equal(_big, File.ReadAllBytes(PathOf("model.bin")));
        Assert.Equal(["installed.json", "model.bin"], Directory.GetFiles(PathOf("")).Select(Path.GetFileName).Order());
        Assert.True(Store().IsInstalled(pack));
    }

    [Fact]
    public async Task Two_callers_download_once_and_delete_keeps_other_files()
    {
        var store = Store();
        await Task.WhenAll(store.InstallAsync(Both, null, default), store.InstallAsync(Both, null, default));
        Assert.Equal(2, _server.Requests.Count);

        using (File.OpenRead(PathOf("small.bin")))
            Assert.Contains("in use", Assert.Throws<ModelStoreException>(() => store.Delete(Both)).Message);
        Assert.False(store.IsInstalled(Both));

        File.WriteAllText(PathOf("mine.txt"), "keep");
        store.Delete(Both);
        Assert.Equal(["mine.txt"], Directory.GetFiles(PathOf("")).Select(Path.GetFileName));
        File.Delete(PathOf("mine.txt"));
        store.Delete(Both);
        Assert.False(Directory.Exists(PathOf("")));
        store.Delete(Both);
    }
}
