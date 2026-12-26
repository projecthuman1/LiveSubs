using System.Net;
using System.Security.Cryptography;
using System.Text;
using LiveSubs.Engines.Updates;
using LiveSubs.Tests.Models;
using LiveSubs.Tests.Storage;
using Xunit;

namespace LiveSubs.Tests.Updates;

public class GitHubUpdatesTests : TempFolder
{
    private const string List = "repos/projecthuman1/LiveSubs/releases", File4 = "projecthuman1/LiveSubs/releases/download/v0.4.0/LiveSubs-Setup-0.4.0.exe";
    private static readonly byte[] Setup = [.. Enumerable.Range(0, 700_000).Select(i => (byte)(i * 7))];
    private static readonly string Hash = Convert.ToHexStringLower(SHA256.HashData(Setup));
    private static UpdateInfo Update => new(new(0, 4, 0), "", "LiveSubs-Setup-0.4.0.exe", Setup.Length, Hash);

    private readonly ModelServer _server = new();
    private readonly GitHubUpdates _updates;

    public GitHubUpdatesTests() => _updates = new(_server.Url, TimeSpan.FromSeconds(30));

    public override void Dispose()
    {
        _server.Dispose();
        base.Dispose();
    }

    private static string Release(string tag, string? digest = null, bool draft = false, bool prerelease = false, string? file = null, string state = "uploaded", string body = "\"new\"") =>
        $$"""{"tag_name":"{{tag}}","draft":{{(draft ? "true" : "false")}},"prerelease":{{(prerelease ? "true" : "false")}},"body":{{body}},"assets":[{"id":1,"name":"notes.txt","state":"uploaded","size":3,"digest":null},{"id":42,"name":"{{file ?? $"LiveSubs-Setup-{tag.TrimStart('v')}.exe"}}","state":"{{state}}","size":{{Setup.Length}},"digest":"{{digest ?? "sha256:" + Hash}}"}]}""";

    private Task<UpdateInfo?> NewestOf(string json)
    {
        _server.Files[List] = Encoding.UTF8.GetBytes(json);
        return _updates.NewestAsync(default);
    }

    private Task<string> DownloadOf(byte[] file, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        _server.Files[File4] = file;
        return _updates.DownloadAsync(Update, Folder, progress, ct);
    }

    [Fact]
    public async Task The_highest_version_counts_not_the_order_on_the_page() =>
        Assert.Equal(new UpdateInfo(new(0, 10, 0), "new", "LiveSubs-Setup-0.10.0.exe", Setup.Length, Hash),
            await NewestOf($"[{Release("v0.9.0")},{Release("v0.10.0", "sha256:" + Hash.ToUpperInvariant())},{Release("v0.2.1")}]"));

