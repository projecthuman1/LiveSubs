using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using LiveSubs.Engines.Models;

namespace LiveSubs.Engines.Updates;

/// <summary>Finds and downloads new versions on the GitHub page of LiveSubs. No login, and nothing about the PC or its user is sent.</summary>
/// <param name="server">Another server on this PC, for trying updates out. Usually LIVESUBS_UPDATE_SERVER says so.</param>
public sealed partial class GitHubUpdates(string? server = null, TimeSpan? patience = null, HttpClient? http = null) : IUpdateSource
{
    public const string Repository = "projecthuman1/LiveSubs";
    private const string CannotReach = "Could not reach GitHub. Check your internet connection and try again.";
    private const string Damaged = "The download is not complete or was changed on the way. Try again.";

    private readonly string? _server = Local(server ?? Environment.GetEnvironmentVariable("LIVESUBS_UPDATE_SERVER"));

    /// <summary>How long GitHub may stay silent.</summary>
    private readonly TimeSpan _patience = patience ?? TimeSpan.FromSeconds(45);

    public async Task<UpdateInfo?> NewestAsync(CancellationToken ct)
    {
        using var answer = new MemoryStream();
        await AskAsync($"{_server ?? "https://api.github.com"}/repos/{Repository}/releases?per_page=30", (piece, token) => answer.WriteAsync(piece, token), "The GitHub page of LiveSubs was not found.", ct).ConfigureAwait(false);
        answer.Position = 0;
        try
        {
            using var releases = JsonDocument.Parse(answer);
            return releases.RootElement.EnumerateArray().Select(Read).OfType<UpdateInfo>().MaxBy(u => u.Version);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new UpdateException("GitHub gave an answer that LiveSubs does not understand. Try again later.", e);
        }
    }

    /// <summary>Null for drafts, tries, and versions without an installer that can be checked.</summary>
    private static UpdateInfo? Read(JsonElement release)
    {
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) return null;
        if (VersionTag().Match(release.GetProperty("tag_name").GetString() ?? "") is not { Success: true } tag || !Version.TryParse(tag.Groups[1].Value, out var version)) return null;
        var name = $"LiveSubs-Setup-{version}.exe";
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != name || asset.GetProperty("state").GetString() != "uploaded") continue;
            if (!asset.TryGetProperty("digest", out var digest) || Digest().Match(digest.GetString() ?? "") is not { Success: true } hash) continue;
            return new(version, release.GetProperty("body").GetString() ?? "", name, asset.GetProperty("size").GetInt64(), hash.Groups[1].Value.ToLowerInvariant());
        }
        return null;
    }

    public async Task<string> DownloadAsync(UpdateInfo update, string folder, IProgress<double>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, update.FileName);
        var part = target + ".part";
        try
        {
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            await using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                long bytes = 0;
                // Put together here and not read from the answer, so it can only ever be a file of this page.
                await AskAsync($"{_server ?? "https://github.com"}/{Repository}/releases/download/v{update.Version}/{update.FileName}", async (piece, token) =>
                {
                    if ((bytes += piece.Length) > update.Bytes) throw new UpdateException(Damaged);
                    hash.AppendData(piece.Span);
                    await file.WriteAsync(piece, token).ConfigureAwait(false);
                    progress?.Report((double)bytes / update.Bytes);
                }, "This version is not on GitHub any more.", ct).ConfigureAwait(false);
                if (bytes != update.Bytes || Convert.ToHexStringLower(hash.GetHashAndReset()) != update.Sha256) throw new UpdateException(Damaged);
            }
            File.Move(part, target, overwrite: true);
            return target;
        }
        catch (Exception e)
        {
            try { File.Delete(part); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { /* the next download writes over it */ }
            if (e is IOException { HResult: unchecked((int)0x80070070) or unchecked((int)0x80070027) })
                throw new UpdateException("There is not enough space for the update on the drive with your user folder. Free some space and try again.", e);
            if (e is UnauthorizedAccessException) throw new UpdateException("LiveSubs is not allowed to save the update in its own folder.", e);
            throw;
        }
    }

    /// <param name="take">Gets the answer piece by piece.</param>
    /// <param name="gone">What to say when there is nothing at this address.</param>
    private async Task AskAsync(string address, Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> take, string gone, CancellationToken ct)
    {
        using var silence = CancellationTokenSource.CreateLinkedTokenSource(ct);
        silence.CancelAfter(_patience);
        try
        {
            using var answer = await (http ?? ModelStore.SharedHttp).GetAsync(address, HttpCompletionOption.ResponseHeadersRead, silence.Token).ConfigureAwait(false);
            if (!answer.IsSuccessStatusCode)
            {
                throw new UpdateException(answer.StatusCode switch
                {
                    HttpStatusCode.NotFound => gone,
                    // Without a login GitHub answers 60 times an hour, counted for the whole internet connection.
                    HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests => "GitHub had too many requests from your internet connection. Try again in an hour.",
                    _ => CannotReach,
                }, new HttpRequestException($"{address} answered {(int)answer.StatusCode}"));
            }
            await using var from = await answer.Content.ReadAsStreamAsync(silence.Token).ConfigureAwait(false);
            var buffer = new byte[256 * 1024];
            while (true)
            {
                int count;
                try { count = await from.ReadAsync(buffer, silence.Token).ConfigureAwait(false); }
                // Only here an IOException is about the connection. In take it is about the file that is written.
                catch (IOException e) { throw new HttpRequestException(e.Message, e); }
                if (count == 0) return;
                silence.CancelAfter(_patience);
                await take(buffer.AsMemory(0, count), silence.Token).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or HttpRequestException)
        {
            ct.ThrowIfCancellationRequested();
            throw new UpdateException(CannotReach, e);
        }
    }

    /// <summary>Null, unless it is this PC: nobody else may stand in for GitHub.</summary>
    internal static string? Local(string? server) =>
        Uri.TryCreate(server, UriKind.Absolute, out var address) && address.IsLoopback && address.Scheme == Uri.UriSchemeHttp ? address.GetLeftPart(UriPartial.Authority) : null;

    [GeneratedRegex(@"^v(\d{1,5}\.\d{1,5}\.\d{1,5})$")] private static partial Regex VersionTag();
    [GeneratedRegex("^sha256:([0-9a-fA-F]{64})$")] private static partial Regex Digest();
}
