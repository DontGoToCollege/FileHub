using System.IO;
using System.Text.Json;
using System.Threading.Channels;
using FileHub.Core.Database;
using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.Platform;
using ToRead = (int id, string? path, string ext, long modified, long size, bool content, bool meta, int drive);
using ContentRow = (string path, long modified, long size, string body);
using PropsRow = (string path, long modified, string json, string text);

namespace FileHub.Core.Indexing;

/// <summary>
/// Background full-text and metadata indexer. Walks the name index, extracts text from files with
/// whitelisted extensions (and unknown ones that look like text) and shell properties from media/documents,
/// and stores them in SQLite FTS5 tables. Re-indexes individual files when the watcher reports changes.
/// </summary>
public sealed partial class ContentIndexer : IDisposable
{
    private readonly IndexService _index;
    private readonly MetaDb _db;
    private readonly AppSettings _settings;
    private readonly CancellationTokenSource _cts = new();
    private readonly Channel<string> _changed = Channel.CreateUnbounded<string>();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Thread? _thread;
    private volatile bool _paused;

    private string _status = "Content indexing idle";
    public string StatusText => _status + _aside.Note;
    private readonly StepAside _aside = new();
    public long Processed { get; private set; }
    public long Candidates { get; private set; }
    public bool IsRunning { get; private set; }
    public event Action? StatusChanged;
    public event Action? PassFinished;
    private (char drive, int total, int start, int end)[] _driveRanges = [];

    /// <summary>Per drive, from the latest pass: files to read (done or not) and files still left. Empty before the first pass.</summary>
    public IReadOnlyList<(char drive, int total, int left)> DriveProgress() => Progress(_driveRanges, Processed);

    /// <summary>A drive's letter, or '\' for a network path.</summary>
    internal static char DriveLetter(string path) => path.Length > 1 && path[1] == ':' ? char.ToUpperInvariant(path[0]) : '\\';

    /// <summary>"NVMe", "SSD", "removable" or "hard drive" (also a network path or a drive Windows can't describe).</summary>
    internal static string KindName(string path) => DriveOf(path).rank switch { 0 => "NVMe", 1 => "SSD", 2 => "removable", _ => "hard drive" };

    /// <summary>Per drive: files wanted, and the first and last place of its files in a pass's drive-sorted to-do list (-1: none left).</summary>
    internal static (char drive, int total, int start, int end)[] DriveRanges(Dictionary<char, int> totals, int count, Func<int, char> letterAt)
    {
        var r = totals.ToDictionary(kv => kv.Key, kv => (total: kv.Value, start: -1, end: -1));
        for (int k = 0; k < count; k++)
        {
            char d = letterAt(k);
            if (r.TryGetValue(d, out var x)) r[d] = (x.total, x.start < 0 ? k : x.start, k);
        }
        // in the pass's order (drives with nothing left last), so the first one with files left is the one being worked on
        return r.OrderBy(kv => kv.Value.start < 0 ? int.MaxValue : kv.Value.start).Select(kv => (kv.Key, kv.Value.total, kv.Value.start, kv.Value.end)).ToArray();
    }

    /// <summary>Files left per drive once a pass has finished the first <paramref name="processed"/> places of its list.</summary>
    internal static IReadOnlyList<(char drive, int total, int left)> Progress((char drive, int total, int start, int end)[] ranges, long processed) =>
        ranges.Select(r => (r.drive, r.total, r.start < 0 ? 0 : (int)Math.Max(0, r.end + 1 - Math.Max(processed, r.start)))).ToList();

    public ContentIndexer(IndexService index, MetaDb db, AppSettings settings)
    {
        _index = index; _db = db; _settings = settings;
        _aside.Changed += () => StatusChanged?.Invoke();
        _index.IndexChanged += () => RequestFullPass();
        // folders too: a folder created, moved or renamed brings files whose contents aren't indexed under that path yet
        _index.FileChanged += (path, isDir) => { if (!CropFiles.IsTemp(path) && !path.EndsWith(Unzip.PartExt, StringComparison.OrdinalIgnoreCase)) _changed.Writer.TryWrite(path); };   // reading a half-written crop could stop it from replacing the original; an unzip's half files are gone at once, each costing a database clean-up
    }

