using System.IO;
using FileHub.Platform;

namespace FileHub.Core.Indexing;

/// <summary>Changes the watchers didn't see (FileHub closed, an overflow): each drive is replayed from its change journal
/// or, where it can't be, listed again on its own. Also which drives are mounted disk images.</summary>
public sealed partial class IndexService
{
    /// <summary>
    /// Replays what changed since the last snapshot save from the NTFS change journals, drive by drive. Returns the roots
    /// that couldn't be replayed (FAT/exFAT, a folder root, a recreated or wrapped journal) and need listing again; null when
    /// the journals are no help at all (none saved yet, no admin rights), so the timed rebuild applies.
    /// </summary>
    private List<string>? CatchUpFromJournal()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var marks = UsnJournal.Load();
        if (marks.Count == 0) { Log.Info("No change journal positions saved: the timed rebuild applies"); return null; }
        var paths = new List<string>();
        var moves = new List<(string From, string To)>();
        var roots = Outermost(GetRoots());   // a folder root inside an indexed drive is covered by that drive's journal
        var relist = SplitCatchUp(roots, root =>
        {
            if (!marks.TryGetValue(root, out var mark) || UsnJournal.ChangedSince(root, mark, _lifetime.Token) is not { } changed) return false;
            paths.AddRange(changed.Paths);
            moves.AddRange(changed.Moves);
            return true;
        });
        if (relist == null) { Log.Info("Change journals need admin rights: the timed rebuild applies"); return null; }
        foreach (var p in paths) _monitor.Inject(new FsChange(ExistsOnDisk(p) ? FsChangeKind.Changed : FsChangeKind.Deleted, p));
        if (moves.Count > 0) Core.Shell.Tags.Moved(moves);
        Log.Info($"Caught up from the change journals: {paths.Count:N0} changed paths on {roots.Count - relist.Count} of {roots.Count} roots in {sw.ElapsedMilliseconds} ms" +
                 (relist.Count > 0 ? $"; no usable journal for {string.Join(", ", relist)}" : ""));
        return relist;
    }

    /// <summary>Runs <paramref name="replay"/> for each root; the ones it can't do (false or a failure) are returned.
    /// Null when the journals may not be opened at all.</summary>
    internal static List<string>? SplitCatchUp(IEnumerable<string> roots, Func<string, bool> replay)
    {
        var rest = new List<string>();
        foreach (var root in roots)
        {
            try { if (!replay(root)) rest.Add(root); }
            catch (UnauthorizedAccessException) { return null; }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { Log.Info($"Change journal of {root}: {e.Message}"); rest.Add(root); }
        }
        return rest;
    }

    /// <summary>The roots that aren't inside another one.</summary>
    internal static List<string> Outermost(IReadOnlyList<string> roots) =>
        roots.Where(r => !roots.Any(o => o.Length < r.Length && r.StartsWith(FileIndex.NormalizeDir(o), StringComparison.OrdinalIgnoreCase))).ToList();

    /// <summary>Lists these roots again, each on its own; the rest of the index stays as it is.</summary>
    private async Task RelistAsync(IReadOnlyList<string> roots)
    {
        if (roots.Count == 0) return;
        lock (_relistDue) _unlisted.UnionWith(roots);
        try { await _buildGate.WaitAsync(_lifetime.Token); } catch (OperationCanceledException) { return; }
        bool changed = false;
        HoldChanges();
        try
        {
            var index = Index;
            var wanted = GetRoots();
            foreach (var root in roots)
            {
                if (!wanted.Contains(root, StringComparer.OrdinalIgnoreCase) || !Directory.Exists(root)) { Log.Info($"Not listing {root} again: it is gone or no longer indexed"); Listed(root); continue; }
                int old = index.FindDirectory(root);
                // a folder root inside an indexed drive: re-read it in place
                if (old >= 0 && index[old].Parent >= 0) { AddPath(index, root.TrimEnd('\\')); Listed(root); changed = true; continue; }
                SetState(IndexState.Building, $"Indexing {root}…");
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var built = IndexBuilder.Build(new[] { root }, _settings.Index.Excludes, CrawlProgress(), _lifetime.Token, _runGate);
                // a listing that came back empty is a failed read, not an emptied drive: keep what there is
                if (built.LiveCount <= 1 && old >= 0 && index.Children(old).Length > 0) { Log.Warn($"Listing {root} again found nothing; keeping the old listing"); continue; }
                // beside the old one and swapped in: searches never find the drive empty, and no dead entries stay behind
                var next = old >= 0 ? index.Compacted(leaveOut: old) : index;
                next.Merge(built);
                Index = index = next;
                Listed(root);
                changed = true;
                Log.Info($"Listed {root} again: {built.LiveCount:N0} entries in {sw.Elapsed.TotalSeconds:F1}s");
            }
            if (changed) { _goodCount = index.LiveCount; _dirty = true; IndexChanged?.Invoke(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error("Listing a drive again failed", ex); }
        finally
        {
            lock (_applying) _building = false;
            ReplayPending();
            if (State == IndexState.Building) SetState(IndexState.Ready, $"{Index.LiveCount:N0} items");
            _buildGate.Release();
        }
        if (changed) await SaveAsync();

        void Listed(string root) { lock (_relistDue) _unlisted.Remove(root); }
    }

    // ------------------------------------------------------------------ overflows on drives without a journal

    private readonly Dictionary<string, DateTime> _relisted = new(StringComparer.OrdinalIgnoreCase);   // under _relistDue: last re-listing per root
    private readonly HashSet<string> _relistDue = new(StringComparer.OrdinalIgnoreCase);
    // under _relistDue: roots whose listing began and hasn't succeeded. The journal can't make up for what they missed, so the next
    // overflow lists them again, or the next start does
    private readonly HashSet<string> _unlisted = new(StringComparer.OrdinalIgnoreCase);
    private bool ListingFailed(string root) { lock (_relistDue) return _unlisted.Contains(root); }

    /// <summary>How long after an overflow its drive is listed again: once the burst is over, and never within 30 minutes of
    /// the last time.</summary>
    internal static TimeSpan RelistWait(DateTime now, DateTime last)
    {
        var cooling = last.AddMinutes(30) - now;
        return cooling > TimeSpan.FromSeconds(5) ? cooling : TimeSpan.FromSeconds(5);
    }

    private readonly TaskCompletionSource _caughtUp = new();   // the journals have been read at this start

    /// <summary>Roots still waiting to be listed again get no saved journal position, so the next start lists them if this run doesn't.</summary>
    private void DropDueMarks(Dictionary<string, UsnJournal.Mark> marks)
    {
        lock (_relistDue) foreach (var root in _relistDue.Concat(_unlisted)) marks.Remove(root);
    }

    /// <summary>Missed changes that no journal can make up for (an overflow): that drive is
    /// listed again. Overflows meanwhile join the waiting one; nothing schedules this periodically.</summary>
    private void OverflowRelist(string root)
    {
        TimeSpan wait;
        lock (_relistDue)
        {
            if (!_relistDue.Add(root)) return;
            wait = RelistWait(DateTime.UtcNow, _relisted.GetValueOrDefault(root));
        }
        Log.Warn($"Changes on {root} may have been missed: listing it again in {wait.TotalSeconds:F0} s");
        _ = Task.Run(async () =>
        {
            try
            {
                await _caughtUp.Task.WaitAsync(_lifetime.Token);   // listing again saves new journal positions: not before the old ones are read
                await Task.Delay(wait, _lifetime.Token);
                lock (_relistDue) { _relistDue.Remove(root); _relisted[root] = DateTime.UtcNow; }
                await RelistAsync(new[] { root });
            }
            catch (OperationCanceledException) { }
        });
    }

    /// <summary>Test mode (--test-relist): lists every root again so many times (0: none), then releases memory at once, which writes the memory line.</summary>
    public async Task TestRelistAsync(int times)
    {
        for (int i = 0; i < times; i++) await RelistAsync(GetRoots());
        Native.ReleaseMemory($"listing again {times} times");
    }

    // ------------------------------------------------------------------ mounted disk images

    /// <summary>Drops a drive's saved contents and thumbnails (set by App).</summary>
    public Action<string>? DropRows { get; set; }

    /// <summary>A mounted VHD/VHDX (bus 14 virtual, 15 file-backed virtual; Storage Spaces is 16). Never the Windows drive:
    /// in a virtual machine that one can look virtual too.</summary>
    internal static bool IsImageBus(int? bus, bool windowsDrive) => !windowsDrive && bus is 14 or 15;

    private static bool IsImageDrive(string root) =>
        IsImageBus(Native.DriveKind(root[0]).bus, string.Equals(root, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase));

    /// <summary>Takes disk images indexed by earlier versions out of drives.json, with their saved rows.</summary>
    private void ForgetImageDrives(IReadOnlyList<string> roots)
    {
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                // a drive listed by hand in Roots stays
                if (!drive.IsReady || roots.Contains(drive.Name, StringComparer.OrdinalIgnoreCase) || !IsImageDrive(drive.Name)) continue;
                if (DriveRegistry.Identify(drive.Name[0]) is not { } id || Drives.Find(id.key) is not { } d) continue;
                // an image cloned from a real drive has that drive's ID: its record and rows are the real one's
                if (!string.Equals(d.Letter, drive.Name[..1], StringComparison.OrdinalIgnoreCase) || roots.Any(r => DriveRegistry.Identify(r[0])?.key == id.key)) continue;
                Log.Info($"Drive {drive.Name[..2]} is a mounted disk image: left out of the index, its saved contents and thumbnails dropped");
                DropRows?.Invoke(d.RowsAt is { } at ? at + ":\\" : DriveRegistry.Parked(d));
                File.Delete(DriveRegistry.SetAsideFile(d));
                Drives.Drives.Remove(d);
            }
            catch (Exception ex) { Log.Warn($"Disk image {drive.Name}: {ex.Message}"); }
        }
    }
}
