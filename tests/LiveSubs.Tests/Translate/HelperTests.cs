using LiveSubs.Core;
using LiveSubs.Engines.Translate;
using Xunit;

namespace LiveSubs.Tests.Translate;

public class HelperTests
{
    [Fact]
    public void Devices_are_read_from_the_programs_output()
    {
        var devices = LlamaDevices.Parse("Available devices:\r\n  Vulkan0: NVIDIA GeForce RTX 4060 (8188 MiB, 7600 MiB free)\r\n"
            + "  Vulkan1: Intel(R) UHD Graphics 770 (16217 MiB, 15000 MiB free)\r\n");
        Assert.Equal(new LlamaDevice("Vulkan0", "NVIDIA GeForce RTX 4060", 8188, 7600), devices[0]);
        Assert.Equal(2, devices.Count);
        Assert.Equal("Vulkan0", LlamaDevices.Best(devices, LlamaDevices.NeededMiB)!.Id); // real card before built-in, though less is free
        Assert.Empty(LlamaDevices.Parse("Available devices:\n"));
    }

    [Theory]
    [InlineData("llvmpipe (LLVM 19.1.0, 256 bits)", 16000)]
    [InlineData("Microsoft Direct3D12 (NVIDIA GeForce RTX 4060)", 12000)]
    [InlineData("NVIDIA GeForce GTX 1050", 1900)] // too little free memory
    public void Unusable_devices_are_left_out(string name, int free) =>
        Assert.Null(LlamaDevices.Best([new("Vulkan0", name, 20000, free)], LlamaDevices.NeededMiB));

    [Theory]
    [InlineData("Intel(R) Iris(R) Xe Graphics", true)]
    [InlineData("Intel(R) Arc(TM) 140V GPU (16GB)", true)]
    [InlineData("Intel(R) Arc(TM) A770 Graphics", false)]
    [InlineData("AMD Radeon(TM) Graphics", true)]
    [InlineData("AMD Radeon 780M Graphics", true)]
    [InlineData("AMD Radeon RX 7800 XT", false)]
    [InlineData("AMD Radeon RX Vega 10 Graphics", true)]
    [InlineData("AMD Radeon(TM) RX Vega 11 Graphics", true)]
    [InlineData("Radeon RX Vega 56", false)]
    public void Built_in_graphics_are_recognised(string name, bool builtIn) =>
        Assert.Equal(builtIn, new LlamaDevice("Vulkan0", name, 1, 1).IsBuiltIn);

    [Fact]
    public void The_start_takes_the_card_that_the_check_found()
    {
        LlamaDevice small = new("Vulkan0", "NVIDIA GeForce MX150", 2002, 1650), builtIn = new("Vulkan1", "Intel(R) UHD Graphics 620", 8100, 7000);
        Assert.Equal(builtIn, LlamaDevices.ForStart([small, builtIn]));
        Assert.Equal(small, LlamaDevices.ForStart([small]));    // the memory filled up since the check: still worth a try
        Assert.Null(LlamaDevices.ForStart([]));
    }

    [Fact]
    public void Language_codes()
    {
        Assert.Equal("German", LanguageNames.Find("de"));
        Assert.Equal("Portuguese", LanguageNames.Find("pt-BR"));
        Assert.Null(LanguageNames.Find("xx"));
        Assert.True(LanguageNames.Same("no", "nb"));
        Assert.False(LanguageNames.Same("zh", "zh-Hant"));
        Assert.False(LanguageNames.Same("xx", "yy"));
    }

    [Fact]
    public void Bergamot_settings_follow_the_files()
    {
        var one = BergamotConfig.Build(["model.deen.intgemm.alphas.bin", "model.deen.intgemm.alphas.bin.gz", "vocab.deen.spm", "lex.50.50.deen.s2t.bin"]);
        Assert.Contains("vocabs: [\"vocab.deen.spm\", \"vocab.deen.spm\"]", one);
        Assert.Contains("shortlist: [\"lex.50.50.deen.s2t.bin\", false]", one);
        Assert.Contains("int8shiftAlphaAll", one);

        var two = BergamotConfig.Build(["model.enja.intgemm8.bin", "srcvocab.enja.spm", "trgvocab.enja.spm"]);
        Assert.Contains("vocabs: [\"srcvocab.enja.spm\", \"trgvocab.enja.spm\"]", two);
        Assert.DoesNotContain("shortlist", two);
        Assert.Contains("gemm-precision: int8shiftAll", two);

        Assert.Throws<TranslatorException>(() => BergamotConfig.Build(["vocab.deen.spm", "model.deen.intgemm.alphas.bin.gz"]));
    }

    [Fact]
    public async Task Pass_through_returns_the_text()
    {
        await using var t = new PassThroughTranslator();
        Assert.True(t.Supports("de", "de"));
        Assert.False(t.Supports(null, "de"));
        Assert.Equal("Hallo.", await t.TranslateAsync(new("Hallo.", "de", "de", true), default));
    }
}
