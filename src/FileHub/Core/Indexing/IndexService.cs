using System.Collections.Concurrent;
using System.IO;
using FileHub.Core.Settings;
using FileHub.Platform;

namespace FileHub.Core.Indexing;

public enum IndexState { Idle, Loading, Building, Ready }

/// <summary>
/// Owns the live <see cref="FileIndex"/>: loads the snapshot at startup, (re)builds in the background,
/// applies file-system change events, and persists the snapshot. All public events fire on a
/// background thread; UI code must marshal.
/// </summary>
public sealed partial class IndexService : IDisposable
{
    private readonly AppSettings _settings;
    private readonly ChangeMonitor _monitor = new();
    private CancellationTokenSource? _buildCts;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<FsChange> _pendingDuringBuild = new();
    private volatile bool _building;
    private readonly SemaphoreSlim _buildGate = new(1, 1);
    private DateTime _lastSave = DateTime.MinValue;

    public FileIndex Index { get; private set; } = new(16);
    public IndexState State { get; private set; } = IndexState.Idle;
    private string _statusText = "Not indexed";
    public string StatusText { get => Paused ? "Paused · " + _statusText : _statusText; private set => _statusText = value; }

    /// <summary>Paused = crawling blocks and live changes queue up until resumed (runtime only).</summary>
    public bool Paused { get; private set; }
    private readonly ManualResetEventSlim _runGate = new(true);
    public bool RealTime => _settings.Index.RealTimeIndexing;
    public long ProgressCount { get; private set; }

    public event Action? IndexChanged;          // a rebuild, or a drive listed again, added or gone (Index alone can also be swapped for a compacted copy: keep the instance ids came from)
    public event Action? StatusChanged;         // state / progress text
    public event Action<string, bool>? FileChanged; // path, isDirectory (for content indexer)

    public IndexService(AppSettings settings) => _settings = settings;

    public void SetPaused(bool paused)
    {
        Paused = paused;
        if (paused) _runGate.Reset(); else _runGate.Set();
        Log.Info(paused ? "Indexing paused" : "Indexing resumed");
        StatusChanged?.Invoke();
    }

    /// <summary>Turns live file-system tracking on/off. Changes made while off are picked up by the next rebuild.</summary>
    public void SetRealTime(bool on)
    {
        _settings.Index.RealTimeIndexing = on;
        if (on) Watch(GetRoots()); else _monitor.Stop();
        Log.Info(on ? "Real-time indexing on" : "Real-time indexing off");
        StatusChanged?.Invoke();
    }

