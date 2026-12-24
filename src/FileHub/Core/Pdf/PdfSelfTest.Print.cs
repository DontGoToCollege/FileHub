using System.Diagnostics;
using System.Drawing.Printing;
using System.IO;
using System.Windows.Media.Imaging;
using FileHub.Core.Shell;

namespace FileHub.Core.Pdf;

/// <summary>--selftest's checks of PDF printing (page ranges and placing as plain logic; real jobs into files through
/// "Microsoft Print to PDF", where it's installed) and of the background helper behind thumbnails and text.</summary>
internal static partial class PdfSelfTest
{
    private static void PrintLogic()
    {
        static string P(string text) => PdfPrint.ParsePages(text, 9) is { } p ? string.Join(",", p.Select(i => i + 1)) : "no";
        SelfTest.Eq("pdf print ranges", () => $"{P("")}|{P("All")}|{P("2-4, 7")}|{P("8-")}|{P("-2;5")}|{P("3,1,3")}",
            "1,2,3,4,5,6,7,8,9|1,2,3,4,5,6,7,8,9|2,3,4,7|8,9|1,2,5|3,1,3");
        SelfTest.Eq("pdf print bad ranges", () => string.Join(" ", new[] { "0", "10", "4-2", "1-10", "a", "-", "1-2-3", "1 2", ",", "99999999999" }.Select(P).Distinct()), "no");
        static string S(int copies, bool two, params int[] pages) => string.Join(",", PdfPrint.Sequence(pages, copies, two));
        SelfTest.Eq("pdf print copies", () => $"{S(2, false, 0, 1, 2)}|{S(2, true, 0, 1, 2)}|{S(2, true, 0, 1)}", "0,1,2,0,1,2|0,1,2,-1,0,1,2|0,1,0,1");
        // a Letter sheet at 600 dpi with a quarter inch of margin all round
        var sheet = new PrintSheet(5100, 6600, 150, 150, 4800, 6300, 600, 600);
        SelfTest.Eq("pdf print fit", () => PdfPrint.Place(612, 792, sheet, false), (0, 44, 4800, 6212));
        SelfTest.Eq("pdf print actual size is centred on the paper", () => PdfPrint.Place(612, 792, sheet, true), (-150, -150, 5100, 6600));
        SelfTest.Eq("pdf print small page at actual size", () => PdfPrint.Place(72, 144, sheet, true), (2100, 2550, 600, 1200));
        SelfTest.Eq("pdf print landscape sheet", () => PdfPrint.Place(792, 612, sheet.Turned(), false), (44, 0, 6212, 4800));
        SelfTest.Eq("pdf print uneven dpi keeps the shape", () => PdfPrint.Place(720, 720, new PrintSheet(6000, 3000, 0, 0, 6000, 3000, 600, 300), false), (0, 0, 6000, 3000));
    }

    /// <summary>A landscape-by-rotation page with a square and a filled field, and a field that has a value but no stored
    /// picture of it (as many filled forms do).</summary>
    private static byte[] Forms() => Build(new[]
    {
        "<< /Type /Catalog /Pages 2 0 R /AcroForm << /DR << /Font << /F1 9 0 R >> >> /Fields [7 0 R 10 0 R] >> >>",
        "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 9 0 R >> >> /Contents 5 0 R /Annots [10 0 R] >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Rotate 90 /Contents 6 0 R /Annots [7 0 R] >>",
        Stream("", "BT /F1 24 Tf 100 500 Td (Printed words) Tj ET"),
        Stream("", "0 0 0 rg 100 100 100 100 re f"),
        "<< /Type /Annot /Subtype /Widget /FT /Tx /T (turned) /Rect [300 100 400 200] /P 4 0 R /F 4 /AP << /N 8 0 R >> >>",
        Stream("/Type /XObject /Subtype /Form /BBox [0 0 100 100]", "1 0 0 rg 0 0 100 100 re f"),
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        "<< /Type /Annot /Subtype /Widget /FT /Tx /T (typed) /V (MMMM) /DA (/F1 60 Tf 0 g) /Rect [100 600 400 700] /P 3 0 R /F 4 >>",
    });

