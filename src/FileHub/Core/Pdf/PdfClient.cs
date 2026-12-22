using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileHub.Core.Shell;
using FileHub.Platform;

namespace FileHub.Core.Pdf;

/// <summary>
/// FileHub's side of one open PDF: its own helper process (<see cref="PdfHost"/>) and a thread that talks to it. The UI
/// thread only posts the list of pictures it wants (<see cref="Want"/>) and never waits; the events are raised on the
/// client's thread. Disposing ends the helper, which is also how a render is cancelled for good.
/// </summary>
public sealed unsafe partial class PdfClient : IDisposable
{
    private readonly object _gate = new();
    private readonly List<PdfJob> _wanted = new();
    private readonly string _path;
    private string? _password;                  // only until it has gone to the helper
    private readonly string _keep;              // and for checking and reloading a filled form; memory only
    private PdfHelper? _helper;
    private PdfJob? _inFlight;
    private int _request;
    private bool _disposed, _exited, _cancelled;

    /// <summary>The page sizes in points, unrotated (the file's own page rotation already applied).</summary>
    public Action<(float W, float H)[]>? Opened;
    public Action<PdfProblem, string>? Failed;
    /// <summary>A wanted picture, frozen; null when that page can't be drawn.</summary>
    public Action<PdfJob, BitmapSource?>? Rendered;

    public int HelperId { get; private set; }
    public long LastRenderMs { get; private set; }

    public PdfClient(string path, string? password = null) => (_path, _password, _keep) = (path, password, password ?? "");

    public void Start() => (_thread = new Thread(Run) { IsBackground = true, Name = "pdf client" }).Start();

    /// <summary>Replaces what's wanted, most wanted first. A render under way that isn't in it any more is cancelled.</summary>
    public void Want(IReadOnlyList<PdfJob> jobs)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _wanted.Clear();
            _wanted.AddRange(jobs);
            // a render already cancelled stays in the list: wanted again (scrolled back), it has to be drawn again.
            // A thumbnail under way gives way to any page.
            if (_inFlight != null && !_cancelled && (_inFlight.Thumb ? _wanted.Count > 0 : !_wanted.Remove(_inFlight))) CancelInFlight();
            Monitor.PulseAll(_gate);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _wanted.Clear();
            _password = null;
            // changes still on their way are applied first; the thread ends the helper itself then
            if (_queued == 0) _helper?.Kill();   // the thread's blocked read ends, and it releases the rest
            else CancelInFlight();
            Monitor.PulseAll(_gate);
        }
    }

    private void Run()
    {
        PdfHelper? helper = null;
        try
        {
            string dll = Library.Pdfium.MainPath ?? throw new InvalidOperationException("PDFium isn't installed");
            var clock = Stopwatch.StartNew();
            helper = PdfHelper.Start(dll);
            lock (_gate)
            {
                if (_disposed && _work.Count == 0) return;
                _helper = helper;
                HelperId = helper.Process.Id;
            }
            // a helper that dies while idle is noticed too
            helper.Process.Exited += (_, _) => { lock (_gate) { _exited = true; Monitor.PulseAll(_gate); } };
            helper.Process.EnableRaisingEvents = true;
            (float, float)[] sizes;
            // shortcut: a hung helper is ended after a fixed time; a 512 MB file on a very slow share could hit the open one
            using (helper.Deadline(120_000))
            {
                if (helper.In.ReadByte() != PdfHost.Ready) throw new InvalidDataException("the helper didn't start");
                Log.Info($"PDF helper {HelperId} ready in {clock.ElapsedMilliseconds} ms");
                helper.Out.Write(PdfHost.OpenCommand); helper.Out.Write(_path); helper.Out.Write(_password ?? ""); helper.Out.Flush();
                _password = null;
                byte status = helper.In.ReadByte();
                if (status != PdfHost.Ok)
                {
                    string why = helper.In.ReadString();
                    Log.Info($"PDF viewer can't open {_path}: {why}");
                    if (!IsDisposed) Failed?.Invoke(status == PdfHost.NeedsPassword ? PdfProblem.Password : status == PdfHost.Unreadable ? PdfProblem.Unreadable : PdfProblem.Damaged, why);
                    return;
                }
                sizes = ReadOpened(helper.In, out _formType, out _signatures, out _hash);
            }
            lock (_gate) _pages = sizes.Length;
            if (!IsDisposed)
            {
                // too big to hold in memory: view only, so there's no form to offer
                lock (_gate) _formWanted = _formType != 0 && _hash != null;
                Opened?.Invoke(sizes);
            }
            Serve(helper);
        }
        catch (Exception e)
        {
            if (IsDisposed) return;   // we ended it
            Log.Warn($"PDF viewer stopped on {_path}: {e.Message}");
            Failed?.Invoke(PdfProblem.Stopped, e.Message);
        }
        finally
        {
            lock (_gate) { _helper = null; _inFlight = null; _work.Clear(); }   // no Cancel or Kill after this: the memory goes away
            helper?.Dispose();
            if (_doc != null) PdfDocs.Release(_doc, this);
            PdfDocs.Idle(Thread.CurrentThread);
        }
    }

    private bool IsDisposed { get { lock (_gate) return _disposed; } }
}

