using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows.Threading;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>
/// One piece of file work (a copy, move, delete or unzip) while it runs: its progress, pause and cancel, which drives it is
/// using, and how many files at once those drives take. FastCopy, FastDelete and ZipFolder all run through it.
/// </summary>
public sealed class FileJob
{
    private static readonly List<FileJob> Running = new();
    private readonly CancellationTokenSource _cancel = new();
    private readonly ManualResetEventSlim _go = new(true);
    private readonly HashSet<string> _roots;
    private Dispatcher? _window;
    private long _doneBytes;
    private int _doneItems;

    private FileJob(string title, IEnumerable<string> paths) { Title = title; _roots = Roots(paths); }

    public string Title { get; }
    /// <summary>What there is to do, once it's known (0 before that).</summary>
    public long TotalBytes { get; set; }
    public int TotalItems { get; set; }
    public long DoneBytes => Interlocked.Read(ref _doneBytes);
    public int DoneItems => Volatile.Read(ref _doneItems);
    /// <summary>The file being worked on.</summary>
    public string? Current { get; set; }
    public CancellationToken Token => _cancel.Token;
    public bool Paused => !_go.IsSet;
    internal long Started = Environment.TickCount64;
    /// <summary>Background reading waits for it: not while it's paused, and for five minutes at most, so a forgotten question or
    /// a day-long copy can't stop indexing.</summary>
    private bool ComesFirst => !Paused && Environment.TickCount64 - Started < 5 * 60_000;
    /// <summary>The work is over (its caller may still be waiting for a newer job that started on the same thread).</summary>
    public bool Finished { get; private set; }
    /// <summary>A question is open: no progress window over it.</summary>
    public bool Asking { get; private set; }

    public void Add(long bytes, int items = 0) { Interlocked.Add(ref _doneBytes, bytes); Interlocked.Add(ref _doneItems, items); }
    public void Pause(bool on) { if (on && !Token.IsCancellationRequested) _go.Reset(); else _go.Set(); }
    public void Cancel() { _cancel.Cancel(); _go.Set(); }

    /// <summary>Between files (and chunks): waits while paused, throws OperationCanceledException once cancelled.</summary>
    public void Step() { _go.Wait(Token); Token.ThrowIfCancellationRequested(); }

    /// <summary>Asks something on the window's thread and waits for the answer.</summary>
    public T Ask<T>(Func<T> question)
    {
        Asking = true;
        try { return _window is { } w ? w.Invoke(question) : question(); }
        finally { Asking = false; }
    }

    /// <summary>
    /// Runs <paramref name="work"/> on a thread of its own while the calling window keeps pumping messages, and gives back its
    /// result (or throws what it threw) on the caller's thread. Without a window's thread it runs right here.
    /// </summary>
    public static T Run<T>(string title, IEnumerable<string> paths, Func<FileJob, T> work)
    {
        var job = new FileJob(title, paths) { _window = Dispatcher.FromThread(Thread.CurrentThread) };
        lock (Running) Running.Add(job);
        // the progress window only comes for a job that takes a while
        DispatcherTimer? show = null;
        if (job._window != null && System.Windows.Application.Current?.Dispatcher == job._window)
        {
            show = new DispatcherTimer(DispatcherPriority.Normal, job._window) { Interval = TimeSpan.FromMilliseconds(500) };
            show.Tick += (_, _) => { if (job.Asking) return; show.Stop(); if (!job.Finished) FileHub.UI.Tools.FileJobWindow.Add(job); };
            show.Start();
        }
        try
        {
            if (job._window == null) return work(job);
            T result = default!; ExceptionDispatchInfo? failed = null; bool ended = false;
            var frame = new DispatcherFrame();
            var t = new Thread(() =>
            {
                try { result = work(job); }
                catch (Exception ex) { failed = ExceptionDispatchInfo.Capture(ex); }
                finally { job.Finished = true; Volatile.Write(ref ended, true); frame.Continue = false; }
            }) { IsBackground = true, Name = title };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            ActionHistory.Aside(() => Dispatcher.PushFrame(frame));
            if (!Volatile.Read(ref ended))   // FileHub is closing, which ends every frame: the job tidies up as if cancelled
            {
                job.Cancel();
                if (!t.Join(10_000)) throw new OperationCanceledException();
            }
            failed?.Throw();
            return result;
        }
        finally
        {
            job.Finished = true;
            lock (Running) Running.Remove(job);
            if (show != null) { show.Stop(); FileHub.UI.Tools.FileJobWindow.Remove(job); }
        }
    }

    /// <summary>Windows is ending the session: stops every job at a safe point (originals and old files stay) and waits for them a moment.</summary>
    public static void CancelAll(int waitMs)
    {
        var jobs = Active;
        jobs.ForEach(j => j.Cancel());
        for (int i = 0; i < waitMs / 20 && jobs.Any(j => !j.Finished); i++) Thread.Sleep(20);
    }

    /// <summary>The jobs at work now.</summary>
    public static List<FileJob> Active { get { lock (Running) return Running.ToList(); } }

    /// <summary>Whether a job is using the drive (or share) this path is on, so background reading can wait for it.</summary>
    public static bool BusyOn(string path)
    {
        if (Running.Count == 0) return false;   // asked for every file an indexing pass reads
        var root = Root(path);
        lock (Running) return Running.Any(j => !j.Finished && j.ComesFirst && j._roots.Contains(root));
    }

    /// <summary>How many files at once these paths' drives take, by the slowest of them. Two at once on a spinning disk makes its
    /// head jump between them; writes to a USB stick or card get in each other's way; past 8 an SSD gained nothing (timed 2026-12-23).</summary>
    public static int FilesAtOnce(IEnumerable<string> paths)
        => Roots(paths).Select(r =>
        {
            if (r.Length < 2 || r[1] != ':') return 2;   // a network share
            var type = new DriveInfo(r).DriveType;
            var (bus, seeks) = Native.DriveKind(r[0]);
            return FilesAtOnce(type, bus, seeks);
        }).DefaultIfEmpty(1).Min();

    internal static int FilesAtOnce(DriveType type, int? bus, bool? seeks)
        => type == DriveType.Network ? 2
         : type == DriveType.Removable || seeks == true || bus is 12 or 13 /* SD, MMC */ || bus == 7 && seeks == null ? 1
         : seeks == false ? Math.Clamp(Environment.ProcessorCount, 2, 8) : 2;

    private static string Root(string path) => (Path.GetPathRoot(path) ?? "").TrimEnd('\\').ToUpperInvariant();
    private static HashSet<string> Roots(IEnumerable<string> paths) => paths.Select(Root).Where(r => r.Length > 0).ToHashSet();
}
