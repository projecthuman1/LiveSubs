using LiveSubs.Core;
using LiveSubs.Engines.Translate;
using Xunit;

namespace LiveSubs.Tests.Translate;

public class FallbackTranslatorTests
{
    private sealed class Fake(string name) : ITranslator
    {
        public Func<CancellationToken, Task> Load = _ => Task.CompletedTask;
        public Func<CancellationToken, Task> Work = _ => Task.CompletedTask;
        public int Disposed;
        public string Name => name;
        public Task LoadAsync(CancellationToken ct) => Load(ct);
        public bool GoesOn { get; init; }
        public bool Supports(string? from, string to) => true;
        public async Task<string> TranslateAsync(TranslationRequest r, CancellationToken ct) { await Work(ct); return $"{name}:{r.Text}"; }
        public ValueTask DisposeAsync() { Disposed++; return ValueTask.CompletedTask; }
    }

    private static TranslationRequest Text(string t) => new(t, "de", "en", true);
    private static Exception Broken => new TranslatorException("broken");

    [Fact]
    public async Task Goes_on_as_long_as_the_first_one_works_that_can()
    {
        await using var t = new FallbackTranslator(new Fake("a") { GoesOn = true, Work = _ => throw Broken }, _ => Task.FromResult<ITranslator?>(new Fake("b")));
        await t.LoadAsync(default);
        Assert.True(t.GoesOn);
        Assert.Equal("b:x", await t.TranslateAsync(Text("x"), default));
        Assert.False(t.GoesOn);
    }

    [Fact]
    public async Task Second_is_not_made_while_the_first_works()
    {
        var made = 0;
        await using var t = new FallbackTranslator(new Fake("a"), _ => { made++; return Task.FromResult<ITranslator?>(new Fake("b")); });
        await t.LoadAsync(default);
        for (var i = 0; i < 20; i++) Assert.Equal("a:x", await t.TranslateAsync(Text("x"), default));
        Assert.Equal(0, made);
    }

    [Fact]
    public async Task First_does_not_load()
    {
        Fake a = new("a") { Load = _ => throw Broken }, b = new("b");
        await using (var t = new FallbackTranslator(a, _ => Task.FromResult<ITranslator?>(b)))
        {
            var reasons = new List<string>();
            t.Failed += e => reasons.Add(e.Message);
            await t.LoadAsync(default);
            Assert.Equal("b", t.Name);
            Assert.Equal(["broken"], reasons);
            Assert.Equal("b:x", await t.TranslateAsync(Text("x"), default));
        }
        Assert.Equal((1, 1), (a.Disposed, b.Disposed));
    }

    [Fact]
    public async Task Without_a_second_the_first_problem_is_reported()
    {
        await using var t = new FallbackTranslator(new Fake("a") { Load = _ => throw Broken }, _ => throw new IOException("no internet"));
        var e = await Assert.ThrowsAsync<TranslatorException>(() => t.LoadAsync(default));
        Assert.Equal("broken", e.Message);
    }

    [Fact]
    public async Task Requests_running_when_the_first_dies_are_done_by_the_second()
    {
        var die = new TaskCompletionSource();
        var ready = new TaskCompletionSource();
        var made = 0;
        await using var t = new FallbackTranslator(new Fake("a") { Work = _ => die.Task },
            _ => { made++; return Task.FromResult<ITranslator?>(new Fake("b") { Load = _ => ready.Task }); });
        await t.LoadAsync(default);
        var running = Enumerable.Range(0, 5).Select(i => t.TranslateAsync(Text($"{i}"), default)).ToArray();
        using var giveUp = new CancellationTokenSource();
        var draft = t.TranslateAsync(Text("draft"), giveUp.Token);
        die.SetException(Broken);
        await giveUp.CancelAsync(); // must not stop the change for the others
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => draft);
        ready.SetResult();
        Assert.Equal(["b:0", "b:1", "b:2", "b:3", "b:4"], await Task.WhenAll(running));
        Assert.Equal(1, made);
    }

    [Fact]
    public async Task Too_slow_changes_over_and_keeps_every_answer()
    {
        var n = 0;
        var switched = new TaskCompletionSource();
        await using var t = new FallbackTranslator(new Fake("a") { Work = ct => Task.Delay(n++ < 5 ? 750 : 60_000, ct) },
            _ => Task.FromResult<ITranslator?>(new Fake("b")));
        t.Switched += switched.SetResult;
        await t.LoadAsync(default);
        for (var i = 0; i < 5; i++) Assert.Equal("a:x", await t.TranslateAsync(Text("x"), default));
        // The sixth is a draft given up on after a long wait: that counts too.
        using var giveUp = new CancellationTokenSource(750);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => t.TranslateAsync(Text("x"), giveUp.Token));
        await switched.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("b:x", await t.TranslateAsync(Text("x"), default));
    }

    [Fact]
    public async Task Slow_start_only_is_fine()
    {
        var n = 0;
        await using var t = new FallbackTranslator(new Fake("a") { Work = ct => Task.Delay(n++ < 3 ? 720 : 1, ct) }, _ => throw Broken);
        for (var i = 0; i < 15; i++) Assert.Equal("a:x", await t.TranslateAsync(Text("x"), default));
    }
}
