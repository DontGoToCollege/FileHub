using FileHub.Platform;
using Microsoft.Data.Sqlite;

namespace FileHub.Core.Database;

/// <summary>Each folder's saved view (sort, columns, view mode, grouping): in meta.db, and all of them in memory so opening a folder never waits for the database.</summary>
public sealed partial class MetaDb
{
    // every saved view once _viewsLoaded; before that only those set this session (null = none saved)
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> _views = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _viewsLoaded;
    internal bool ViewsInMemory => _viewsLoaded;

    /// <summary>Part of opening the database, so no write can come in between.</summary>
    private void LoadViews()
    {
        try
        {
            using var c = Open(); using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT path, json FROM folder_views ORDER BY rowid DESC";   // the same folder in another case: the newest counts
            using var r = cmd.ExecuteReader();
            while (r.Read()) _views.TryAdd(r.GetString(0), r.GetString(1));   // one set while this ran is newer
            _viewsLoaded = true;
        }
        catch (SqliteException ex) { Log.Warn("Folder views stay in the database: " + ex.Message); }
    }

    public string? GetFolderView(string path)
    {
        if (_views.TryGetValue(path, out var json) || _viewsLoaded) return json;
        using var c = Open();
        if (_viewsLoaded) return _views.GetValueOrDefault(path);   // came in while Open waited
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
            if (!_views.TryGetValue(path, out json)) return;   // the newest (two saves waiting here may get the lock in either order); gone: all were just forgotten
            using var c = Open();
            using var cmd = c.CreateCommand();
            if (json == null) { cmd.CommandText = "DELETE FROM folder_views WHERE path=$p COLLATE NOCASE"; }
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
            using var put = c.CreateCommand();
            put.Transaction = tx;
            put.CommandText = "INSERT OR REPLACE INTO folder_views(path, json) VALUES($p,$j)";
            var pp = put.Parameters.Add("$p", SqliteType.Text);
            var pj = put.Parameters.Add("$j", SqliteType.Text);
            foreach (var path in paths)
            {
                string json = update(GetFolderView(path));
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
        lock (_writeLock) { using var c = Open(); Exec(c, "DELETE FROM folder_views"); _views.Clear(); }
    }

    /// <summary>The views under one prefix follow it to another, as MoveRows did with their rows (a drive under a new letter).</summary>
    private void MoveViews(string from, string to)
    {
        lock (_writeLock)
            foreach (var key in _views.Keys)
                if (key.StartsWith(from, StringComparison.OrdinalIgnoreCase) && _views.TryRemove(key, out var json)) _views[to + key[from.Length..]] = json;
    }
}
