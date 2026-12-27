using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileHub.Core.Database;
using FileHub.Core.Indexing;
using FileHub.Core.Shell;

namespace FileHub.Core;

/// <summary>--selftest's checks of text in pictures: which files and in what order, keeping and putting back the text
/// (temporary databases), and one real recognition of words drawn in memory.</summary>
public static partial class SelfTest
{
    private static void Ocr()
    {
        Eq("ocr which files", () => string.Join(" ", new[] { @"D:\p\a.png", @"D:\p\b.JPG", @"D:\p\c.cr2", @"D:\p\d.ico", @"D:\p\e.txt", @"D:\x\node_modules\f.png",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "g.png") }.Select(p => OcrIndexer.Wanted(p) ? "1" : "0")), "1 1 0 0 0 0 0");
        Eq("ocr too small", () => $"{OcrIndexer.TooSmall(16, 16)} {OcrIndexer.TooSmall(256, 256)} {OcrIndexer.TooSmall(900, 20)} {OcrIndexer.TooSmall(600, 200)}", "True True True False");
        Eq("ocr order", () => string.Join(" ", OcrIndexer.Rank(@"D:\Screenshots\a.jpg", 0, 0), OcrIndexer.Rank(@"D:\p\Screenshot 1.jpg", 0, 0), OcrIndexer.Rank(@"D:\p\a.png", 1920, 1080),
            OcrIndexer.Rank(@"D:\p\a.png", 1170, 2532), OcrIndexer.Rank(@"D:\p\a.png", 800, 800), OcrIndexer.Rank(@"D:\p\a.jpg", 1920, 1080), OcrIndexer.Rank(@"D:\p\a.pdf", 0, 0)), "0 0 0 0 1 1 2");

        Eq("indexing progress line", () => UI.Common.IndexingStatus.ProgressLine("contents", 1000, 7000, [('E', 0), ('F', 6000)], 50) + "|" + UI.Common.IndexingStatus.ProgressLine("contents", 5, 5, [], 0),
            $"contents: {6000:N0} of {7000:N0} files left (F: {6000:N0}); 50 files/s in the last minute, about 2 min at that pace|contents: 0 of 5 files left");

        string dir = Path.Combine(Path.GetTempPath(), "FileHub-ocrtest-" + Environment.ProcessId);
        try
        {
            using var kept = new OcrDb(Path.Combine(dir, "ocr.db"));
            using var meta = new MetaDb(Path.Combine(dir, "meta.db"));
            meta.KeptText = kept.Text;
            string Found(string word) => string.Join(",", meta.SearchContent(word, 10, false).Select(Path.GetFileName).Order());
            const string png = @"C:\nowhere\shot.png", pdf = @"C:\nowhere\scan.pdf", real = @"C:\nowhere\real.pdf";

            kept.Put(png, 5, 100, "zebra"); kept.Put(pdf, 6, 200, "giraffe");
            Eq("ocr kept by stamp", () => $"{kept.Text(png, 5)}|{kept.Text(png, 4) ?? "-"}", "zebra|-");
            meta.UpsertContentBatch([(pdf, 6, 200, ""), (real, 7, 300, "walrus")]);
            meta.PutOcr([(png, 5, 100, "zebra"), (real, 7, 300, "impostor")]);
            Eq("ocr text searchable", () => $"{Found("zebra")} {Found("giraffe")}", "shot.png scan.pdf");
            Eq("ocr never replaces a PDF's own text", () => $"{Found("walrus")}|{Found("impostor")}", "real.pdf|");
            meta.ClearContent();
            meta.UpsertContentBatch([(pdf, 6, 200, "")]);   // the content pass, reading it again
            meta.PutOcr([(png, 5, 100, kept.Text(png, 5)!)]);
            Eq("ocr put back after a rebuild", () => $"{Found("zebra")} {Found("giraffe")}", "shot.png scan.pdf");
            Eq("ocr empty PDFs", () => { meta.UpsertContentBatch([(@"C:\nowhere\blank.pdf", 1, 1, "")]); return string.Join(",", meta.EmptyPdfs().Select(r => Path.GetFileName(r.path))); }, "blank.pdf");

            Eq("ocr moved file", () => $"{kept.FindMoved(@"C:\other\shot.png", 5, 100)}|{kept.FindMoved(@"C:\nowhere\renamed.png", 5, 100)}|{kept.FindMoved(@"C:\other\shot.png", 5, 101) ?? "-"}", "zebra|zebra|-");
            kept.MovePrefix(@"C:\nowhere\", @"Q:\nowhere\");
            Eq("ocr drive letter change", () => $"{kept.Text(png, 5) ?? "-"} {kept.Text(@"Q:\nowhere\shot.png", 5)}", "- zebra");
            kept.Remove(@"Q:\nowhere");
            Eq("ocr folder removed", () => kept.Stamps().Count, 0);
            meta.RemovePath(png);
            Eq("ocr gone when deleted", () => Found("zebra"), "");

            // upkeep lets other writers in between its steps, stops when asked, and loses nothing
            meta.BulkMode(true);
            for (int i = 0; i < 12; i++) meta.UpsertContentBatch([($@"C:\nowhere\m{i:D2}.txt", 1, 1, "marmot")]);
            Eq("upkeep steps aside", () =>
            {
                int steps = 0; bool wrote = false;
                meta.Maintain(CancellationToken.None, () => { steps++; wrote = Task.Run(() => meta.SetValue("k", "v")).Wait(Stuck); return false; });
                return $"{steps} {wrote} {meta.SearchContent("marmot", 100, false).Count}";
            }, "1 True 12");

            // one insert serves a whole batch: every row its own text, whatever is in it; one that stops halfway leaves nothing and the priority as it was
            Eq("contents written in a batch", () =>
            {
                static IEnumerable<(string, long, long, string)> Stops() { yield return (@"C:\nowhere\half.txt", 1, 1, "ibex"); throw new IOException("stop"); }
                string stopped = "no";
                try { meta.UpsertContentBatch(Stops()); } catch (IOException) { stopped = "yes"; }
                meta.UpsertContentBatch([(@"C:\nowhere\a.txt", 1, 1, "émeu before\0quokka \uD800 after"), (@"C:\nowhere\none.txt", 1, 1, ""), (@"C:\nowhere\b.txt", 1, 1, "tapir"), (@"C:\nowhere\a.txt", 2, 1, "émeu before\0quokka \uD800 numbat")]);
                return $"{stopped} {Thread.CurrentThread.Priority} {Found("ibex")}|{Found("émeu")}|{Found("quokka")}|{Found("numbat")}|{Found("after")}|{Found("tapir")}";
            }, "yes Normal |a.txt|a.txt|a.txt||b.txt");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch { }
        }

        string? read = null; Exception? failed = null;
        var t = new Thread(() =>
        {
            try
            {
                using var ocr = WinOcr.Create();
                if (ocr == null) return;
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())   // no background: see-through, as some PNGs are
                    dc.DrawText(new FormattedText("Purple elephant invoice", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 36, Brushes.Black, 1.0), new Point(20, 20));
                var bitmap = new RenderTargetBitmap(640, 100, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(visual);
                read = ocr.Read(bitmap).ToLowerInvariant();
            }
            catch (Exception e) { failed = e; }
        });
        t.SetApartmentState(ApartmentState.MTA);
        t.Start(); t.Join();
        if (read == null && failed == null) Lines.Add("PASS ocr recognition: skipped, Windows has no OCR language installed");
        else Eq("ocr recognition", () => failed?.ToString() ?? read, "purple elephant invoice");
    }
}
