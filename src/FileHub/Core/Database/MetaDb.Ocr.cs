using Microsoft.Data.Sqlite;

namespace FileHub.Core.Database;

/// <summary>Recognised text (ocr.db) in the content index: which PDFs have none of their own, and putting it in.</summary>
public sealed partial class MetaDb
{
    /// <summary>The recognised text kept for this version of a file: used when a PDF is stored with no text of its own, so
    /// the content pass (a touched file, a rebuild, a recovery) never wipes it.</summary>
    public Func<string, long, string?>? KeptText;

    // a contentless table can't be read back, but its docsize rows say which documents hold any word (sz x'00': none)
    private const string HasWords = "EXISTS(SELECT 1 FROM content_fts_docsize d WHERE d.id = m.rowid AND d.sz <> x'00')";

    /// <summary>PDFs the content pass read and found no text in: path, modified, size.</summary>
    public List<(string path, long modified, long size)> EmptyPdfs()
    {
        var list = new List<(string, long, long)>();
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT path, modified, size FROM content_meta m WHERE path LIKE '%.pdf' AND NOT {HasWords}";
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add((r.GetString(0), r.GetInt64(1), r.GetInt64(2)));
        return list;
    }

    /// <summary>Stores recognised text, except where this version of the file already has words in the index.</summary>
    public int PutOcr(IReadOnlyList<(string path, long modified, long size, string body)> rows)
    {
        if (rows.Count == 0) return 0;
        lock (_writeLock)
        {
            var missing = new List<(string, long, long, string)>();
            using (var c = Open())
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = $"SELECT 1 FROM content_meta m WHERE path=$p AND modified=$m AND {HasWords}";
                var p = cmd.Parameters.Add("$p", SqliteType.Text); var m = cmd.Parameters.Add("$m", SqliteType.Integer);
                foreach (var row in rows) { p.Value = row.path; m.Value = row.modified; if (cmd.ExecuteScalar() == null) missing.Add(row); }
            }
            if (missing.Count > 0) UpsertContentBatch(missing);
            return missing.Count;
        }
    }
}
