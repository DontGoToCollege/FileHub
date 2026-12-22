using System.IO;
using FileHub.Platform;
using Microsoft.Data.Sqlite;

namespace FileHub.Core.Database;

/// <summary>
/// Thumbnail store (thumbs.db, beside meta.db): one 256 px image per picture, video, PDF or folder (JPEG, or PNG when
/// it has transparency), shown at every view size by scaling it down when read (0.3–0.5 ms). Its own file, so making
/// thousands of thumbnails never waits on the content index or the other way round, and it can be cleared alone.
/// Only a cache: a damaged file is simply started again. An empty image means "this file has no thumbnail".
/// </summary>
public sealed class ThumbDb : IDisposable
{
    public const int Size = 256;

    /// <summary>Stored when a thumbnail can't be made: tried once more on a later pass or view, and only a second failure
    /// for the same version of the file is kept as empty (no thumbnail). Video thumbnailers fail now and then on a busy drive.</summary>
    public static readonly byte[] Failed = { 0 };
    private readonly string _file;
    private readonly string _connString;
    private readonly object _writeLock = new();
    private int _resets;

    public ThumbDb(string file)
    {
        _file = file;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        _connString = new SqliteConnectionStringBuilder { DataSource = file, Cache = SqliteCacheMode.Private, Pooling = true }.ToString();
        _opened = new Task(() => Platform.StartupLog.Timed("thumbs.db opened", () =>
        {
            try { Init(); }
            catch (Exception ex) when (MetaDb.IsCorrupt(ex)) { ResetUnlocked(); }   // no lock: see MetaDb
        }));
        _opened.Start(TaskScheduler.Default);
    }

    private readonly Task _opened;

    private SqliteConnection Open()
    {
        if (Task.CurrentId != _opened.Id) _opened.GetAwaiter().GetResult();
        var c = new SqliteConnection(_connString); c.Open(); return c;
    }

