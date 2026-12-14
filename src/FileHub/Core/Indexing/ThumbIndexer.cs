using System.Collections.Concurrent;
using System.IO;
using System.Threading.Channels;
using FileHub.Core.Database;
using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.Platform;

namespace FileHub.Core.Indexing;

/// <summary>
/// Makes thumbnails ahead of time, in the background, so icon views show them at once instead of when a folder is first
/// opened. Covers pictures, videos and PDFs everywhere except Windows, program and code-library folders (their images
/// are made when such a folder is opened, then kept). A pass runs at start and every 30 minutes, alongside the content
/// indexer (on a hard drive only once that is done: both read every file), in the same drive order: NVMe, SSD, removable,
/// hard drive, A to Z, a hard drive one file at a time. Files saved or changed are done right away.
/// </summary>
public sealed class ThumbIndexer : IDisposable
{
    private readonly IndexService _index;
    private readonly ThumbDb _db;
    private readonly AppSettings _settings;
    private readonly ContentIndexer _content;
    private readonly Channel<string> _changed = Channel.CreateUnbounded<string>();
    private readonly CancellationTokenSource _cts = new();
    private Thread? _thread;
    private volatile bool _paused, _fullPassRequested;

    public bool IsRunning { get; private set; }
    public int Candidates { get; private set; }
    public int Processed { get; private set; }
    public string StatusText { get; private set; } = "Thumbnails idle";
    public event Action? StatusChanged;
    /// <summary>True while the next batch is on a hard drive that waits for content indexing.</summary>
    public bool WaitingForContent { get; private set; }
    private (char drive, int total, int start, int end)[] _driveRanges = [];

    /// <summary>Per drive, from the latest pass: pictures, videos and PDFs to cover (done or not) and how many are left.</summary>
    public IReadOnlyList<(char drive, int total, int left)> DriveProgress() => ContentIndexer.Progress(_driveRanges, Processed);

    public ThumbIndexer(IndexService index, ThumbDb db, AppSettings settings, ContentIndexer content)
    {
        _index = index; _db = db; _settings = settings; _content = content;
        _index.IndexChanged += () => _fullPassRequested = true;
        _index.FileChanged += (path, isDir) => { if (!isDir) _changed.Writer.TryWrite(path); };
    }

    public bool Paused { get => _paused; set { _paused = value; Status(value ? "Thumbnails paused" : IsRunning ? "Thumbnails resuming…" : "Thumbnails idle"); if (!value) _fullPassRequested = true; } }

    /// <summary>Looks for missing thumbnails again (after a drive's were deleted to be rebuilt).</summary>
    public void RequestFullPass() => _fullPassRequested = true;

    public void Start()
    {
        if (_thread != null) return;
        _thread = new Thread(Loop) { IsBackground = true, Name = "FileHub.ThumbIndexer", Priority = ThreadPriority.Lowest };
        _thread.Start();
    }

    internal void Status(string s) { if (s == StatusText) return; StatusText = s; StatusChanged?.Invoke(); }

    /// <summary>A thumbnail is made ahead of time for this file: a picture, video or PDF outside Windows and program folders.</summary>
    private static bool Wanted(string path) => FileTypes.HasThumbnail(FileTypes.ExtensionOf(path)) && SearchEngine.PlaceTier(path) < 2;

