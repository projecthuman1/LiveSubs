namespace LiveSubs.Engines.Updates;

/// <summary>A newer LiveSubs that can be downloaded.</summary>
/// <param name="Notes">What is new, as it was written on the page (Markdown).</param>
/// <param name="Sha256">Of the installer, in lower-case hex, as GitHub worked it out when the file was uploaded.</param>
public sealed record UpdateInfo(Version Version, string Notes, string FileName, long Bytes, string Sha256);

/// <summary>The message is plain English and can be shown to the user as it is.</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

public interface IUpdateSource
{
    /// <summary>The newest version there is, also when it is not newer than this one. Null when nothing was published yet.</summary>
    Task<UpdateInfo?> NewestAsync(CancellationToken ct);

    /// <summary>Gets the installer and checks that it is exactly the published one.</summary>
    /// <returns>The path of the installer.</returns>
    Task<string> DownloadAsync(UpdateInfo update, string folder, IProgress<double>? progress, CancellationToken ct);
}