/// <summary>A started helper process and the memory it shares with FileHub.</summary>
internal sealed unsafe class PdfHelper : IDisposable
{
    private static int _serial;
    private MemoryMappedFile _map = null!;
    private MemoryMappedViewAccessor _view = null!;

    public Process Process { get; private set; } = null!;
    public BinaryReader In { get; private set; } = null!;
    public BinaryWriter Out { get; private set; } = null!;
    public byte* Shared { get; private set; }

    public static PdfHelper Start(string dll)
    {
        var h = new PdfHelper();
        string name = $"filehub-pdf-{Environment.ProcessId}-{Interlocked.Increment(ref _serial)}";
        h._map = MemoryMappedFile.CreateNew(name, PdfHost.SharedBytes);
        h._view = h._map.CreateViewAccessor(0, PdfHost.SharedBytes);
        byte* p = null;
        h._view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
        h.Shared = p;
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
                WorkingDirectory = Path.GetDirectoryName(dll)!,
            };
            start.ArgumentList.Add("--pdf-host"); start.ArgumentList.Add(name); start.ArgumentList.Add(dll);
            h.Process = Process.Start(start)!;
            MpvPlayer.KeepInJob(h.Process.Handle);
            Native.AllowEfficiencyMode(h.Process.Handle, false);
        }
        catch { h.Dispose(); throw; }
        h.In = new BinaryReader(h.Process.StandardOutput.BaseStream, Encoding.UTF8);
        h.Out = new BinaryWriter(h.Process.StandardInput.BaseStream, Encoding.UTF8);
        return h;
    }

    public void Cancel(int request) => Volatile.Write(ref *(int*)Shared, request);

    /// <summary>Ends the helper (never blocks).</summary>
    public void Kill() { try { Process.Kill(); } catch { } }

    /// <summary>Ends the helper if the returned timer isn't disposed in time: a stuck page then reads as "stopped".</summary>
    public IDisposable Deadline(int ms) => new System.Threading.Timer(_ => Kill(), null, ms, Timeout.Infinite);

    public void Dispose()
    {
        if (Process != null) { Kill(); Process.Dispose(); }
        _view.SafeMemoryMappedViewHandle.ReleasePointer();
        _view.Dispose(); _map.Dispose();
    }
}

/// <summary>One picture the view wants: the tile (X, Y, W, H) of a page drawn FullW × FullH device pixels, turned Rotate
/// quarter turns. Thumb marks a sidebar thumbnail, drawn when no page is wanted.</summary>
public sealed record PdfJob(int Page, int FullW, int FullH, int X, int Y, int W, int H, int Rotate, bool Thumb = false);

/// <summary>Why a PDF can't be shown.</summary>
public enum PdfProblem { Damaged, Password, Unreadable, Stopped }
