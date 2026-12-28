namespace FileHub.Core.Settings;

/// <summary>Saved paths follow a drive whose letter changes, or that is parked under "::key\" while another has its letter.</summary>
public static class DriveMove
{
    /// <summary>A path on a parked drive (its key holds '|', which no real place's name does).</summary>
    public static bool IsParked(string path) => path.StartsWith("::", StringComparison.Ordinal) && path.Contains('|');

    /// <summary>Rewrites the settings' paths under <paramref name="from"/> ("D:\" or "::key\") to <paramref name="to"/>.</summary>
    public static void Apply(AppSettings s, string from, string to)
    {
        string New(string p) => p.StartsWith(from, StringComparison.OrdinalIgnoreCase) ? to + p[from.Length..] : p;
        // new lists, not changed in place: other threads may be reading the old ones
        List<string> All(List<string> list) => list.Select(New).ToList();
        // a whole drive listed to index or skip is a choice of letter, so it stays
        List<string> Below(List<string> list) => list.Select(p => p.Length > 3 ? New(p) : p).ToList();

        var ex = s.Explorer;
        ex.StartLocation = New(ex.StartLocation);
        ex.QuickAccess = All(ex.QuickAccess);
        ex.RecentFolders = All(ex.RecentFolders);
        ex.LastTabs = All(ex.LastTabs);
        ex.FolderViews = Keys(ex.FolderViews);
        s.ContextMenu.FavoriteFolders = All(s.ContextMenu.FavoriteFolders);
        s.ContextMenu.FavoritePrograms = All(s.ContextMenu.FavoritePrograms);
        foreach (var item in s.ContextMenu.Items) item.Command = New(item.Command);
        foreach (var pin in s.StartMenu.Pinned.Concat(s.StartMenu.RecentApps)) pin.Path = New(pin.Path);
        if (s.Taskbar.Pins is { } pins) s.Taskbar.Pins = All(pins);
        s.Taskbar.TaskOrder = s.Taskbar.TaskOrder.Select(t => t.StartsWith("pin:", StringComparison.Ordinal) ? "pin:" + New(t[4..]) : New(t)).ToList();
        s.Associations = s.Associations.ToDictionary(kv => kv.Key, kv => New(kv.Value), StringComparer.OrdinalIgnoreCase);
        var ix = s.Index;
        ix.Roots = Below(ix.Roots);
        ix.Excludes = Below(ix.Excludes);
        ix.WebpDrives = Keys(ix.WebpDrives);
        // a parked drive's compacting waits behind the drives that are here
        ix.CompactDrives = All(ix.CompactDrives).OrderBy(IsParked).ToList();
        ix.CompactCursor = New(ix.CompactCursor);

        Dictionary<string, T> Keys<T>(Dictionary<string, T> old)
        {
            var moved = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in old.OrderBy(kv => New(kv.Key) != kv.Key)) moved[New(key)] = value;   // the moved drive's wins
            return moved;
        }
    }
}