    public bool Paused
    {
        get => _paused;
        set
        {
            _paused = value;
            // a pass still finishing the chunk it was reading (minutes on a hard drive) is not idle
            Status(value ? "Content indexing paused" : IsRunning ? "Content indexing resuming…" : "Content indexing idle");
            if (!value) RequestFullPass();   // pick up where the interrupted pass left off (already-indexed files are skipped)
        }
    }

    public void Start()
    {
        if (_thread != null) return;
        _thread = new Thread(Loop) { IsBackground = true, Name = "FileHub.ContentIndexer" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    private volatile bool _fullPassRequested;
    public void RequestFullPass() => _fullPassRequested = true;

    /// <summary>Video lengths the metadata pass already read ("24:24", "1:02:03"), for those of the paths it has.</summary>
    public Dictionary<string, string> Durations(IReadOnlyList<string> paths) => _db.GetPropValues(paths, "Duration");

    /// <summary>Empties the content index (seconds to minutes on a big one, so it says so) and starts reading every file again.</summary>
    public void ClearAndRebuild(bool metadataToo = true)
    {
        Status("Clearing the content index…");
        _db.ClearContent(metadataToo);   // also ends a schema-2 upgrade in progress: it checks the version every batch
        Status("Content index cleared; rebuilding…");
        RequestFullPass();
    }

    internal void Status(string s) { if (s == _status) return; _status = s; StatusChanged?.Invoke(); }

    private void Loop()
    {
        var ct = _cts.Token;
        var lastPass = DateTime.MinValue;
        var lastUpkeep = DateTime.MinValue;
        var lastDue = DateTime.MinValue;
        bool wroteSinceUpkeep = false;
        bool upgraded = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // a damaged meta.db (seen by a search or a write here) is replaced, then every file is read again
                if (_db.RecoverRequested) { Status("Repairing the content index…"); _db.Recover(); RequestFullPass(); Status("Content indexing idle"); }
                // one try per run: if it fails, indexing carries on with the old table (writes work on both) and it resumes next start
                if (!upgraded) _db.RereadOnce("reread_gps_1", "props", "jpg", "jpeg", "heic", "tif", "tiff", "webp");   // photo locations are read since 0.3.235
                if (!upgraded) _db.FillDetails(ct, (done, total) => Status($"Upgrading file details for search filters (one time, results incomplete) {done:N0} / {total:N0}"));
                if (!upgraded) { upgraded = true; _db.UpgradeContentFts(ct, (done, total) => Status($"Upgrading the content index (one time) {done:N0} / {total:N0}")); Status("Content indexing idle"); }
                if (lastPass == DateTime.MinValue) _db.RereadOnce("reread_office_1", "content_meta", "docx", "xlsx", "pptx");   // 0.3.236: more of each is read
                if (_paused) { Thread.Sleep(1000); continue; }
                if (!_settings.Index.ContentIndexing && !_settings.Index.MetadataIndexing) { Thread.Sleep(2000); continue; }

                // individual changed files first
                if (DrainChanged(ct).Count > 0) { wroteSinceUpkeep = true; continue; }

                // one full pass per start, then only when the file index is reloaded or rebuilt (IndexChanged): live changes
                // come in through DrainChanged, and re-checking millions of files every 30 min hitched the whole PC (0.3.131)
                if (_fullPassRequested || lastPass == DateTime.MinValue)
                {
                    if (_index.State != IndexState.Ready) { Status("Content indexing waits for the file index to finish"); Thread.Sleep(2000); continue; }
                    _fullPassRequested = false;
                    try { FullPass(ct); } finally { IsRunning = false; }   // a pass that fails partway must not look busy forever
                    lastPass = DateTime.UtcNow;
                    wroteSinceUpkeep = true;
                }
                // FTS segment merges and free-page upkeep, at most every 30 min and only after something was written; sooner
                // (looked up once a minute) when saves are leaving merging to it or a big merge can run now
                bool due = false;
                if ((DateTime.UtcNow - lastDue).TotalMinutes >= 1) { lastDue = DateTime.UtcNow; due = _db.MergeDue(); }
                if (due || wroteSinceUpkeep && (DateTime.UtcNow - lastUpkeep).TotalMinutes > 30)
                {
                    wroteSinceUpkeep = false;
                    try
                    {
                        _db.Maintain(ct, () =>
                        {
                            _aside.For(Paths.DataDir, ct);
                            // it can take a while after a big pass: files saved meanwhile are read, and a full pass doesn't wait for it
                            try { if (!_paused && (_settings.Index.ContentIndexing || _settings.Index.MetadataIndexing) && DrainChanged(ct).Count > 0) wroteSinceUpkeep = true; }
                            catch (Exception ex) when (ex is not OperationCanceledException && !MetaDb.IsCorrupt(ex)) { Log.Warn("Reading changed files during upkeep failed: " + ex.Message); }
                            return !_fullPassRequested && !_db.RecoverRequested;
                        });
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn("meta.db upkeep failed: " + ex.Message); if (MetaDb.IsCorrupt(ex)) _db.RecoverRequested = true; }
                    lastUpkeep = DateTime.UtcNow;
                    continue;
                }
                if (!_changed.Reader.TryPeek(out _)) Thread.Sleep(1000);   // a batch of gone files only, and more to come: no wait between them
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (MetaDb.IsCorrupt(ex)) { Log.Warn("Content index damaged: " + ex.Message); _db.RecoverRequested = true; }
            catch (Exception ex) { Log.Error("Content indexer loop error", ex); Thread.Sleep(5000); }
        }
    }

    /// <summary>Indexes up to 200 queued changed files/folders; returns the files looked at (empty when nothing was queued).</summary>
    private HashSet<string> DrainChanged(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var changedBatch = new List<string>();
        while (changedBatch.Count < 200 && _changed.Reader.TryRead(out var p))
        {
            if (!_times.Change(p, now)) continue;
            if (FileJob.BusyOn(p)) _times.Hold(p, now);   // a copy is using its drive: once that's done, and other drives' files meanwhile
            else changedBatch.Add(p);
        }
        changedBatch.AddRange(_times.Due(now, 200 - changedBatch.Count, FileJob.BusyOn));
        if (changedBatch.Count == 0) return new HashSet<string>();
        var seen = ProcessPaths(changedBatch.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), ct);
        _times.Done(seen, now);
        return seen;
    }

