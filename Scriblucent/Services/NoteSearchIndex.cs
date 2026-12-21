using System.IO;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace Scriblucent.Services;

/// <summary>
/// Where search finds words inside notes: an index beside the library (SQLite, by every three letters),
/// so the texts stay on the disk and a search reads only the index. Each text is indexed once by its
/// file's name, which copies share. The words are kept in capitals, as search compares them.
/// </summary>
internal sealed class NoteSearchIndex(string path)
{
    internal const string FileName = "NotesSearch.db";
    private const int Version = 1;
    // One writer at a time; searches read alongside.
    private readonly SemaphoreSlim _writing = new(1, 1);
    private HashSet<string>? _indexed;

    /// <summary>Indexes the texts not yet in the index; true when it took any.</summary>
    internal async Task<bool> Add(IReadOnlyList<(string File, string? Folder, string? Format)> texts)
    {
        await _writing.WaitAsync().ConfigureAwait(false);
        try { return await NoteSearchText.OnWpfThread(() => AddNow(texts)).ConfigureAwait(false); }
        catch (Exception error) when (error is SqliteException or IOException)
        {
            // Made anew from the texts the next time.
            CrashLog.Append("NoteSearchIndex", error);
            Delete();
            return false;
        }
        finally { _writing.Release(); }
    }

    private bool AddNow(IReadOnlyList<(string File, string? Folder, string? Format)> texts)
    {
        using var db = Open();
        var indexed = Indexed(db);
        var added = false;
        var transaction = db.BeginTransaction();
        var written = 0L;
        foreach (var (file, folder, format) in texts)
        {
            if (indexed.Contains(file) || NoteTextStore.Read(folder, file) is not { } content) continue;
            var words = NoteSearchText.Read(content, format).ToUpperInvariant();
            Run(db, transaction, "INSERT INTO texts(file) VALUES ($file); INSERT INTO words(rowid, body) VALUES (last_insert_rowid(), $words)",
                ("$file", file), ("$words", words));
            indexed.Add(file);
            added = true;
            // In parts, so that a search meanwhile is not kept waiting long.
            if ((written += words.Length) < 4 << 20) continue;
            transaction.Commit();
            transaction.Dispose();
            transaction = db.BeginTransaction();
            written = 0;
        }
        transaction.Commit();
        transaction.Dispose();
        return added;
    }

    /// <summary>Forgets the texts no note names any more.</summary>
    internal async Task Forget(IReadOnlySet<string> used)
    {
        await _writing.WaitAsync().ConfigureAwait(false);
        try
        {
            using var db = Open();
            var indexed = Indexed(db);
            using var transaction = db.BeginTransaction();
            foreach (var file in indexed.Where(file => !used.Contains(file)).ToList())
            {
                Run(db, transaction, "DELETE FROM words WHERE rowid = (SELECT id FROM texts WHERE file = $file); DELETE FROM texts WHERE file = $file", ("$file", file));
                indexed.Remove(file);
            }
            transaction.Commit();
        }
        catch (Exception error) when (error is SqliteException or IOException) { CrashLog.Append("NoteSearchIndex", error); }
        finally { _writing.Release(); }
    }

    /// <summary>For each word, the files of the texts holding it.</summary>
    internal Task<Dictionary<string, HashSet<string>>> Find(IReadOnlyList<string> words) => Task.Run(() =>
    {
        using var db = OpenAs(readOnly: true);
        var found = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var word in words.Distinct(StringComparer.Ordinal))
        {
            var capitals = word.ToUpperInvariant();
            using var command = db.CreateCommand();
            // The index knows runs of three letters; a shorter word is looked for in every text.
            command.CommandText = capitals.EnumerateRunes().Count() >= 3
                ? "SELECT texts.file FROM words JOIN texts ON texts.id = words.rowid WHERE words MATCH $word"
                : "SELECT texts.file FROM words JOIN texts ON texts.id = words.rowid WHERE instr(words.body, $word) > 0";
            command.Parameters.AddWithValue("$word", capitals.EnumerateRunes().Count() >= 3 ? '"' + capitals.Replace("\"", "\"\"") + '"' : capitals);
            var files = found[word] = new(StringComparer.OrdinalIgnoreCase);
            using var reader = command.ExecuteReader();
            while (reader.Read()) files.Add(reader.GetString(0));
        }
        return found;
    });

    private HashSet<string> Indexed(SqliteConnection db)
    {
        if (_indexed is not null) return _indexed;
        var indexed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var command = db.CreateCommand();
        command.CommandText = "SELECT file FROM texts";
        using (var reader = command.ExecuteReader())
            while (reader.Read()) indexed.Add(reader.GetString(0));
        return _indexed = indexed;
    }

    /// <summary>The index for writing, made anew when it is damaged or of another version.</summary>
    private SqliteConnection Open()
    {
        try { return OpenAs(); }
        catch (SqliteException error)
        {
            CrashLog.Append("NoteSearchIndex", error);
            Delete();
            return OpenAs();
        }
    }

    private void Delete()
    {
        _indexed = null;
        foreach (var file in new[] { path, path + "-wal", path + "-shm" })
            try { File.Delete(file); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { CrashLog.Append("NoteSearchIndex", error); }
    }

    private SqliteConnection OpenAs(bool readOnly = false)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Pooling = false, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate }.ToString());
        try
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA user_version";
            var version = Convert.ToInt32(command.ExecuteScalar());
            if (version == Version) return db;
            if (version != 0) throw new SqliteException("The search index is of another version.", 0);
            Run(db, null, $"""
                PRAGMA journal_mode = WAL;
                CREATE TABLE texts(id INTEGER PRIMARY KEY, file TEXT NOT NULL UNIQUE);
                CREATE VIRTUAL TABLE words USING fts5(body, tokenize = 'trigram case_sensitive 1');
                PRAGMA user_version = {Version};
                """);
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    private static void Run(SqliteConnection db, SqliteTransaction? transaction, string sql, params (string Name, string Value)[] values)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value);
        command.ExecuteNonQuery();
    }
}
