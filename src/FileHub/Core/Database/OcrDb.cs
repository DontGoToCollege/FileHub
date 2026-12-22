using System.IO;
using FileHub.Platform;
using Microsoft.Data.Sqlite;

namespace FileHub.Core.Database;

/// <summary>
/// The text recognised in pictures and scanned PDFs (ocr.db, beside meta.db). Recognition is slow and the content index
/// can't give its text back, so it's kept here ("" = nothing found): after a rebuild it is put back without recognising
/// again. A damaged file is started again.
/// </summary>
public sealed class OcrDb : IDisposable
{
    private readonly string _file, _connString;
    private readonly object _writeLock = new();
    private bool _ready, _reset;

    public OcrDb(string file)
    {
        _file = file;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        _connString = new SqliteConnectionStringBuilder { DataSource = file, Cache = SqliteCacheMode.Private, Pooling = true }.ToString();
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_connString); c.Open();
        if (!_ready)
            lock (_writeLock)
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; " +
                                  "CREATE TABLE IF NOT EXISTS ocr(path TEXT PRIMARY KEY COLLATE NOCASE, modified INTEGER NOT NULL, size INTEGER NOT NULL, text TEXT NOT NULL); " +
                                  "CREATE INDEX IF NOT EXISTS ocr_stamp ON ocr(size, modified);";
                cmd.ExecuteNonQuery();
                _ready = true;
            }
        return c;
    }

    private T Guard<T>(Func<T> work, T fallback)
    {
        try { return work(); }
        catch (Exception ex) when (MetaDb.IsCorrupt(ex)) { Reset(); return fallback; }
        catch (Exception ex) { Log.Warn("ocr.db: " + ex.Message); return fallback; }
    }

    private void Reset()
    {
        lock (_writeLock)
        {
            if (_reset) return;
            _reset = true; _ready = false;
            Log.Warn("ocr.db is damaged; starting a fresh one (pictures are read again)");
            SqliteConnection.ClearAllPools();
            foreach (var f in new[] { _file + "-wal", _file + "-shm", _file })
                try { File.Delete(f); } catch (IOException e) { Log.Warn(e.Message); }
        }
    }

    private int Write(string sql, params (string name, object value)[] values) => Guard(() =>
    {
        lock (_writeLock)
        {
            using var c = Open(); using var cmd = c.CreateCommand(); cmd.CommandText = sql;
            foreach (var (n, v) in values) cmd.Parameters.AddWithValue(n, v);
            return cmd.ExecuteNonQuery();
        }
    }, 0);

    public void Put(string path, long modified, long size, string text) =>
        Write("INSERT OR REPLACE INTO ocr(path, modified, size, text) VALUES($p,$m,$s,$t)", ("$p", path), ("$m", modified), ("$s", size), ("$t", text));

    /// <summary>The text kept for this version of the file; null when it hasn't been read.</summary>
    public string? Text(string path, long modified) => Guard(() =>
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT text FROM ocr WHERE path=$p AND modified=$m";
        cmd.Parameters.AddWithValue("$p", path); cmd.Parameters.AddWithValue("$m", modified);
        return cmd.ExecuteScalar() as string;
    }, null);

    /// <summary>Every file read so far: its stamp and whether text was found.</summary>
    public Dictionary<string, (long modified, long size, bool text)> Stamps() => Guard(() =>
    {
        var d = new Dictionary<string, (long, long, bool)>(StringComparer.OrdinalIgnoreCase);
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT path, modified, size, length(text) > 0 FROM ocr";
        using var r = cmd.ExecuteReader();
        while (r.Read()) d[r.GetString(0)] = (r.GetInt64(1), r.GetInt64(2), r.GetInt64(3) != 0);
        return d;
    }, new Dictionary<string, (long, long, bool)>(StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// The text of a moved or renamed file: the same size and modified time, under the same name, or one whose old path is
    /// gone (never asked of a sleeping drive).
    /// </summary>
    public string? FindMoved(string path, long modified, long size) => Guard(() =>
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT path, text FROM ocr WHERE size=$s AND modified=$m LIMIT 20";
        cmd.Parameters.AddWithValue("$s", size); cmd.Parameters.AddWithValue("$m", modified);
        using var r = cmd.ExecuteReader();
        string name = Path.GetFileName(path);
        while (r.Read())
        {
            string old = r.GetString(0);
            if (Path.GetFileName(old).Equals(name, StringComparison.OrdinalIgnoreCase)
                || !old.StartsWith("::", StringComparison.Ordinal) && !DriveState.IsAsleep(old) && !File.Exists(old))
                return r.GetString(1);
        }
        return null;
    }, (string?)null);

    /// <summary>Drops a file's text, or a folder's (a drive's "F:\" or "::key\") and everything under it.</summary>
    public void Remove(string path)
    {
        // ']' follows '\' in sort order, so the range is exactly the paths inside the folder
        Write("DELETE FROM ocr WHERE path=$p OR (path >= $p || '\\' AND path < $p || ']')", ("$p", path.TrimEnd('\\')));
    }

    public void MovePrefix(string from, string to) => Guard(() => MetaDb.MoveRows(Open, _writeLock, ["ocr"], from, to, null), 0L);

    public void Dispose() => SqliteConnection.ClearAllPools();
}