    // a file that keeps changing (another program's log) is read again only now and then: re-reading and re-indexing a 9 MB
    // log on each write kept a core busy (0.3.191). Loop thread only. A test copy can shorten the waits (seconds).
    private readonly RereadTimes _times = new(App.TestMode && int.TryParse(Environment.GetEnvironmentVariable("FILEHUB_REREAD"), out int seconds) ? TimeSpan.FromSeconds(seconds) : TimeSpan.FromMinutes(5));

    private static readonly Dictionary<char, (int rank, bool oneAtATime)> _drives = new();

    /// <summary>Drive letters changed hands: look each drive's kind up again.</summary>
    internal static void ForgetDrives() { lock (_drives) _drives.Clear(); }

    /// <summary>
    /// A file's drive: its place in the content pass (0 NVMe, 1 other SSD, 2 removable, 3 hard drive or unknown) and
    /// whether to read its files one at a time (a spinning disk, or one Windows can't describe: a network path…).
    /// </summary>
    internal static (int rank, bool oneAtATime) DriveOf(string path)
    {
        if (path.Length < 2 || path[1] != ':') return (3, true);
        char d = char.ToUpperInvariant(path[0]);
        lock (_drives)
        {
            if (_drives.TryGetValue(d, out var kind)) return kind;
            (int? bus, bool? seeks) k = (null, null);
            bool removable = false;
            try { k = Native.DriveKind(d); removable = new DriveInfo(d.ToString()).DriveType == DriveType.Removable; } catch { }
            removable |= k.bus is 7 or 12 or 13;   // USB, SD, MMC
            int rank = removable ? 2 : k.bus == 17 ? 0 : k.seeks == false ? 1 : 3;
            _drives[d] = kind = (rank, k.seeks != false);
            Log.Info($"Drive {d}: {(rank switch { 0 => "NVMe", 1 => "SSD", 2 => "removable", _ => k.seeks == true ? "hard drive" : "type unknown" })}" +
                     $" (bus {k.bus?.ToString() ?? "?"}); content indexed {(rank + 1) switch { 1 => "1st", 2 => "2nd", 3 => "3rd", _ => "4th" }}, read {(kind.oneAtATime ? "one file at a time" : "in parallel")}");
            return kind;
        }
    }

