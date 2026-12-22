using Microsoft.Data.Sqlite;

namespace FileHub.Core.Database;

/// <summary>Has files of some types read again once, after an update that reads more out of them.</summary>
public sealed partial class MetaDb
{
    /// <summary>
    /// Marks every row of these types in "content_meta" or "props" as out of date, once per <paramref name="key"/>, so the next
    /// full pass reads the files again. What was found before stays searchable until then. In steps, so the write lock is only held briefly.
    /// </summary>
    public void RereadOnce(string key, string table, params string[] exts)
    {
        if (GetValue(key) != null) return;
        string types = string.Join(" OR ", exts.Select((_, i) => "path LIKE $e" + i));
        long max;
        using (var c = Open()) max = Scalar(c, $"SELECT coalesce(max(rowid), 0) FROM {table}");
        for (long from = 0; from <= max; from += 20_000)
            lock (_writeLock)
            {
                using var c = Open(); using var cmd = c.CreateCommand();
                cmd.CommandText = $"UPDATE {table} SET modified = 0 WHERE rowid >= $a AND rowid < $b AND ({types})";
                cmd.Parameters.AddWithValue("$a", from); cmd.Parameters.AddWithValue("$b", from + 20_000);
                for (int i = 0; i < exts.Length; i++) cmd.Parameters.AddWithValue("$e" + i, "%." + exts[i]);
                cmd.ExecuteNonQuery();
            }
        SetValue(key, "1");
    }
}
