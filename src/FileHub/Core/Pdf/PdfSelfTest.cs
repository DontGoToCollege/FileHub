using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using FileHub.Core.Shell;
using FileHub.UI.Controls;

namespace FileHub.Core.Pdf;

/// <summary>--selftest's PDF checks: the viewer's layout (always), and the real helper process on tiny PDFs made here
/// (only where PDFium is installed: FILEHUB_LIBRARY or FileHub-Library beside the exe).</summary>
internal static partial class PdfSelfTest
{
    public static void Run()
    {
        Layout();
        Logic();
        PrintLogic();
        FormLogic();
        MarkLogic();
        PagesLogic();
        if (!Library.Pdfium.Installed) return;
        string dir = Path.Combine(Path.GetTempPath(), "filehub-pdf-test-" + Environment.ProcessId);
        try
        {
            Directory.CreateDirectory(dir);
            Helper(dir);
            TextAndSearch(dir);
            BackgroundHelper(dir);
            FormsAndSave(dir);
            Markup(dir);
            ManagePages(dir);
            Cleaning(dir);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    private static void Layout()
    {
        var pages = new (float, float)[] { (612, 792), (612, 792), (792, 612) };
        var l = new PdfLayout(pages, 0, 1, 1000);
        static string R(Rect r) => $"{r.X:0},{r.Y:0} {r.Width:0}x{r.Height:0}";
        SelfTest.Eq("pdf layout pages", () => $"{R(l[0])}; {R(l[1])}; {R(l[2])}; {l.Width:0}x{l.Height:0}", "130,10 816x1056; 130,1076 816x1056; 10,2142 1056x816; 1076x2968");
        SelfTest.Eq("pdf layout visible", () => $"{l.Visible(0, 500)} {l.Visible(1000, 200)} {l.Visible(2500, 468)} {l.PageAt(1e9)}", "(0, 0) (0, 1) (2, 2) 2");
        SelfTest.Eq("pdf layout current", () => $"{l.Current(0, 600)} {l.Current(900, 600)} {l.Current(2968 - 600, 600)}", "0 1 2");
        SelfTest.Eq("pdf layout turned", () => R(new PdfLayout(pages, 1, 0.5, 1000)[0]), "236,10 528x408");
        SelfTest.Eq("pdf zoom fit", () => $"{PdfLayout.FitWidth(pages, 0, 1076):0.###} {PdfLayout.FitPage(pages[0], 0, 1000, 548):0.###} {PdfLayout.FitWidth(pages, 0, 1):0.###}", $"{1.0:0.###} {0.5:0.###} {0.1:0.###}");
        SelfTest.Eq("pdf zoom clamp", () => $"{PdfLayout.Clamp(100)} {PdfLayout.Clamp(0)} {PdfLayout.Clamp(double.NaN)}", $"6 {0.1} 1");
        SelfTest.Eq("pdf zoom keeps the spot under the pointer", () =>
        {
            var after = new PdfLayout(pages, 0, 2, 1000);
            var pointer = new Point(500, 300);
            var at = PdfLayout.Anchor(l, new Point(0, 1100), pointer, after);
            double was = (1100 + pointer.Y - l[1].Y) / l[1].Height, now = (at.Y + pointer.Y - after[1].Y) / after[1].Height;
            double wasX = (pointer.X - l[1].X) / l[1].Width, nowX = (at.X + pointer.X - after[1].X) / after[1].Width;
            return Math.Abs(was - now) < 1e-9 && Math.Abs(wasX - nowX) < 1e-9;
        }, true);
        static string J(PdfJob j) => $"{j.X},{j.Y} {j.W}x{j.H} of {j.FullW}x{j.FullH}";
        SelfTest.Eq("pdf small page is one picture", () => { var (w, t) = PdfLayout.Jobs(0, 800, 1000, new Rect(0, 0, 800, 600), 0); return $"{J(w)}; {t.Count}"; }, "0,0 800x1000 of 800x1000; 0");
        SelfTest.Eq("pdf big page is tiles", () => { var (w, t) = PdfLayout.Jobs(0, 5000, 7000, new Rect(1000, 1000, 1100, 1100), 0); return $"{J(w)}; {t.Count}: {J(t[0])} .. {J(t[^1])}"; },
            "0,0 1462x2048 of 1462x2048; 9: 0,0 1024x1024 of 5000x7000 .. 2048,2048 1024x1024 of 5000x7000");
        SelfTest.Eq("pdf edge tile is cut to the page", () => J(PdfLayout.Jobs(0, 5000, 7000, new Rect(4900, 6900, 100, 100), 0).Tiles.Single()), "4096,6144 904x856 of 5000x7000");
        SelfTest.Eq("pdf page out of view has no tiles", () => PdfLayout.Jobs(0, 5000, 7000, Rect.Empty, 0).Tiles.Count, 0);
    }

    /// <summary>A tiny PDF: a Letter page with a black square and a red form field, then a page turned 90° in the file.</summary>
    private static byte[] Sample()
    {
        string[] objects =
        {
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [7 0 R] >> >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 5 0 R /Annots [7 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Rotate 90 /Contents 6 0 R >>",
            Stream("", "0 0 0 rg 100 592 100 100 re f"),
            Stream("", "0 0 0 rg 100 100 100 100 re f"),
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (name) /Rect [300 592 400 692] /P 3 0 R /F 4 /AP << /N 8 0 R >> >>",
            Stream("/Type /XObject /Subtype /Form /BBox [0 0 100 100]", "1 0 0 rg 0 0 100 100 re f"),
        };
        return Build(objects);
    }

    private static string Stream(string dictionary, string content) => $"<< {dictionary} /Length {content.Length} >>\nstream\n{content}\nendstream";

    /// <summary>Objects 1…n as a PDF file, object 1 the catalogue; characters are written as single bytes.</summary>
    private static byte[] Build(IReadOnlyList<string> objects, string trailer = "")
    {
        var pdf = new StringBuilder("%PDF-1.7\n");
        var at = new List<int>();
        for (int i = 0; i < objects.Count; i++) { at.Add(pdf.Length); pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n"); }
        int xref = pdf.Length;
        pdf.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (int offset in at) pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R {trailer} >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(pdf.ToString());
    }

    /// <summary>One client on one file, its events gathered so the test can wait for them.</summary>
    private sealed class Session : IDisposable
    {
        private readonly System.Collections.Concurrent.BlockingCollection<object> _events = new();
        public readonly PdfClient Client;
        private readonly System.Collections.Concurrent.BlockingCollection<PdfFormState> _forms = new();

        public PdfFormState? NextForm(int ms = SelfTest.Stuck) => _forms.TryTake(out var f, ms) ? f : null;
        public void SkipForms() { while (_forms.TryTake(out _)) { } }

        public Session(string path, string? password = null)
        {
            Client = new PdfClient(path, password);
            Client.Opened = s => _events.Add(s);
            Client.Failed = (p, _) => _events.Add(p);
            Client.Rendered = (j, b) => _events.Add((j, b));
            Client.TextRead = (page, text) => _events.Add((page, text));
            Client.OutlineRead = items => _events.Add(items);
            Client.InfoRead = info => _events.Add(info);
            Client.Found = (id, page, matches, searched, end) => _events.Add(new Hit(id, page, matches, searched, end));
            Client.FormChanged = f => _forms.Add(f);
            Client.Copied = (text, _) => _events.Add(text);
            Client.Start();
        }

        public object? Next() => _events.TryTake(out var e, SelfTest.Stuck) ? e : null;

        public BitmapSource? Draw(PdfJob job)
        {
            Client.Want(new[] { job });
            return Next() is (PdfJob j, BitmapSource b) && j == job ? b : null;
        }

        public void Dispose() => Client.Dispose();
    }

    private static string Colour(BitmapSource? b, int x, int y)
    {
        if (b == null) return "none";
        var px = new byte[4];
        b.CopyPixels(new Int32Rect(x, y, 1, 1), px, 4, 0);
        return $"{px[2]:x2}{px[1]:x2}{px[0]:x2}";
    }

    private static void Helper(string dir)
    {
        string good = Path.Combine(dir, "sample é.pdf"), bad = Path.Combine(dir, "bad.pdf");
        File.WriteAllBytes(good, Sample());
        File.WriteAllText(bad, "%PDF-1.7\nnot really a PDF");
        using (var s = new Session(good))
        {
            var sizes = s.Next() as (float W, float H)[];
            SelfTest.Eq("pdf helper opens", () => sizes == null ? "no" : string.Join(" ", sizes.Select(p => $"{p.W}x{p.H}")), "612x792 792x612");
            var page = s.Draw(new PdfJob(0, 612, 792, 0, 0, 612, 792, 0));
            // in picture pixels the square spans x 100-200, y 100-200; the field 300-400
            SelfTest.Eq("pdf helper draws the page and its form field", () => $"{Colour(page, 150, 150)} {Colour(page, 350, 150)} {Colour(page, 50, 50)}", "000000 ff0000 ffffff");
            SelfTest.Eq("pdf helper draws a tile", () => { var t = s.Draw(new PdfJob(0, 1224, 1584, 600, 200, 256, 256, 0)); return $"{Colour(t, 100, 100)} {Colour(t, 250, 100)} {Colour(t, 100, 250)}"; }, "ff0000 ffffff ffffff");
            SelfTest.Eq("pdf helper turns a page", () => { var t = s.Draw(new PdfJob(0, 792, 612, 0, 0, 792, 612, 1)); return $"{Colour(t, 642, 150)} {Colour(t, 642, 350)} {Colour(t, 150, 150)}"; }, "000000 ff0000 ffffff");
            SelfTest.Eq("pdf helper survives a page it can't draw", () => { s.Client.Want(new[] { new PdfJob(99, 100, 100, 0, 0, 100, 100, 0) }); return s.Next() is (PdfJob, null); }, true);
        }
        using (var s = new Session(bad)) SelfTest.Eq("pdf damaged file", () => s.Next() is PdfProblem p ? p.ToString() : "no answer", "Damaged");
        using (var s = new Session(Path.Combine(dir, "gone.pdf"))) SelfTest.Eq("pdf missing file", () => s.Next() is PdfProblem p ? p.ToString() : "no answer", "Unreadable");
        using (var s = new Session(good))
        {
            s.Next();
            using var helper = Process.GetProcessById(s.Client.HelperId);
            helper.Kill();
            SelfTest.Eq("pdf helper that dies is reported", () => s.Next() is PdfProblem p ? p.ToString() : "no answer", "Stopped");
        }
        var closing = new Session(good);
        closing.Next();
        using (var helper = Process.GetProcessById(closing.Client.HelperId))
        {
            closing.Dispose();
            SelfTest.Eq("pdf closing ends the helper", () => helper.WaitForExit(SelfTest.Stuck), true);
        }
        SelfTest.Eq("pdf file is free after closing", () => { File.Delete(good); return !File.Exists(good); }, true);
    }
}