    private void FullPass(CancellationToken ct)
    {
        IsRunning = true;
        Status("Scanning for files to index…");
        var index = _index.Index;
        var contentExts = new HashSet<string>(_settings.Index.ContentExtensions, StringComparer.OrdinalIgnoreCase);
        var metaExts = new HashSet<string>(_settings.Index.MetadataExtensions, StringComparer.OrdinalIgnoreCase);
        long maxBytes = Math.Max(1, _settings.Index.ContentMaxMB) * 1024L * 1024L;
        var haveContent = _settings.Index.ContentIndexing ? _db.LoadContentIndexedPaths() : new HashSet<string>();
        var haveProps = _settings.Index.MetadataIndexing ? _db.LoadPropsIndexedPaths() : new HashSet<string>();

        // only what still needs reading
        var todo = new List<ToRead>();
        var totals = new Dictionary<char, int>();   // per drive: files to read, done or not
        var entries = index.Entries; int count = index.Count;
        Span<char> nameBuf = stackalloc char[256];
        bool contentOn = _settings.Index.ContentIndexing, metaOn = _settings.Index.MetadataIndexing;
        var contentNames = contentExts.GetAlternateLookup<ReadOnlySpan<char>>();
        var metaNames = metaExts.GetAlternateLookup<ReadOnlySpan<char>>();
        var skippedFolders = new Dictionary<int, bool>();   // a folder's id → unknown types in it aren't read
        for (int i = 0; i < count; i++)
        {
            ref var e = ref entries[i];
            if (e.IsDeleted || e.IsDirectory) continue;
            var extSpan = FileTypes.ExtensionSpan(index.Name(in e, nameBuf));
            var reading = contentOn ? WhatToRead(contentExts, extSpan, e.Size, e.Attributes, maxBytes) : Reading.No;
            string? metaExt = null;
            bool wantMeta = metaOn && metaNames.TryGetValue(extSpan, out metaExt);
            if (reading == Reading.Sniffed && e.Parent >= 0)
            {
                if (!skippedFolders.TryGetValue(e.Parent, out bool skip))
                {
                    try { skip = InSkippedPlace(index.PathOf(e.Parent).TrimEnd('\\') + "\\"); } catch { skip = true; }
                    skippedFolders[e.Parent] = skip;
                }
                if (skip) reading = Reading.No;
            }
            bool wantContent = reading != Reading.No;
            if (!wantContent && !wantMeta) continue;
            string path;
            try { path = index.PathOf(i); } catch { continue; }
            if (ZipFolder.IsTemp(path)) continue;
            string stamp = path + "|" + e.Modified;
            char letter = DriveLetter(path);
            totals[letter] = totals.GetValueOrDefault(letter) + 1;
            wantContent &= !haveContent.Contains(stamp);
            wantMeta &= !haveProps.Contains(stamp);
            // drive order: NVMe, then other SSDs, removable drives, hard drives; same kind by letter
            int drive = DriveOf(path).rank * 32 + (path.Length > 1 && path[1] == ':' ? char.ToUpperInvariant(path[0]) - 'A' : 31);
            // no path or fresh ext string kept per file: millions of them held the whole pass took hundreds of MB (0.3.50);
            // the path is looked up from the index when the file is read
            // "" = sniff it; else the list's own string
            string ext = reading == Reading.Listed && contentNames.TryGetValue(extSpan, out var ce) ? ce : reading == Reading.Sniffed ? "" : metaExt ?? "";
            if (wantContent || wantMeta) todo.Add((i, null, ext, e.Modified, e.Size, wantContent, wantMeta, drive));
        }
        // on each drive: small files first, then under 1 MB, the largest last (storing costs about what the text weighs, so
        // most files are searchable soonest), each group in index order (the crawl lists a folder's files together, so a hard
        // drive reads neighbours).
        // A photo read only for its details costs the same at any size, so it counts as small.
        static int SizeGroup(long size, bool content) => !content || size < 64 * 1024 ? 0 : size < 1024 * 1024 ? 1 : 2;
        todo.Sort((a, b) => a.drive != b.drive ? a.drive.CompareTo(b.drive)
            : SizeGroup(a.size, a.content) != SizeGroup(b.size, b.content) ? SizeGroup(a.size, a.content).CompareTo(SizeGroup(b.size, b.content))
            : a.id.CompareTo(b.id));
        Processed = 0;
        _driveRanges = DriveRanges(totals, todo.Count, k => LetterOf(todo[k]));
        Candidates = todo.Count;
        haveContent.Clear(); haveContent.TrimExcess(); haveProps.Clear(); haveProps.TrimExcess();
        Native.ReleaseMemorySoon("the content scan");
        Status($"Indexing content 0 / {Candidates:N0}");

        // the next chunk is read while the previous one is written (the write is the slow part). Chunks of up to 2,000 files
        // or 64 MB of text to read: one bigger write is ~1.5x faster than four of 500 files; the cap keeps big files' text
        // from piling up in memory
        var starts = new List<int>();
        for (int k = 0; k < todo.Count;)
        {
            starts.Add(k);
            long bytes = 0; int end = k;
            for (; end < todo.Count && end - k < 2000; end++)
            {
                long size = todo[end].content ? Math.Min(todo[end].size, maxBytes) : 0;   // only that much is read; details alone cost none
                if (end > k && bytes + size > 64L << 20) break;
                bytes += size;
            }
            k = end;
        }
        starts.Add(todo.Count);
        Task<(List<ContentRow> content, List<PropsRow> props)> Read(int i) =>
            Task.Run(() => ReadFiles(todo, starts[i], starts[i + 1] - starts[i], maxBytes, ct, index), ct);

        // one "done" line per drive (last todo index, file count), so each drive's speed shows in the log
        var driveRuns = new List<(int key, int end, int files)>();
        for (int k = 0; k < todo.Count; k++)
            if (driveRuns.Count > 0 && driveRuns[^1].key == todo[k].drive) driveRuns[^1] = (todo[k].drive, k, driveRuns[^1].files + 1);
            else driveRuns.Add((todo[k].drive, k, 1));
        int nextDone = 0;
        var driveClock = System.Diagnostics.Stopwatch.StartNew();

        if (todo.Count > 0) { Native.FullSpeed(true); _db.BulkMode(true); }
        try
        {
        var next = todo.Count > 0 ? Read(0) : null;
        var drained = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // changed files indexed while `next` was being read
        for (int i = 0; next != null; i++)
        {
            var (content, props) = next.GetAwaiter().GetResult();
            // the chunk may hold an older copy of a file saved meanwhile: the copy read for the change is the current one
            if (drained.Count > 0) { content.RemoveAll(r => drained.Contains(r.path)); props.RemoveAll(r => drained.Contains(r.path)); drained.Clear(); }
            bool more = i + 2 < starts.Count && !_paused && !_fullPassRequested && !ct.IsCancellationRequested;
            next = more ? Read(i + 1) : null;
            _aside.For(Paths.DataDir, ct);
            if (content.Count > 0) _db.UpsertContentBatch(content);
            if (props.Count > 0) _db.UpsertPropsBatch(props);
            Processed = starts[i + 1];
            Status($"Indexing content {Processed:N0} / {Candidates:N0}");
            for (; nextDone < driveRuns.Count && driveRuns[nextDone].end < Processed; nextDone++, driveClock.Restart())
            {
                var (_, end, files) = driveRuns[nextDone];
                double s = driveClock.Elapsed.TotalSeconds;
                Log.Info($"Drive {LetterOf(todo[end])}: contents done, {files:N0} files in {(s < 120 ? $"{s:N1} s" : $"{s / 60:N0} min")} ({files / Math.Max(0.1, s):N0} files/s)");
            }
            // files saved meanwhile go first, while the next chunk keeps reading; one batch per chunk, so a noisy disk can't stall the pass
            if (_changed.Reader.TryPeek(out _)) drained.UnionWith(DrainChanged(ct));
        }
        }
        finally { if (todo.Count > 0) { Native.FullSpeed(false); try { _db.BulkMode(false); } catch (Exception ex) { Log.Warn("Content index: merging back on failed: " + ex.Message); } } }
        IsRunning = false;
        PassFinished?.Invoke();
        if (_paused) { Status($"Content indexing paused at {Processed:N0} / {Candidates:N0}"); return; }
        if (_fullPassRequested) return;   // cut short for a new pass, which sets its own status: not up to date yet
        var stats = _db.Stats();
        Status($"Content index up to date ({stats.contentRows:N0} documents, {stats.propsRows:N0} with metadata)");
    }