    private void Init()
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        // auto_vacuum before the table exists: space from deleted thumbnails goes back to the disk in Maintain
        cmd.CommandText = "PRAGMA auto_vacuum=INCREMENTAL; PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; " +
                          "CREATE TABLE IF NOT EXISTS thumbs(path TEXT PRIMARY KEY COLLATE NOCASE, modified INTEGER NOT NULL, img BLOB NOT NULL);";
        cmd.ExecuteNonQuery();
    }

    /// <summary>Once (user_version 1, 0.3.76): videos stored as "no thumbnail" before retries existed get one more try.
    /// Scans the whole table, so it runs on the thumbnail pass's thread, not at startup.</summary>
    public void RetryOldVideoFailures() => Guard(() =>
    {
        lock (_writeLock)
        {
            using var c = Open(); using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA user_version"; if (Convert.ToInt64(cmd.ExecuteScalar()) >= 1) return true;
            cmd.CommandText = "UPDATE thumbs SET img = x'00' WHERE length(img) = 0 AND (" +
                              string.Join(" OR ", Core.Search.FileTypes.Groups["video"].Select(e => $"path LIKE '%.{e}'")) + ")";
            Log.Info($"thumbs.db: {cmd.ExecuteNonQuery():N0} videos without a thumbnail will be tried again");
            cmd.CommandText = "PRAGMA user_version = 1"; cmd.ExecuteNonQuery();
        }
        return true;
    }, false);

    /// <summary>Starts over with an empty file, once per run (a thumbnail cache has nothing worth saving).</summary>
    private void Reset() { lock (_writeLock) ResetUnlocked(); }

    private void ResetUnlocked()
    {
        if (_resets++ > 0) return;
        Log.Warn("thumbs.db is damaged; starting a fresh one (thumbnails are made again)");
        SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _file + "-wal", _file + "-shm", _file })   // the WAL first, so a fresh file never meets it
            for (int i = 0; ; i++)
            {
                try { File.Delete(f); break; }
                catch (IOException) when (i < 40) { Thread.Sleep(250); SqliteConnection.ClearAllPools(); }
            }
        Init();
    }

    private T Guard<T>(Func<T> work, T fallback)
    {
        try { return work(); }
        catch (Exception ex) when (MetaDb.IsCorrupt(ex)) { Reset(); return fallback; }
        catch (Exception ex) { Log.Warn("thumbs.db: " + ex.Message); return fallback; }
    }

    /// <summary>The stored thumbnail for this version of the file; null if none, empty if the file has no thumbnail.</summary>
    public byte[]? Get(string path, long modified) => Guard(() =>
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT img FROM thumbs WHERE path=$p AND modified=$m";
        cmd.Parameters.AddWithValue("$p", path); cmd.Parameters.AddWithValue("$m", modified);
        return cmd.ExecuteScalar() as byte[];
    }, null);

    /// <summary>Whatever is stored for this path, of any version (a sleeping drive: the last look beats none).</summary>
    public byte[]? GetAnyVersion(string path) => Guard(() =>
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT img FROM thumbs WHERE path=$p";
        cmd.Parameters.AddWithValue("$p", path);
        return cmd.ExecuteScalar() as byte[];
    }, null);

    public void Put(IReadOnlyCollection<(string path, long modified, byte[] img)> rows)
    {
        if (rows.Count == 0) return;
        Guard(() =>
        {
            lock (_writeLock)
            {
                using var c = Open(); using var tx = c.BeginTransaction(); using var cmd = c.CreateCommand(); cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO thumbs(path, modified, img) VALUES($p,$m,$i) ON CONFLICT(path) DO UPDATE SET modified=excluded.modified, " +
                                  "img=CASE WHEN excluded.img=x'00' AND thumbs.img=x'00' AND thumbs.modified=excluded.modified THEN x'' ELSE excluded.img END";   // second failure: no thumbnail
                var p = cmd.Parameters.Add("$p", SqliteType.Text); var m = cmd.Parameters.Add("$m", SqliteType.Integer); var i = cmd.Parameters.Add("$i", SqliteType.Blob);
                foreach (var r in rows) { p.Value = r.path; m.Value = r.modified; i.Value = r.img; cmd.ExecuteNonQuery(); }
                tx.Commit();
            }
            return true;
        }, false);
    }

    /// <summary>"path|modified" of every stored thumbnail, so a pass only makes the missing or outdated ones.</summary>
    public HashSet<string> LoadStamps() => Guard(() =>
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT path || '|' || modified FROM thumbs WHERE length(img) <> 1";   // Failed ones are tried again
        using var r = cmd.ExecuteReader();
        while (r.Read()) set.Add(r.GetString(0));
        return set;
    }, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Once, when FFmpeg is first in FileHub's library: every video's thumbnail is made again with it (Windows' thumbnailer
    /// had picked title cards and white flashes, 2026-12-11). Marked stale rather than deleted, so a folder shows the old
    /// picture until the new one is made.
    /// </summary>
    public void RedoVideosOnce() => Guard(() =>
    {
        lock (_writeLock)
        {
            using var c = Open(); using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA user_version"; if (Convert.ToInt64(cmd.ExecuteScalar()) >= 2) return true;
            cmd.CommandText = "UPDATE thumbs SET modified = 0 WHERE length(img) > 1 AND (" +
                              string.Join(" OR ", Core.Search.FileTypes.Groups["video"].Select(e => $"path LIKE '%.{e}'")) + ")";
            Log.Info($"thumbs.db: {cmd.ExecuteNonQuery():N0} video thumbnails will be made again with FFmpeg");
            cmd.CommandText = "PRAGMA user_version = 2"; cmd.ExecuteNonQuery();
        }
        return true;
    }, false);

    /// <summary>
    /// Once (application_id 1): PDF thumbnails made before form fields were drawn may show blank forms, so each is made
    /// again. Marked by a negated stamp: the old picture still serves a sleeping drive (GetAnyVersion) until the pass, or
    /// a view of the folder, reaches it on an awake one. Its own marker: user_version belongs to the video redos.
    /// </summary>
    public void RedoPdfsOnce() => Guard(() =>
    {
        lock (_writeLock)
        {
            using var c = Open(); using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA application_id"; if (Convert.ToInt64(cmd.ExecuteScalar()) >= 1) return true;
            using var tx = c.BeginTransaction(); cmd.Transaction = tx;
            cmd.CommandText = "UPDATE thumbs SET modified = -modified WHERE modified > 0 AND length(img) > 1 AND path LIKE '%.pdf'";
            Log.Info($"thumbs.db: {cmd.ExecuteNonQuery():N0} PDF thumbnails will be made again, with form fields");
            cmd.CommandText = "PRAGMA application_id = 1"; cmd.ExecuteNonQuery();
            tx.Commit();
        }
        return true;
    }, false);

    /// <summary>Every file that got no thumbnail is tried again (a decoder was added to FileHub's library).</summary>
    public void RetryFailed() => Guard(() =>
    {
        lock (_writeLock)
        {
            using var c = Open(); using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE thumbs SET img = x'00' WHERE length(img) = 0";
            Log.Info($"thumbs.db: {cmd.ExecuteNonQuery():N0} files without a thumbnail will be tried again");
        }
        return true;
    }, false);

    /// <summary>Drops a file's thumbnail, or a folder's and everything under it.</summary>
    public void Remove(string path) => Guard(() =>
    {
        lock (_writeLock)
        {
            using var c = Open(); using var cmd = c.CreateCommand();
            // ']' follows '\' in sort order, so the range is exactly the paths inside the folder
            cmd.CommandText = "DELETE FROM thumbs WHERE path=$p OR (path >= $p || '\\' AND path < $p || ']')";
            cmd.Parameters.AddWithValue("$p", path.TrimEnd('\\'));
            return cmd.ExecuteNonQuery();
        }
    }, 0);

    /// <summary>Drops thumbnails of files that no longer exist (deleted while FileHub wasn't running).</summary>
    public int Prune(Func<string, bool> stillThere) => Guard(() =>
    {
        var gone = new List<string>();
        using (var c = Open()) using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT path FROM thumbs";
            using var r = cmd.ExecuteReader();
            while (r.Read()) { var p = r.GetString(0); if (!stillThere(p)) gone.Add(p); }
        }
        if (gone.Count == 0) return 0;
        lock (_writeLock)
        {
            using var c = Open(); using var tx = c.BeginTransaction(); using var cmd = c.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM thumbs WHERE path=$p"; var p = cmd.Parameters.Add("$p", SqliteType.Text);
            foreach (var g in gone) { p.Value = g; cmd.ExecuteNonQuery(); }
            tx.Commit();
        }
        return gone.Count;
    }, 0);

    /// <summary>Re-keys every thumbnail under path prefix <paramref name="from"/> to <paramref name="to"/> (a drive under a new letter).</summary>
    public long MovePrefix(string from, string to, Action<long>? progress = null) =>
        Guard(() => MetaDb.MoveRows(Open, _writeLock, ["thumbs"], from, to, progress), 0L);

    /// <summary>Once: an index holding each thumbnail's size beside its path, so sizes per drive are read from it in well
    /// under a second instead of reading every image (~45 s). Building it reads the whole table, so it runs on the pass's thread.</summary>
    public void EnsureSizeIndex() => Guard(() =>
    {
        lock (_writeLock)
        {
            using var c = Open(); using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE name='thumbs_bytes'";
            if (Convert.ToInt64(cmd.ExecuteScalar()) > 0) return true;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            cmd.CommandText = "CREATE INDEX thumbs_bytes ON thumbs(path, length(img))"; cmd.ExecuteNonQuery();
            Log.Info($"thumbs.db: size index built in {sw.Elapsed.TotalSeconds:F0} s");
        }
        return true;
    }, false);

    /// <summary>Thumbnails (with a picture) and their bytes per drive ("F:" or a parked "::key\"); null until <see cref="EnsureSizeIndex"/> has run.</summary>
    public Dictionary<string, (long count, long bytes)>? BytesByDrive() => Guard(() =>
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE name='thumbs_bytes'";
        if (Convert.ToInt64(cmd.ExecuteScalar()) == 0) return null;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        cmd.CommandText = $"SELECT {MetaDb.DriveKeySql} k, sum(length(img) > 1), sum(length(img)) FROM thumbs INDEXED BY thumbs_bytes GROUP BY k";
        var d = new Dictionary<string, (long, long)>(StringComparer.OrdinalIgnoreCase);
        using (var r = cmd.ExecuteReader()) while (r.Read()) if (!r.IsDBNull(0)) d[r.GetString(0)] = (r.GetInt64(1), r.GetInt64(2));
        Log.Info($"thumbs.db: sizes by drive in {sw.ElapsedMilliseconds} ms");
        return d;
    }, null);

    /// <summary>Thumbnails with a picture under <paramref name="root"/> ("F:\\"), all or only those up to <paramref name="upTo"/> (from the size index).</summary>
    public long CountUnder(string root, string upTo = "") => Guard(() =>
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM thumbs INDEXED BY thumbs_bytes WHERE path >= $r AND path < $e AND length(img) > 1" + (upTo.Length > 0 ? " AND path <= $u" : "");
        cmd.Parameters.AddWithValue("$r", root); cmd.Parameters.AddWithValue("$e", root[..^1] + (char)(root[^1] + 1)); cmd.Parameters.AddWithValue("$u", upTo);
        return Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
    }, 0L);

    /// <summary>The next <paramref name="n"/> thumbnails with a picture under <paramref name="root"/> after path <paramref name="after"/>, in path order.</summary>
    public List<(string path, long modified)> PageUnder(string root, string after, int n) => Guard(() =>
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT path, modified FROM thumbs WHERE path >= $r AND path < $e AND path > $a AND length(img) > 1 ORDER BY path LIMIT $n";
        cmd.Parameters.AddWithValue("$r", root); cmd.Parameters.AddWithValue("$e", root[..^1] + (char)(root[^1] + 1));
        cmd.Parameters.AddWithValue("$a", after); cmd.Parameters.AddWithValue("$n", n);
        var list = new List<(string, long)>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add((r.GetString(0), r.GetInt64(1)));
        return list;
    }, new List<(string, long)>());

    public long Count() => Guard(() =>
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM thumbs WHERE length(img) > 1";
        return (long)(cmd.ExecuteScalar() ?? 0L);
    }, 0L);

    public long FileSize => File.Exists(_file) ? new FileInfo(_file).Length : 0;

    public void Clear() => Guard(() => { lock (_writeLock) { using var c = Open(); using var cmd = c.CreateCommand(); cmd.CommandText = "DELETE FROM thumbs"; cmd.ExecuteNonQuery(); } Maintain(); return true; }, false);

    /// <summary>Gives free space back to the disk (8 MB a step, keeping 16 MB for upcoming writes) and empties the WAL.</summary>
    public void Maintain() => Guard(() =>
    {
        using var c = Open();
        long Scalar(string sql) { using var cmd = c.CreateCommand(); cmd.CommandText = sql; return Convert.ToInt64(cmd.ExecuteScalar() ?? 0L); }
        while (Scalar("PRAGMA freelist_count") > 4096)
            lock (_writeLock) { using var cmd = c.CreateCommand(); cmd.CommandText = "PRAGMA incremental_vacuum(2048)"; cmd.ExecuteNonQuery(); }
        lock (_writeLock) { using var cmd = c.CreateCommand(); cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)"; cmd.ExecuteNonQuery(); }
        return true;
    }, false);

    public void Dispose() => SqliteConnection.ClearAllPools();
}
