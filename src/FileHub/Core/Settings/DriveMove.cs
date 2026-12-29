using System.IO;

namespace FileHub.Core.Settings;

/// <summary>Saved paths follow a drive whose letter changes, or that is parked under "::key\" while another has its letter.</summary>
public static class DriveMove
{
    /// <summary>A path on a parked drive (its key holds '|', which no real place's name does).</summary>
    public static bool IsParked(string path) => path.StartsWith("::", StringComparison.Ordinal) && path.Contains('|');

    /// <summary>Which saved paths under <paramref name="from"/> stay when the drive there moves away: a drive of any kind can
    /// sit on the old letter by then (a stick, a share, one that isn't indexed), and what's on it is its own. A drive's root
    /// names the drive that moved, so it goes along. Each path is looked at once.</summary>
    // shortcut: a drive holding the same files (a mirror) keeps their entries, and nothing is known of one unplugged again;
    // tags would have to record their drive to do better
    public static Func<string, bool> Stays(string from)
    {
        bool taken = !from.StartsWith("::", StringComparison.Ordinal) && Directory.Exists(from);   // asked once: a gone share is slow
        var seen = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        return p => taken && p.Length > from.Length && p.StartsWith(from, StringComparison.OrdinalIgnoreCase) && seen.GetOrAdd(p, Path.Exists);
    }

    /// <summary>Rewrites the settings' paths under <paramref name="from"/> ("D:\" or "::key\") to <paramref name="to"/>.
    /// The user's paths that <paramref name="stays"/> names are left; FileHub's own index settings always follow the drive.</summary>
    public static void Apply(AppSettings s, string from, string to, Func<string, bool>? stays = null)
    {
        string Own(string p) => p.StartsWith(from, StringComparison.OrdinalIgnoreCase) ? to + p[from.Length..] : p;
        string New(string p) => stays?.Invoke(p) == true ? p : Own(p);
        // new lists, not changed in place: other threads may be reading the old ones
        List<string> All(List<string> list) => list.Select(New).ToList();
        // a whole drive listed to index or skip is a choice of letter, so it stays
        List<string> Below(List<string> list) => list.Select(p => p.Length > 3 ? Own(p) : p).ToList();

        var ex = s.Explorer;
        ex.StartLocation = New(ex.StartLocation);
        ex.QuickAccess = All(ex.QuickAccess);
        ex.RecentFolders = All(ex.RecentFolders);
        ex.LastTabs = All(ex.LastTabs);
        ex.FolderViews = Keys(ex.FolderViews, New);
        s.ContextMenu.FavoriteFolders = All(s.ContextMenu.FavoriteFolders);
        s.ContextMenu.FavoritePrograms = All(s.ContextMenu.FavoritePrograms);
        foreach (var item in s.ContextMenu.Items) item.Command = New(item.Command);
        // a destination's menu key is saved by its path ("#copy:E:\x")
        s.General.MenuKeys = Keys(s.General.MenuKeys, k => k.StartsWith('#') && k.IndexOf(':') is var i && i > 0 ? k[..(i + 1)] + New(k[(i + 1)..]) : k);
        foreach (var pin in s.StartMenu.Pinned.Concat(s.StartMenu.RecentApps)) pin.Path = New(pin.Path);
        if (s.Taskbar.Pins is { } pins) s.Taskbar.Pins = All(pins);
        s.Taskbar.TaskOrder = s.Taskbar.TaskOrder.Select(t => t.StartsWith("pin:", StringComparison.Ordinal) ? "pin:" + New(t[4..]) : New(t)).ToList();
        s.Associations = s.Associations.ToDictionary(kv => kv.Key, kv => New(kv.Value), StringComparer.OrdinalIgnoreCase);
        var ix = s.Index;
        ix.Roots = Below(ix.Roots);
        ix.Excludes = Below(ix.Excludes);
        ix.WebpDrives = Keys(ix.WebpDrives, Own);
        // a parked drive's compacting waits behind the drives that are here
        ix.CompactDrives = ix.CompactDrives.Select(Own).OrderBy(IsParked).ToList();
        ix.CompactCursor = Own(ix.CompactCursor);

        static Dictionary<string, T> Keys<T>(Dictionary<string, T> old, Func<string, string> at)
        {
            var moved = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in old.OrderBy(kv => at(kv.Key) != kv.Key)) moved[at(key)] = value;   // the moved drive's wins
            return moved;
        }
    }
}
