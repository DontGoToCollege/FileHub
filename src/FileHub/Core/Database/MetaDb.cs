using System.IO;
using System.Text;
using FileHub.Platform;
using Microsoft.Data.Sqlite;

namespace FileHub.Core.Database;

/// <summary>
/// SQLite database (meta.db) holding everything the flat name index does not: full-text content,
/// extracted file properties/metadata, thumbnail cache, per-folder view settings and misc key/values.
/// </summary>
public sealed partial class MetaDb : IDisposable
{
    private readonly string _connString;
    private readonly string _file;
    private readonly object _writeLock = new();

    public MetaDb(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        _file = file;
        _connString = new SqliteConnectionStringBuilder { DataSource = file, Cache = SqliteCacheMode.Private, Pooling = true /* private cache + WAL: readers never wait on the content indexer's writes */ }.ToString();
        // opened on the side (at sign-in a 5 GB file can take seconds): whoever asks first waits in Open
        _opened = new Task(() => Platform.StartupLog.Timed("meta.db opened", () =>
        {
            try { Init(); }
            // no lock here: a writer holding it is waiting in Open for this very task, so nothing is writing
            catch (Exception ex) when (IsCorrupt(ex)) { RecoverUnlocked(); }
        }));
        _opened.Start(TaskScheduler.Default);
    }

    private readonly Task _opened;

    /// <summary>SQLite's "malformed" (11) or "not a database" (26): the file is damaged, and only a fresh one helps.</summary>
    public static bool IsCorrupt(Exception ex) => ex is SqliteException { SqliteErrorCode: 11 or 26 };

    /// <summary>Set when a search or write hits a damaged file; the content indexer then calls <see cref="Recover"/>.</summary>
    public volatile bool RecoverRequested;
    private int _recoveries;

    /// <summary>
    /// Replaces a damaged meta.db with a fresh one, with no action from the user. Everything in it can be rebuilt (the
    /// content indexer re-reads the files, thumbnails are made again) except folder views and saved values, which are
    /// carried over when they can still be read. Once per run, so a damage that keeps coming back can't loop re-indexing.
    /// </summary>
    public void Recover() { lock (_writeLock) RecoverUnlocked(); }

    private void RecoverUnlocked()
    {
        if (_recoveries++ > 0) { RecoverRequested = false; Log.Warn("meta.db is damaged again; not replacing it twice in one run"); return; }
        Log.Warn("meta.db is damaged ('malformed'); replacing it with a fresh one and re-indexing file contents");
        var views = new List<(string, string)>(); var values = new List<(string, string)>();
        void Salvage(string sql, List<(string, string)> into)
        {
            try
            {
                using var c = Open(); using var cmd = c.CreateCommand(); cmd.CommandText = sql;
                using var r = cmd.ExecuteReader();
                while (r.Read()) if (!r.IsDBNull(0) && !r.IsDBNull(1)) into.Add((r.GetString(0), r.GetString(1)));
            }
            catch (Exception ex) { Log.Warn("Could not carry over from the damaged meta.db: " + ex.Message); }
        }
        Salvage("SELECT path, json FROM folder_views", views);
        Salvage("SELECT key, value FROM kv WHERE key <> 'fts_v2_cursor'", values);
        SqliteConnection.ClearAllPools();
        // the WAL first: a fresh file must never meet the old file's WAL
        foreach (var f in new[] { _file + "-wal", _file + "-shm", _file })
            for (int i = 0; ; i++)
            {
                try { File.Delete(f); break; }
                catch (IOException) when (i < 40) { Thread.Sleep(250); SqliteConnection.ClearAllPools(); }   // a search may still have it open
            }
        Init();
        using (var c = Open())
        using (var tx = c.BeginTransaction())
        {
            foreach (var (p, j) in views) { using var cmd = c.CreateCommand(); cmd.Transaction = tx; cmd.CommandText = "INSERT OR REPLACE INTO folder_views(path, json) VALUES($p,$j)"; cmd.Parameters.AddWithValue("$p", p); cmd.Parameters.AddWithValue("$j", j); cmd.ExecuteNonQuery(); }
            foreach (var (k, v) in values) { using var cmd = c.CreateCommand(); cmd.Transaction = tx; cmd.CommandText = "INSERT OR REPLACE INTO kv(key, value) VALUES($k,$v)"; cmd.Parameters.AddWithValue("$k", k); cmd.Parameters.AddWithValue("$v", v); cmd.ExecuteNonQuery(); }
            tx.Commit();
        }
        RecoverRequested = false;
        Log.Info($"Fresh meta.db ready ({views.Count} folder views and {values.Count} saved values carried over); file contents are being re-indexed");
    }

