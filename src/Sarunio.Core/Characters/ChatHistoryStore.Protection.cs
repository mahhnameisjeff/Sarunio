using Microsoft.Data.Sqlite;
using Sarunio.Core.Privacy;

namespace Sarunio.Core.Characters;

/// <summary>
/// The database is plain or sealed as a whole, with its journal; see <see cref="FileProtection"/>. SQLite seals it page by
/// page itself, so everything else in here works the same.
/// </summary>
public sealed partial class ChatHistoryStore
{
    /// <summary>What the conversations were in before they were protected. It stays until the user no longer wants it.</summary>
    public const string UnprotectedCopyName = "history-unprotected.db";

    /// <summary>Any number of jobs at the same time, but none while the file is being replaced.</summary>
    private static readonly ReaderWriterLockSlim InUse = new();

    /// <exception cref="IOException">It could not be converted, and is as it was.</exception>
    internal Task ConvertAsync(DataKey key, bool seals, CancellationToken ct) => Task.Run(() =>
    {
        InUse.EnterWriteLock();
        try
        {
            foreach (var leftover in Directory.EnumerateFiles(dataFolder, $"{FileName}.*").Where(f => PrivateFiles.IsTemporary(f)))
            {
                File.Delete(leftover);
            }

            if (HasContent && IsPlain == seals)
            {
                Replace(seals ? null : key, seals ? key : null, ct);
            }
        }
        catch (SqliteException e)
        {
            throw new IOException($"The conversations in {_path} could not be {(seals ? "protected" : "opened")}: {e.Message}", e);
        }
        finally
        {
            InUse.ExitWriteLock();
        }
    }, ct);

    /// <summary>The database into another folder, as a plain one.</summary>
    internal Task ExportAsync(string folder, CancellationToken ct) => Task.Run(() =>
    {
        InUse.EnterReadLock();
        try
        {
            if (HasContent)
            {
                Copy(Path.Combine(folder, FileName), FindKey(), null, ct);
            }
        }
        catch (SqliteException e)
        {
            throw new IOException($"The conversations in {_path} could not be copied: {e.Message}", e);
        }
        finally
        {
            InUse.ExitReadLock();
        }
    }, ct);

    /// <summary>Moves a sealed database into another folder. A plain one stays.</summary>
    internal void SetAside(string folder)
    {
        InUse.EnterWriteLock();
        try
        {
            if (!HasContent || IsPlain)
            {
                return;
            }

            // The journal of a crash belongs to it.
            foreach (var name in new[] { FileName + "-journal", FileName }.Where(n => File.Exists(Path.Combine(dataFolder, n))))
            {
                File.Move(Path.Combine(dataFolder, name), Path.Combine(folder, name));
            }
        }
        finally
        {
            InUse.ExitWriteLock();
        }
    }

    private bool HasContent => new FileInfo(_path) is { Exists: true, Length: > 0 };

    private bool IsPlain
    {
        get
        {
            var mark = "SQLite format 3\0"u8;
            using var file = BusyFile.OpenRead(_path);
            var start = new byte[mark.Length];
            return file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) == start.Length && mark.SequenceEqual(start);
        }
    }

    /// <returns>Null for a plain file, and for a damaged one when nothing is protected: SQLite says what is wrong with it.</returns>
    private DataKey? FindKey()
    {
        if (HasContent && IsPlain)
        {
            return null;
        }

        var vault = Vault.Of(dataFolder);
        return vault.IsLocked ? throw new LockedFilesException() : HasContent || vault.IsOn ? vault.Key : null;
    }

    private static SqliteConnection Connect(string path, DataKey? key)
    {
        // Without pooling the file is free again as soon as the job is done, so the data folder can be moved or copied.
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, Password = key?.DatabaseKey }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private void Replace(DataKey? from, DataKey? to, CancellationToken ct)
    {
        var (temporary, before) = (PrivateFiles.TemporaryNameFor(_path), PrivateFiles.TemporaryNameFor(_path));
        try
        {
            if (from is null)
            {
                // Copied, not moved: at no moment may the conversations be gone.
                File.Copy(_path, before);
            }

            Copy(temporary, from, to, ct);
            BusyFile.Replace(temporary, _path);
            if (from is null)
            {
                BusyFile.Replace(before, Path.Combine(dataFolder, UnprotectedCopyName));
            }
        }
        catch
        {
            File.Delete(temporary);
            File.Delete(before);
            throw;
        }
    }

    /// <summary>Writes the database with another key, and makes sure that every row is in there.</summary>
    private void Copy(string path, DataKey? from, DataKey? to, CancellationToken ct)
    {
        using var source = Connect(_path, from);

        // Takes in what a crash has left in the journal, and keeps others from writing until the copy is compared.
        using var reading = source.BeginTransaction(deferred: true);
        _ = Read(source, "SELECT count(*) FROM sqlite_master").ToList();
        File.Copy(_path, path);
        if (from != to)
        {
            using var changing = Connect(path, from);
            using var rekey = Command(changing, $"PRAGMA rekey = '{to?.DatabaseKey}'");
            rekey.ExecuteNonQuery();
        }

        using (var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite))
        {
            file.Flush(flushToDisk: true);
        }

        using var copy = Connect(path, to);
        const string schema = "SELECT type, name, sql FROM sqlite_master ORDER BY type, name";
        var tables = Read(source, "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name").Select(r => $"SELECT * FROM \"{r[0]}\"").ToList();
        foreach (var query in tables.Prepend(schema))
        {
            using var copied = Read(copy, query).GetEnumerator();
            foreach (var row in Read(source, query))
            {
                ct.ThrowIfCancellationRequested();
                if (!copied.MoveNext() || !row.Zip(copied.Current).All(v => AreSame(v.First, v.Second)))
                {
                    throw Different();
                }
            }

            if (copied.MoveNext())
            {
                throw Different();
            }
        }

        if (Read(copy, "PRAGMA integrity_check").Single()[0] is not "ok")
        {
            throw Different();
        }

        IOException Different() => new($"A copy of the conversations in {_path} was not the same. They stay as they are.");

        static bool AreSame(object one, object other) => one is byte[] a && other is byte[] b ? a.AsSpan().SequenceEqual(b) : one.Equals(other);
    }

    private static IEnumerable<object[]> Read(SqliteConnection connection, string sql, params (string Name, object Value)[] values)
    {
        using var command = Command(connection, sql, values);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var row = new object[reader.FieldCount];
            reader.GetValues(row);
            yield return row;
        }
    }
}
