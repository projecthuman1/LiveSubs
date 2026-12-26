using System.Diagnostics;
using LiveSubs.Core;
using LiveSubs.Engines.Translate;
using Xunit;

namespace LiveSubs.Tests.Translate;

public class LlamaTranslatorTests
{
    private static TranslationRequest Text(string t) => new(t, "de", "en", true);

    // One test, because every start loads the model again.
    [LlamaFact]
    public async Task Translates_cancels_restarts_and_leaves_nothing_running()
    {
        var t = new LlamaTranslator(RealFiles.Llama, RealFiles.Gguf);
        await t.LoadAsync(default);
        await t.LoadAsync(default); // does nothing the second time
        Assert.Equal("Good morning.", await t.TranslateAsync(Text("Guten Morgen."), default));
        Assert.Matches("[\u4e00-\u9fff]", await t.TranslateAsync(new("Guten Abend, meine Damen und Herren.", "de", "zh-Hant", true), default));

        // Cancelling really stops the server: the next answer does not wait for the long one.
        var longText = string.Join(' ', Enumerable.Range(1, 40).Select(i => $"Am {i}. Tag fuhren wir mit dem Zug weiter nach Norden."));
        using (var cancel = new CancellationTokenSource(400))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => t.TranslateAsync(Text(longText), cancel.Token));
        var watch = Stopwatch.StartNew();
        await t.TranslateAsync(Text("Guten Morgen."), default);
        Assert.InRange(watch.ElapsedMilliseconds, 0, 800);

        // Crash in the middle of requests: none is lost.
        var firstId = t.ServerProcessId!.Value;
        var running = Enumerable.Range(1, 4).Select(i => t.TranslateAsync(Text($"Wir haben {i} neue Autos gekauft."), default)).ToArray();
        Kill(firstId);
        Assert.All(await Task.WhenAll(running), a => Assert.Contains("car", a));
        var secondId = t.ServerProcessId!.Value;
        Assert.NotEqual(firstId, secondId);

        // Again soon after: give up with a clear message.
        Kill(secondId);
        var e = await Assert.ThrowsAsync<TranslatorException>(() => t.TranslateAsync(Text("Guten Morgen."), default));
        Assert.StartsWith("The translator stopped twice", e.Message);

        await t.LoadAsync(default); // a new Start by the user works again
        var lastId = t.ServerProcessId!.Value;
        await t.DisposeAsync();
        Assert.False(StillRuns(lastId));
    }

    [LlamaFact]
    public async Task A_broken_model_gives_a_readable_error()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "broken.gguf");
        await File.WriteAllTextAsync(file, "this is not a model");
        await using var t = new LlamaTranslator(RealFiles.Llama, file);
        var e = await Assert.ThrowsAsync<TranslatorException>(() => t.LoadAsync(default));
        Assert.StartsWith("The translator could not start:", e.Message);
        Assert.Contains("failed to load model", e.Message);
        Assert.Contains("invalid magic", e.Details);
    }

    [Fact]
    public async Task Missing_files_give_a_readable_error()
    {
        await using var t = new LlamaTranslator(@"C:\nothing", @"C:\nothing.gguf");
        Assert.False(LlamaTranslator.HasUsableGpu(@"C:\nothing"));
        Assert.Contains("missing", (await Assert.ThrowsAsync<TranslatorException>(() => t.LoadAsync(default))).Message);
    }

    [LlamaFact]
    public async Task A_start_goes_on_for_the_next_caller_and_a_server_that_hangs_is_replaced()
    {
        await using var t = new LlamaTranslator(RealFiles.Llama, RealFiles.Gguf);
        using (var cancel = new CancellationTokenSource(700))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => t.LoadAsync(cancel.Token));
        await t.LoadAsync(default);     // at once, with the first one still on its way
        var stuckId = t.ServerProcessId!.Value;

        Suspend(stuckId);
        // As the pipeline does it: a finished sentence gets 15 s.
        using (var pipeline = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
        {
            try { Assert.Equal("Good morning.", await t.TranslateAsync(Text("Guten Morgen."), pipeline.Token)); }
            catch (OperationCanceledException) { }      // a slow start of the new one
        }
        Assert.False(StillRuns(stuckId));
        Assert.Equal("Good morning.", await t.TranslateAsync(Text("Guten Morgen."), default));
        Assert.NotEqual(stuckId, t.ServerProcessId);
    }

    [LlamaFact]
    public async Task Cancelling_the_start_leaves_nothing_running()
    {
        var before = Process.GetProcessesByName("llama-server").Select(p => p.Id).ToHashSet();
        await using var t = new LlamaTranslator(RealFiles.Llama, RealFiles.Gguf);
        using var cancel = new CancellationTokenSource(1500);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => t.LoadAsync(cancel.Token));
        await t.DisposeAsync();
        Assert.Null(t.ServerProcessId);
        // Other programs on this PC may run their own; only count new ones started by this test.
        Assert.DoesNotContain(Process.GetProcessesByName("llama-server"), p => !before.Contains(p.Id) && !p.HasExited && ParentId(p) == Environment.ProcessId);
    }

    // Windows may list a process for a moment after it has ended.
    private static bool StillRuns(int id)
    {
        try { using var p = Process.GetProcessById(id); return !p.HasExited; }
        catch (ArgumentException) { return false; }
    }

    private static void Suspend(int id)
    {
        using var p = Process.GetProcessById(id);
        Assert.Equal(0, NtSuspendProcess(p.Handle));
    }

    [System.Runtime.InteropServices.DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr process);

    private static void Kill(int id)
    {
        using var p = Process.GetProcessById(id);
        p.Kill();
        p.WaitForExit();
    }

    private static int ParentId(Process p)
    {
        using var ps = Process.Start(new ProcessStartInfo("powershell", $"-NoProfile -Command (Get-CimInstance Win32_Process -Filter 'ProcessId={p.Id}').ParentProcessId")
            { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
        return int.TryParse(ps.StandardOutput.ReadToEnd(), out var id) ? id : 0;
    }
}