    private void Init()
    {
        using var c = Open();
        // auto_vacuum only takes on a new file; older ones are switched by Maintain's one-time VACUUM
        Exec(c, "PRAGMA auto_vacuum=INCREMENTAL; PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA temp_store=MEMORY;");
        bool fresh = Scalar(c, "SELECT count(*) FROM sqlite_master WHERE name='content_fts'") == 0;
        Exec(c, $"""
            CREATE TABLE IF NOT EXISTS content_meta(path TEXT PRIMARY KEY, modified INTEGER NOT NULL, size INTEGER NOT NULL, indexed INTEGER NOT NULL);
            CREATE VIRTUAL TABLE IF NOT EXISTS content_fts USING {ContentFtsDef};
            CREATE TABLE IF NOT EXISTS props(path TEXT PRIMARY KEY, modified INTEGER NOT NULL, json TEXT NOT NULL);
            CREATE VIRTUAL TABLE IF NOT EXISTS props_fts USING fts5(path UNINDEXED, body, tokenize='unicode61 remove_diacritics 2');
            DROP TABLE IF EXISTS thumbs; -- 0.3.28: thumbnails live in thumbs.db; Maintain gives the space back
            CREATE TABLE IF NOT EXISTS folder_views(path TEXT PRIMARY KEY, json TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS kv(key TEXT PRIMARY KEY, value TEXT);
            """);
        Exec(c, DetailsSchema);
        if (fresh) Exec(c, "PRAGMA user_version = 2");
        else MigrateFtsToRowids(c);
    }

    /// <summary>
    /// Schema 2 content table: only the search index (FileHub never reads the text back; that stored copy was most of
    /// the 5 GB database) plus prefix indexes for the word starts in Index.ContentPrefix (3- and 4-letter by default), so
    /// as-you-type searches like "con" don't expand into every word that starts that way. contentless_delete keeps rowid
    /// DELETEs working. The setting only shapes a new table: a contentless one can't be rebuilt from itself.
    /// </summary>
    private static string ContentFtsDef => $"fts5(body, content='', contentless_delete=1, prefix='{Core.Settings.AppSettings.Current.Index.ContentPrefix}', tokenize='unicode61 remove_diacritics 2')";