    /// <summary>Whether anything is drawn inside the area (x, y, w, h as fractions of the picture).</summary>
    private static bool Inked(BitmapSource? b, double x, double y, double w, double h)
    {
        if (b == null) return false;
        var area = new System.Windows.Int32Rect((int)(x * b.PixelWidth), (int)(y * b.PixelHeight), (int)(w * b.PixelWidth), (int)(h * b.PixelHeight));
        var px = new byte[area.Width * area.Height * 4];
        b.CopyPixels(area, px, area.Width * 4, 0);
        for (int i = 0; i < px.Length; i += 4) if (px[i] < 100 && px[i + 1] < 100 && px[i + 2] < 100) return true;
        return false;
    }

    private static void BackgroundHelper(string dir)
    {
        string sample = Path.Combine(dir, "thumb é.pdf"), forms = Path.Combine(dir, "forms.pdf"), bad = Path.Combine(dir, "bad thumb.pdf");
        File.WriteAllBytes(sample, Sample());
        File.WriteAllBytes(forms, Forms());
        File.WriteAllText(bad, "%PDF-1.7\nnot really a PDF");
        Pdfium.ThumbDeadline = SelfTest.Stuck;   // the helper runs below normal priority: on a busy PC a drawing can take the app's 10 s
        // 612 × 792 at 256 px: the square is around (48, 48), the form field around (113, 48)
        string Thumb() { var t = Pdfium.FirstPage(sample, 256); return t == null ? "none" : $"{t.PixelWidth}x{t.PixelHeight} {Colour(t, 48, 48)} {Colour(t, 113, 48)} {Colour(t, 10, 10)}"; }
        const string drawn = "197x256 000000 ff0000 ffffff";
        SelfTest.Eq("pdf thumbnail draws form fields", Thumb, drawn);
        SelfTest.Eq("pdf thumbnail draws a typed field without a stored look", () => Inked(Pdfium.FirstPage(forms, 512), 0.16, 0.12, 0.49, 0.12), true);
        SelfTest.Eq("pdf text for the index", () => Pdfium.Text(forms, 1000)?.Trim(), "Printed words");
        SelfTest.Eq("pdf text is capped", () => Pdfium.Text(forms, 7), "Printed");
        SelfTest.Eq("pdf damaged or missing file is skipped", () => $"{Pdfium.FirstPage(bad, 256) == null} {Pdfium.FirstPage(bad + "x", 256) == null} [{Pdfium.Text(bad, 100)}] [{Pdfium.Text(bad + "x", 100)}]", "True True [] []");
        // text in pictures keeps such a file as "no text" only while its helper lives; else every start would try it again
        SelfTest.Eq("pdf damaged file leaves the scan helper running", () => $"{Pdfium.Page(bad, 0, 256) == null} {Pdfium.ScanHelperRuns}", "True True");
        SelfTest.Eq("pdf background helper that died is replaced", () =>
        {
            using (var p = Process.GetProcessById(Pdfium.HelperIds.Thumbs)) { p.Kill(); p.WaitForExit(SelfTest.Stuck); }
            return Thumb();
        }, drawn);
        SelfTest.Eq("pdf hung helper costs one file only", () =>
        {
            int usual = Pdfium.ThumbDeadline;
            using var before = Process.GetProcessById(Pdfium.HelperIds.Thumbs);
            // stopped for real, so it can never answer first (a deadline of 0 raced the drawing)
            if (NtSuspendProcess(before.Handle) != 0) return "the helper can't be stopped";
            Pdfium.ThumbDeadline = 300;
            bool skipped = Pdfium.FirstPage(sample, 2048) == null;
            Pdfium.ThumbDeadline = usual;
            return $"{skipped} {before.WaitForExit(SelfTest.Stuck)} {Thumb()}";
        }, $"True True {drawn}");
        PrintJobs(dir, forms, sample);
    }

    [System.Runtime.InteropServices.DllImport("ntdll.dll")] private static extern int NtSuspendProcess(IntPtr process);

