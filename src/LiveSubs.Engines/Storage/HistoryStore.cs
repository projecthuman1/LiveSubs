using LiveSubs.Core;
using Microsoft.Data.Sqlite;

namespace LiveSubs.Engines.Storage;

/// <summary>The saved subtitles, in one SQLite file. Safe to call from any thread: calls run one after another in the order
/// they were made, off the caller's thread. Every line is on disk when its task completes, so a crash loses nothing.</summary>
public sealed class HistoryStore : IHistoryStore
{
    private readonly SqliteConnection _db;
    private readonly SemaphoreSlim _turn = new(1);
    private bool _disposed;

    public HistoryStore(string dbFile)
    {
        try { _db = OpenOrReplace(Path.GetFullPath(dbFile)); }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
        {
            // Protected or in use by another program. The file itself is fine, so it stays as it is, and this time the
            // lines are only kept in memory.
            CannotSave = e;
            _db = Open(":memory:");
        }
    }

    /// <summary>Why the file could not be used, or null. If set, everything works but is gone when the program ends.</summary>
    public Exception? CannotSave { get; }

    private static SqliteConnection OpenOrReplace(string dbFile)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dbFile)!);
        try { return Open(dbFile); }
        catch (SqliteException e) when (e.SqliteErrorCode is 11 or 26)   // SQLITE_CORRUPT, SQLITE_NOTADB
        {
            // A damaged history must not stop the app. Keep it, someone may still want to rescue it.
            foreach (var suffix in new[] { "", "-wal", "-shm" })
                if (File.Exists(dbFile + suffix)) File.Move(dbFile + suffix, dbFile + ".bad" + suffix, overwrite: true);
            return Open(dbFile);
        }
    }

    private static SqliteConnection Open(string dbFile)
    {
        // No pooling: closing must really release the file. The timeout is for a file another program has locked; the app
        // starts without a window until this is done.
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbFile, Pooling = false, DefaultTimeout = 3 }.ToString());
        try
        {
            db.Open();
            // secure_delete: what the user deletes is overwritten, not just marked as free.
            Run(db, """
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;
                PRAGMA foreign_keys = ON;
                PRAGMA secure_delete = ON;
                """);
            // The index holds only folded words (see SearchText.Fold), never a second copy of the text.
            // Times: started, ended and at are Unix milliseconds; start_ms and end_ms count from the start of listening.
            Run(db, """
                BEGIN IMMEDIATE;
                CREATE TABLE IF NOT EXISTS sessions(
                    id INTEGER PRIMARY KEY AUTOINCREMENT, started INTEGER NOT NULL, ended INTEGER,
                    from_lang TEXT NOT NULL, to_lang TEXT NOT NULL, source TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS lines(
                    id INTEGER PRIMARY KEY AUTOINCREMENT, session_id INTEGER NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
                    at INTEGER NOT NULL, start_ms INTEGER NOT NULL, end_ms INTEGER NOT NULL,
                    original TEXT NOT NULL, translation TEXT NOT NULL, speaker INTEGER NOT NULL DEFAULT 0);
                CREATE INDEX IF NOT EXISTS lines_by_session ON lines(session_id, id);
                CREATE VIRTUAL TABLE IF NOT EXISTS lines_index USING fts5(
                    original, translation, content='', contentless_delete=1, tokenize='unicode61 remove_diacritics 0');
                CREATE TRIGGER IF NOT EXISTS lines_deleted AFTER DELETE ON lines BEGIN
                    DELETE FROM lines_index WHERE rowid = old.id; END;
                PRAGMA user_version = 1;

                -- Tidy up after a crash: drop sessions in which nothing was said, close the ones left open.
                DELETE FROM sessions WHERE NOT EXISTS (SELECT 1 FROM lines WHERE session_id = sessions.id);
                UPDATE sessions SET ended = (SELECT MAX(at) FROM lines WHERE session_id = sessions.id) WHERE ended IS NULL;
                COMMIT;
                """);
            // From before 0.4. Older versions name the columns they use, so they can still open the file afterwards.
            using (var old = Command(db, "SELECT COUNT(*) FROM pragma_table_info('lines') WHERE name = 'speaker'", []))
                if ((long)old.ExecuteScalar()! == 0) Run(db, "ALTER TABLE lines ADD COLUMN speaker INTEGER NOT NULL DEFAULT 0");
            db.CreateFunction<string, string, string, bool>("contains_all", ContainsAll, isDeterministic: true);
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    public Task<long> StartSessionAsync(string from, string to, string source) => InTurn(() =>
        Scalar("INSERT INTO sessions(started, from_lang, to_lang, source) VALUES ($now, $from, $to, $source) RETURNING id",
            ("$now", Now()), ("$from", from), ("$to", to), ("$source", source)));

    /// <summary>A session in which nothing was said disappears.</summary>
    public Task EndSessionAsync(long session) => InTurn(() =>
    {
        var removed = Run(_db, "DELETE FROM sessions WHERE id = $id AND NOT EXISTS (SELECT 1 FROM lines WHERE session_id = $id)", ("$id", session));
        if (removed == 0) Run(_db, "UPDATE sessions SET ended = $now WHERE id = $id AND ended IS NULL", ("$now", Now()), ("$id", session));
        return true;
    });

    /// <summary>Adds one line each time it is called, so call it once per finished sentence.</summary>
    public Task<HistoryLine> AppendAsync(long session, SubtitleLine line) => InTurn(() =>
    {
        var at = Now();
        using var transaction = _db.BeginTransaction();
        if (Scalar("SELECT COUNT(*) FROM sessions WHERE id = $id", ("$id", session)) == 0)
            throw new InvalidOperationException($"History session {session} does not exist (any more).");
        var id = Scalar("""
            INSERT INTO lines(session_id, at, start_ms, end_ms, original, translation, speaker)
            VALUES ($session, $at, $start, $end, $original, $translation, $speaker) RETURNING id
            """,
            ("$session", session), ("$at", at), ("$start", (long)line.Start.TotalMilliseconds), ("$end", (long)line.End.TotalMilliseconds),
            ("$original", line.Original), ("$translation", line.Translation), ("$speaker", line.Speaker));
        Run(_db, "INSERT INTO lines_index(rowid, original, translation) VALUES ($id, $original, $translation)",
            ("$id", id), ("$original", SearchText.Fold(line.Original)), ("$translation", SearchText.Fold(line.Translation)));
        transaction.Commit();
        return new HistoryLine(id, session, FromUnix(at), line.Start, line.End, line.Original, line.Translation) { Speaker = line.Speaker };
    });

    /// <summary>Does nothing when the line was deleted in the meantime.</summary>
    public Task SetSpeakerAsync(long line, int speaker) => InTurn(() =>
        Run(_db, "UPDATE lines SET speaker = $speaker WHERE id = $id", ("$speaker", speaker), ("$id", line)));

    /// <summary>Newest first.</summary>
    public Task<IReadOnlyList<SessionInfo>> SessionsAsync() => InTurn(ReadSessions);

    /// <summary>Every typed word must start a word of the line, in either language. If no line matches that way, the words may
    /// also stand inside other words ("bahn" finds "Autobahn"); languages without spaces are always searched that way.
    /// A search gives the newest first, so a limit cuts off the oldest; without a query it is the order of speech.</summary>
    public Task<IReadOnlyList<HistoryLine>> SearchAsync(string? query, long? session, int skip, int take) => InTurn(() =>
    {
        var terms = SearchText.Terms(query ?? "");
        var where = "($session IS NULL OR session_id = $session)";
        var search = "";
        if (terms.Length > 0)
        {
            const string inIndex = " AND id IN (SELECT rowid FROM lines_index WHERE lines_index MATCH $search)";
            search = SearchText.IndexQuery(terms);
            // Decided for the whole result, not per page, so paging never switches between the two ways.
            if (search is not null && Scalar($"SELECT EXISTS (SELECT 1 FROM lines WHERE {where}{inIndex})", ("$session", session), ("$search", search)) == 1)
                where += inIndex;
            else
            {
                search = string.Join(' ', terms);
                where += " AND contains_all(original, translation, $search)";
            }
        }
        return ReadLines($"{where} ORDER BY id {(terms.Length > 0 ? "DESC" : "ASC")} LIMIT $take OFFSET $skip",
            ("$session", session), ("$search", search), ("$take", Math.Max(0, take)), ("$skip", Math.Max(0, skip)));
    });

    public async Task ExportAsync(long session, ExportFormat format, ExportText text, string path)
    {
        var (info, lines) = await InTurn(() => (
            ReadSessions().FirstOrDefault(s => s.Id == session) ?? throw new InvalidOperationException($"History session {session} does not exist (any more)."),
            ReadLines("session_id = $session ORDER BY id", ("$session", session)))).ConfigureAwait(false);
        await Task.Run(() => AtomicFile.Write(path, HistoryExport.Create(info, lines, format, text), bom: format == ExportFormat.Csv)).ConfigureAwait(false);
    }

    /// <summary>A session that is still running is emptied but stays, so listening can go on.</summary>
    public Task DeleteSessionAsync(long session) => InTurn(() =>
    {
        Run(_db, "DELETE FROM lines WHERE session_id = $id; DELETE FROM sessions WHERE id = $id AND ended IS NOT NULL", ("$id", session));
        ForgetDeleted("INSERT INTO lines_index(lines_index) VALUES ('optimize')");
        return true;
    });

    /// <summary>Throws away everything that was said. A session that is still running stays, empty.</summary>
    public Task DeleteAllAsync() => InTurn(() =>
    {
        Run(_db, "DELETE FROM lines; DELETE FROM sessions WHERE ended IS NOT NULL");
        ForgetDeleted("INSERT INTO lines_index(lines_index) VALUES ('delete-all'); VACUUM;");
        return true;
    });

    /// <summary>Deleted words also linger in the index until it is rebuilt, and in the write-ahead file until it is emptied.</summary>
    private void ForgetDeleted(string cleanIndex)
    {
        Run(_db, cleanIndex);
        Run(_db, "PRAGMA wal_checkpoint(TRUNCATE)");
    }

    public void Dispose()
    {
        _turn.WaitAsync().GetAwaiter().GetResult();   // queues behind everything already asked for, so no line is lost
        if (!_disposed) _db.Dispose();
        _disposed = true;
        _turn.Release();
    }

    /// <summary>Takes the place in the queue right away on the caller's thread, then works on a background thread.</summary>
    private Task<T> InTurn<T>(Func<T> work)
    {
        var turn = _turn.WaitAsync();
        return Task.Run(async () =>
        {
            await turn.ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return work();
            }
            finally { _turn.Release(); }
        });
    }

    private static bool ContainsAll(string original, string translation, string terms)
    {
        var (a, b) = (SearchText.Fold(original), SearchText.Fold(translation));
        return terms.Split(' ').All(t => a.Contains(t, StringComparison.Ordinal) || b.Contains(t, StringComparison.Ordinal));
    }

    private IReadOnlyList<SessionInfo> ReadSessions() => Read("""
        SELECT id, started, ended, from_lang, to_lang, source, (SELECT COUNT(*) FROM lines WHERE session_id = sessions.id)
        FROM sessions ORDER BY id DESC
        """,
        r => new SessionInfo(r.GetInt64(0), FromUnix(r.GetInt64(1)), r.IsDBNull(2) ? null : FromUnix(r.GetInt64(2)),
            r.GetString(3), r.GetString(4), r.GetString(5), r.GetInt32(6)));

    private IReadOnlyList<HistoryLine> ReadLines(string where, params (string, object?)[] values) => Read(
        "SELECT id, session_id, at, start_ms, end_ms, original, translation, speaker FROM lines WHERE " + where,
        r => new HistoryLine(r.GetInt64(0), r.GetInt64(1), FromUnix(r.GetInt64(2)), TimeSpan.FromMilliseconds(r.GetInt64(3)),
            TimeSpan.FromMilliseconds(r.GetInt64(4)), r.GetString(5), r.GetString(6)) { Speaker = r.GetInt32(7) }, values);

    private List<T> Read<T>(string sql, Func<SqliteDataReader, T> row, params (string, object?)[] values)
    {
        using var command = Command(_db, sql, values);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(row(reader));
        return rows;
    }

    private long Scalar(string sql, params (string, object?)[] values)
    {
        using var command = Command(_db, sql, values);
        return (long)command.ExecuteScalar()!;
    }

    private static int Run(SqliteConnection db, string sql, params (string, object?)[] values)
    {
        using var command = Command(db, sql, values);
        return command.ExecuteNonQuery();
    }

    private static SqliteCommand Command(SqliteConnection db, string sql, (string Name, object? Value)[] values)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private static DateTimeOffset FromUnix(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime();
}
