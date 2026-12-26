using LiveSubs.Core;
using LiveSubs.Engines.Storage;
using Xunit;

namespace LiveSubs.Tests.Storage;

/// <summary>One history with lines in several languages, shared by the search tests.</summary>
public sealed class MixedHistory : TempFolder, IAsyncLifetime
{
    public HistoryStore Store { get; }

    public MixedHistory() => Store = new HistoryStore(At("history.db"));

    public async Task InitializeAsync()
    {
        var id = await Store.StartSessionAsync("auto", "en", "x");
        foreach (var (original, translation) in new[]
        {
            ("Die Straße ist gesperrt.", "The road is closed."),
            ("Der Müller mahlt über Nacht.", "The miller grinds overnight."),
            ("Auf der Autobahn war Stau.", "There was a traffic jam on the motorway."),
            ("今天天气很好。", "The weather is nice today."),
            ("東京の天気は晴れです。", "It is sunny in Tokyo."),
            ("วันนี้อากาศดีมาก", "Nice weather."),
            ("Привет, как дела?", "Hi, how are you?"),
            ("Das sind 50% mehr.", "That is 50% more."),
            ("Lustig 😀", "Funny"),
            ("Obst, z.B. Äpfel", "Fruit, e.g. apples"),
        })
            await Store.AppendAsync(id, new SubtitleLine(1, 1, original, translation, true, TimeSpan.Zero, TimeSpan.FromSeconds(1)));
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public override void Dispose()
    {
        Store.Dispose();
        base.Dispose();
    }
}

public sealed class HistorySearchTests(MixedHistory history) : IClassFixture<MixedHistory>
{
    private async Task<string[]> Find(string query) => [.. (await history.Store.SearchAsync(query, null, 0, 100)).Select(l => l.Original)];

    [Theory]
    [InlineData("straß", "Die Straße ist gesperrt.")]        // start of a word
    [InlineData("STRASSE", "Die Straße ist gesperrt.")]
    [InlineData("gesperrt die", "Die Straße ist gesperrt.")] // any order
    [InlineData("closed straße", "Die Straße ist gesperrt.")] // across both languages
    [InlineData("müll", "Der Müller mahlt über Nacht.")]
    [InlineData("MULLER uber", "Der Müller mahlt über Nacht.")]
    [InlineData("bahn", "Auf der Autobahn war Stau.")]        // inside a word, when no word starts like it
    [InlineData("天气", "今天天气很好。")]
    [InlineData("天気 東京", "東京の天気は晴れです。")]
    [InlineData("อากาศ", "วันนี้อากาศดีมาก")]
    [InlineData("привет", "Привет, как дела?")]
    [InlineData("50%", "Das sind 50% mehr.")]
    [InlineData("😀", "Lustig 😀")]
    [InlineData("z.B.", "Obst, z.B. Äpfel")]
    public async Task Search_finds(string query, string expected)
    {
        Assert.Equal([expected], await Find(query));
    }

    [Theory]
    [InlineData("\"")]
    [InlineData("\"\"\" OR *")]
    [InlineData("a AND")]
    [InlineData("NEAR(x y")]
    [InlineData("original:x")]
    [InlineData("-x ^y {z} (")]
    [InlineData("%")]
    [InlineData("_")]
    [InlineData("'; DROP TABLE lines; --")]
    [InlineData("ab\0cd")]
    [InlineData("\uD83D")]
    [InlineData("***")]
    public async Task Search_accepts_anything_typed(string query)
    {
        var hits = await Find(query);
        Assert.True(hits.Length < 10, "Nonsense must not match everything.");
        Assert.Equal(10, (await Find("  ")).Length);
    }
}
