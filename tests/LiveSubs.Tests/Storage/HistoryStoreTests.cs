using LiveSubs.Core;
using LiveSubs.Engines.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiveSubs.Tests.Storage;

public sealed class HistoryStoreTests : TempFolder
{
    private string DbFile => At("history.db");

    private static SubtitleLine Line(string original, string translation = "", double start = 0, double end = 1) =>
        new(1, 1, original, translation, true, TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end));

    private static async Task<string[]> Find(HistoryStore store, string? query, long? session = null, int skip = 0, int take = 100) =>
        [.. (await store.SearchAsync(query, session, skip, take)).Select(l => l.Original)];

    [Fact]
    public async Task Lines_come_back_as_they_were_said()
    {
        long id;
        HistoryLine added;
        using (var store = new HistoryStore(DbFile))
        {
            id = await store.StartSessionAsync("de", "en", "All sound");
            added = await store.AppendAsync(id, Line("Grüße aus Köln, 😀!", "Greetings from Cologne, 😀!", 1.25, 3.5));
            await store.AppendAsync(id, Line("Zweite Zeile", "Second line", 4, 5));
            await store.EndSessionAsync(id);
        }
        using var again = new HistoryStore(DbFile);
        var lines = await again.SearchAsync(null, id, 0, 10);
        Assert.Equal(2, lines.Count);
        Assert.Equal(added, lines[0]);
        Assert.Equal((TimeSpan.FromSeconds(1.25), "Greetings from Cologne, 😀!"), (lines[0].Start, lines[0].Translation));

        var session = Assert.Single(await again.SessionsAsync());
        Assert.Equal((id, "de", "en", "All sound", 2), (session.Id, session.From, session.To, session.Source, session.LineCount));
        Assert.InRange(DateTimeOffset.Now - session.Started, TimeSpan.Zero, TimeSpan.FromMinutes(1));
        Assert.True(session.Ended >= session.Started);
    }

    [Fact]
    public async Task Who_said_it_is_kept_also_when_it_is_known_later()
    {
        using var store = new HistoryStore(DbFile);
        var id = await store.StartSessionAsync("de", "en", "x");
        var first = await store.AppendAsync(id, Line("Hallo") with { Speaker = 2 });
        var second = await store.AppendAsync(id, Line("Tag"));
        Assert.Equal((2, 0), (first.Speaker, second.Speaker));
        await store.SetSpeakerAsync(second.Id, 1);
        await store.SetSpeakerAsync(12345, 7);      // deleted in the meantime
        Assert.Equal([2, 1], (await store.SearchAsync(null, id, 0, 10)).Select(l => l.Speaker));
    }

    [Fact]
    public async Task A_history_from_before_the_speakers_can_still_be_used()
    {
        // As version 0.3 made it.
        using (var db = new SqliteConnection($"Data Source={DbFile};Pooling=False"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = """
                CREATE TABLE sessions(id INTEGER PRIMARY KEY AUTOINCREMENT, started INTEGER NOT NULL, ended INTEGER,
                    from_lang TEXT NOT NULL, to_lang TEXT NOT NULL, source TEXT NOT NULL);
                CREATE TABLE lines(id INTEGER PRIMARY KEY AUTOINCREMENT, session_id INTEGER NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
                    at INTEGER NOT NULL, start_ms INTEGER NOT NULL, end_ms INTEGER NOT NULL, original TEXT NOT NULL, translation TEXT NOT NULL);
                INSERT INTO sessions VALUES (1, 1000, 2000, 'de', 'en', 'x');
                INSERT INTO lines VALUES (1, 1, 1500, 0, 1000, 'Hallo', 'Hello');
                """;
            command.ExecuteNonQuery();
        }
        for (int run = 0; run < 2; run++)
        {
            using var store = new HistoryStore(DbFile);
            Assert.Null(store.CannotSave);
            var old = (await store.SearchAsync(null, 1, 0, 1))[0];
            Assert.Equal(("Hallo", "Hello", 0), (old.Original, old.Translation, old.Speaker));
            Assert.Equal(3, (await store.AppendAsync(1, Line("Neu") with { Speaker = 3 })).Speaker);
        }
    }

    [Fact]
    public async Task Sessions_without_lines_disappear_at_the_end_and_at_the_next_start()
    {
        using (var store = new HistoryStore(DbFile))
        {
            await store.EndSessionAsync(await store.StartSessionAsync("de", "en", "x"));
            Assert.Empty(await store.SessionsAsync());

            var kept = await store.StartSessionAsync("de", "en", "kept");
            await store.AppendAsync(kept, Line("Hallo"));
            await store.StartSessionAsync("de", "en", "never used");
            Assert.Equal(["never used", "kept"], (await store.SessionsAsync()).Select(s => s.Source));
            // Closed without EndSessionAsync, as after a crash.
        }
        using var again = new HistoryStore(DbFile);
        var session = Assert.Single(await again.SessionsAsync());
        Assert.Equal("kept", session.Source);
        Assert.NotNull(session.Ended);
    }


    [Fact]
    public async Task Search_pages_newest_first_and_can_stay_in_one_session()
    {
        using var store = new HistoryStore(DbFile);
        var first = await store.StartSessionAsync("de", "en", "1");
        var second = await store.StartSessionAsync("de", "en", "2");
        for (var i = 0; i < 10; i++) await store.AppendAsync(i % 2 == 0 ? first : second, Line($"Satz {i}"));

        Assert.Equal(["Satz 6", "Satz 5"], await Find(store, "satz", skip: 3, take: 2));
        Assert.Equal(["Satz 7", "Satz 5"], await Find(store, "satz", second, skip: 1, take: 2));
        Assert.Equal(["Satz 8"], await Find(store, "", first, skip: 4, take: int.MaxValue));
        Assert.Empty(await Find(store, "satz", skip: 50));
    }

    [Fact]
    public async Task Deleted_words_are_really_gone_from_the_disk()
    {
        using var store = new HistoryStore(DbFile);
        var secret = await store.StartSessionAsync("de", "en", "x");
        await store.AppendAsync(secret, Line("Geheimniskrämerei", "topsecretword"));
        await store.EndSessionAsync(secret);
        var other = await store.StartSessionAsync("de", "en", "y");
        await store.AppendAsync(other, Line("Harmlos", "harmlessword"));

        await store.DeleteSessionAsync(secret);
        Assert.Empty(await Find(store, "topsecretword"));
        Assert.Equal(["Harmlos"], await Find(store, "harmless"));
        Assert.False(OnDisk("topsecret"));
        Assert.True(OnDisk("harmless"));

        await store.DeleteAllAsync();
        Assert.False(OnDisk("harmless"));
        // Still listening: the running session goes on.
        await store.AppendAsync(other, Line("Danach"));
        Assert.Equal(["Danach"], await Find(store, "danach"));
        Assert.Equal(other, Assert.Single(await store.SessionsAsync()).Id);
    }

    private bool OnDisk(string word) => Directory.GetFiles(Folder).Any(f =>
    {
        using var stream = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, System.Text.Encoding.Latin1);
        return reader.ReadToEnd().Contains(word, StringComparison.OrdinalIgnoreCase);
    });

    [Fact]
    public async Task Many_threads_at_once_and_closing_right_after_lose_nothing()
    {
        using (var store = new HistoryStore(DbFile))
        {
            var id = await store.StartSessionAsync("de", "en", "x");
            await Task.WhenAll(Enumerable.Range(0, 8).Select(t => Task.Run(async () =>
            {
                for (var i = 0; i < 50; i++)
                {
                    await store.AppendAsync(id, Line($"Faden {t} Satz {i}"));
                    if (i % 10 == 0) await store.SearchAsync("faden", null, 0, 20);
                }
            })));
            for (var i = 0; i < 100; i++) _ = store.AppendAsync(id, Line($"Danach {i}"));
        }
        using var again = new HistoryStore(DbFile);
        Assert.Equal(500, Assert.Single(await again.SessionsAsync()).LineCount);
        Assert.Equal(Enumerable.Range(0, 100).Reverse().Select(i => $"Danach {i}"), await Find(again, "danach"));
    }

    [Fact]
    public async Task Lines_survive_when_the_program_is_killed()
    {
        using var store = new HistoryStore(DbFile);
        var id = await store.StartSessionAsync("de", "en", "x");
        await store.AppendAsync(id, Line("Noch da"));
        // What a killed program leaves behind: the files as they are now, without a clean close.
        var copy = Directory.CreateDirectory(At("copy")).FullName;
        foreach (var f in Directory.GetFiles(Folder, "history.db*"))
        {
            using var from = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var to = File.Create(Path.Combine(copy, Path.GetFileName(f)));
            if (!f.EndsWith("-shm")) from.CopyTo(to);
        }
        using var recovered = new HistoryStore(Path.Combine(copy, "history.db"));
        Assert.Equal(["Noch da"], await Find(recovered, "noch"));
    }

    [Fact]
    public async Task A_damaged_file_is_kept_aside()
    {
        await File.WriteAllTextAsync(DbFile, new string('?', 9000));
        using var store = new HistoryStore(DbFile);
        Assert.Empty(await store.SessionsAsync());
        Assert.Equal(9000, new FileInfo(DbFile + ".bad").Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_file_that_cannot_be_opened_is_left_alone_and_the_lines_stay_in_memory(bool isLocked)
    {
        using (var store = new HistoryStore(DbFile)) await store.AppendAsync(await store.StartSessionAsync("de", "en", "x"), Line("Von gestern"));
        var before = await File.ReadAllBytesAsync(DbFile);
        if (!isLocked) File.SetAttributes(DbFile, FileAttributes.ReadOnly);
        using (isLocked ? new FileStream(DbFile, FileMode.Open, FileAccess.Read, FileShare.None) : null)
        using (var store = new HistoryStore(DbFile))
        {
            Assert.NotNull(store.CannotSave);
            await store.AppendAsync(await store.StartSessionAsync("de", "en", "x"), Line("Heute"));
            Assert.Equal(["Heute"], await Find(store, "heute"));
            await store.DeleteAllAsync();
        }
        File.SetAttributes(DbFile, FileAttributes.Normal);
        Assert.Equal(before, await File.ReadAllBytesAsync(DbFile));
        Assert.False(File.Exists(DbFile + ".bad"));
        using var again = new HistoryStore(DbFile);
        Assert.Null(again.CannotSave);
        Assert.Equal(["Von gestern"], await Find(again, null));
    }

    [Fact]
    public async Task Wrong_use_gives_clear_errors()
    {
        var store = new HistoryStore(DbFile);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.AppendAsync(99, Line("x")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ExportAsync(99, ExportFormat.Txt, ExportText.Both, At("x.txt")));
        await store.EndSessionAsync(99);
        store.Dispose();
        store.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => store.SessionsAsync());
        File.Delete(DbFile);   // released
    }

    [Fact]
    public async Task Export_writes_the_file_and_replaces_an_old_one()
    {
        using var store = new HistoryStore(DbFile);
        var id = await store.StartSessionAsync("de", "en", "x");
        await store.AppendAsync(id, Line("Grüße", "Greetings", 1, 3));
        var file = At("export.csv");
        await File.WriteAllTextAsync(file, new string('x', 5000));

        await store.ExportAsync(id, ExportFormat.Csv, ExportText.Both, file);
        var bytes = await File.ReadAllBytesAsync(file);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Contains("\"Grüße\"", await File.ReadAllTextAsync(file));

        await store.ExportAsync(id, ExportFormat.Srt, ExportText.Translation, At("export.srt"));
        Assert.Equal("1\r\n00:00:01,000 --> 00:00:03,000\r\nGreetings\r\n\r\n", await File.ReadAllTextAsync(At("export.srt")));
        Assert.NotEqual(0xEF, (await File.ReadAllBytesAsync(At("export.srt")))[0]);
        Assert.Empty(Directory.GetFiles(Folder, "*.tmp"));
    }
}
