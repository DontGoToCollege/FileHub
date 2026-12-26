using System.IO;
using System.Threading.Channels;
using FileHub.Core.Database;
using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.Platform;

namespace FileHub.Core.Indexing;

/// <summary>
/// Text in pictures and scanned PDFs: recognises it in the background (Windows' OCR) and puts it in the content index, one
/// file at a time at lowest priority, only while the content and thumbnail passes are idle. One full pass per start and on
/// IndexChanged; live changes as they come. Screenshots first, then pictures, then scanned PDFs. A sleeping
/// drive wakes when its turn comes; cloud files that aren't on the PC are never fetched.
/// </summary>
public sealed class OcrIndexer : IDisposable
{
    internal const int Screenshot = 0, Picture = 1, ScannedPdf = 2;
    private const int DecodeSide = 4000, PdfSide = 2500, MaxPdfPages = 20;
    private const long MinBytes = 2048;
    // Offline, RecallOnOpen, RecallOnDataAccess: reading such a file would download it
    private const FileAttributes Cloud = FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;

    private readonly IndexService _index;
    private readonly MetaDb _meta;
    private readonly OcrDb _db;
    private readonly AppSettings _settings;
    private readonly ContentIndexer _content;
    private readonly ThumbIndexer _thumbs;
    private readonly Channel<string> _changed = Channel.CreateUnbounded<string>();
    private readonly Dictionary<string, (DateTime due, int tries)> _deferred = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _cts = new();
    private Thread? _thread;
    private volatile bool _fullPassRequested;
    private WinOcr? _ocr;

    private string _status = "Text in pictures idle";
    public string StatusText => _status + _aside.Note;
    private readonly StepAside _aside = new();
    public bool IsRunning { get; private set; }
    public event Action? StatusChanged;

    public OcrIndexer(IndexService index, MetaDb meta, OcrDb db, AppSettings settings, ContentIndexer content, ThumbIndexer thumbs)
    {
        _index = index; _meta = meta; _db = db; _settings = settings; _content = content; _thumbs = thumbs;
        _aside.Changed += () => StatusChanged?.Invoke();
        _index.IndexChanged += () => _fullPassRequested = true;
        content.PassFinished += () => _fullPassRequested = true;   // after a rebuild or recovery: put the kept text back
        _index.FileChanged += (path, isDir) => { if (isDir || (Wanted(path) || IsPdf(path)) && !CropFiles.IsTemp(path)) _changed.Writer.TryWrite(path); };
    }

    public void Start()
    {
        if (_thread != null) return;
        _thread = new Thread(Loop) { IsBackground = true, Name = "FileHub.OcrIndexer", Priority = ThreadPriority.Lowest };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    private void Status(string s) { if (s == _status) return; _status = s; StatusChanged?.Invoke(); }

    // ------------------------------------------------------------------ which files

    private static bool IsPdf(string path) => path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);

    /// <summary>A picture to look for text in: one the viewer decodes (no camera RAW, no icons), outside Windows, program
    /// and code-library folders.</summary>
    internal static bool Wanted(string path)
    {
        string ext = FileTypes.ExtensionOf(path);
        return PictureDecoder.Decodes(ext) && !ext.Equals("ico", StringComparison.OrdinalIgnoreCase) && SearchEngine.PlaceTier(path) < 2;
    }

    /// <summary>Icons and sprites.</summary>
    internal static bool TooSmall(int width, int height) => Math.Min(width, height) < 32 || Math.Max(width, height) <= 256;

    private static readonly HashSet<(int, int)> Screens = new()
    {
        (1280, 720), (1280, 800), (1280, 1024), (1366, 768), (1440, 900), (1536, 864), (1600, 900), (1680, 1050), (1920, 1080), (1920, 1200),
        (2560, 1080), (2560, 1440), (2560, 1600), (2880, 1800), (3440, 1440), (3840, 1600), (3840, 2160),
        (1334, 750), (2340, 1080), (2400, 1080), (2532, 1170), (2556, 1179), (2778, 1284), (2796, 1290),   // phones, long side first
    };

