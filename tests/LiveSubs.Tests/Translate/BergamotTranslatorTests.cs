using LiveSubs.Core;
using LiveSubs.Engines.Translate;
using Xunit;

namespace LiveSubs.Tests.Translate;

public class BergamotTranslatorTests
{
    private static TranslationRequest Text(string t) => new(t, "de", "en", true);

    [BergamotFact]
    public async Task Translates_also_when_asked_in_parallel()
    {
        await using var t = new BergamotTranslator(RealFiles.Bergamot, null, "de", "en");
        await t.LoadAsync(default);
        Assert.True(t.Supports("de", "en"));
        Assert.False(t.Supports(null, "en"));
        Assert.False(t.Supports("en", "de"));
        var answers = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => t.TranslateAsync(Text("Er sagte, dass er morgen nach Hause fährt."), default)));
        Assert.All(answers, a => Assert.Contains("home tomorrow", a));
        Assert.Equal("", await t.TranslateAsync(Text("  "), default));
        await Assert.ThrowsAsync<TranslatorException>(() => t.TranslateAsync(new("Hallo", "fr", "en", true), default));
    }

    [BergamotFact]
    public async Task Closing_waits_for_a_running_translation()
    {
        var t = new BergamotTranslator(RealFiles.Bergamot, null, "de", "en");
        await t.LoadAsync(default);
        var running = t.TranslateAsync(Text(string.Join(' ', Enumerable.Repeat("Das ist ein langer Satz über das Wetter.", 40))), default);
        await t.DisposeAsync();
        await t.DisposeAsync();
        Assert.Contains("weather", await running);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => t.TranslateAsync(Text("Hallo"), default));
    }

    [BergamotFact]
    public async Task Works_from_a_folder_with_special_letters()
    {
        var folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "Jörg Žižek 日本")).FullName;
        foreach (var f in Directory.GetFiles(RealFiles.Bergamot).Where(f => !f.EndsWith(".gz")))
            File.Copy(f, Path.Combine(folder, Path.GetFileName(f)), true);
        try
        {
            await using var t = new BergamotTranslator(folder, null, "de", "en");
            await t.LoadAsync(default);
            Assert.Equal("Good morning.", await t.TranslateAsync(Text("Guten Morgen."), default));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task Missing_files_give_a_readable_error()
    {
        await using var t = new BergamotTranslator(Path.Combine(AppContext.BaseDirectory, "nothing"), null, "de", "en");
        var e = await Assert.ThrowsAsync<TranslatorException>(() => t.LoadAsync(default));
        Assert.Contains("download it again", e.Message);
    }
}