    [Fact]
    public async Task What_is_not_ready_or_cannot_be_checked_is_left_out()
    {
        string[] releases = [Release("v0.9.0", draft: true), Release("v0.8.0", prerelease: true), Release("v0.7.0", digest: ""), Release("v0.6.0", digest: "sha256:12"),
            Release("v0.5.0", file: "LiveSubs-Setup-0.4.0.exe"), Release("v0.4.0", state: "starter"), Release("nightly"), Release("v0.3.0-beta"), Release("v0.2.0", body: "null")];
        var newest = await NewestOf($"[{string.Join(',', releases)}]");
        Assert.Equal((new Version(0, 2, 0), ""), (newest!.Version, newest.Notes));
        Assert.Null(await NewestOf("[]"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "too many requests")]
    [InlineData(HttpStatusCode.TooManyRequests, "too many requests")]
    [InlineData(HttpStatusCode.BadGateway, "Could not reach")]
    [InlineData(HttpStatusCode.NotFound, "was not found")]
    public async Task Problems_are_told_in_plain_words(HttpStatusCode code, string words)
    {
        _server.Errors.Enqueue(code);
        Assert.Contains(words, (await Assert.ThrowsAsync<UpdateException>(() => NewestOf("[]"))).Message);
    }

    [Theory]
    [InlineData("{\"message\":\"x\"}")]
    [InlineData("<html>Please log in to this network</html>")]
    [InlineData("[{\"tag_name\":\"v1.0.0\"}]")]
    public async Task A_strange_answer_is_no_crash(string answer) =>
        Assert.Contains("does not understand", (await Assert.ThrowsAsync<UpdateException>(() => NewestOf(answer))).Message);

    [Fact]
    public async Task No_server_is_a_connection_problem()
    {
        _server.Dispose();
        Assert.Contains("internet connection", (await Assert.ThrowsAsync<UpdateException>(() => _updates.NewestAsync(default))).Message);
    }

    [Fact]
    public async Task A_download_arrives_whole_and_with_its_progress()
    {
        var told = new List<double>();
        var path = await DownloadOf(Setup, new Direct(told.Add));
        Assert.Equal(At("LiveSubs-Setup-0.4.0.exe"), path);
        Assert.Equal(Setup, File.ReadAllBytes(path));
        Assert.Equal(1, told[^1]);
        Assert.Equal(told.Order(), told);
        Assert.Single(Directory.GetFiles(Folder));
    }

    [Fact]
    public async Task A_wrong_file_is_never_kept()
    {
        byte[] changed = [.. Setup];
        changed[500_000]++;
        foreach (var file in new[] { changed, Setup[..^1], [.. Setup, 1], [] })
        {
            Assert.Contains("not complete or was changed", (await Assert.ThrowsAsync<UpdateException>(() => DownloadOf(file))).Message);
            Assert.Empty(Directory.GetFiles(Folder));
        }
    }

    [Fact]
    public async Task A_version_that_was_taken_back_is_told()
    {
        Assert.Contains("not on GitHub any more", (await Assert.ThrowsAsync<UpdateException>(() => _updates.DownloadAsync(Update, Folder, null, default))).Message);
        Assert.Empty(Directory.GetFiles(Folder));
    }

    [Fact]
    public async Task A_broken_connection_is_told_and_leaves_nothing()
    {
        _server.CutAfter.Enqueue(300_000);
        Assert.Contains("internet connection", (await Assert.ThrowsAsync<UpdateException>(() => DownloadOf(Setup))).Message);
        Assert.Empty(Directory.GetFiles(Folder));
        await DownloadOf(Setup);
    }

    /// <summary>Over https a connection that ends in the middle gives a plain IOException, like a full disk does.</summary>
    [Fact]
    public async Task A_connection_that_ends_in_the_middle_is_told_too()
    {
        var updates = new GitHubUpdates(http: new(new EndsInTheMiddle()));
        Assert.Contains("internet connection", (await Assert.ThrowsAsync<UpdateException>(() => updates.NewestAsync(default))).Message);
        Assert.Contains("internet connection", (await Assert.ThrowsAsync<UpdateException>(() => updates.DownloadAsync(Update, Folder, null, default))).Message);
        Assert.Empty(Directory.GetFiles(Folder));
    }

    [Fact]
    public async Task Silence_is_a_problem_but_slow_is_not()
    {
        var updates = new GitHubUpdates(_server.Url, TimeSpan.FromSeconds(2));
        _server.Files[File4] = Setup;
        _server.Pause = TimeSpan.FromMilliseconds(300);     // 3 s in all, but never silent for long
        await updates.DownloadAsync(Update, Folder, null, default);
        (_server.Pause, _server.Hang) = (default, true);
        Assert.Contains("internet connection", (await Assert.ThrowsAsync<UpdateException>(() => updates.DownloadAsync(Update, Folder, null, default))).Message);
    }

    [Fact]
    public async Task Stopping_is_not_a_problem_and_leaves_nothing()
    {
        using var stop = new CancellationTokenSource();
        _server.Hang = true;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DownloadOf(Setup, new Direct(_ => stop.Cancel()), stop.Token));
        Assert.Empty(Directory.GetFiles(Folder));
    }

    [Theory]
    [InlineData(unchecked((int)0x80070070), "not enough space")]
    [InlineData(0, "not allowed to save")]
    public async Task A_download_that_cannot_be_saved_says_what_to_do(int code, string words)
    {
        // The progress is told from inside the download, so this fails in the same place as writing does.
        var full = new Direct(_ => throw (code == 0 ? new UnauthorizedAccessException() : new IOException("full", code)));
        Assert.Contains(words, (await Assert.ThrowsAsync<UpdateException>(() => DownloadOf(Setup, full))).Message);
        Assert.Empty(Directory.GetFiles(Folder));
    }

    /// <summary>It would get the version list from anywhere otherwise. Nothing is sent here: these names lead nowhere.</summary>
    [Theory]
    [InlineData("http://updates.invalid/")]
    [InlineData("https://127.0.0.1.updates.invalid/")]
    [InlineData("file:///C:/updates")]
    [InlineData("nonsense")]
    public void Only_this_PC_may_stand_in_for_GitHub(string server) => Assert.Null(GitHubUpdates.Local(server));

    [Fact]
    public void This_PC_may() => Assert.Equal("http://127.0.0.1:5005", GitHubUpdates.Local("http://127.0.0.1:5005/x"));

    private sealed class EndsInTheMiddle : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage { Content = new StreamContent(new Broken()) });

        private sealed class Broken : MemoryStream
        {
            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => throw new IOException("Received an unexpected EOF.");
        }
    }

    private sealed class Direct(Action<double> tell) : IProgress<double> { public void Report(double value) => tell(value); }
}
