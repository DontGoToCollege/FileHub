using System.IO;
using System.Text.RegularExpressions;
using FileHub.Core.Shell;
using FileHub.Platform;

namespace FileHub.Core.Pdf;

public enum PrintSides { One, LongEdge, ShortEdge }
public enum PrintOutcome { Done, Cancelled, Failed }

/// <summary>What to print: Pages are 0-based, in the order to print them; Output is a file for a printer that writes files
/// (null: Windows asks, if it has to).</summary>
public sealed record PrintOptions(string Printer, int[] Pages, int Copies = 1, bool ActualSize = false, PrintSides Sides = PrintSides.One,
    bool Grey = false, bool AsPicture = false, string? Output = null);

/// <summary>A sheet of paper and its printable area, in the printer's pixels (DpiX × DpiY an inch).</summary>
public readonly record struct PrintSheet(int PaperW, int PaperH, int OffX, int OffY, int AreaW, int AreaH, int DpiX, int DpiY)
{
    public PrintSheet Turned() => new(PaperH, PaperW, OffY, OffX, AreaH, AreaW, DpiY, DpiX);
}

/// <summary>Printing's plain logic (page ranges, the sheets to send, where a page sits on its sheet), shared by the print
/// window's preview and the helper process that prints (<see cref="PdfHost"/>).</summary>
public static class PdfPrint
{
    public const int MaxCopies = 999;
    private const int MaxSheets = 100_000;

    /// <summary>"1-3, 5, 8-" as 0-based pages in the order typed; blank or "all" is every page; null when it isn't a
    /// range of this file's pages.</summary>
    public static int[]? ParsePages(string text, int count)
    {
        text = text.Trim();
        if (text.Length == 0 || text.Equals("all", StringComparison.OrdinalIgnoreCase)) return Enumerable.Range(0, count).ToArray();
        var pages = new List<int>();
        foreach (var part in text.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var m = Regex.Match(part, @"^(\d*)\s*([-–]?)\s*(\d*)$");
            string a = m.Groups[1].Value, b = m.Groups[3].Value;
            bool range = m.Groups[2].Length > 0;
            if (!m.Success || a.Length + b.Length == 0 || (!range && b.Length > 0)) return null;
            int first = 1, last = count;
            if (a.Length > 0 && !int.TryParse(a, out first)) return null;
            if (!range) last = first;
            else if (b.Length > 0 && !int.TryParse(b, out last)) return null;
            if (first < 1 || last > count || first > last || pages.Count + (last - first + 1) > MaxSheets) return null;
            for (int p = first; p <= last; p++) pages.Add(p - 1);
        }
        return pages.Count == 0 ? null : pages.ToArray();
    }

    /// <summary>Every side to send, copies one after another (-1: a blank side, so two-sided copies each start a new sheet).
    /// The copies are sent by FileHub itself: many drivers ignore the copy count.</summary>
    public static IEnumerable<int> Sequence(int[] pages, int copies, bool twoSided)
    {
        for (int c = 0; c < copies; c++)
        {
            foreach (int p in pages) yield return p;
            if (twoSided && c < copies - 1 && pages.Length % 2 == 1) yield return -1;
        }
    }

    /// <summary>Where a page of w × h points goes on its sheet, in printer pixels from the printable area's corner. Fit:
    /// as big as the printable area takes, centred in it. Actual size: its real size, centred on the paper.</summary>
    public static (int X, int Y, int W, int H) Place(float w, float h, PrintSheet s, bool actual)
    {
        double pw = w / 72.0 * s.DpiX, ph = h / 72.0 * s.DpiY, x, y;
        if (actual) (x, y) = ((s.PaperW - pw) / 2 - s.OffX, (s.PaperH - ph) / 2 - s.OffY);
        else
        {
            // by shape in inches: the two directions may have different dots an inch
            double k = Math.Min(s.AreaW / pw, s.AreaH / ph);
            (pw, ph) = (pw * k, ph * k);
            (x, y) = ((s.AreaW - pw) / 2, (s.AreaH - ph) / 2);
        }
        return ((int)Math.Round(x), (int)Math.Round(y), Math.Max(1, (int)Math.Round(pw)), Math.Max(1, (int)Math.Round(ph)));
    }
}