    /// <summary>The word starts the content table was made with ("3 4", "" for none).</summary>
    public string ContentPrefixInUse()
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT sql FROM sqlite_master WHERE name='content_fts'";
        var m = System.Text.RegularExpressions.Regex.Match(cmd.ExecuteScalar() as string ?? "", @"prefix='([^']*)'");
        return m.Success ? m.Groups[1].Value : "";
    }

    /// <summary>
    /// Bytes the content search index takes, read instantly from FTS5's structure record (row 10: every segment's first
    /// and last leaf page; each leaf is one database page). Matched the file size within 1% on samples. -1 if unreadable.
    /// </summary>
    public long ContentIndexBytes()
    {
        try
        {
            using var c = Open(); using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT block FROM content_fts_data WHERE id=10";
            if (cmd.ExecuteScalar() is not byte[] d) return -1;
            int i = 4;
            bool v2 = d.Length > 8 && d[4] == 0xFF && d[5] == 0 && d[6] == 0 && d[7] == 1;   // contentless_delete's structure format
            if (v2) i += 4;
            long V()   // SQLite varint
            {
                ulong r = 0;
                for (int k = 0; k < 9; k++) { byte b = d[i++]; if (k == 8) return (long)((r << 8) | b); r = (r << 7) | (uint)(b & 0x7F); if (b < 0x80) break; }
                return (long)r;
            }
            long levels = V(); V(); V();   // levels, segments, write counter
            long pages = 0;
            for (long l = 0; l < levels; l++)
            {
                V(); long segs = V();   // merge count, segments on this level
                for (long s = 0; s < segs; s++) { V(); long first = V(), last = V(); pages += last - first + 1; if (v2) { V(); V(); V(); V(); V(); } }
            }
            return pages * Scalar(c, "PRAGMA page_size");
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or SqliteException) { return -1; }
    }

    private static long Scalar(SqliteConnection c, string sql, SqliteTransaction? tx = null, long cursor = 0)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx; cmd.CommandText = sql; cmd.Parameters.AddWithValue("$c", cursor);
        return cmd.ExecuteScalar() is long v ? v : -1;
    }

    /// <summary>
    /// One-time copy of a schema-1 content table into the schema-2 one, in short batches (writes elsewhere wait a
    /// second at most; searches keep using the old table until the swap). Resumes where it stopped after a restart.
    /// Runs on the content indexer's thread, the only writer of the content tables.
    /// </summary>
    public void UpgradeContentFts(CancellationToken ct, Action<long, long> progress)
    {
        long total;
        using (var c = Open()) { if (Scalar(c, "PRAGMA user_version") >= 2) return; total = Scalar(c, "SELECT count(*) FROM content_meta"); }
        Log.Info("Upgrading the content index to schema 2 (one time, in the background; search keeps working)");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long copied = 0;
        while (!ct.IsCancellationRequested)
        {
            lock (_writeLock)
            {
                using var c = Open();
                if (Scalar(c, "PRAGMA user_version") >= 2) return;   // ClearContent finished it meanwhile
                using var tx = c.BeginTransaction();
                Exec(c, $"CREATE VIRTUAL TABLE IF NOT EXISTS content_fts_v2 USING {ContentFtsDef}", tx);
                long cursor = Math.Max(0, Scalar(c, "SELECT CAST(value AS INTEGER) FROM kv WHERE key='fts_v2_cursor'", tx));
                long next = Scalar(c, "SELECT max(r) FROM (SELECT rowid AS r FROM content_fts WHERE rowid > $c ORDER BY rowid LIMIT 500)", tx, cursor);
                if (next < 0)
                {
                    Exec(c, "DROP TABLE content_fts; ALTER TABLE content_fts_v2 RENAME TO content_fts; DELETE FROM kv WHERE key='fts_v2_cursor'; PRAGMA user_version = 2;", tx);
                    tx.Commit();
                    Log.Info($"Content index upgraded: {copied:N0} documents copied in {sw.Elapsed.TotalSeconds:F0} s this run");
                    return;
                }
                using (var cmd = c.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "INSERT INTO content_fts_v2(rowid, body) SELECT rowid, body FROM content_fts WHERE rowid > $c AND rowid <= $n; INSERT OR REPLACE INTO kv(key, value) VALUES('fts_v2_cursor', $n);";
                    cmd.Parameters.AddWithValue("$c", cursor); cmd.Parameters.AddWithValue("$n", next);
                    copied += cmd.ExecuteNonQuery() - 1;   // minus the cursor row
                }
                tx.Commit();
                // documents done so far, this run and earlier ones (FTS rowid = content_meta rowid)
                progress(Scalar(c, "SELECT count(*) FROM content_meta WHERE rowid <= $c", null, next), total);
            }
        }
    }

    /// <summary>
    /// Keeps meta.db small and its search index tidy, with no action from the user: the content indexer runs it after
    /// each pass (every 30 min). A database from before 0.3.17 is switched once to incremental auto-vacuum (one VACUUM,
    /// seconds here; searches keep reading meanwhile). Each run then merges the FTS segments into one when more than
    /// 10 have built up (fewer segments = faster searches) and hands free pages back to the disk, every step a short
    /// write so thumbnails and folder views never wait long. <paramref name="between"/> runs after each step, outside the
    /// lock; false ends the merging and freeing early (the next run carries on from there).
    /// </summary>
    public void Maintain(CancellationToken ct, Func<bool> between)
    {
        using var c = Open();
        // after each step the other writers get as long as it took: retaking the lock at once kept them out, and a
        // 20-minute merge brought reading text in pictures to a stop (0.3.236)
        bool Step(string sql, out long changed)
        {
            var step = System.Diagnostics.Stopwatch.StartNew();
            lock (_writeLock)
            {
                long before = Scalar(c, "SELECT total_changes()");
                Exec(c, sql);
                changed = Scalar(c, "SELECT total_changes()") - before;
            }
            ct.WaitHandle.WaitOne((int)Math.Clamp(step.ElapsedMilliseconds, 15, 2000));
            return between() && !ct.IsCancellationRequested;
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long sizeBefore = new FileInfo(_file).Length;
        if (Scalar(c, "PRAGMA auto_vacuum") != 2)
        {
            Log.Info($"Compacting meta.db ({sizeBefore / 1e9:F2} GB, one time)");
            // temp_store=FILE: VACUUM builds its copy in the temp store, which must not be RAM for a multi-GB file
            lock (_writeLock) Exec(c, "PRAGMA auto_vacuum=INCREMENTAL; PRAGMA temp_store=FILE; VACUUM; PRAGMA temp_store=MEMORY;");
        }
        bool go = true;
        foreach (var t in new[] { "content_fts", "props_fts", "details_fts" })
        {
            if (!go || Scalar(c, $"SELECT count(DISTINCT segid) FROM {t}_idx") <= 10) continue;
            // a positive merge only joins segments of the same size (4 or more at a level): the negative one used before
            // worked towards a single segment, rewriting the whole multi-GB index every pass (100-480 s of heavy disk
            // reads every 30 min, 2026-12-11)
            for (long changed = 2; go && changed >= 2;)
                go = Step($"INSERT INTO {t}({t}, rank) VALUES('merge', 500)", out changed);
        }
        // keep up to 16 MB of free pages for upcoming writes; give the rest back 8 MB per step
        while (go && Scalar(c, "PRAGMA freelist_count") > 4096)
            go = Step("PRAGMA incremental_vacuum(2048)", out _);
        lock (_writeLock) Exec(c, "PRAGMA wal_checkpoint(TRUNCATE)");   // a VACUUM or big merge leaves a WAL as large as what it wrote
        long sizeAfter = new FileInfo(_file).Length;
        if (sizeBefore - sizeAfter > 16 << 20 || sw.ElapsedMilliseconds > 2000)
            Log.Info($"meta.db upkeep: {sizeBefore / 1e9:F2} → {sizeAfter / 1e9:F2} GB in {sw.Elapsed.TotalSeconds:F1} s");
    }

    /// <summary>
    /// Schema 1: each FTS row's rowid equals its content_meta / props rowid, so replacing or removing a file's
    /// text is a rowid lookup. Before, rows were found by the UNINDEXED path column: a full scan of every
    /// stored document per file, which made a full content pass take days. Existing rows are carried over.
    /// </summary>
    private static void MigrateFtsToRowids(SqliteConnection c)
    {
        using (var v = c.CreateCommand()) { v.CommandText = "PRAGMA user_version"; if (Convert.ToInt64(v.ExecuteScalar()) >= 1) return; }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        // CROSS JOIN keeps the FTS table as the outer loop (one scan); the meta side is a primary-key lookup
        cmd.CommandText = """
            CREATE VIRTUAL TABLE content_fts_new USING fts5(path UNINDEXED, body, tokenize='unicode61 remove_diacritics 2');
            INSERT INTO content_fts_new(rowid, path, body) SELECT m.rowid, f.path, f.body FROM content_fts f CROSS JOIN content_meta m ON m.path = f.path GROUP BY m.rowid;
            DROP TABLE content_fts;
            ALTER TABLE content_fts_new RENAME TO content_fts;
            CREATE VIRTUAL TABLE props_fts_new USING fts5(path UNINDEXED, body, tokenize='unicode61 remove_diacritics 2');
            INSERT INTO props_fts_new(rowid, path, body) SELECT m.rowid, f.path, f.body FROM props_fts f CROSS JOIN props m ON m.path = f.path GROUP BY m.rowid;
            DROP TABLE props_fts;
            ALTER TABLE props_fts_new RENAME TO props_fts;
            PRAGMA user_version = 1;
            """;
        try
        {
            cmd.ExecuteNonQuery();
            tx.Commit();
            Log.Info($"meta.db migrated to rowid-keyed full-text tables in {sw.ElapsedMilliseconds} ms");
        }
        catch (SqliteException ex)
        {
            // never block startup: start the content/metadata tables over; the indexer refills them
            Log.Error("meta.db migration failed; content and metadata will be re-indexed", ex);
            tx.Rollback();
            Exec(c, $"""
                DROP TABLE IF EXISTS content_fts_new; DROP TABLE IF EXISTS props_fts_new;
                DELETE FROM content_meta; DELETE FROM props; DROP TABLE content_fts; DROP TABLE props_fts;
                CREATE VIRTUAL TABLE content_fts USING {ContentFtsDef};
                CREATE VIRTUAL TABLE props_fts USING fts5(path UNINDEXED, body, tokenize='unicode61 remove_diacritics 2');
                PRAGMA user_version = 2;
                """);
        }
    }

    private SqliteConnection Open()
    {
        if (Task.CurrentId != _opened.Id) _opened.GetAwaiter().GetResult();
        var c = new SqliteConnection(_connString);
        c.Open();
        return c;
    }

    private static void Exec(SqliteConnection c, string sql, SqliteTransaction? tx = null)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    // ------------------------------------------------------------------ content / props

    public bool IsContentCurrent(string path, long modified, long size)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT modified, size FROM content_meta WHERE path=$p";
        cmd.Parameters.AddWithValue("$p", path);
        using var r = cmd.ExecuteReader();
        return r.Read() && r.GetInt64(0) == modified && r.GetInt64(1) == size;
    }

    /// <summary>
    /// During a content pass the search tables only collect new segments (no merging on each write, and up to 64 MB of
    /// text buffered before a segment is written): about twice as fast. Afterwards merging is back on, and Maintain
    /// (run after every pass) merges what built up. A pass cut short by a crash leaves it off until the next pass ends;
    /// Maintain still merges every 30 min meanwhile.
    /// </summary>
    public void BulkMode(bool on)
    {
        lock (_writeLock)
        {
            using var c = Open();
            foreach (var t in new[] { "content_fts", "props_fts" })
                Exec(c, $"INSERT INTO {t}({t}, rank) VALUES('automerge', {(on ? 0 : 4)}); INSERT INTO {t}({t}, rank) VALUES('crisismerge', {(on ? 64 : 16)}); INSERT INTO {t}({t}, rank) VALUES('hashsize', {(on ? 64 << 20 : 1 << 20)});");
        }
    }

    /// <summary>"path|modified" of these paths' content and props rows, like the Load…IndexedPaths sets but for a few paths.</summary>
    public (HashSet<string> content, HashSet<string> props) IndexedStamps(IEnumerable<string> paths)
    {
        var content = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var props = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var c = Open();
        using var a = c.CreateCommand(); a.CommandText = "SELECT modified FROM content_meta WHERE path=$p"; var ap = a.Parameters.Add("$p", SqliteType.Text);
        using var b = c.CreateCommand(); b.CommandText = "SELECT modified FROM props WHERE path=$p"; var bp = b.Parameters.Add("$p", SqliteType.Text);
        foreach (var path in paths)
        {
            ap.Value = bp.Value = path;
            if (a.ExecuteScalar() is long m) content.Add(path + "|" + m);
            if (b.ExecuteScalar() is long n) props.Add(path + "|" + n);
        }
        return (content, props);
    }

    public HashSet<string> LoadContentIndexedPaths()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT path || '|' || modified FROM content_meta";
        using var r = cmd.ExecuteReader();
        while (r.Read()) set.Add(r.GetString(0));
        return set;
    }

    public HashSet<string> LoadPropsIndexedPaths()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT path || '|' || modified FROM props";
        using var r = cmd.ExecuteReader();
        while (r.Read()) set.Add(r.GetString(0));
        return set;
    }

    public void UpsertContentBatch(IEnumerable<(string path, long modified, long size, string body)> rows)
    {
        lock (_writeLock)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            // upsert (not INSERT OR REPLACE) keeps the row's rowid, which is also its FTS rowid
            using var meta = c.CreateCommand(); meta.Transaction = tx;
            meta.CommandText = "INSERT INTO content_meta(path, modified, size, indexed) VALUES($p,$m,$s,$i) ON CONFLICT(path) DO UPDATE SET modified=excluded.modified, size=excluded.size, indexed=excluded.indexed RETURNING rowid";
            var mp = meta.Parameters.Add("$p", SqliteType.Text); var mm = meta.Parameters.Add("$m", SqliteType.Integer); var ms = meta.Parameters.Add("$s", SqliteType.Integer); var mi = meta.Parameters.Add("$i", SqliteType.Integer);
            using var del = c.CreateCommand(); del.Transaction = tx; del.CommandText = "DELETE FROM content_fts WHERE rowid=$r"; var dr = del.Parameters.Add("$r", SqliteType.Integer);
            // no path column: works on both the schema-1 table (path left empty) and the schema-2 contentless one
            using var ins = c.CreateCommand(); ins.Transaction = tx; ins.CommandText = "INSERT INTO content_fts(rowid, body) VALUES($r,$b)"; var ir = ins.Parameters.Add("$r", SqliteType.Integer); var ib = ins.Parameters.Add("$b", SqliteType.Text);
            long now = DateTime.UtcNow.Ticks;
            foreach (var (path, modified, size, body) in rows)
            {
                mp.Value = path; mm.Value = modified; ms.Value = size; mi.Value = now;
                long rowid = Convert.ToInt64(meta.ExecuteScalar());
                dr.Value = rowid; del.ExecuteNonQuery();
                // a scanned PDF has no text of its own: what was recognised in it goes in instead
                var words = string.IsNullOrWhiteSpace(body) && path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? KeptText?.Invoke(path, modified) ?? body : body;
                if (words.Length > 0) { ir.Value = rowid; ib.Value = words; ins.ExecuteNonQuery(); }
            }
            tx.Commit();
        }
    }

    public void UpsertPropsBatch(IEnumerable<(string path, long modified, string json, string text)> rows)
    {
        lock (_writeLock)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            using var meta = c.CreateCommand(); meta.Transaction = tx;
            meta.CommandText = "INSERT INTO props(path, modified, json) VALUES($p,$m,$j) ON CONFLICT(path) DO UPDATE SET modified=excluded.modified, json=excluded.json RETURNING rowid";
            var mp = meta.Parameters.Add("$p", SqliteType.Text); var mm = meta.Parameters.Add("$m", SqliteType.Integer); var mj = meta.Parameters.Add("$j", SqliteType.Text);
            using var del = c.CreateCommand(); del.Transaction = tx; del.CommandText = "DELETE FROM props_fts WHERE rowid=$r"; var dr = del.Parameters.Add("$r", SqliteType.Integer);
            using var ins = c.CreateCommand(); ins.Transaction = tx; ins.CommandText = "INSERT INTO props_fts(rowid, path, body) VALUES($r,$p,$b)"; var ir = ins.Parameters.Add("$r", SqliteType.Integer); var ip = ins.Parameters.Add("$p", SqliteType.Text); var ib = ins.Parameters.Add("$b", SqliteType.Text);
            using var details = new DetailsWriter(c, tx);
            foreach (var (path, modified, json, text) in rows)
            {
                mp.Value = path; mm.Value = modified; mj.Value = json;
                long rowid = Convert.ToInt64(meta.ExecuteScalar());
                dr.Value = rowid; del.ExecuteNonQuery();
                details.Set(rowid, path, json);
                if (text.Length > 0) { ir.Value = rowid; ip.Value = path; ib.Value = text; ins.ExecuteNonQuery(); }
            }
            tx.Commit();
        }
    }

    public void RemovePath(string path)
    {
        lock (_writeLock)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            // the path itself plus everything under it (a deleted/renamed folder); "\" < "]" makes the range an exact prefix match
            const string match = "(path=$p OR (path>=$lo AND path<$hi))";
            cmd.CommandText = $"""
                DELETE FROM content_fts WHERE rowid IN (SELECT rowid FROM content_meta WHERE {match}); DELETE FROM content_meta WHERE {match};
                DELETE FROM props_fts WHERE rowid IN (SELECT rowid FROM props WHERE {match}); DELETE FROM props WHERE {match};
                """;
            string dir = path.TrimEnd('\\');
            cmd.Parameters.AddWithValue("$p", path);
            cmd.Parameters.AddWithValue("$lo", dir + "\\");
            cmd.Parameters.AddWithValue("$hi", dir + "]");
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Deletes every content and metadata row under a path prefix (a drive's "F:\" or parked "::key\"), 500 rows a
    /// step so the content pass's writes never wait long.</summary>
    public long RemovePrefix(string prefix)
    {
        string dir = prefix.TrimEnd('\\');
        long removed = 0;
        foreach (var (table, fts) in new[] { ("content_meta", "content_fts"), ("props", "props_fts") })
            while (true)
                lock (_writeLock)
                {
                    using var c = Open(); using var cmd = c.CreateCommand();
                    cmd.CommandText = $"SELECT rowid FROM {table} WHERE path >= $lo AND path < $hi LIMIT 500";   // "\\" < "]": exactly the prefix
                    cmd.Parameters.AddWithValue("$lo", dir + "\\"); cmd.Parameters.AddWithValue("$hi", dir + "]");
                    var ids = new List<long>();
                    using (var r = cmd.ExecuteReader()) while (r.Read()) ids.Add(r.GetInt64(0));
                    if (ids.Count == 0) break;
                    string list = string.Join(",", ids);
                    Exec(c, $"DELETE FROM {fts} WHERE rowid IN ({list}); DELETE FROM {table} WHERE rowid IN ({list})");
                    removed += ids.Count;
                }
        return removed;
    }

    /// <summary>Content and metadata rows per drive: "F:" for a drive's letter, "::key\" for a parked drive.</summary>
    public Dictionary<string, long> RowsByDrive()
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT k, count(*) FROM (SELECT {DriveKeySql} k FROM content_meta UNION ALL SELECT {DriveKeySql} FROM props) GROUP BY k";
        var d = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        using var r = cmd.ExecuteReader();
        while (r.Read()) if (!r.IsDBNull(0)) d[r.GetString(0)] = r.GetInt64(1);
        return d;
    }

    /// <summary>A row's drive from its path, in SQL: "F:" or a parked "::key\".</summary>
    internal const string DriveKeySql = "CASE WHEN path LIKE '::%' THEN substr(path, 1, instr(path, '\\')) ELSE upper(substr(path, 1, 2)) END";

    public string? GetPropsJson(string path)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT json FROM props WHERE path=$p";
        cmd.Parameters.AddWithValue("$p", path);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>Photo "date taken" (UTC) for those of the paths the metadata indexer has one for.</summary>
    public Dictionary<string, DateTime> GetDatesTaken(IReadOnlyList<string> paths)
    {
        var result = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        // stored as the shell formats a FILETIME: "2018/09/25:22:32:40.000" (UTC)
        foreach (var (path, text) in GetPropValues(paths, "DateTaken"))
            if (DateTime.TryParseExact(text, "yyyy/MM/dd:HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var d))
                result[path] = d;
        return result;
    }

    /// <summary>One indexed file detail (e.g. "Artist", "Duration") for those of the paths that have it.</summary>
    public Dictionary<string, string> GetPropValues(IReadOnlyList<string> paths, string name)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^[A-Za-z]+$")) return result;
        try
        {
            using var c = Open();
            for (int i = 0; i < paths.Count; i += 500)
            {
                var chunk = paths.Skip(i).Take(500).ToList();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT path, json_extract(json, $jp) FROM props WHERE path IN (" + string.Join(",", chunk.Select((_, k) => "$p" + k)) + ") AND instr(json, $n) > 0";
                cmd.Parameters.AddWithValue("$jp", "$." + name);
                cmd.Parameters.AddWithValue("$n", "\"" + name + "\"");
                for (int k = 0; k < chunk.Count; k++) cmd.Parameters.AddWithValue("$p" + k, chunk[k]);
                using var r = cmd.ExecuteReader();
                while (r.Read()) if (!r.IsDBNull(1)) result[r.GetString(0)] = Convert.ToString(r.GetValue(1)) ?? "";
            }
        }
        catch (Exception ex) { Log.Warn($"{name} lookup failed: " + ex.Message); }
        return result;
    }

    /// <summary>
    /// Full-text search over file contents (and optionally extracted properties). Returns matching paths, best match
    /// first (FTS5 rank: a short note about the word beats a long licence file that mentions it once).
    /// </summary>
    public List<string> SearchContent(string userQuery, int limit, bool includeProps = true, CancellationToken ct = default)
    {
        var results = new List<string>();
        string match = ToFtsQuery(userQuery);
        if (match.Length == 0) return results;
        try
        {
            using var c = Open();
            // this connection is this search's alone; disposing the registration (before c) waits for a running interrupt
            using var interrupt = ct.Register(() => SQLitePCL.raw.sqlite3_interrupt(c.Handle));
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (table, meta) in includeProps ? new[] { ("content_fts", "content_meta"), ("props_fts", "props") } : new[] { ("content_fts", "content_meta") })
            {
                ct.ThrowIfCancellationRequested();   // an interrupt between two statements does nothing by itself
                using var cmd = c.CreateCommand();
                cmd.Parameters.AddWithValue("$q", match);
                cmd.Parameters.AddWithValue("$n", limit);
                // ranking scores every match, so a half-typed word in 50,000 files ("con") costs ~1 s. Past 5,000 matches
                // skip the rank (the caller still lists your documents first); counting stops there too (325k: 785 ms → 2).
                cmd.CommandText = $"SELECT count(*) FROM (SELECT 1 FROM {table} WHERE {table} MATCH $q LIMIT 5001)";
                bool rank = Convert.ToInt64(cmd.ExecuteScalar()) <= 5000;
                // the path comes from the meta table (same rowid); the FTS row has none (schema 2) or its whole text with it
                cmd.CommandText = rank
                    ? $"SELECT m.path FROM (SELECT rowid AS r, rank AS rk FROM {table} WHERE {table} MATCH $q ORDER BY rank LIMIT $n) x JOIN {meta} m ON m.rowid = x.r ORDER BY x.rk"
                    : $"SELECT m.path FROM (SELECT rowid AS r FROM {table} WHERE {table} MATCH $q LIMIT $n) x JOIN {meta} m ON m.rowid = x.r ORDER BY x.r";
                using var r = cmd.ExecuteReader();
                while (r.Read()) { var p = r.GetString(0); if (seen.Add(p)) results.Add(p); }
            }
        }
        catch (SqliteException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch (SqliteException ex) { Log.Warn("FTS query failed: " + ex.Message); if (IsCorrupt(ex)) RecoverRequested = true; }
        return results;
    }

    /// <summary>Turns free text into a safe FTS5 MATCH expression: each word becomes a quoted prefix token, quoted phrases stay phrases.</summary>
    public static string ToFtsQuery(string text)
    {
        var sb = new StringBuilder();
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length) break;
            string token;
            bool phrase = false;
            if (text[i] == '"')
            {
                int end = text.IndexOf('"', i + 1);
                if (end < 0) end = text.Length;
                token = text[(i + 1)..end];
                i = end + 1; phrase = true;
            }
            else
            {
                int start = i;
                while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
                token = text[start..i];
            }
            token = token.Replace("\"", "\"\"").Trim();
            if (token.Length == 0) continue;
            if (sb.Length > 0) sb.Append(' ');
            sb.Append('"').Append(token).Append('"');
            if (!phrase) sb.Append('*');
        }
        return sb.ToString();
    }

    public (long contentRows, long propsRows) Stats()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT (SELECT COUNT(*) FROM content_meta), (SELECT COUNT(*) FROM props)";
        using var r = cmd.ExecuteReader();
        return r.Read() ? (r.GetInt64(0), r.GetInt64(1)) : (0, 0);
    }

    /// <summary>Empties the content index (made again with the current ContentPrefix); metadataToo = false keeps the metadata.</summary>
    public void ClearContent(bool metadataToo = true)
    {
        lock (_writeLock)
        {
            using var c = Open();
            // recreated rather than emptied: also finishes a pending schema-2 upgrade
            Exec(c, $"""
                DROP TABLE IF EXISTS content_fts_v2; DROP TABLE content_fts; CREATE VIRTUAL TABLE content_fts USING {ContentFtsDef};
                DELETE FROM kv WHERE key='fts_v2_cursor'; PRAGMA user_version = 2;
                DELETE FROM content_meta;
                """);
            if (metadataToo) { ClearDetails(c); Exec(c, "DELETE FROM props_fts; DELETE FROM props;"); }
        }
    }

    // ------------------------------------------------------------------ folder views / kv

    // views set this session, read back at once: the write itself may wait behind a content-index write for a moment
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> _views = new(StringComparer.OrdinalIgnoreCase);

    public string? GetFolderView(string path)
    {
        if (_views.TryGetValue(path, out var json)) return json;
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT json FROM folder_views WHERE path=$p";
        cmd.Parameters.AddWithValue("$p", path);
        return cmd.ExecuteScalar() as string;
    }

    public void SetFolderView(string path, string? json)
    {
        _views[path] = json;
        lock (_writeLock)
        {
            json = _views[path];   // the newest: two saves waiting here may get the lock in either order
            using var c = Open();
            using var cmd = c.CreateCommand();
            if (json == null) { cmd.CommandText = "DELETE FROM folder_views WHERE path=$p"; }
            else { cmd.CommandText = "INSERT OR REPLACE INTO folder_views(path, json) VALUES($p,$j)"; cmd.Parameters.AddWithValue("$j", json); }
            cmd.Parameters.AddWithValue("$p", path);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Rewrites many folders' saved views in one transaction: <paramref name="update"/> gets each folder's current json
    /// (null = none saved) and returns the new one. Each folder keeps its own row, so later changes to one never touch the others.
    /// </summary>
    public void UpdateFolderViews(IReadOnlyList<string> paths, Func<string?, string> update)
    {
        lock (_writeLock)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            using var get = c.CreateCommand();
            get.Transaction = tx;
            get.CommandText = "SELECT json FROM folder_views WHERE path=$p";
            var gp = get.Parameters.Add("$p", Microsoft.Data.Sqlite.SqliteType.Text);
            using var put = c.CreateCommand();
            put.Transaction = tx;
            put.CommandText = "INSERT OR REPLACE INTO folder_views(path, json) VALUES($p,$j)";
            var pp = put.Parameters.Add("$p", Microsoft.Data.Sqlite.SqliteType.Text);
            var pj = put.Parameters.Add("$j", Microsoft.Data.Sqlite.SqliteType.Text);
            foreach (var path in paths)
            {
                string? old;
                if (!_views.TryGetValue(path, out old)) { gp.Value = path; old = get.ExecuteScalar() as string; }
                string json = update(old);
                pp.Value = path; pj.Value = json;
                put.ExecuteNonQuery();
                _views[path] = json;
            }
            tx.Commit();
        }
    }

    public List<string> ListFolderViews()
    {
        var list = new List<string>();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT path FROM folder_views ORDER BY path";
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    public void ClearFolderViews()
    {
        _views.Clear();
        lock (_writeLock) { using var c = Open(); Exec(c, "DELETE FROM folder_views"); }
    }

    public string? GetValue(string key)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT value FROM kv WHERE key=$k";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string;
    }

    public void SetValue(string key, string value)
    {
        lock (_writeLock)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT OR REPLACE INTO kv(key, value) VALUES($k,$v)";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", value);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Re-keys every row under path prefix <paramref name="from"/> to <paramref name="to"/> (a drive under a new letter).</summary>
    public long MovePrefix(string from, string to, Action<long>? progress = null)
    {
        long n = MoveRows(Open, _writeLock, ["content_meta", "props", "folder_views"], from, to, progress);
        HashMoved();
        _views.Clear();
        return n;
    }

    /// <summary>
    /// The prefix move behind MetaDb's and ThumbDb's MovePrefix: 500 rows per statement, so the write lock is only ever
    /// held briefly. Rowids stay (they're the FTS rowids); a row already at the new path is replaced.
    /// </summary>
    internal static long MoveRows(Func<SqliteConnection> open, object writeLock, string[] tables, string from, string to, Action<long>? progress)
    {
        long moved = 0;
        foreach (var table in tables)
            for (int n = 500; n == 500; moved += n, progress?.Invoke(moved))
                lock (writeLock)
                {
                    using var c = open(); using var cmd = c.CreateCommand();
                    // "\" < "]": the range is exactly the paths starting with the prefix
                    cmd.CommandText = $"UPDATE OR REPLACE {table} SET path = $to || substr(path, $len + 1) WHERE rowid IN (SELECT rowid FROM {table} WHERE path >= $from AND path < $hi LIMIT 500)";
                    cmd.Parameters.AddWithValue("$to", to); cmd.Parameters.AddWithValue("$from", from);
                    cmd.Parameters.AddWithValue("$hi", from[..^1] + "]"); cmd.Parameters.AddWithValue("$len", from.Length);
                    n = cmd.ExecuteNonQuery();
                }
        return moved;
    }

    public void Dispose() => SqliteConnection.ClearAllPools();
}
