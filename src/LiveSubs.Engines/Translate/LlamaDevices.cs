using System.Diagnostics;
using System.Text.RegularExpressions;

namespace LiveSubs.Engines.Translate;

internal sealed record LlamaDevice(string Id, string Name, int TotalMiB, int FreeMiB)
{
    /// <summary>Drawn by the processor, or a translation layer that is far slower than the card's own driver.</summary>
    public bool IsSoftware => LlamaDevices.Software.IsMatch(Name);

    /// <summary>Part of the processor: shares its memory, so its "free" number says little about speed.</summary>
    public bool IsBuiltIn => LlamaDevices.BuiltIn.IsMatch(Name);
}

/// <summary>Finds graphics cards by asking llama-server itself, so we see exactly what it can use.</summary>
internal static partial class LlamaDevices
{
    public const string ServerExe = "llama-server.exe";

    // Model about 1.35 GB, plus working memory, plus room for the video that is playing.
    public const int NeededMiB = 2500;

    [GeneratedRegex(@"llvmpipe|lavapipe|swiftshader|basic render|direct3d12|\bcpu\b", RegexOptions.IgnoreCase)]
    internal static partial Regex Software { get; }

    [GeneratedRegex(@"\bUHD\b|\bIris\b|\bHD Graphics\b|Arc(\(TM\))? (Pro )?(\d{3}[TV]\b|Graphics)|Intel(\(R\))? Graphics|Radeon(\(TM\))? ((RX )?Vega \d+ |\d+M )?Graphics|Radeon(\(TM\))? \d{3}M\b", RegexOptions.IgnoreCase)]
    internal static partial Regex BuiltIn { get; }

    // "  Vulkan0: NVIDIA GeForce RTX 4060 (8188 MiB, 7600 MiB free)"
    [GeneratedRegex(@"^\s*(?<id>\w+): (?<name>.+) \((?<total>\d+) MiB, (?<free>\d+) MiB free\)", RegexOptions.Multiline)]
    private static partial Regex DeviceLine { get; }

    public static IReadOnlyList<LlamaDevice> Parse(string output) =>
        [.. DeviceLine.Matches(output).Select(m => new LlamaDevice(m.Groups["id"].Value, m.Groups["name"].Value.Trim(),
            int.Parse(m.Groups["total"].Value), int.Parse(m.Groups["free"].Value)))];

    /// <summary>One device only: spreading a small model over two cards makes it slower.</summary>
    public static LlamaDevice? Best(IEnumerable<LlamaDevice> devices, int neededMiB) => devices
        .Where(d => !d.IsSoftware && d.FreeMiB >= neededMiB)
        .OrderBy(d => d.IsBuiltIn).ThenByDescending(d => d.FreeMiB)
        .FirstOrDefault();

    /// <summary>The card to start on: the one the check for a usable card would pick, or else whatever there is.</summary>
    public static LlamaDevice? ForStart(IReadOnlyList<LlamaDevice> devices) => Best(devices, NeededMiB) ?? Best(devices, 0);

    public static async Task<IReadOnlyList<LlamaDevice>> ListAsync(string llamaFolder, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(llamaFolder, ServerExe), "--list-devices")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        try
        {
            // Both must be read, or a full pipe would block the program.
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            return Parse(await output.ConfigureAwait(false) + "\n" + await errors.ConfigureAwait(false));
        }
        finally
        {
            try { process.Kill(); } catch (InvalidOperationException) { } // already gone: the normal case
        }
    }
}
