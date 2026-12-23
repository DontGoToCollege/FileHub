using System.Globalization;
using System.Text.Json;
using FileHub.Core.Search;
using FileHub.Platform;
using Microsoft.Data.Sqlite;

namespace FileHub.Core.Database;

/// <summary>
/// The numbers and texts search filters on, one "details" row (and "details_fts" row) per props row that has any, same
/// rowid. Filled by UpsertPropsBatch; deletes and moves of props rows are followed by triggers.
/// </summary>
public sealed partial class MetaDb
{
    private static readonly string[] NumberColumns = { "width", "height", "duration", "bitrate", "taken", "year" };

    // ph/nh NULL: the row moved to another path and HashMoved hasn't been over it yet
    private static readonly string DetailsSchema = $"""
        CREATE TABLE IF NOT EXISTS details(id INTEGER PRIMARY KEY, nh INTEGER, ph INTEGER, {string.Join(", ", NumberColumns.Select(n => n + " INTEGER"))}, lat REAL, lon REAL);
        {string.Concat(NumberColumns.Select(n => $"CREATE INDEX IF NOT EXISTS details_{n} ON details({n}, id, nh, ph) WHERE {n} IS NOT NULL;\n"))}
        CREATE INDEX IF NOT EXISTS details_place ON details(lat, id, lon, nh, ph) WHERE lat IS NOT NULL;
        CREATE INDEX IF NOT EXISTS details_moved ON details(id) WHERE ph IS NULL;
        CREATE VIRTUAL TABLE IF NOT EXISTS details_fts USING fts5({string.Join(", ", DetailTerm.TextKeys)}, content='', contentless_delete=1, prefix='2 3', tokenize='unicode61 remove_diacritics 2');
        CREATE TRIGGER IF NOT EXISTS details_gone AFTER DELETE ON props BEGIN
            DELETE FROM details WHERE id = old.rowid; DELETE FROM details_fts WHERE rowid = old.rowid;
        END;
        CREATE TRIGGER IF NOT EXISTS details_replaced BEFORE UPDATE OF path ON props BEGIN
            DELETE FROM details WHERE id IN (SELECT rowid FROM props WHERE path = new.path AND rowid <> old.rowid);
            DELETE FROM details_fts WHERE rowid IN (SELECT rowid FROM props WHERE path = new.path AND rowid <> old.rowid);
        END;
        CREATE TRIGGER IF NOT EXISTS details_moved AFTER UPDATE OF path ON props BEGIN
            UPDATE details SET nh = NULL, ph = NULL WHERE id = new.rowid;
        END;
        """;

    private static void ClearDetails(SqliteConnection c) => Exec(c, "DELETE FROM details; DROP TABLE details_fts;" + DetailsSchema);

    internal sealed record Details(long?[] Numbers, double? Lat, double? Lon, string?[] Texts);

    /// <summary>What a props row's json holds that can be filtered on; null when nothing does.</summary>
    internal static Details? ReadDetails(string json)
    {
        if (json.Length <= 2) return null;
        Dictionary<string, string>? p;
        try { p = JsonSerializer.Deserialize<Dictionary<string, string>>(json); }
        catch (JsonException) { return null; }
        if (p == null) return null;
        string? Get(string key) => p.GetValueOrDefault(key);
        // the shell's numbers may carry grouping spaces, commas, a unit or direction marks
        static long? Whole(string? s) => s != null && long.TryParse(new string(s.Where(char.IsAsciiDigit).ToArray()), out var n) ? n : null;
        static double? Degrees(string? s, double limit) =>
            s != null && double.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && Math.Abs(d) <= limit ? d : null;
        var numbers = new long?[]
        {
            Whole(Get("Width") ?? Get("FrameWidth")), Whole(Get("Height") ?? Get("FrameHeight")),
            Seconds(Get("Duration")), Whole(Get("Bitrate")), Taken(Get("DateTaken")), Whole(Get("Year")),
        };
        double? lat = Degrees(Get("Latitude"), 90), lon = Degrees(Get("Longitude"), 180);
        if (lat == null || lon == null) lat = lon = null;
        string camera = string.Join(' ', new[] { Get("CameraMaker"), Get("CameraModel") }.Where(s => s != null));
        var texts = new[] { Get("Artist"), Get("Album"), Get("Genre"), Get("Title"), Get("Author"), camera.Length > 0 ? camera : null };
        return lat == null && numbers.All(n => n == null) && texts.All(t => t == null) ? null : new Details(numbers, lat, lon, texts);
    }