    private static void PrintJobs(string dir, string forms, string sample)
    {
        const string printer = "Microsoft Print to PDF";
        if (!PrinterSettings.InstalledPrinters.Cast<string>().Contains(printer)) return;
        int n = 0;
        // prints into a file and reads it back: the pages' shapes, then what 'look' sees in each
        string Print(string file, int[] pages, Func<BitmapSource?, float, float, int, string> look, int copies = 1, bool grey = false, bool picture = false)
        {
            string to = Path.Combine(dir, $"printed {++n}.pdf");
            using var done = new ManualResetEventSlim();
            string outcome = "no answer";
            // the output file is always given: nothing is ever asked on screen
            var job = new PdfPrintJob(file, null, new PrintOptions(printer, pages, copies, Grey: grey, AsPicture: picture, Output: to));
            job.Done = (o, why) => { outcome = $"{o} {why}".Trim(); done.Set(); };
            job.Start();
            if (!done.Wait(2 * SelfTest.Stuck)) { job.Cancel(); return "stuck"; }
            if (outcome != "Done") return outcome;
            // the spooler writes the file after the job is handed over, one job at a time for the whole PC
            for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < 2 * SelfTest.Stuck; Thread.Sleep(100))
            {
                if (new FileInfo(to) is not { Exists: true, Length: > 0 }) continue;   // not opened while the spooler still has it to make
                using var s = new Session(to);
                if (s.Next() is not (float W, float H)[] sizes) continue;
                return string.Join("; ", sizes.Select((size, i) =>
                    $"{(size.W > size.H ? "wide" : "tall")} {look(s.Draw(new PdfJob(i, (int)size.W, (int)size.H, 0, 0, (int)size.W, (int)size.H, 0)), size.W, size.H, i)}"));
            }
            return "no file";
        }
        // a point of the original page (from its top left) on whatever paper it was fitted to
        static string At(BitmapSource? b, float w, float h, double pageW, double pageH, double x, double y)
        {
            double k = Math.Min(w / pageW, h / pageH);
            string c = Colour(b, (int)((w - pageW * k) / 2 + x * k), (int)((h - pageH * k) / 2 + y * k));
            // a driver may store pictures with a little loss: fe0000 is red
            return c.Length != 6 ? c : string.Concat(Enumerable.Range(0, 3).Select(i => Convert.ToInt32(c.Substring(i * 2, 2), 16) switch { > 0xf4 => "ff", < 0x0b => "00", _ => c.Substring(i * 2, 2) }));
        }
        Func<BitmapSource?, float, float, int, string> square = (b, w, h, i) => i == 0 ? $"{At(b, w, h, 612, 792, 150, 150)} {At(b, w, h, 612, 792, 350, 150)} {At(b, w, h, 612, 792, 50, 50)}" : At(b, w, h, 792, 612, 150, 150);
        const string both = "tall 000000 ff0000 ffffff; wide 000000";
        SelfTest.Eq("pdf print draws form fields, and turns the paper for a wide page", () => Print(sample, new[] { 0, 1 }, square), both);
        SelfTest.Eq("pdf print as picture", () => Print(sample, new[] { 0, 1 }, square, picture: true), both);
        SelfTest.Eq("pdf print greyscale", () => Print(sample, new[] { 0 }, (b, w, h, _) => At(b, w, h, 612, 792, 350, 150) is var c && c[..2] == c[2..4] && c[2..4] == c[4..] && c != "ffffff" ? "grey" : c, grey: true), "tall grey");
        // page 2 is turned in the file: its field (black square at 150,150; red field at 150,350) must land turned with it
        SelfTest.Eq("pdf print range and copies, a field on a turned page", () => Print(forms, new[] { 1 }, (b, w, h, _) => $"{At(b, w, h, 792, 612, 150, 150)} {At(b, w, h, 792, 612, 150, 350)}", copies: 2),
            "wide 000000 ff0000; wide 000000 ff0000");
        SelfTest.Eq("pdf print keeps a typed field without a stored look", () => Print(forms, new[] { 0 }, (b, _, _, _) => Inked(b, 0.16, 0.12, 0.49, 0.12).ToString()), "tall True");
        SelfTest.Eq("pdf print can be cancelled", () =>
        {
            using var done = new ManualResetEventSlim();
            PrintOutcome? outcome = null;
            var job = new PdfPrintJob(sample, null, new PrintOptions(printer, new[] { 0 }, PdfPrint.MaxCopies, Output: Path.Combine(dir, "cancelled.pdf")));
            job.Progress = (_, _) => job.Cancel();   // with the job under way
            job.Done = (o, _) => { outcome = o; done.Set(); };
            job.Start();
            done.Wait(2 * SelfTest.Stuck);
            return outcome?.ToString();
        }, "Cancelled");
    }
}