    /// <summary>The roots to index. Drives switched off are left out by their last-known letter (SyncDrives, which passes
    /// <paramref name="withExcluded"/>, checks each drive's partition instead).</summary>
    // shortcut: an explicit folder root on a switched-off drive is still indexed; filter Roots too if that ever matters
    public IReadOnlyList<string> GetRoots(bool withExcluded = false)
    {
        var roots = new List<string>();
        var off = _settings.Index.ExcludedDrives;
        var offLetters = withExcluded || off.Count == 0 ? new HashSet<string>() :
            Drives.Drives.Where(d => off.Contains(d.Key)).Select(d => d.Letter)
                .Except(Drives.Drives.Where(d => d.Online && !off.Contains(d.Key)).Select(d => d.Letter)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (_settings.Index.IndexAllFixedDrives)
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady) continue;
                    if ((d.DriveType == DriveType.Fixed || (d.DriveType == DriveType.Removable && _settings.Index.IndexRemovableDrives))
                        && !offLetters.Contains(d.Name[..1]) && !IsImageDrive(d.Name))
                        roots.Add(d.RootDirectory.FullName);
                }
                catch { }
            }
        }
        foreach (var r in _settings.Index.Roots)
        {
            if (string.IsNullOrWhiteSpace(r)) continue;
            var norm = FileIndex.NormalizeDir(r.Trim());
            if (!roots.Any(x => string.Equals(x, norm, StringComparison.OrdinalIgnoreCase) || string.Equals(FileIndex.NormalizeDir(x), norm, StringComparison.OrdinalIgnoreCase)))
                roots.Add(norm);
        }
        return roots;
    }

    /// <summary>The start-up catch-up and rebuild wait for this (the UI being up); loading the snapshot does not.</summary>
    public Task HeavyWorkAfter { get; set; } = Task.CompletedTask;

    public void Start()
    {
        Task.Run(async () =>
        {
            SetState(IndexState.Loading, "Loading index…");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var loaded = IndexStore.Load(Paths.IndexFile);
            if (loaded != null)
            {
                Index = loaded;
                _goodCount = loaded.LiveCount;
                _lastSave = DateTime.UtcNow; // the snapshot on disk is current; no need to re-save on the first watcher event
                // searchable now; Ready (which lets the content and thumbnail passes start) once the drives are matched up
                SetState(IndexState.Loading, $"{loaded.LiveCount:N0} items (snapshot)");
                IndexChanged?.Invoke();
                Log.Info($"Index snapshot loaded: {loaded.LiveCount:N0} entries in {sw.ElapsedMilliseconds} ms");
            }
            if (RealTime) Watch(GetRoots());
            _ = Task.Run(ConsumeChangesAsync);
            await Task.WhenAny(HeavyWorkAfter, Task.Delay(60_000));   // State stays Loading, so nothing is saved meanwhile

            var missed = loaded != null && _settings.Index.UseChangeJournal && !_settings.Index.RebuildOnStartup ? CatchUpFromJournal() : null;
            _caughtUp.TrySetResult();
            bool stale = loaded == null || loaded.LiveCount == 0   // never built (stopped during the first listing)
                         || _settings.Index.RebuildOnStartup
                         || missed == null && (DateTime.UtcNow - loaded.BuiltUtc).TotalHours >= Math.Max(1, _settings.Index.RebuildIntervalHours);
            await SyncDrivesAsync(crawl: !stale);   // a full rebuild follows anyway: no need to crawl new drives first
            _driveMask = string.Join("", Environment.GetLogicalDrives());
            _drivePoll = new Timer(_ => PollDrives(), null, 3000, 3000);
            if (stale) await RebuildAsync();
            else
            {
                SetState(IndexState.Ready, $"{Index.LiveCount:N0} items");
                if (missed != null) await RelistAsync(missed);
            }
        });
    }

    // ------------------------------------------------------------------ drives

    /// <summary>The drives FileHub knows by partition ID (drives.json).</summary>
    public DriveRegistry Drives { get; } = DriveRegistry.Load();

    /// <summary>Re-keys a drive's meta.db / thumbs.db rows from one path prefix to another, reporting rows moved (set by App).</summary>
    public Action<string, string, Action<long>>? MoveRows { get; set; }

    private Timer? _drivePoll;
    private string _driveMask = "";
    private volatile bool _syncQueued;

    // shortcut: watches drive letters only, so a drive swapped for another under the same letter within 3 s, or a card
    // put into an empty reader slot, is noticed at the next start; upgrade to WM_DEVICECHANGE if that ever matters
    private void PollDrives()
    {
        string mask = string.Join("", Environment.GetLogicalDrives());
        if (mask == _driveMask) return;
        _driveMask = mask;
        Log.Info("Drive letters changed: " + mask.Replace(":\\", ""));
        if (_syncQueued) return;
        _syncQueued = true;
        _ = Task.Run(() => SyncDrivesAsync(crawl: true));
    }

    /// <summary>Re-checks which drives are plugged in and switched on (after Include changes in Index &amp; database).</summary>
    public Task ResyncDrivesAsync() => SyncDrivesAsync(crawl: true);

    /// <summary>Drops a drive's set-aside file list and, unless <paramref name="keepRecord"/>, FileHub's record of it
    /// (Delete in Index &amp; database; its meta.db / thumbs.db rows are the caller's to delete).</summary>
    public async Task ForgetDriveAsync(string key, bool keepRecord)
    {
        await _buildGate.WaitAsync(_lifetime.Token);
        try
        {
            if (Drives.Find(key) is not { } d) return;
            try { File.Delete(DriveRegistry.SetAsideFile(d)); } catch { }
            if (!keepRecord) Drives.Drives.Remove(d);
            Drives.Save();
        }
        finally { _buildGate.Release(); }
    }

    private async Task SyncDrivesAsync(bool crawl)
    {
        try { await _buildGate.WaitAsync(_lifetime.Token); } catch (OperationCanceledException) { return; }
        _syncQueued = false;
        HoldChanges();
        try { SyncDrives(crawl); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error("Drive check failed", ex); }
        finally
        {
            lock (_applying) _building = false;
            ReplayPending();
            if (State != IndexState.Ready && State != IndexState.Loading) SetState(IndexState.Ready, $"{Index.LiveCount:N0} items");
            _buildGate.Release();
        }
    }

    /// <summary>
    /// Matches the drives plugged in now to the ones FileHub knows by partition ID. A known drive under another letter (or
    /// on another PC) keeps its file list, contents and thumbnails, moved to the new letter, and only it is re-read for
    /// changes; an unplugged one is set aside, not wiped; a new drive or folder root is crawled on its own.
    /// </summary>
    private void SyncDrives(bool crawl)
    {
        ContentIndexer.ForgetDrives();
        var roots = GetRoots(withExcluded: true).ToList();
        ForgetImageDrives(roots);
        var index = Index;
        var present = new Dictionary<char, (string key, string label, string kind)>();
        // a clone shares its original's ID: the letter the drive was last seen under keeps it, the other counts as new
        var found = roots.Where(r => r.Length == 3 && r[1] == ':').Select(r => (letter: char.ToUpperInvariant(r[0]), id: DriveRegistry.Identify(r[0])))
            .Where(x => x.id != null).OrderBy(x => Drives.Find(x.id!.Value.key)?.Letter == x.letter.ToString() ? 0 : 1).ToList();
        // a drive switched off is handled as if unplugged: its file list is set aside and its contents and thumbnails kept
        foreach (var (letter, id) in found.Where(x => _settings.Index.ExcludedDrives.Contains(x.id!.Value.key)).ToList())
        {
            found.RemoveAll(x => x.letter == letter);
            roots.RemoveAll(r => r.Length == 3 && char.ToUpperInvariant(r[0]) == letter);
            if (Drives.Find(id!.Value.key) is { } off) { off.Letter = letter.ToString(); off.Label = id.Value.label; off.Kind = id.Value.kind; }
        }
        foreach (var (letter, id) in found)
        {
            var p = id!.Value;
            if (present.Values.Any(o => o.key == p.key)) { Log.Warn($"Drive {letter}: same partition ID as another drive plugged in (a clone?); treated as a new drive"); p.key += "#" + letter; }
            present[letter] = p;
        }
        string? KeyAt(string letter) => present.TryGetValue(letter[0], out var p) ? p.key : null;

        bool changed = false;
        var aside = new Dictionary<string, FileIndex>();
        // 1. each known drive leaves a letter that now holds another drive (or none)
        foreach (var d in Drives.Drives)
        {
            d.Online = false;
            if (d.IndexAt is { } at && KeyAt(at) != d.Key)
            {
                int root = index.FindDirectory(at + ":\\");
                if (root >= 0 && index[root].Parent < 0)
                {
                    aside[d.Key] = index.ExtractRoot(root);
                    index.RemoveRoot(root);
                    Log.Info($"Drive {at}: ({d.Label}) gone; its {aside[d.Key].LiveCount:N0} files are set aside");
                }
                d.IndexAt = null; changed = true;
            }
            // its saved contents and thumbnails stay under the letter unless another drive now has it
            if (d.RowsAt is { } rows && KeyAt(rows) is { } other && other != d.Key) { Move(rows + ":\\", DriveRegistry.Parked(d)); d.RowsAt = null; Drives.SaveRows(d); }
        }
        // 2. each drive plugged in comes back under its letter
        var refresh = new List<string>();
        foreach (var (letter, p) in present)
        {
            string at = letter.ToString(), root = at + ":\\";
            var d = Drives.Find(p.key);
            if (d == null)
            {
                // first sight: what's listed or stored under this letter and claimed by no other drive is this one's (that's how
                // the letter-keyed data of 0.3.38 and earlier is taken over)
                d = new DriveRecord { Key = p.key };
                if (!Drives.Drives.Any(o => o.RowsAt == at)) d.RowsAt = at;
                if (!Drives.Drives.Any(o => o.IndexAt == at) && index.FindDirectory(root) >= 0) d.IndexAt = at;
                Drives.Drives.Add(d);
                Log.Info($"Drive {at}: new to FileHub ({p.label}, {p.kind}, {p.key})");
                changed = true;
            }
            d.Letter = at; d.Label = p.label; d.Kind = p.kind; d.LastSeenUtc = DateTime.UtcNow; d.Online = true;
            if (d.RowsAt != at) { Move(d.RowsAt is { } was ? was + ":\\" : DriveRegistry.Parked(d), root); d.RowsAt = at; Drives.SaveRows(d); }
            if (d.IndexAt != at)
            {
                int stale = index.FindDirectory(root);
                if (stale >= 0 && index[stale].Parent < 0) index.RemoveRoot(stale);   // listed under this letter, but no known drive's
                string file = DriveRegistry.SetAsideFile(d);
                var tree = aside.Remove(d.Key, out var t) ? t : IndexStore.Load(file);
                if (tree != null)
                {
                    index.Merge(tree, root);
                    refresh.Add(root);
                    Log.Info($"Drive {at}: recognised ({p.label}); its {tree.LiveCount:N0} files are back, re-reading the drive for changes");
                }
                try { File.Delete(file); } catch { }
                d.IndexAt = at; changed = true;
            }
        }
        // drives still unplugged: their file lists wait on disk
        foreach (var (key, tree) in aside)
        {
            try
            {
                string file = DriveRegistry.SetAsideFile(Drives.Find(key)!);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                IndexStore.Save(tree, file);
            }
            catch (Exception ex) { Log.Warn("Set-aside file list not saved: " + ex.Message); }
        }
        // 3. roots no longer wanted go; new ones (a new drive, a folder added in Settings) are crawled on their own
        var wanted = new HashSet<string>(roots.Select(FileIndex.NormalizeDir), StringComparer.OrdinalIgnoreCase);
        foreach (int r in index.Roots.ToArray())
            if (!wanted.Contains(FileIndex.NormalizeDir(index.PathOf(r)))) { Log.Info($"Root {index.PathOf(r)} no longer indexed"); index.RemoveRoot(r); changed = true; }
        var live = index.Roots.Select(r => FileIndex.NormalizeDir(index.PathOf(r))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var toCrawl = wanted.Where(w => !live.Contains(w)).Concat(refresh).ToList();
        if (crawl && toCrawl.Count > 0)
        {
            SetState(IndexState.Building, $"Indexing {string.Join(", ", toCrawl)}…");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var built = IndexBuilder.Build(toCrawl, _settings.Index.Excludes, CrawlProgress(), _lifetime.Token, _runGate);
            foreach (var r in refresh) { int id = index.FindDirectory(r); if (id >= 0) index.RemoveRoot(id); }
            index.Merge(built);
            Log.Info($"Indexed {string.Join(", ", toCrawl)}: {built.LiveCount:N0} entries in {sw.Elapsed.TotalSeconds:F1}s");
            changed = true;
        }

        Drives.Save();
        if (!changed) return;
        if (index.MostlyDead) Index = index = index.Compacted();
        _goodCount = index.LiveCount;   // an unplugged drive is no reason to think the index broke (see SaveAsync)
        _dirty = true;
        IndexChanged?.Invoke();
        if (RealTime) Watch(roots);
        _ = SaveAsync();

        void Move(string from, string to)
        {
            if (MoveRows == null) return;
            static string Name(string prefix) => prefix.StartsWith("::") ? "storage" : prefix.TrimEnd('\\');
            string what = $"Moving saved contents and thumbnails {Name(from)} → {Name(to)}";
            SetState(IndexState.Building, what + "…");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            long shown = 0;
            MoveRows(from, to, n =>
            {
                if (sw.ElapsedMilliseconds - shown < 250) return;
                shown = sw.ElapsedMilliseconds;
                StatusText = $"{what}: {n:N0} rows"; StatusChanged?.Invoke();
            });
            Log.Info($"Drive data moved {from} -> {to} in {sw.ElapsedMilliseconds} ms");
        }
    }

    private IProgress<IndexProgress> CrawlProgress()
    {
        var counts = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        return new Progress<IndexProgress>(p =>
        {
            lock (counts) { counts[p.Root] = p.Entries; ProgressCount = counts.Values.Sum(); }
            StatusText = $"Indexing… {ProgressCount:N0} items";
            StatusChanged?.Invoke();
        });
    }

    public async Task RebuildAsync()
    {
        if (!await _buildGate.WaitAsync(2000)) return; // already building (DropDead holds this too, but for under a second)
        try
        {
            _buildCts?.Cancel();
            _buildCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            var ct = _buildCts.Token;
            _building = true;
            lock (_pendingDuringBuild) _pendingDuringBuild.Clear();
            var roots = GetRoots();
            SetState(IndexState.Building, "Indexing…");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var progress = CrawlProgress();
            FileIndex built;
            try
            {
                built = await Task.Run(() => IndexBuilder.Build(roots, _settings.Index.Excludes, progress, ct, _runGate), ct);
            }
            catch (OperationCanceledException)
            {
                // the old index stays: apply what changed meanwhile instead of dropping it
                lock (_applying) _building = false;
                ReplayPending();
                SetState(IndexState.Ready, $"{Index.LiveCount:N0} items");
                return;
            }

            Index = built;
            _goodCount = built.LiveCount;
            foreach (var d in Drives.Drives.Where(d => d.Online)) d.IndexAt = built.FindDirectory(d.Letter + ":\\") >= 0 ? d.Letter : null;
            Drives.Save();
            lock (_applying) _building = false;
            ReplayPending();
            SetState(IndexState.Ready, $"{built.LiveCount:N0} items");
            IndexChanged?.Invoke();
            Log.Info($"Index built: {built.LiveCount:N0} entries in {sw.Elapsed.TotalSeconds:F1}s");
            if (RealTime) Watch(roots);
            // the file table on disk can be a few seconds behind Windows' memory: replay what the journals saw since the
            // last save (before SaveAsync moves those positions on)
            // off this thread: a rebuild from the Hub or tray runs here on the window's thread, and the replay reads the disk
            if (_settings.Index.UseChangeJournal) await Task.Run(CatchUpFromJournal);
            await SaveAsync();
        }
        finally { lock (_applying) _building = false; _buildGate.Release(); }
    }

    private readonly object _applying = new();

    /// <summary>From here on live changes queue up (ReplayPending applies them once _building is off again); one being applied is
    /// finished first, so none lands in an index that is about to be replaced.</summary>
    private void HoldChanges() { lock (_applying) _building = true; }

    /// <summary>Swaps in a copy without the deleted entries once there are many. The change thread calls it between two batches,
    /// so it costs nothing until some 350,000 of 1.2M files have gone, and then ~0.5 s off the window's thread.</summary>
    private void DropDead()
    {
        if (!Index.MostlyDead || _building || !_buildGate.Wait(0)) return;   // a listing is at work: after a later batch
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int places = Index.Count;
            Index = Index.Compacted();
            Log.Info($"Index made again without deleted entries: {places:N0} → {Index.Count:N0} places in {sw.ElapsedMilliseconds} ms");
            Native.ReleaseMemorySoon("clearing out deleted entries");
        }
        catch (Exception e) { Log.Warn("Index not made again without deleted entries: " + e.Message); }   // no memory for a second copy: thrown on, it would end the change thread
        finally { _buildGate.Release(); }
    }

    private void ReplayPending()
    {
        List<FsChange> replay;
        lock (_pendingDuringBuild) { replay = _pendingDuringBuild.ToList(); _pendingDuringBuild.Clear(); }
        foreach (var c in replay)
            try { Apply(c); } catch (Exception ex) { Log.Warn("Apply change failed: " + ex.Message); }
    }

    private readonly SemaphoreSlim _saveGate = new(1, 1);

    public Task SaveAsync() => Task.Run(() =>
    {
        if (!_saveGate.Wait(0)) return; // a save is already running
        try
        {
            // never store an index that lost over half its entries through live changes: something went wrong
            // (that's how an empty index got saved once); keep the good snapshot and rebuild instead
            int live = Index.LiveCount;
            if (_goodCount > 10_000 && live < _goodCount / 2)
            {
                Log.Warn($"Index shrank from {_goodCount:N0} to {live:N0} entries without a rebuild; not saving it, rebuilding instead");
                if (!_building && !_lifetime.IsCancellationRequested) _ = Task.Run(RebuildAsync);
                return;
            }
            _dirty = false;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            // where each journal is now, read before the snapshot is written: the next start replays from here
            var marks = _settings.Index.UseChangeJournal ? UsnJournal.Read(GetRoots()) : null;
            IndexStore.Save(Index, Paths.IndexFile);
            if (marks != null) { DropDueMarks(marks); UsnJournal.Save(marks); }
            _lastSave = DateTime.UtcNow;
            _goodCount = live;
            Log.Info($"Index snapshot saved in {sw.ElapsedMilliseconds} ms");
        }
        catch (Exception ex) { Log.Error("Index save failed", ex); }
        finally { _saveGate.Release(); }
    });

    private volatile bool _dirty;   // live changes applied since the last snapshot save
    private volatile int _goodCount; // entries at the last load, build or save: the yardstick for "the index suddenly shrank"

    /// <summary>Called on exit: writes the snapshot if live changes would otherwise be lost (never while loading, so an empty index can't overwrite a good one).</summary>
    public void SaveIfChanged()
    {
        if (_dirty && State == IndexState.Ready) SaveAsync().Wait(10_000);
    }

    public void CancelBuild() => _buildCts?.Cancel();

    private void SetState(IndexState s, string text)
    {
        State = s; StatusText = text;
        StatusChanged?.Invoke();
    }

    // ------------------------------------------------------------------ change application

    private async Task ConsumeChangesAsync()
    {
        var reader = _monitor.Changes;
        try
        {
            while (await reader.WaitToReadAsync(_lifetime.Token))
            {
                // paused: leave changes queued in the channel until resumed
                while (Paused) await Task.Delay(250, _lifetime.Token);
                // coalesce: apps often fire many "Changed" events for the same file in a burst
                var changedSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int n = 0;
                while (n++ < 5000 && reader.TryRead(out var change))
                {
                    if (change.Kind == FsChangeKind.Changed && !changedSeen.Add(change.Path)) continue;
                    lock (_applying)
                    {
                        if (_building) { lock (_pendingDuringBuild) _pendingDuringBuild.Add(change); continue; }
                        try { Apply(change); } catch (Exception ex) { Log.Warn("Apply change failed: " + ex.Message); }
                    }
                }
                DropDead();
                // opportunistic snapshot save after activity, hourly: each one rewrites the whole snapshot (155 MB at 2.6M entries); exit saves too (0.3.131)
                if ((DateTime.UtcNow - _lastSave).TotalMinutes > 60 && State == IndexState.Ready) _ = SaveAsync();
            }
        }
        catch (OperationCanceledException) { }
    }

    private void Apply(FsChange c)
    {
        var index = Index;
        _dirty = true;
        switch (c.Kind)
        {
            case FsChangeKind.Created:
                AddPath(index, c.Path);
                break;
            case FsChangeKind.Deleted:
            {
                int id = index.FindByPath(c.Path);
                // a drive root can't be deleted: such an event is bogus, and removing the root would empty the whole index
                if (id >= 0 && index[id].Parent < 0) { Log.Warn("Ignored a delete event for drive root " + c.Path); break; }
                // still on disk: a late or bogus event (e.g. an app that deletes and re-creates a file while saving)
                if (id >= 0 && ExistsOnDisk(c.Path)) break;
                if (id >= 0) RemoveLogged(index, id, c.Path);
                FileChanged?.Invoke(c.Path, false);
                break;
            }
            case FsChangeKind.Changed:
            {
                int id = index.FindByPath(c.Path);
                if (id >= 0 && !index[id].IsDirectory)
                {
                    try
                    {
                        var fi = new FileInfo(c.Path);
                        if (fi.Exists) { index.Update(id, fi.Length, fi.LastWriteTimeUtc.Ticks, fi.Attributes); FileChanged?.Invoke(c.Path, false); }
                    }
                    catch { }
                }
                else if (id >= 0)
                {
                    // folder contents changed: keep its timestamp current so Explorer's index preview matches disk
                    try { var di = new DirectoryInfo(c.Path); if (di.Exists) index.Update(id, 0, di.LastWriteTimeUtc.Ticks, di.Attributes); } catch { }
                }
                else AddPath(index, c.Path);
                break;
            }
            case FsChangeKind.Renamed:
            {
                int id = c.OldPath != null ? index.FindByPath(c.OldPath) : -1;
                // the watcher reports the watched root as the old path when it lost the old name; treat it as a new item,
                // never as "the drive moved" (removing the root would empty the whole index)
                bool rootOld = id >= 0 && index[id].Parent < 0;
                if (rootOld) id = -1;   // common under load (thousands a day): not worth a log line
                string newName = Path.GetFileName(c.Path);
                if (id >= 0)
                {
                    bool isDir = index[id].IsDirectory;   // read before Remove frees the slot
                    string oldParent = Path.GetDirectoryName(c.OldPath!) ?? string.Empty;
                    string newParent = Path.GetDirectoryName(c.Path) ?? string.Empty;
                    if (string.Equals(oldParent, newParent, StringComparison.OrdinalIgnoreCase))
                    {
                        // safe-save (write temp, rename over the original): the original's entry would stay as a duplicate
                        int dup = index.FindByPath(c.Path);
                        if (dup >= 0 && dup != id) RemoveLogged(index, dup, c.Path);
                        index.Rename(id, newName);
                    }
                    else
                    {
                        // moved to another folder; only drop the old entry if it's really gone from the old place
                        if (!ExistsOnDisk(c.OldPath!)) RemoveLogged(index, id, c.OldPath!);
                        AddPath(index, c.Path);
                    }
                    FileChanged?.Invoke(c.Path, isDir);
                }
                else AddPath(index, c.Path);
                // a rename by any program keeps its colour tag, also on items the index leaves out (never the bogus root)
                if (c.OldPath != null && !rootOld && Path.GetDirectoryName(c.OldPath) != null) Core.Shell.Tags.Moved(new[] { (c.OldPath, c.Path) });
                // drop the old path's content rows (and a folder's children); skip case-only renames, which would re-add the old casing
                // never the bogus drive-root old path: the content pass would expand it into every file on the drive (0.3.34)
                if (c.OldPath != null && !rootOld && !string.Equals(c.OldPath, c.Path, StringComparison.OrdinalIgnoreCase))
                    FileChanged?.Invoke(c.OldPath, false);
                break;
            }
            case FsChangeKind.Overflow:
                // the changes Windows dropped are in the drive's change journal: replay them from where it was (no rebuild)
                if (_liveMarks.ContainsKey(c.Path) && !ListingFailed(c.Path))
                {
                    lock (_overflowed) { _overflowed.Add(c.Path); if (_replayRunning) break; _replayRunning = true; }
                    _ = Task.Run(ReplayOverflowsAsync);
                    break;
                }
                OverflowRelist(c.Path);
                break;
        }
    }

    // where each NTFS drive's change journal was when its watcher started or its last overflow was replayed (needs admin)
    private ConcurrentDictionary<string, UsnJournal.Mark> _liveMarks = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _overflowed = new(StringComparer.OrdinalIgnoreCase);   // roots waiting for a replay
    private bool _replayRunning;   // under _overflowed: one replay at a time, and a burst of overflows joins it

    private void Watch(IEnumerable<string> roots)
    {
        _liveMarks = new(UsnJournal.Read(roots), StringComparer.OrdinalIgnoreCase);   // read first: nothing between it and the watchers is missed
        _monitor.Watch(roots);
    }

    private async Task ReplayOverflowsAsync()
    {
        while (true)
        {
            try { await Task.Delay(2000, _lifetime.Token); } catch (OperationCanceledException) { return; }   // let the burst end: several overflows a second, one replay
            string[] roots;
            lock (_overflowed)
            {
                if (_overflowed.Count == 0) { _replayRunning = false; return; }
                roots = _overflowed.ToArray(); _overflowed.Clear();
            }
            foreach (var root in roots)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    // the position now, read before the journal: a change in between is replayed twice, never missed
                    if (!_liveMarks.TryGetValue(root, out var since) || !UsnJournal.Read(new[] { root }).TryGetValue(root, out var now)) { OverflowRelist(root); continue; }
                    // moved on first: when the old position is gone from the journal the drive is listed again, which makes up for everything
                    // until now. Left behind, no later overflow could be replayed either: all of C: again every half hour until the next start.
                    _liveMarks[root] = now;
                    var changed = UsnJournal.ChangedSince(root, since, _lifetime.Token);
                    if (changed == null) { OverflowRelist(root); continue; }
                    foreach (var p in changed.Value.Paths) _monitor.Inject(new FsChange(ExistsOnDisk(p) ? FsChangeKind.Changed : FsChangeKind.Deleted, p));
                    if (changed.Value.Moves.Count > 0) Core.Shell.Tags.Moved(changed.Value.Moves);
                    Log.Info($"Watcher overflow on {root}: replayed {changed.Value.Paths.Count:N0} changed paths from the change journal in {sw.ElapsedMilliseconds} ms");
                }
                catch (OperationCanceledException) { return; }
                catch (Exception e) { Log.Info($"Watcher overflow on {root}: change journal not usable ({e.Message})"); OverflowRelist(root); }
            }
        }
    }

    /// <summary>Test mode (--test-overflow): the watchers miss everything for <paramref name="seconds"/>, then report an overflow on the
    /// folder's drive as Windows does; logs whether the index then matches the folder's items on disk.</summary>
    public async Task TestOverflowAsync(string folder, int seconds)
    {
        folder = Path.GetFullPath(folder).TrimEnd('\\');
        _monitor.Stop();
        Log.Info($"Test overflow: watchers off for {seconds} s");
        await Task.Delay(seconds * 1000);
        _monitor.Watch(GetRoots());   // the journal positions stay where they were, as after a real overflow
        _monitor.Inject(new FsChange(FsChangeKind.Overflow, Path.GetPathRoot(folder)!));
        await Task.Delay(6000);   // the replay's 2 s wait, then the injected changes drain
        var onDisk = Directory.EnumerateFileSystemEntries(folder).ToList();
        int dir = Index.FindDirectory(folder);
        int stale = dir < 0 ? 0 : Index.Children(dir).Count(id => !ExistsOnDisk(Index.PathOf(id)));
        Log.Info($"Test overflow: {onDisk.Count(p => Index.FindByPath(p) >= 0)} of {onDisk.Count} items in {folder} are in the index; {stale} gone ones still listed");
    }

    private static bool ExistsOnDisk(string path)
    {
        try { return File.Exists(path) || Directory.Exists(path); } catch { return false; }
    }

    /// <summary>Removes an entry (a folder takes its contents with it) and logs any removal that takes a big bite out of the index.</summary>
    private static void RemoveLogged(FileIndex index, int id, string path)
    {
        int before = index.LiveCount;
        index.Remove(id);
        int gone = before - index.LiveCount;
        if (gone >= 10_000) Log.Warn($"Removing {path} took {gone:N0} entries out of the index ({before:N0} -> {index.LiveCount:N0})");
    }

    private void AddPath(FileIndex index, string path)
    {
        try
        {
            // live changes under an excluded folder stay out, as a rebuild leaves them
            if (IndexBuilder.InExcluded(path, _settings.Index.Excludes, _settings.Index.Roots)) return;
            int existing = index.FindByPath(path);
            // a listed folder reported as new may be another one moved in under its name (the old one's delete is ignored
            // because the path exists): list it afresh, or the index and the content search keep the old files
            if (existing >= 0 && index[existing].IsDirectory && index[existing].Parent >= 0 && Directory.Exists(path)) { index.Remove(existing); existing = -1; }
            if (existing >= 0)
            {
                // already listed (a re-created file, or a snapshot older than the change): refresh it and re-read its contents
                bool dir = index[existing].IsDirectory;
                if (!dir && File.Exists(path)) { var f = new FileInfo(path); index.Update(existing, f.Length, f.LastWriteTimeUtc.Ticks, f.Attributes); }
                FileChanged?.Invoke(path, dir);
                return;
            }
            string? parentPath = Path.GetDirectoryName(path);
            if (parentPath == null) return;
            int parent = index.FindDirectory(parentPath);
            if (parent < 0) return; // outside indexed roots or parent missing
            FileAttributes attrs;
            long size = 0, modified, created;
            if (Directory.Exists(path))
            {
                var di = new DirectoryInfo(path);
                attrs = di.Attributes; modified = di.LastWriteTimeUtc.Ticks; created = di.CreationTimeUtc.Ticks;
                int id = index.Add(di.Name, parent, 0, modified, created, attrs);
                if ((attrs & FileAttributes.ReparsePoint) == 0 && !IndexBuilder.IsExcluded(path, di.Name, _settings.Index.Excludes))
                    IndexBuilder.CrawlInto(index, path, id, _settings.Index.Excludes, _lifetime.Token);
                FileChanged?.Invoke(path, true);
            }
            else if (File.Exists(path))
            {
                var fi = new FileInfo(path);
                attrs = fi.Attributes; size = fi.Length; modified = fi.LastWriteTimeUtc.Ticks; created = fi.CreationTimeUtc.Ticks;
                index.Add(fi.Name, parent, size, modified, created, attrs);
                FileChanged?.Invoke(path, false);
            }
        }
        catch (FileNotFoundException) { }       // short-lived temp file already gone
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) { Log.Warn("AddPath failed for " + path + ": " + ex.Message); }
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _drivePoll?.Dispose();
        _buildCts?.Cancel();
        _monitor.Dispose();
    }
}
