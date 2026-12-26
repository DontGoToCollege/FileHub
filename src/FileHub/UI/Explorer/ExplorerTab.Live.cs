using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.Platform;
using FileHub.UI.Common;

namespace FileHub.UI.Explorer;

/// <summary>Keeps a tab's list current while it's open: what other programs change in the folder shown, and FileHub's own file work at once.</summary>
public sealed partial class ExplorerTab
{
    private System.IO.FileSystemWatcher? _watcher;
    private string? _watched;
    private System.Windows.Threading.DispatcherTimer? _changed;
    private int _told;   // 1: the timer runs, so further changes only note their time
    private long _firstChange, _lastChange;

    /// <summary>Keeps the shown folder current, like Windows' Explorer: files other programs add, remove, rename or
    /// write (a browser drop, a download, a move from another window) show up without F5. Changes are gathered for
    /// 300 ms of quiet, or a second when they never stop, then the folder reloads in place.</summary>
    private void WatchFolder(string path)
    {
        if (string.Equals(path, _watched, StringComparison.OrdinalIgnoreCase) && _watcher != null) return;
        StopWatching();
        if (IsVirtual || IsSearch || DriveState.IsAsleep(path) || !System.IO.Directory.Exists(path)) return;
        _changed ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(300), System.Windows.Threading.DispatcherPriority.Background,
            (_, _) => ReloadWhenDue(), System.Windows.Threading.Dispatcher.CurrentDispatcher);
        _changed.Stop();
        try
        {
            var w = new System.IO.FileSystemWatcher(path)
            {
                NotifyFilter = System.IO.NotifyFilters.FileName | System.IO.NotifyFilters.DirectoryName | System.IO.NotifyFilters.Size | System.IO.NotifyFilters.LastWrite,   // a same-size save too
                IncludeSubdirectories = false,
            };
            var timer = _changed;
            // only the first change of a run goes to the window's thread: a call for each held the lock of its message queue
            // so often that on a busy PC the window waited for it, up to 0.8 s at a time (2026-12-26)
            void Soon(object? s, EventArgs e)
            {
                long now = Environment.TickCount64;
                Volatile.Write(ref _lastChange, now);
                if (Interlocked.Exchange(ref _told, 1) == 0) timer.Dispatcher.Post(() => { _firstChange = now; timer.Interval = TimeSpan.FromMilliseconds(300); timer.Start(); });
            }
            w.Created += Soon; w.Deleted += Soon; w.Renamed += Soon; w.Changed += Soon;
            w.Error += (_, e) =>
            {
                if (e.GetException() is InternalBufferOverflowException) Soon(null, e);   // more changes than Windows could tell: it goes on watching
                else Log.Warn($"Folder watch stopped for {path}: {e.GetException().Message}");
            };
            w.EnableRaisingEvents = true;
            _watcher = w; _watched = path;
        }
        catch (Exception e) { Log.Warn($"Can't watch {path} for changes: {e.Message}"); }
    }

    private void ReloadWhenDue()
    {
        long now = Environment.TickCount64;
        if (IsLoading) _firstChange = now;   // a new reload would cancel this one: a slow folder would never show
        long wait = IsLoading ? 300 : ReloadIn(now, _firstChange, Volatile.Read(ref _lastChange));
        if (wait > 0) { _changed!.Interval = TimeSpan.FromMilliseconds(wait); return; }
        _changed!.Stop();
        Volatile.Write(ref _told, 0);   // before the reload, so a change during it brings the next one
        if (_watcher != null && string.Equals(_watched, _path, StringComparison.OrdinalIgnoreCase) && !IsSearch) Refresh();
    }

    /// <summary>How many ms until a changed folder reloads: 300 after its last change, but at most a second after the first.</summary>
    internal static long ReloadIn(long now, long first, long last) => Math.Max(0, Math.Min(last + 300, first + 1000) - now);

    private void StopWatching()
    {
        _changed?.Stop();
        Volatile.Write(ref _told, 0);
        if (_watcher == null) return;
        _watcher.EnableRaisingEvents = false;
        _watcher.Dispose();
        _watcher = null; _watched = null;
    }

    // ---------------------------------------------------------------- FileHub's own file work

    // paths FileHub's own work just removed: the index hears of them a moment later, so a search would list them again
    private static readonly ConcurrentDictionary<string, long> GoneAt = new(StringComparer.OrdinalIgnoreCase);
    private const int GoneMs = 30_000;
    private DispatcherTimer? _again;

    public static List<string> RecentlyGone => GoneAt.Keys.ToList();

    /// <summary>A copy's or move's files, where they were and where they went.</summary>
    public static IEnumerable<string> WithCopiesIn(string folder, IReadOnlyList<string> files) =>
        files.Concat(files.Select(f => System.IO.Path.Combine(folder, System.IO.Path.GetFileName(f.TrimEnd('\\')))));

    private static bool JustGone(string path)
    {
        if (GoneAt.IsEmpty) return false;
        for (string? p = path; p is { Length: > 3 }; p = System.IO.Path.GetDirectoryName(p))
            if (GoneAt.TryGetValue(p, out long at) && Environment.TickCount64 - at < GoneMs) return true;
        return false;
    }

    /// <summary>
    /// FileHub just did something with these paths (where things were and where they went, done or not): every open tab
    /// showing them changes at once, then re-reads to confirm. Goes by what the disk says now, so a failed or half-done action shows the truth.
    /// </summary>
    /// <param name="origin">The tab it was done in: always re-read.</param>
    /// <param name="ready">Runs just before the lists change (what to select in them).</param>
    public static async Task FilesTouched(IEnumerable<string> paths, ExplorerTab? origin = null, IReadOnlyDictionary<string, string>? renamed = null, Action? ready = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var touched = paths.Select(p => p.TrimEnd('\\')).Where(p => p.Length > 3).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var now = new Dictionary<string, FileItem?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, known, item) in await Task.Run(() => touched.AsParallel().Select(OnDisk).ToList())) if (known) now[path] = item;
        foreach (var (p, at) in GoneAt) if (Environment.TickCount64 - at >= GoneMs) GoneAt.TryRemove(p, out _);
        foreach (var (p, item) in now) if (item == null) GoneAt[p] = Environment.TickCount64; else GoneAt.TryRemove(p, out _);
        ready?.Invoke();
        foreach (var tab in Application.Current.Windows.OfType<ExplorerWindow>().SelectMany(w => w.Tabs).Select(t => t.Tab).ToList())
            _ = tab.PutIn(now, touched, renamed, tab == origin, sw);
    }

    private static (string Path, bool Known, FileItem? Item) OnDisk(string path)
    {
        if (path.StartsWith("::") || DriveState.IsAsleep(path)) return (path, false, null);
        try
        {
            var item = FileItem.FromInfo((File.GetAttributes(path) & FileAttributes.Directory) != 0 ? new DirectoryInfo(path) : new FileInfo(path));
            _ = item.TypeName;
            return (path, true, item);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return (path, true, null); }
        catch { return (path, false, null); }   // no access: the re-read decides
    }

    private async Task PutIn(IReadOnlyDictionary<string, FileItem?> now, List<string> touched, IReadOnlyDictionary<string, string>? renamed, bool origin, System.Diagnostics.Stopwatch sw)
    {
        bool results = IsSearch || _path.StartsWith(Tags.PlacePrefix);   // items from many folders: only what's listed changes
        string path = _path;
        if (!results && !touched.Any(p => string.Equals(System.IO.Path.GetDirectoryName(p)?.TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
        {
            if (origin) Refresh();
            return;
        }
        var shown = _items; string sortBy = _sortBy; bool desc = _sortDesc;
        var next = await Task.Run(() =>
        {
            var list = Merge(shown, results ? null : path, now, renamed, out bool sort);
            return list != null && (!sort || SortList(list, sortBy, desc, hurry: true)) ? list : null;
        });
        if (_path != path || results != (IsSearch || _path.StartsWith(Tags.PlacePrefix))) return;
        if (next != null && ReferenceEquals(_items, shown) && _sortBy == sortBy && _sortDesc == desc)
        {
            ShowInPlace(next);
            if (!results) Status = $"{next.Count:N0} items";
            if (App.TestMode) Log.Info($"List changed at once: {shown.Count} to {next.Count} items after {sw.ElapsedMilliseconds} ms in {(IsSearch ? "search " + SearchText : path)}");
        }
        if (!results) { Refresh(); return; }
        if (next == null && !origin) return;
        // results come from the index, which hears of the change in a moment
        _again ??= new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) =>
        {
            _again!.Stop();
            if (IsSearch && !IsLoading || _path.StartsWith(Tags.PlacePrefix)) Refresh();
        }, Dispatcher.CurrentDispatcher);
        _again.Stop(); _again.Start();
    }

    /// <summary>A listing with the touched items as they are now: gone ones out, new ones in (at the end: <paramref name="sort"/>), rows that
    /// didn't change kept. Null when nothing changes. Without a <paramref name="folder"/> (search results) nothing is added, but a renamed item keeps its row.</summary>
    internal static List<FileItem>? Merge(List<FileItem> shown, string? folder, IReadOnlyDictionary<string, FileItem?> now, IReadOnlyDictionary<string, string>? renamed, out bool sort)
    {
        sort = false;
        bool changed = false;
        var next = new List<FileItem>(shown.Count + 8);
        var here = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool UnderGone(string path)
        {
            while (System.IO.Path.GetDirectoryName(path) is { Length: > 3 } up) if (now.TryGetValue(path = up, out var n) && n == null) return true;
            return false;
        }
        foreach (var i in shown)
        {
            if (folder == null && renamed != null && renamed.TryGetValue(i.FullPath, out var to) && now.GetValueOrDefault(to) is { } moved) { next.Add(moved); changed = true; continue; }
            if (now.TryGetValue(i.FullPath, out var n))
            {
                if (n != null && SameFile(i, n)) next.Add(i);
                else { changed = true; if (n != null) { next.Add(n); sort |= folder != null; } }
                if (n != null) here.Add(i.FullPath);
            }
            else if (folder == null && UnderGone(i.FullPath)) changed = true;
            else next.Add(i);
        }
        if (folder != null)
        {
            var ex = AppSettings.Current.Explorer;
            foreach (var n in now.Values)
                if (n != null && !here.Contains(n.FullPath) && string.Equals(n.Location.TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                    && (ex.ShowHidden || !n.IsHidden) && (ex.ShowSystem || (n.Attributes & FileAttributes.System) == 0) && !CropFiles.IsTemp(n.FullPath))
                { next.Add(n); changed = sort = true; }
        }
        return changed ? next : null;
    }
}