    private int _batches;   // keeps the log from folding two like lines into one

    /// <summary>Indexes changed files (a folder: the files inside it); returns the files looked at.</summary>
    private HashSet<string> ProcessPaths(List<string> paths, CancellationToken ct)
    {
        var contentExts = new HashSet<string>(_settings.Index.ContentExtensions, StringComparer.OrdinalIgnoreCase);
        var metaExts = new HashSet<string>(_settings.Index.MetadataExtensions, StringComparer.OrdinalIgnoreCase);
        long maxBytes = Math.Max(1, _settings.Index.ContentMaxMB) * 1024L * 1024L;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<ToRead>();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long tList = 0, tGone = 0, tStamps = 0;
        var gone = new List<string>();
        foreach (var (path, size, modified, attrs) in ExpandFolders(paths, contentExts, metaExts, maxBytes))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                long length = size, written = modified;
                var attributes = attrs;
                if (size < 0)   // not from the index's listing: ask the disk
                {
                    if (!File.Exists(path)) { if (!Directory.Exists(path)) gone.Add(path); continue; }   // gone: drop it and, for a folder, its children
                    var fi = new FileInfo(path);
                    length = fi.Length; written = fi.LastWriteTimeUtc.Ticks; attributes = fi.Attributes;
                }
                if (ZipFolder.IsTemp(path)) continue;
                string ext = FileTypes.ExtensionOf(Path.GetFileName(path));
                var reading = _settings.Index.ContentIndexing ? WhatToRead(contentExts, ext, length, attributes, maxBytes) : Reading.No;
                if (reading == Reading.Sniffed && InSkippedPlace(path)) reading = Reading.No;
                bool content = reading != Reading.No;
                bool meta = _settings.Index.MetadataIndexing && metaExts.Contains(ext);
                if (!content && !meta || !seen.Add(path)) continue;
                files.Add((-1, path, reading == Reading.Sniffed ? "" : ext, written, length, content, meta, 0));
            }
            catch (Exception ex) { Log.Warn("Re-index failed for " + path + ": " + ex.Message); }
        }
        tList = sw.ElapsedMilliseconds;
        int dropped = 0;
        try { if (gone.Count > 0) dropped = _db.RemovePaths(gone); }
        catch (Exception ex) when (!MetaDb.IsCorrupt(ex)) { Log.Warn($"Dropping {gone.Count} gone files from the content index failed: {ex.Message}"); }
        tGone = sw.ElapsedMilliseconds;
        // a repeated event or a folder reported again (e.g. after a rebuild) is already indexed as it is now: nothing to read
        var (haveContent, haveProps) = _db.IndexedStamps(seen);
        files = files.Select(f => f with { content = f.content && !haveContent.Contains(f.path + "|" + f.modified), meta = f.meta && !haveProps.Contains(f.path + "|" + f.modified) })
                     .Where(f => f.content || f.meta).ToList();
        tStamps = sw.ElapsedMilliseconds;
        // read like the full pass and written 500 files at a time: never a big moved folder's text all in memory, and the
        // write lock (which saving a folder view or closing a window waits on) only ever held briefly
        long waiting = 0, lockedBefore = MetaDb.LockWaitMs, readMs = 0;
        for (int from = 0; from < files.Count; from += 500)
        {
            long t = sw.ElapsedMilliseconds;
            var (content, props) = ReadFiles(files, from, Math.Min(500, files.Count - from), maxBytes, ct);
            long read = sw.ElapsedMilliseconds;
            _aside.For(Paths.DataDir, ct);
            readMs += read - t; waiting += sw.ElapsedMilliseconds - read;
            if (content.Count > 0) _db.UpsertContentBatch(content);
            if (props.Count > 0) _db.UpsertPropsBatch(props);
        }
        waiting += MetaDb.LockWaitMs - lockedBefore;
        if (App.TestMode && files.Count + gone.Count > 0) Log.Info($"Changed files, batch {++_batches}: {gone.Count} gone ({dropped} had contents), read: {string.Join(", ", files.Take(20).Select(f => Path.GetFileName(f.path)))}");
        if (sw.ElapsedMilliseconds > 500)
            Log.Info($"Slow changed-files batch: {paths.Count} paths, {seen.Count} indexable, {files.Count} read, {gone.Count} gone ({dropped} had contents), {sw.ElapsedMilliseconds} ms " +
                     $"(listing {tList}, dropping {tGone - tList}, stamps {tStamps - tGone}, reading {readMs}, waiting {waiting}, writing {sw.ElapsedMilliseconds - tStamps - readMs - waiting}); biggest: " +
                     string.Join(", ", files.OrderByDescending(f => f.size).Take(3).Select(f => $"{f.path} {f.size / 1024:N0} KB")));
        return seen;
    }

    private static readonly int Readers = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);

    /// <summary>
    /// Reads files [from, from+count) of the list. SSD files on several threads; a hard drive's one at a time in list order,
    /// one reader per drive: parallel readers sent its head between folders and halved its speed (0.3.25).
    /// </summary>
    /// <summary>A to-do entry's drive letter: from its path, or (full pass, no path kept) from its drive sort key.</summary>
    private static char LetterOf(in ToRead t) => t.path != null ? DriveLetter(t.path) : t.drive % 32 == 31 ? '\\' : (char)('A' + t.drive % 32);
    private static (int rank, bool oneAtATime) DriveOfLetter(char c) => DriveOf(c == '\\' ? "\\\\" : c + ":");

    private (List<ContentRow> content, List<PropsRow> props) ReadFiles(List<ToRead> todo, int from, int count, long maxBytes, CancellationToken ct, FileIndex? index = null)
    {
        var content = new System.Collections.Concurrent.ConcurrentBag<ContentRow>();
        var props = new System.Collections.Concurrent.ConcurrentBag<PropsRow>();
        var range = Enumerable.Range(from, count).ToList();
        var spinning = range.Where(k => DriveOfLetter(LetterOf(todo[k])).oneAtATime).GroupBy(k => LetterOf(todo[k]))
            .Select(g => Task.Run(() => { foreach (int k in g) { ct.ThrowIfCancellationRequested(); ReadOne(k); } }, ct)).ToArray();
        Parallel.ForEach(range.Where(k => !DriveOfLetter(LetterOf(todo[k])).oneAtATime), new ParallelOptions { MaxDegreeOfParallelism = Readers, CancellationToken = ct }, ReadOne);
        Task.WaitAll(spinning, ct);
        return (content.ToList(), props.ToList());

        void ReadOne(int k)
        {
            var t = todo[k];
            string? path = t.path;
            try
            {
                if (path == null)
                {
                    if (index == null || index[t.id].IsDeleted) return;   // deleted since the scan
                    path = index.PathOf(t.id);
                }
                _aside.For(path, ct);
                if (CropFiles.IsTemp(path)) return;   // a crop being written: holding it open could fail the crop
                // a PDF (7z, rar) read before PDFium (7-Zip) is there isn't stored, so the next pass reads it again
                if (t.content && ExtractText(path, t.ext, maxBytes) is { } body) content.Add((path, t.modified, t.size, body));
                if (t.meta)
                {
                    var p = PropertyReader.Read(path);
                    if (p.Count == 0 && NotReadableNow(path)) return;   // keeps the details it had
                    if (p.Count == 0) { props.Add((path, t.modified, "{}", "")); return; }
                    string text = string.Join(" \n", p.Where(kv => kv.Key is not ("Width" or "Height" or "FrameWidth" or "FrameHeight" or "Bitrate" or "Latitude" or "Longitude")).Select(kv => kv.Value));
                    props.Add((path, t.modified, JsonSerializer.Serialize(p), text));
                }
            }
            catch (Exception ex) { Log.Warn("Index read failed for " + (path ?? "#" + t.id) + ": " + ex.Message); }
        }
    }

    /// <summary>
    /// The changed paths, each folder replaced by the files under it that get read. A folder the index holds is listed from
    /// the index, with each file's size and date: listing it from the disk took up to 5 s. Size -1 = ask the disk.
    /// </summary>
    private IEnumerable<(string path, long size, long modified, FileAttributes attributes)> ExpandFolders(List<string> paths, HashSet<string> contentExts, HashSet<string> metaExts, long maxBytes)
    {
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var index = _index.Index;
        // size and attributes 1 and none when they aren't known yet: ProcessPaths asks again with the real ones
        bool Wanted(string name, long size, FileAttributes attributes)
        {
            string ext = FileTypes.ExtensionOf(name);
            return metaExts.Contains(ext) || WhatToRead(contentExts, ext, size, attributes, maxBytes) != Reading.No;
        }
        foreach (var path in paths)
        {
            if (Path.GetDirectoryName(path) == null) continue;   // never a whole drive: that's the full pass's job (0.3.197)
            if (!Directory.Exists(path)) { yield return (path, -1, 0, 0); continue; }
            int listed = 0;
            int dir = index.FindDirectory(path);
            if (dir >= 0 && (index[dir].Attributes & FileAttributes.ReparsePoint) == 0)
            {
                var folders = new Stack<int>();
                folders.Push(dir);
                while (folders.Count > 0)
                    foreach (int id in index.Children(folders.Pop()))
                    {
                        var e = index[id];
                        if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (e.IsDirectory) { folders.Push(id); continue; }
                        listed++;
                        if (Wanted(index.NameOf(id), e.Size, e.Attributes)) yield return (index.PathOf(id), e.Size, e.Modified, e.Attributes);
                    }
            }
            else   // left out of the index: from the disk
            {
                List<string> files;   // listed up front: a folder deleted mid-listing mustn't throw out of the whole batch
                try { files = Directory.EnumerateFiles(path, "*", opts).ToList(); } catch { continue; }
                listed = files.Count;
                foreach (var f in files)
                    if (Wanted(Path.GetFileName(f), 1, 0)) yield return (f, -1, 0, 0);
            }
            if (listed > 20000) Log.Info($"Changed folder {path} holds {listed:N0} files: listed for the content index");
        }
    }

    public void Dispose() => _cts.Cancel();
}
