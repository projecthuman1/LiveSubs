using LiveSubs.Engines.Translate;
using Xunit;

namespace LiveSubs.Tests.Translate;

/// <summary>Where the real programs and models are on a development PC. Tests that need them are skipped elsewhere.</summary>
internal static class RealFiles
{
    public static readonly string Llama = Path.Combine(TestFiles.Native, "llama");
    public static readonly string Gguf = Path.Combine(TestFiles.Models, "hy-mt3", "Hy-MT3-1.8B-Q4_K_M.gguf");
    /// <summary>As the app downloads it, or a folder made by hand.</summary>
    public static readonly string Bergamot = new[] { "mozilla-de-en", "bergamot-deen" }.Select(f => Path.Combine(TestFiles.Models, f))
        .FirstOrDefault(Directory.Exists) ?? "";

    public static readonly bool HasLlama = File.Exists(Gguf) && LlamaTranslator.HasUsableGpu(Llama);
    public static readonly bool HasBergamot = Directory.Exists(Bergamot);
}

public sealed class LlamaFactAttribute : FactAttribute
{
    public LlamaFactAttribute() { if (!RealFiles.HasLlama) Skip = "Needs a graphics card, llama-server and the Hy-MT3 model."; }
}

public sealed class BergamotFactAttribute : FactAttribute
{
    public BergamotFactAttribute() { if (!RealFiles.HasBergamot) Skip = "Needs the Mozilla de-en model."; }
}