/// <summary>One print job, in a helper process of its own (it flattens its own copy of the file, and a driver or page that
/// crashes ends only it). Events are raised on the job's thread.</summary>
public sealed class PdfPrintJob
{
    private readonly object _gate = new();
    private readonly string _path;
    private readonly PrintOptions _options;
    private string? _password;
    private PdfHelper? _helper;
    private bool _cancelled;

    /// <summary>Sides sent, of how many.</summary>
    public Action<int, int>? Progress;
    public Action<PrintOutcome, string>? Done;

    public PdfPrintJob(string path, string? password, PrintOptions options) => (_path, _password, _options) = (path, password, options);

    public void Start()
    {
        // a test may only ever print into a file: nothing on paper, no dialog on the owner's screen
        if (App.TestMode && (_options.Printer != "Microsoft Print to PDF" || string.IsNullOrEmpty(_options.Output)))
        {
            Log.Info("Test print refused: only Microsoft Print to PDF with an output file");
            Done?.Invoke(PrintOutcome.Failed, "Tests print only to Microsoft Print to PDF with an output file.");
            return;
        }
        new Thread(Run) { IsBackground = true, Name = "pdf print" }.Start();
    }

    /// <summary>Stops after the page being sent; a driver that doesn't answer in 10 s loses its helper.</summary>
    public void Cancel()
    {
        lock (_gate)
        {
            _cancelled = true;
            if (_helper == null) return;
            _helper.Cancel(PdfHost.PrintRequest);
            _ = Task.Delay(10_000).ContinueWith(_ => { lock (_gate) _helper?.Kill(); });
        }
    }

    private void Run()
    {
        PdfHelper? helper = null;
        var outcome = PrintOutcome.Failed;
        string message = "";
        try
        {
            helper = PdfHelper.Start(Library.Pdfium.MainPath ?? throw new InvalidOperationException("PDFium isn't installed"));
            lock (_gate)
            {
                if (_cancelled) { outcome = PrintOutcome.Cancelled; return; }
                _helper = helper;
            }
            using (helper.Deadline(120_000))
            {
                if (helper.In.ReadByte() != PdfHost.Ready) throw new InvalidDataException("the helper didn't start");
                helper.Out.Write(PdfHost.OpenCommand); helper.Out.Write(_path); helper.Out.Write(_password ?? ""); helper.Out.Flush();
                _password = null;
                if (helper.In.ReadByte() != PdfHost.Ok) { message = "The file can't be opened: " + helper.In.ReadString(); return; }
                for (int i = helper.In.ReadInt32(); i > 0; i--) { helper.In.ReadSingle(); helper.In.ReadSingle(); }
            }
            AllowSetForegroundWindow(helper.Process.Id);   // a "Save print output as" box may come up, in front
            var o = _options;
            var w = helper.Out;
            w.Write(PdfHost.PrintCommand);
            w.Write(o.Printer); w.Write(o.Output ?? ""); w.Write(Path.GetFileName(_path));
            w.Write(Math.Clamp(o.Copies, 1, PdfPrint.MaxCopies)); w.Write((int)o.Sides); w.Write(o.ActualSize); w.Write(o.Grey); w.Write(o.AsPicture);
            w.Write(o.Pages.Length);
            foreach (int p in o.Pages) w.Write(p);
            w.Flush();
            byte status;
            while ((status = helper.In.ReadByte()) == PdfHost.PrintProgress)
            {
                int done = helper.In.ReadInt32(), total = helper.In.ReadInt32();   // read even with no listener (Progress?.Invoke wouldn't)
                Progress?.Invoke(done, total);
            }
            message = helper.In.ReadString();
            outcome = status == PdfHost.Ok ? PrintOutcome.Done : status == PdfHost.Cancelled ? PrintOutcome.Cancelled : PrintOutcome.Failed;
        }
        catch (Exception e)
        {
            bool cancelled; lock (_gate) cancelled = _cancelled;
            outcome = cancelled ? PrintOutcome.Cancelled : PrintOutcome.Failed;
            message = "Printing stopped. \"Print as picture\" may get this file through.";
            if (!cancelled) Log.Warn($"Printing {_path} stopped: {e.Message}");
        }
        finally
        {
            lock (_gate) _helper = null;
            helper?.Dispose();
            Log.Info($"Print {Path.GetFileName(_path)} on {_options.Printer}: {outcome} {message}");
            Done?.Invoke(outcome, message);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int process);
}
