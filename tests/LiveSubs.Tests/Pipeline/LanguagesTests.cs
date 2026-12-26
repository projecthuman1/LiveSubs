using LiveSubs.Core;
using Xunit;

namespace LiveSubs.Tests.Pipeline;

public class LanguagesTests
{
    [Fact]
    public void Table_is_complete_and_sorted()
    {
        Assert.Equal(100, Languages.All.Where(l => l.CanListen).Count());      // Whisper
        Assert.Equal(100, Languages.All.Where(l => l.CanTranslate).Count());   // Hy-MT3's 102 without two rare scripts
        Assert.Equal(Languages.All.OrderBy(l => l.EnglishName, StringComparer.Ordinal), Languages.All);
        Assert.Equal(25, Languages.Parakeet.Count);
        Assert.All(Languages.Parakeet, code => Assert.True(Languages.Find(code) is { CanListen: true, CanTranslate: true }));
    }

    [Fact]
    public void Names_and_special_codes()
    {
        Assert.Equal("German", Languages.NameOf("de"));
        Assert.Equal("Automatic", Languages.NameOf("auto"));
        Assert.Equal("Automatic", Languages.NameOf(null));
        Assert.Equal("xx", Languages.NameOf("xx"));
        Assert.Equal("Cyrillic Kazakh", Languages.Find("KK")!.PromptName);
        Assert.Equal("jw", Languages.Find("jv")!.WhisperCode);
        Assert.Equal("de", Languages.Find("de")!.WhisperCode);
    }
}