    private void Loop()
    {
        var ct = _cts.Token;
        var firstPassAt = DateTime.UtcNow.AddSeconds(30);   // first pass ~30 s after start: the content pass goes first
        bool passedOnce = false;   // then only when the file index is reloaded or rebuilt: live changes come through DrainChanged (0.3.131)
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (_paused || !_settings.Index.ThumbnailCaching) { Thread.Sleep(2000); continue; }
                if (DrainChanged(ct)) continue;
                if (_fullPassRequested && _index.State != IndexState.Ready) { Status("Thumbnails wait for the file index to finish"); Thread.Sleep(1000); continue; }
                if ((_fullPassRequested || (!passedOnce && DateTime.UtcNow >= firstPassAt)) && _index.State == IndexState.Ready)
                {
                    _fullPassRequested = false;
                    Native.FullSpeed(true);
                    try { FullPass(ct); } finally { Native.FullSpeed(false); IsRunning = false; }
                    passedOnce = true;
                    _db.Maintain();
                    continue;
                }
                Thread.Sleep(1000);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { Log.Error("Thumbnail indexer error", ex); Thread.Sleep(5000); }
        }
    }

    /// <summary>Files saved, changed or deleted since: up to 100 per call; false when nothing was queued.</summary>
    private bool DrainChanged(CancellationToken ct)
    {
        var paths = new List<string>();
        while (paths.Count < 100 && _changed.Reader.TryRead(out var p)) paths.Add(p);
        if (paths.Count == 0) return false;
        var todo = new List<(string path, long modified)>();
        foreach (var p in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(p)) { if (!Directory.Exists(p)) _db.Remove(p); continue; }   // gone: drop it (a folder: all inside)
            if (Wanted(p)) todo.Add((p, File.GetLastWriteTimeUtc(p).Ticks));
        }
        _db.Put(Make(todo, ct));
        return true;
    }

    private void FullPass(CancellationToken ct)
    {
        IsRunning = true;
        Status("Scanning for thumbnails to make…");
        var index = _index.Index;
        // roots listed as the scan starts: thumbnails of a drive that's unplugged (or comes back mid-pass) are never pruned
        var roots = index.Roots.Select(r => index.PathOf(r).TrimEnd('\\') + "\\").ToArray();
        _db.RetryOldVideoFailures();
        if (Library.FFmpeg.Installed) _db.RedoVideosOnce();
        _db.EnsureSizeIndex();
        var have = _db.LoadStamps();
        var exists = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // every picture/video/PDF still there, for pruning
        var todo = new List<(int id, long modified, int drive)>();   // ids, not paths: hundreds of thousands of paths cost ~100 MB for the whole pass
        var totals = new Dictionary<char, int>();   // per drive: files to cover, done or not
        var entries = index.Entries; int count = index.Count;
        Span<char> nameBuf = stackalloc char[256];
        for (int i = 0; i < count; i++)
        {
            ref var e = ref entries[i];
            if (e.IsDeleted || e.IsDirectory || !FileTypes.HasThumbnail(new string(FileTypes.ExtensionSpan(index.Name(in e, nameBuf))))) continue;
            string path;
            try { path = index.PathOf(i); } catch { continue; }
            exists.Add(path);
            if (SearchEngine.PlaceTier(path) == 2) continue;
            char letter = ContentIndexer.DriveLetter(path);
            totals[letter] = totals.GetValueOrDefault(letter) + 1;
            if (have.Contains(path + "|" + e.Modified)) continue;
            todo.Add((i, e.Modified, ContentIndexer.DriveOf(path).rank * 32 + (path.Length > 1 && path[1] == ':' ? char.ToUpperInvariant(path[0]) - 'A' : 31)));
        }
        // folders keep their thumbnail while they exist; files only while they're in the index (or on a drive not listed now)
        int pruned = _db.Prune(p => exists.Contains(p) || index.FindDirectory(p) >= 0 || !roots.Any(r => p.StartsWith(r, StringComparison.OrdinalIgnoreCase)));
        if (pruned > 0) Log.Info($"Thumbnails: dropped {pruned:N0} of files that are gone");
        exists.Clear(); exists.TrimExcess(); have = null;
        Native.ReleaseMemorySoon("the thumbnail scan");
        todo.Sort((a, b) => a.drive != b.drive ? a.drive.CompareTo(b.drive) : a.id.CompareTo(b.id));   // index order keeps a folder's files together
        Processed = 0;
        _driveRanges = ContentIndexer.DriveRanges(totals, todo.Count, k => ContentIndexer.DriveLetter(RootOf(todo[k].drive)));
        Candidates = todo.Count;
        if (todo.Count > 0)
            Log.Info($"Thumbnails: making {todo.Count:N0} ({string.Join(", ", todo.GroupBy(t => Where(RootOf(t.drive))).Select(g => $"{g.Key} {g.Count():N0}"))})");
        string hardDrives = string.Join(", ", todo.Select(t => RootOf(t.drive)).Distinct().Where(r => ContentIndexer.DriveOf(r).oneAtATime).Select(Letter));
        const int chunk = 200;
        // batches overlap: the next starts as soon as every file of this one is under way, so lanes don't sit idle while
        // the batch's slowest files finish (the batch is stored once it's done)
        Task<List<(string path, long modified, byte[] img)>>? running = null; int runningEnd = 0;
        void Finish()
        {
            if (running == null) return;
            try { _db.Put(running.Result); Processed = runningEnd; }
            catch (AggregateException e) when (e.InnerException is OperationCanceledException) { }
            running = null;
        }
        for (int from = 0; from < todo.Count; from += chunk)
        {
            // runs alongside content indexing, except on a hard drive: two passes reading one at once would send its head
            // back and forth and slow both, so its thumbnails wait for the content pass. A pause or a new pass stops this
            // one (done thumbnails are kept)
            var files = todo.GetRange(from, Math.Min(chunk, todo.Count - from)).Where(t => !index[t.id].IsDeleted)
                .Select(t => (path: index.PathOf(t.id), t.modified)).ToList();
            if (files.Count == 0) { Processed = Math.Min(todo.Count, from + chunk); continue; }
            while (_content.IsRunning && files.Any(f => ContentIndexer.DriveOf(f.path).oneAtATime) && !_paused && !_fullPassRequested && !ct.IsCancellationRequested)
            { WaitingForContent = true; Status($"Thumbnails {Processed:N0} / {Candidates:N0}: hard drives {hardDrives} wait for content indexing ({_content.Processed:N0} / {_content.Candidates:N0})"); Thread.Sleep(2000); }
            WaitingForContent = false;
            if (_paused || _fullPassRequested) break;
            ct.ThrowIfCancellationRequested();
            DrainChanged(ct);
            Status($"Thumbnails {Processed:N0} / {Candidates:N0} ({Where(files[0].path)})");
            // lengths the metadata pass already read spare FFmpeg a first look at each video (F: 17/s → 26/s, 2026-12-11)
            foreach (var (p, len) in _content.Durations(files.Where(f => FileTypes.IsIn("video", FileTypes.ExtensionOf(f.path))).Select(f => f.path).ToList()))
                if (ShellImaging.ParseLength(len) is { } secs) ShellImaging.KnownLengths[p] = secs;
            using var started = new ManualResetEventSlim();
            var next = Task.Run(() => Make(files, ct, started));
            while (!started.Wait(250) && !next.IsCompleted) { }
            Finish();
            running = next; runningEnd = Math.Min(todo.Count, from + chunk);
        }
        Finish();
        ct.ThrowIfCancellationRequested();
        if (_fullPassRequested && !_paused) return;   // cut short for a new pass, which sets its own status: not up to date yet
        Status(_paused ? $"Thumbnails paused at {Processed:N0} / {Candidates:N0}" : $"Thumbnails up to date ({_db.Count():N0})");
    }

    /// <summary>"C:" (or a network stand-in) from a to-do entry's drive sort key, for the drive helpers that read a path's start.</summary>
    private static string RootOf(int drive) => drive % 32 == 31 ? "\\\\" : (char)('A' + drive % 32) + ":";

    private static string Letter(string path) => path.Length > 1 && path[1] == ':' ? char.ToUpperInvariant(path[0]) + ":" : "network";

    /// <summary>Drive and kind for status lines: "G: NVMe", "E: hard drive".</summary>
    private static string Where(string path) => Letter(path) is "network" ? "network" : Letter(path) + " " + ContentIndexer.KindName(path);

    /// <summary>
    /// Makes the thumbnails on STA threads (the shell's thumbnailers want one): SSD files on several at once. A hard drive's
    /// files go in platter order, pictures first: one thread reads them while three decode (reading and decoding one after
    /// the other took twice as long, 2026-12-11), then videos and the rest on four lanes with FFmpeg (two through Windows' thumbnailer). Both give way to a
    /// folder being viewed on that drive. A file with no thumbnail is stored as Failed (tried once more later, then kept empty).
    /// </summary>
    private static List<(string path, long modified, byte[] img)> Make(List<(string path, long modified)> files, CancellationToken ct, ManualResetEventSlim? started = null)
    {
        var done = new ConcurrentBag<(string, long, byte[])>();
        int notStarted = files.Count;   // <paramref name="started"/> is set once every file is under way, so the next batch can begin
        var busy = new ConcurrentDictionary<int, (string path, long modified, long since)>();   // what each lane is on
        void One((string path, long modified) f, byte[]? data = null)
        {
            if (Interlocked.Decrement(ref notStarted) == 0) started?.Set();
            busy[Environment.CurrentManagedThreadId] = (f.path, f.modified, Environment.TickCount64);
            try { var b = data != null ? ShellImaging.MakeThumb(f.path, data) : ShellImaging.MakeThumb(f.path, false); done.Add((f.path, f.modified, b == null ? ThumbDb.Failed : ShellImaging.Encode(b))); }
            catch (Exception ex) { Log.Warn("Thumbnail failed for " + f.path + ": " + ex.Message); }
            finally { busy.TryRemove(Environment.CurrentManagedThreadId, out _); }
        }
        Thread Start(Action body, bool sta = true)
        {
            var t = new Thread(() => body()) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
            if (sta) t.SetApartmentState(ApartmentState.STA);
            t.Start();
            return t;
        }
        List<Thread> Lanes(int n, Action body) => Enumerable.Range(0, n).Select(_ => Start(body)).ToList();
        // Windows' thumbnailer can chew on a file it can't decode for minutes (MPEG-2 DVD rips without the MPEG-2
        // extension: 5-170 s each, 2026-12-11): past 15 s the file is stored as Failed and a fresh lane takes over,
        // leaving the stuck one to finish (or not) on its own, so one file never holds up the batch
        void Await(List<Thread> lanes, Action body)
        {
            while (lanes.Count > 0)
            {
                lanes[0].Join(250);
                lanes.RemoveAll(t => !t.IsAlive);
                foreach (var t in lanes.ToList())
                    if (busy.TryGetValue(t.ManagedThreadId, out var b) && Environment.TickCount64 - b.since > 15_000)
                    {
                        Log.Warn($"Thumbnail gave up after 15 s: {b.path}");
                        done.Add((b.path, b.modified, ThumbDb.Failed));
                        lanes.Remove(t); busy.TryRemove(t.ManagedThreadId, out _);
                        if (!ct.IsCancellationRequested) lanes.Add(Start(body));
                    }
            }
        }
        void GiveWay(string path) { while (ShellImaging.RecentlyViewed(path) && !ct.IsCancellationRequested) Thread.Sleep(100); }

        var threads = new List<Thread>();
        var fast = new ConcurrentQueue<(string, long)>(files.Where(f => !ContentIndexer.DriveOf(f.path).oneAtATime));
        void FastLane() { while (!ct.IsCancellationRequested && fast.TryDequeue(out var f)) One(f); }
        var fastLanes = Lanes(Math.Min(fast.Count, Math.Clamp(Environment.ProcessorCount / 2, 2, 8)), FastLane);
        foreach (var drive in files.Where(f => ContentIndexer.DriveOf(f.path).oneAtATime).GroupBy(f => char.ToUpperInvariant(f.path[0])))
        {
            var ordered = drive.Select(f => (f, at: Native.FirstCluster(f.path))).OrderBy(x => x.at).Select(x => x.f).ToList();
            threads.Add(Start(() =>
            {
                var pics = new BlockingCollection<((string, long) f, byte[]? data)>(8);
                var decoders = Lanes(3, () => { foreach (var (f, data) in pics.GetConsumingEnumerable()) One(f, data); });
                foreach (var f in ordered.Where(f => ShellImaging.DecodesItself(f.path)))
                {
                    if (ct.IsCancellationRequested) break;
                    GiveWay(f.path);
                    byte[]? data = null;   // past 64 MB the decoder reads the file itself
                    try { if (new FileInfo(f.path).Length <= 64 << 20) data = File.ReadAllBytes(f.path); } catch { }
                    pics.Add((f, data));
                }
                pics.CompleteAdding();
                decoders.ForEach(t => t.Join());
                var rest = new ConcurrentQueue<(string path, long modified)>(ordered.Where(f => !ShellImaging.DecodesItself(f.path)));
                void RestLane() { while (!ct.IsCancellationRequested && rest.TryDequeue(out var f)) { GiveWay(f.path); One(f); } }
                // FFmpeg (own processes) on E:'s videos: 1 lane 3.0/s, 2 lanes 7.2/s, 4 lanes 9.1/s, 8 lanes 8.6/s (2026-12-11);
                // Windows' shared thumbnailer gained little past 2
                Await(Lanes(Math.Min(rest.Count, Library.FFmpeg.Installed ? 4 : 2), RestLane), RestLane);
            }, sta: false));
        }
        Await(fastLanes, FastLane);
        foreach (var t in threads) t.Join();
        ct.ThrowIfCancellationRequested();
        return done.ToList();
    }

    public void Dispose() => _cts.Cancel();
}