    /// <summary>Screenshots go first: by folder or name, or a PNG the size of a screen (either way up).</summary>
    internal static int Rank(string path, int width, int height) =>
        IsPdf(path) ? ScannedPdf
        : path.Contains("\\Screenshots\\", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(path).StartsWith("Screenshot", StringComparison.OrdinalIgnoreCase)
          || path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && Screens.Contains((Math.Max(width, height), Math.Min(width, height))) ? Screenshot
        : Picture;

    // ------------------------------------------------------------------ the pass

    /// <summary>Switched off, or content indexing paused (the same button): nothing more is read.</summary>
    private bool Stopped => !_settings.Index.PictureText || _content.Paused || _cts.IsCancellationRequested;

    private void Loop()
    {
        var ct = _cts.Token;
        var firstPassAt = DateTime.UtcNow.AddSeconds(60);   // after the content pass and thumbnails have started
        bool passedOnce = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!_settings.Index.PictureText) { Status("Text in pictures off"); _fullPassRequested = true; Thread.Sleep(2000); continue; }
                if (_content.Paused) { Status("Text in pictures paused"); Thread.Sleep(1000); continue; }
                bool due = _fullPassRequested || !passedOnce && DateTime.UtcNow >= firstPassAt;
                if (_index.State != IndexState.Ready || _content.IsRunning)
                {
                    if (StatusText.EndsWith("off") || StatusText.EndsWith("paused")) Status("Text in pictures waits for content indexing");
                    Thread.Sleep(1000); continue;
                }
                if (_ocr == null && (_ocr = WinOcr.Create()) == null)
                {
                    Status("Text in pictures idle: Windows has no OCR language installed");
                    Thread.Sleep(60_000); continue;
                }
                if (due)
                {
                    _fullPassRequested = false;
                    try { FullPass(ct); } finally { IsRunning = false; }
                    passedOnce = true;
                    continue;
                }
                if (passedOnce && DrainChanged(ct)) continue;
                if (StatusText.EndsWith("off") || StatusText.EndsWith("paused")) Status("Text in pictures idle");
                Thread.Sleep(1000);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { Log.Error("Picture text indexer error", ex); Thread.Sleep(5000); }
        }
    }

    private void FullPass(CancellationToken ct)
    {
        IsRunning = true;
        Status("Text in pictures: looking for files to read");
        var index = _index.Index;
        var roots = index.Roots.Select(r => index.PathOf(r).TrimEnd('\\') + "\\").ToArray();
        var have = _db.Stamps();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // of those in ocr.db, the ones still there
        var kept = new List<(string path, long modified, long size)>();   // with text: put back where the content index lacks it
        var todo = new List<(string path, long modified, long size, int rank, int drive)>();
        var entries = index.Entries; int count = index.Count;
        Span<char> nameBuf = stackalloc char[256];
        for (int i = 0; i < count; i++)
        {
            ref var e = ref entries[i];
            if (e.IsDeleted || e.IsDirectory) continue;
            var ext = FileTypes.ExtensionSpan(index.Name(in e, nameBuf));
            bool pdf = ext.Equals("pdf", StringComparison.OrdinalIgnoreCase);
            if (!pdf && !PictureDecoder.Decodes(new string(ext))) continue;
            string path;
            try { path = index.PathOf(i); } catch { continue; }
            if (have.TryGetValue(path, out var h))
            {
                seen.Add(path);
                if (h.modified == e.Modified && h.size == e.Size) { if (h.text) kept.Add((path, h.modified, h.size)); continue; }
            }
            if (!pdf && e.Size >= MinBytes && (e.Attributes & Cloud) == 0 && Wanted(path))
                todo.Add((path, e.Modified, e.Size, Picture, DriveKey(path)));
        }

        // kept text first: instant, and it's what a rebuilt content index is missing
        int put = 0;
        foreach (var chunk in kept.Chunk(500))
        {
            if (Stopped) return;
            put += _meta.PutOcr(chunk.Select(k => (k.path, k.modified, k.size, _db.Text(k.path, k.modified) ?? "")).Where(r => r.Item4.Length > 0).ToList());
        }
        if (put > 0) Log.Info($"Text in pictures: {put:N0} files' text put back in the content index without reading them again");

        // scanned PDFs: the content pass found no text in them
        foreach (var (path, modified, size) in _meta.EmptyPdfs())
            if (!path.StartsWith("::", StringComparison.Ordinal) && SearchEngine.PlaceTier(path) < 2
                && !(have.TryGetValue(path, out var h) && h.modified == modified && h.size == size))
                todo.Add((path, modified, size, ScannedPdf, DriveKey(path)));

        // screenshots first; the sizes of PNGs come from the details already indexed, not from opening them
        var pngs = todo.Where(t => t.path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)).Select(t => t.path).ToList();
        var widths = _meta.GetPropValues(pngs, "Width"); var heights = _meta.GetPropValues(pngs, "Height");
        static int Pixels(Dictionary<string, string> d, string p) => d.TryGetValue(p, out var s) && int.TryParse(new string(s.Where(char.IsDigit).ToArray()), out int n) ? n : 0;
        for (int k = 0; k < todo.Count; k++) todo[k] = todo[k] with { rank = Rank(todo[k].path, Pixels(widths, todo[k].path), Pixels(heights, todo[k].path)) };
        todo = todo.OrderBy(t => t.rank).ThenBy(t => t.drive).ToList();   // stable: index order keeps a folder's files together

        var sw = System.Diagnostics.Stopwatch.StartNew();
        int done = 0, read = 0;
        for (int k = 0; k < todo.Count; k++)
        {
            while (!Stopped && (_content.IsRunning || _thumbs.IsRunning) && !_fullPassRequested)
            { Status($"Text in pictures waits for content indexing and thumbnails ({done:N0} / {todo.Count:N0})"); Thread.Sleep(2000); }
            if (Stopped || _fullPassRequested) break;
            DrainChanged(ct);
            var t = todo[k];
            Status($"Text in pictures {done:N0} / {todo.Count:N0}");
            _aside.For(t.path, ct);
            if (Process(t.path, ct) == true) read++;
            done++;
        }
        if (done == todo.Count && !_fullPassRequested && !Stopped)
        {
            // gone since (and not moved: those have been matched by now); files on drives not listed now are kept
            var gone = have.Keys.Where(p => !seen.Contains(p) && roots.Any(r => p.StartsWith(r, StringComparison.OrdinalIgnoreCase))).ToList();
            foreach (var p in gone) _db.Remove(p);
            _meta.RemovePaths(gone);
            if (gone.Count > 0) Log.Info($"Text in pictures: dropped {gone.Count:N0} files that are gone");
        }
        if (read > 0) Log.Info($"Text in pictures: {read:N0} files read in {sw.Elapsed.TotalSeconds:F1} s ({read / Math.Max(0.1, sw.Elapsed.TotalSeconds):F1} files/s)");
        if (Stopped) _fullPassRequested = true;   // paused partway: carry on when resumed
        Native.ReleaseMemorySoon("reading text in pictures");
        Status(!_settings.Index.PictureText ? "Text in pictures off" : Stopped ? $"Text in pictures paused at {done:N0} / {todo.Count:N0}" : "Text in pictures idle");
    }

    private static int DriveKey(string path) => ContentIndexer.DriveOf(path).rank * 32 + (path.Length > 1 && path[1] == ':' ? char.ToUpperInvariant(path[0]) - 'A' : 31);

    /// <summary>Files saved, moved or deleted since: up to 100 a call; false when there was nothing to do.</summary>
    private bool DrainChanged(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var index = _index.Index;
        int took = 0;
        while (took < 100 && _changed.Reader.TryRead(out var p))
        {
            took++;
            // a folder moved or renamed in: its files, from the index
            if (index.FindDirectory(p) is var dir and >= 0)
            {
                var folders = new Stack<int>(); folders.Push(dir);
                while (folders.Count > 0)
                    foreach (int id in index.Children(folders.Pop()))
                        if (index[id].IsDirectory) folders.Push(id);
                        else if (index.PathOf(id) is var f && (Wanted(f) || IsPdf(f))) Defer(f, now);
            }
            else Defer(p, now);
        }
        var ready = _deferred.Where(kv => kv.Value.due <= now).Take(20).ToList();
        // files that are there before files that are gone: a renamed one still finds its old text
        foreach (var (path, (_, tries)) in ready.OrderBy(kv => File.Exists(kv.Key) ? 0 : 1))
        {
            _aside.For(path, ct);
            if (Stopped) break;
            _deferred.Remove(path);
            if (!File.Exists(path)) { if (!Directory.Exists(path)) { _db.Remove(path); _meta.RemovePath(path); } continue; }
            // not readable yet (still being written, or the content pass hasn't seen the PDF): once more, later
            if (Process(path, ct) == null && tries < 1) _deferred[path] = (now.AddMinutes(5), tries + 1);
        }
        return took > 0 || ready.Count > 0;
    }

    // a few seconds for the writer to finish and the content pass to read a PDF first
    private void Defer(string path, DateTime now) { if (!_deferred.ContainsKey(path)) _deferred[path] = (now.AddSeconds(10), 0); }

    /// <summary>Reads one file into ocr.db and the content index. True: recognised now; false: nothing to do; null: try later.</summary>
    private bool? Process(string path, CancellationToken ct)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || (fi.Attributes & Cloud) != 0) return false;
            long modified = fi.LastWriteTimeUtc.Ticks, size = fi.Length;
            if (IsPdf(path))
            {
                if (SearchEngine.PlaceTier(path) == 2) return false;
                // only a PDF the content pass found empty (real text is never replaced)
                var (read, _) = _meta.IndexedStamps(new[] { path });
                if (!read.Contains(path + "|" + modified)) return _settings.Index.ContentIndexing ? null : false;
            }
            else if (!Wanted(path) || size < MinBytes) return false;
            if (_db.Text(path, modified) is { } known) { Put(known); return false; }
            if (_db.FindMoved(path, modified, size) is { } moved) { _db.Put(path, modified, size, moved); Put(moved); return false; }
            string? text = IsPdf(path) ? ReadPdf(path) : ReadPicture(path, ct);
            if (text == null) return null;
            _db.Put(path, modified, size, text);
            Put(text);
            return true;

            // no text now: written too when the picture had some before, or its old words would still find it
            void Put(string body) { if (body.Length > 0 || !IsPdf(path) && _meta.IndexedStamps(new[] { path }).content.Count > 0) _meta.PutOcr([(path, modified, size, body)]); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { Log.Warn("Reading text in " + path + " failed: " + ex.Message); return false; }
    }

    private string? ReadPicture(string path, CancellationToken ct)
    {
        if (PictureDecoder.ViaFfmpeg(FileTypes.ExtensionOf(path)) && !Library.FFmpeg.Installed) return null;
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { }   // held by its writer: later
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(30_000);
        var picture = PictureDecoder.Decode(path, Math.Min(DecodeSide, _ocr!.MaxDimension), deadline.Token);
        if (picture.Image == null || TooSmall(picture.Width, picture.Height)) return "";
        return _ocr.Read(picture.Image).Trim();
    }

    private string? ReadPdf(string path)
    {
        if (!Library.Pdfium.Installed) return null;
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { }   // held by another program: later
        var text = new System.Text.StringBuilder();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // shortcut: the helper loads the file again for each page; fine under the 20-page cap, keep it open if that grows
        for (int page = 0; page < MaxPdfPages && sw.Elapsed.TotalSeconds < 120; page++)
        {
            if (Stopped) return null;
            if (Pdfium.Page(path, page, PdfSide) is not { } picture)
            {
                // past the last page, or a damaged or password-protected file: kept as "no text", or every start would wake
                // its drive to try it again. The helper failed (it's gone then): not kept
                if (!Pdfium.ScanHelperRuns) return null;
                break;
            }
            text.Append(_ocr!.Read(picture)).Append('\n');
        }
        return text.ToString().Trim();
    }

    public void Dispose() => _cts.Cancel();
}