    /// <summary>"1:02:03" or "3:05" as PropertyReader writes it, or the shell's own count of 100 ns.</summary>
    internal static long? Seconds(string? s)
    {
        if (s == null) return null;
        var parts = s.Split(':');
        long total = 0;
        foreach (var part in parts)
        {
            if (!long.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return null;
            total = total * 60 + n;
        }
        return parts.Length == 1 ? total / TimeSpan.TicksPerSecond : total;
    }

    /// <summary>UTC ticks of "2018/09/25:22:32:40.000" (how the shell writes a FILETIME), or of an ordinary date.</summary>
    internal static long? Taken(string? s)
    {
        if (s == null) return null;
        const DateTimeStyles utc = DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal;
        return DateTime.TryParseExact(s, "yyyy/MM/dd:HH:mm:ss.fff", CultureInfo.InvariantCulture, utc, out var d)
            || DateTime.TryParse(s, CultureInfo.InvariantCulture, utc, out d) || DateTime.TryParse(s, CultureInfo.CurrentCulture, utc, out d) ? d.Ticks : null;
    }

    private sealed class DetailsWriter : IDisposable
    {
        private readonly SqliteCommand _delete, _untext, _insert, _text;

        public DetailsWriter(SqliteConnection c, SqliteTransaction tx)
        {
            SqliteCommand Make(string sql, params string[] names)
            {
                var cmd = c.CreateCommand(); cmd.Transaction = tx; cmd.CommandText = sql;
                foreach (var n in names) cmd.Parameters.Add(new SqliteParameter { ParameterName = n, Value = DBNull.Value });
                return cmd;
            }
            _delete = Make("DELETE FROM details WHERE id=$r", "$r");
            _untext = Make("DELETE FROM details_fts WHERE rowid=$r", "$r");
            var columns = new[] { "id", "nh", "ph" }.Concat(NumberColumns).Concat(new[] { "lat", "lon" }).ToArray();
            _insert = Make($"INSERT INTO details({string.Join(",", columns)}) VALUES({string.Join(",", columns.Select(n => "$" + n))})", columns.Select(n => "$" + n).ToArray());
            var texts = new[] { "rowid" }.Concat(DetailTerm.TextKeys).ToArray();
            _text = Make($"INSERT INTO details_fts({string.Join(",", texts)}) VALUES({string.Join(",", texts.Select(n => "$" + n))})", texts.Select(n => "$" + n).ToArray());
        }

        public void Set(long rowid, string path, string json)
        {
            _delete.Parameters[0].Value = rowid;
            // only a row that had details can have text: an FTS delete for each new row is far dearer than the check
            if (_delete.ExecuteNonQuery() > 0) { _untext.Parameters[0].Value = rowid; _untext.ExecuteNonQuery(); }
            if (ReadDetails(json) is not { } d) return;
            int i = 0;
            void Put(object? value) => _insert.Parameters[i++].Value = value ?? DBNull.Value;
            Put(rowid); Put(DetailSet.NameHash(path)); Put(DetailSet.Hash(path));
            foreach (var n in d.Numbers) Put(n);
            Put(d.Lat); Put(d.Lon);
            _insert.ExecuteNonQuery();
            if (d.Texts.All(t => t == null)) return;
            _text.Parameters[0].Value = rowid;
            for (int k = 0; k < d.Texts.Length; k++) _text.Parameters[k + 1].Value = (object?)d.Texts[k] ?? DBNull.Value;
            _text.ExecuteNonQuery();
        }

        public void Dispose() { _delete.Dispose(); _untext.Dispose(); _insert.Dispose(); _text.Dispose(); }
    }

    /// <summary>
    /// One time: the details of rows indexed before there was such a table, from the json they already have (no file is
    /// read). In short steps with the place saved in each, so writes elsewhere barely wait and a restart carries on.
    /// </summary>
    public void FillDetails(CancellationToken ct, Action<long, long> progress, int step = 1000)
    {
        // a failure here must not stop the content indexer: it is logged, and the fill carries on at the next start
        try { Fill(ct, progress, step); }
        catch (Exception ex) when (ex is not OperationCanceledException && !IsCorrupt(ex)) { Log.Warn("File details for search filters not finished: " + ex.Message); }
    }

    private void Fill(CancellationToken ct, Action<long, long> progress, int step)
    {
        HashMoved();   // a drive's move cut short
        if (GetValue("details_done") != null) return;
        long total, done, cursor;
        cursor = long.TryParse(GetValue("details_cursor"), out var saved) ? saved : 0;
        using (var q = Open()) { total = Scalar(q, "SELECT count(*) FROM props"); done = Scalar(q, "SELECT count(*) FROM props WHERE rowid <= $c", null, cursor); }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // one connection for the whole fill, with a bigger page cache: the indexes get rows all over (2 MB made it 10x slower)
        using var c = Open();
        Exec(c, "PRAGMA cache_size=-65536; PRAGMA synchronous=NORMAL");
        using var restore = new Restore(() => Exec(c, "PRAGMA cache_size=-2000; PRAGMA synchronous=FULL"));   // the pool hands it out again
        while (!ct.IsCancellationRequested)
        {
            progress(done, total);
            int rows = 0;
            lock (_writeLock)
            {
                using var tx = c.BeginTransaction();
                var batch = new List<(long, string, string)>(step);
                using (var read = c.CreateCommand())
                {
                    read.Transaction = tx;
                    read.CommandText = "SELECT rowid, path, json FROM props WHERE rowid > $c ORDER BY rowid LIMIT " + step;
                    read.Parameters.AddWithValue("$c", cursor);
                    using var r = read.ExecuteReader();
                    while (r.Read()) batch.Add((r.GetInt64(0), r.GetString(1), r.GetString(2)));
                }
                using var writer = new DetailsWriter(c, tx);
                foreach (var (id, path, json) in batch) { writer.Set(id, path, json); cursor = id; }
                rows = batch.Count;
                using var save = c.CreateCommand(); save.Transaction = tx;
                save.CommandText = "INSERT OR REPLACE INTO kv(key, value) VALUES($k, $v)";
                save.Parameters.AddWithValue("$k", rows > 0 ? "details_cursor" : "details_done");
                save.Parameters.AddWithValue("$v", cursor.ToString(CultureInfo.InvariantCulture));
                save.ExecuteNonQuery();
                tx.Commit();
            }
            done += rows;
            if (rows == 0) { Log.Info($"File details ready for search filters: {total:N0} rows in {sw.Elapsed.TotalSeconds:F0} s"); return; }
            Thread.Sleep(5);   // lets a waiting writer in between steps
        }
    }

    private sealed record Restore(Action Run) : IDisposable { public void Dispose() => Run(); }

    /// <summary>Hashes the new paths of rows a drive's move re-keyed.</summary>
    private void HashMoved()
    {
        for (int n = 2000; n == 2000;)
            lock (_writeLock)
            {
                using var c = Open();
                using var tx = c.BeginTransaction();
                var batch = new List<(long, string?)>();
                using (var read = c.CreateCommand())
                {
                    read.Transaction = tx;
                    read.CommandText = "SELECT d.id, p.path FROM details d LEFT JOIN props p ON p.rowid = d.id WHERE d.ph IS NULL LIMIT 2000";
                    using var r = read.ExecuteReader();
                    while (r.Read()) batch.Add((r.GetInt64(0), r.IsDBNull(1) ? null : r.GetString(1)));
                }
                using var cmd = c.CreateCommand(); cmd.Transaction = tx;
                var pid = cmd.Parameters.Add("$r", SqliteType.Integer); var pn = cmd.Parameters.Add("$n", SqliteType.Integer); var pp = cmd.Parameters.Add("$p", SqliteType.Integer);
                foreach (var (id, path) in batch)
                {
                    pid.Value = id; pn.Value = path == null ? 0 : DetailSet.NameHash(path); pp.Value = path == null ? 0 : DetailSet.Hash(path);
                    cmd.CommandText = path == null ? "DELETE FROM details WHERE id=$r" : "UPDATE details SET nh=$n, ph=$p WHERE id=$r";
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
                n = batch.Count;
            }
    }

    /// <summary>The files a detail filter matches (all of them: no limit).</summary>
    public DetailSet SearchDetails(DetailTerm term, CancellationToken ct = default)
    {
        var set = new DetailSet();
        if (term.Match is "") return set;
        try
        {
            using var c = Open();
            using var interrupt = ct.Register(() => SQLitePCL.raw.sqlite3_interrupt(c.Handle));
            ct.ThrowIfCancellationRequested();
            using var cmd = c.CreateCommand();
            var near = term.Near;
            if (term.Match != null)
            {
                // CROSS JOIN: the text index leads
                cmd.CommandText = "SELECT d.nh, d.ph FROM details_fts f CROSS JOIN details d ON d.id = f.rowid WHERE details_fts MATCH $q AND d.ph IS NOT NULL";
                cmd.Parameters.AddWithValue("$q", term.Match);
            }
            else if (near is { } n)
            {
                double span = double.IsInfinity(n.Meters) ? 180 : n.Meters / 111_000 + 0.001;   // degrees of latitude
                cmd.CommandText = "SELECT nh, ph, lat, lon FROM details WHERE lat BETWEEN $a AND $b AND ph IS NOT NULL";
                cmd.Parameters.AddWithValue("$a", double.IsInfinity(n.Meters) ? -90 : n.Lat - span);
                cmd.Parameters.AddWithValue("$b", double.IsInfinity(n.Meters) ? 90 : n.Lat + span);
            }
            else
            {
                if (!NumberColumns.Contains(term.Column)) return set;
                cmd.CommandText = $"SELECT nh, ph FROM details WHERE {term.Column} BETWEEN $a AND $b AND ph IS NOT NULL";
                cmd.Parameters.AddWithValue("$a", term.Min); cmd.Parameters.AddWithValue("$b", term.Max);
            }
            // read first, then both sets at their full size, side by side: growing them while reading was half the time of a
            // filter with 400k files
            var names = new List<long>(); var paths = new List<long>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (near is { } p && !double.IsInfinity(p.Meters) && DetailTerm.Distance(p.Lat, p.Lon, r.GetDouble(2), r.GetDouble(3)) > p.Meters) continue;
                names.Add(r.GetInt64(0)); paths.Add(r.GetInt64(1));
            }
            static void Fill(HashSet<long> into, List<long> from) { into.EnsureCapacity(from.Count); foreach (long h in from) into.Add(h); }
            Parallel.Invoke(() => Fill(set.Names, names), () => Fill(set.Paths, paths));
        }
        catch (SqliteException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch (SqliteException ex) { Log.Warn("Details search failed: " + ex.Message); if (IsCorrupt(ex)) RecoverRequested = true; }
        return set;
    }
}
