using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using FileHub.UI.Controls;

namespace FileHub.Core.Pdf;

/// <summary>--selftest's checks of the PDF viewer's text: search, selection, links, outline, password and copy, as plain
/// logic and through the real helper on PDFs made here (two columns, a turned page, right-to-left, a looping outline).</summary>
internal static partial class PdfSelfTest
{
    private sealed record Hit(int Id, int Page, PdfMatch[] Matches, int Searched, bool End);

    private static int[] Codes(string s) => s.Select(c => (int)c).ToArray();

    private static void Logic()
    {
        var codes = Codes("The quick exam\u0002\r\nple, the\r\n  Quick fox");
        static string F(List<(int, int)> found) => string.Join(" ", found.Select(f => $"{f.Item1}+{f.Item2}"));
        SelfTest.Eq("pdf find ignores case and line breaks", () => $"{F(PdfText.Find(codes, "quick"))}; {F(PdfText.Find(codes, "the quick"))}; {F(PdfText.Find(codes, "THE   QUICK"))}", "4+5 29+5; 0+9 22+12; 0+9 22+12");
        SelfTest.Eq("pdf find joins a word broken at a line's end", () => F(PdfText.Find(codes, "example")), "10+10");
        SelfTest.Eq("pdf find nothing", () => $"{PdfText.Find(codes, "zebra").Count} {PdfText.Find(codes, "  ").Count} {PdfText.Find(codes, "").Count} {PdfText.Find(Codes(""), "a").Count}", "0 0 0 0");
        SelfTest.Eq("pdf find hits don't overlap", () => F(PdfText.Find(Codes("aaaa"), "aa")), "0+2 2+2");
        SelfTest.Eq("pdf copy", () => PdfText.Copy(codes, 10, 20) + "|" + PdfText.Copy(codes, -5, 3) + "|" + PdfText.Copy(codes, 30, int.MaxValue), "exam-\r\nple|The|uick fox");
        SelfTest.Eq("pdf copy astral characters", () => PdfText.Copy(new[] { 0x1F600, 0xD83D, 0xDE00, 0, 0x110000 }, 0, 9), "\U0001F600\U0001F600");
        // "ab cd" on one line, "ef" on the next, and a second column to the right
        var text = Codes("ab cd\r\nefXY");
        Rect B(double x, double y) => new(x, y, 10, 12);
        var boxes = new[] { B(0, 0), B(10, 0), new Rect(20, 0, 0, 0), B(30, 0), B(40, 0), default(Rect) with { Width = 0 }, new Rect(0, 0, 0, 0), B(0, 20), B(10, 20), B(300, 0), B(310, 0) };
        SelfTest.Eq("pdf caret", () => string.Join(" ", new[] { new Point(2, 6), new Point(8, 6), new Point(55, 6), new Point(280, 6), new Point(-50, 26), new Point(100, 500), new Point(12, 17) }
            .Select(p => PdfText.Caret(text, boxes, p))), "0 1 5 9 7 9 8");
        SelfTest.Eq("pdf caret right to left", () => $"{PdfText.Caret(new[] { 0x5D0 }, new[] { B(0, 0) }, new Point(2, 6))} {PdfText.Caret(new[] { 0x5D0 }, new[] { B(0, 0) }, new Point(8, 6))}", "1 0");
        SelfTest.Eq("pdf word and line", () => $"{PdfText.Word(text, 3)} {PdfText.Word(text, 2)} {PdfText.Word(Codes("a, b"), 1)} {PdfText.Line(text, 8)} {PdfText.Word(Codes(""), 3)}", "(3, 5) (2, 3) (1, 2) (7, 11) (0, 0)");
        SelfTest.Eq("pdf highlight per line and column", () => string.Join("; ", PdfText.Areas(boxes, 0, 99).Select(r => $"{r.X:0},{r.Y:0} {r.Width:0}x{r.Height:0}")), "0,0 50x12; 0,20 20x12; 300,0 20x12");
        SelfTest.Eq("pdf only web and mail links open", () => string.Join(" ", new[] { "https://example.com/a b", "HTTP://example.com", "mailto:a@example.com", "file:///C:/Windows/notepad.exe", "C:\\Windows\\notepad.exe",
            "javascript:alert(1)", "ms-settings:", "\\\\server\\share", "relative/page", "https://x.com/\r\nfile:", "http://" + new string('a', 3000), "" }.Select(u => PdfText.Allowed(u) == null ? "n" : "y")), "y y y n n n n n n n n n");
        SelfTest.Eq("pdf date", () => $"{PdfText.Date("D:20260102030405+01'00'")}|{PdfText.Date("D:20260102")}|{PdfText.Date("yesterday")}|{PdfText.Date("D:20261399")}",
            $"{new DateTime(2026, 1, 2, 3, 4, 5):g}|{new DateTime(2026, 1, 2):g}|yesterday|D:20261399");
        SelfTest.Eq("pdf turned and back", () =>
        {
            var size = (W: 600f, H: 800f);
            var p = new Point(100, 50);
            return string.Join(" ", Enumerable.Range(0, 4).Select(r => $"{PdfLayout.Turned(p, size, r)}{(PdfLayout.Unturned(PdfLayout.Turned(p, size, r), size, r) == p ? "" : "!")}"));
        }, $"{new Point(100, 50)} {new Point(750, 100)} {new Point(500, 750)} {new Point(50, 500)}");
        SelfTest.Eq("pdf place and back", () =>
        {
            var pages = new (float, float)[] { (600, 800), (600, 800) };
            var l = new PdfLayout(pages, 1, 2, 1000);
            var area = l.Place(1, new Rect(100, 50, 20, 10), pages[1], 1);
            var back = l.OnPage(1, new Point(area.X + area.Width / 2, area.Y + area.Height / 2), pages[1], 1);
            return $"{back.X:0.##},{back.Y:0.##} {area.Width / area.Height:0.##}";
        }, "110,55 0.5");
    }

    /// <summary>Page 1: two columns and links; page 2: turned in the file, written to read upright; page 3: words to find and
    /// a right-to-left word. An outline that loops, with a very long title.</summary>
    private static byte[] TextSample()
    {
        const string cmap = "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /T def /CMapType 2 def 1 begincodespacerange <00> <FF> endcodespacerange 3 beginbfchar <61> <05D0> <62> <05D1> <63> <05D2> endbfchar endcmap end end";
        static string At(int x, int y, string s, string font = "F1") => $"BT /{font} 12 Tf 1 0 0 1 {x} {y} Tm ({s}) Tj ET\n";
        const string fonts = "/Resources << /Font << /F1 9 0 R /F2 10 0 R >> >>";
        string Page(int contents, string more = "") => $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] {fonts} /Contents {contents} 0 R {more} >>";
        string Link(string what, int y) => $"<< /Type /Annot /Subtype /Link /Rect [72 {y} 172 {y + 14}] /Border [0 0 0] {what} >>";
        return Build(new[]
        {
            "<< /Type /Catalog /Pages 2 0 R /Outlines 16 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 >>",
            Page(6, "/Annots [12 0 R 13 0 R 14 0 R 15 0 R]"),
            Page(7, "/Rotate 90"),
            Page(8),
            Stream("", At(72, 700, "alpha one") + At(72, 684, "alpha two") + At(350, 700, "beta one") + At(350, 684, "beta two") + At(72, 400, "see https://example.org/x here")),
            Stream("", "BT /F1 12 Tf 0 1 -1 0 100 72 Tm (turned words here) Tj ET"),
            Stream("", At(72, 700, "needle in a haystack") + At(72, 600, "another Needle") + At(72, 500, "cba", "F2")),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /ToUnicode 11 0 R >>",
            Stream("", cmap),
            Link("/A << /S /URI /URI (https://example.com/page) >>", 300),
            Link("/Dest [5 0 R /XYZ 0 396 0]", 270),
            Link("/A << /S /Launch /F (notepad.exe) >>", 240),
            Link("/A << /S /URI /URI (javascript:alert) >>", 210),
            "<< /Type /Outlines /First 17 0 R /Last 18 0 R >>",
            "<< /Title (First) /Parent 16 0 R /Next 18 0 R /First 19 0 R /Last 19 0 R /Dest [3 0 R /Fit] >>",
            $"<< /Title ({new string('x', 2000)}) /Parent 16 0 R /A << /S /GoTo /D [5 0 R /Fit] >> >>",
            "<< /Title (Child) /Parent 17 0 R /Next 19 0 R /Dest [4 0 R /Fit] >>",
            "<< /Title (Sample title) /CreationDate (D:20260102030405) >>",
        }, "/Info 20 0 R");
    }

    private static byte[] Rc4(byte[] key, byte[] data)
    {
        var s = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        for (int i = 0, j = 0; i < 256; i++) { j = (j + s[i] + key[i % key.Length]) & 255; (s[i], s[j]) = (s[j], s[i]); }
        var result = new byte[data.Length];
        for (int k = 0, i = 0, j = 0; k < data.Length; k++)
        {
            i = (i + 1) & 255; j = (j + s[i]) & 255; (s[i], s[j]) = (s[j], s[i]);
            result[k] = (byte)(data[k] ^ s[(s[i] + s[j]) & 255]);
        }
        return result;
    }

    /// <summary>One page reading "locked words", protected with the PDF standard 40-bit handler and the password "open".</summary>
    private static byte[] LockedSample()
    {
        byte[] pad = Convert.FromHexString("28BF4E5E4E758A4164004E56FFFA01082E2E00B6D0683E802F0CA9FE6453697A");
        byte[] Padded(string s) => Encoding.Latin1.GetBytes(s).Concat(pad).Take(32).ToArray();
        byte[] id = new byte[16], p = BitConverter.GetBytes(-4);
        byte[] owner = Rc4(MD5.HashData(Padded("owner"))[..5], Padded("open"));
        byte[] key = MD5.HashData(Padded("open").Concat(owner).Concat(p).Concat(id).ToArray())[..5];
        byte[] pageKey = MD5.HashData(key.Concat(new byte[] { 4, 0, 0, 0, 0 }).ToArray())[..10];
        string content = Encoding.Latin1.GetString(Rc4(pageKey, Encoding.Latin1.GetBytes("BT /F1 12 Tf 72 700 Td (locked words) Tj ET")));
        string hexId = Convert.ToHexString(id);
        return Build(new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>",
            Stream("", content),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Filter /Standard /V 1 /R 2 /P -4 /O <{Convert.ToHexString(owner)}> /U <{Convert.ToHexString(Rc4(key, pad))}> >>",
        }, $"/Encrypt 6 0 R /ID [<{hexId}> <{hexId}>]");
    }

    private static void TextAndSearch(string dir)
    {
        string file = Path.Combine(dir, "text.pdf"), locked = Path.Combine(dir, "locked.pdf");
        File.WriteAllBytes(file, TextSample());
        File.WriteAllBytes(locked, LockedSample());
        using (var s = new Session(file))
        {
            s.Next();
            PdfPageText? Page(int n) { s.Client.WantText(new[] { n }); return s.Next() is (int got, PdfPageText t) && got == n ? t : null; }
            var one = Page(0);
            if (one == null) { SelfTest.Eq("pdf text is read", () => "nothing", "text"); return; }
            string all = PdfText.Copy(one.Codes, 0, one.Codes.Length);
            SelfTest.Eq("pdf text, one column then the other", () => all.Replace("\r\n", "/"), "alpha one/alpha two/beta one/beta two/see https://example.org/x here");
            // text baselines at y 700 and 684 of 792: the lines' middles are about 88 and 104 points from the top
            string Drag(Point a, Point b) => PdfText.Copy(one.Codes, PdfText.Caret(one.Codes, one.Boxes, a), PdfText.Caret(one.Codes, one.Boxes, b)).Replace("\r\n", "/");
            SelfTest.Eq("pdf selecting down one column stays in it", () => Drag(new(72, 88), new(200, 104)), "alpha one/alpha two");
            SelfTest.Eq("pdf selecting in the second column", () => Drag(new(345, 88), new(500, 88)), "beta one");
            SelfTest.Eq("pdf character boxes are on the page", () => one.Boxes.Where(b => b.Width > 0).All(b => b.Left >= 70 && b.Right <= 450 && b.Top >= 75 && b.Bottom <= 400 && b.Height is > 8 and < 20), true);
            SelfTest.Eq("pdf links", () => string.Join(" ", one.Links.Select(l => l.Uri ?? $"page {l.Page + 1} {l.Down:0.##}")), "https://example.com/page page 3 0.5 javascript:alert https://example.org/x");
            SelfTest.Eq("pdf link areas are where the file has them", () => $"{one.Links[0].Area.X:0},{one.Links[0].Area.Y:0} {one.Links[0].Area.Width:0}x{one.Links[0].Area.Height:0}", "72,478 100x14");
            var two = Page(1)!;
            SelfTest.Eq("pdf turned page text", () => PdfText.Copy(two.Codes, 0, two.Codes.Length), "turned words here");
            // written from (100, 72) upwards on the unturned page: shown 72 from the left and 100 from the top
            SelfTest.Eq("pdf turned page reads left to right", () => { var b = two.Boxes[0]; var e = two.Boxes[^1]; return b.Left is > 68 and < 76 && b.Top is > 84 and < 104 && e.Left > b.Left + 60 && Math.Abs(e.Top - b.Top) < 1; }, true);
            SelfTest.Eq("pdf selecting on a turned page", () => PdfText.Copy(two.Codes, PdfText.Caret(two.Codes, two.Boxes, new(72, 96)), PdfText.Caret(two.Codes, two.Boxes, new(700, 96))), "turned words here");
            var three = Page(2)!;
            SelfTest.Eq("pdf right-to-left text reads in its own order", () => PdfText.Copy(three.Codes, 0, three.Codes.Length).Replace("\r\n", "/"), "needle in a haystack/another Needle/\u05D0\u05D1\u05D2");

            (string Pages, int Total, List<PdfMatch> All) Search(int id, string query, int from)
            {
                s.Client.Find(id, query, from);
                var pages = new List<string>(); var matches = new List<PdfMatch>();
                while (s.Next() is Hit h)
                {
                    if (h.Id != id) continue;
                    if (h.Matches.Length > 0) pages.Add($"{h.Page + 1}:{h.Matches.Length}");
                    matches.AddRange(h.Matches);
                    if (h.End) break;
                }
                return (string.Join(" ", pages), matches.Count, matches);
            }
            SelfTest.Eq("pdf search starts at the current page and goes round", () => Search(1, "e", 1).Pages is var p && p.StartsWith("2:", StringComparison.Ordinal) && p.IndexOf("3:", StringComparison.Ordinal) < p.IndexOf("1:", StringComparison.Ordinal), true);
            var needle = Search(2, "needle", 0);
            SelfTest.Eq("pdf search results", () => $"{needle.Pages} = {needle.Total}", "3:2 = 2");
            SelfTest.Eq("pdf search marks", () => string.Join(" ", needle.All.Select(m => $"{m.Start}+{m.Count} at {m.Areas.Length}:{(m.Areas[0].X is > 70 and < 130 && m.Areas[0].Width > 30 ? "ok" : m.Areas[0].ToString())}")), "0+6 at 1:ok 30+6 at 1:ok");
            SelfTest.Eq("pdf search with no results", () => Search(3, "zzz", 2).Total, 0);
            SelfTest.Eq("pdf a new search replaces the old one", () => { s.Client.Find(4, "e", 0); return Search(5, "beta", 0).Total; }, 2);

            SelfTest.Eq("pdf copy across pages", () => { s.Client.Copy(0, one.Codes.Length - 4, 2, 6); return (s.Next() as string)?.Replace("\r\n", "/"); }, "here/turned words here/needle");
            SelfTest.Eq("pdf copy of everything", () => { s.Client.Copy(0, 0, 2, int.MaxValue); return (s.Next() as string)?.Length > all.Length + 40; }, true);
            SelfTest.Eq("pdf outline, looping entries and long titles", () =>
            {
                s.Client.WantOutline();
                return s.Next() is List<PdfOutlineItem> o ? string.Join(" ", o.Select(i => $"{i.Depth}:{(i.Title.Length > 20 ? i.Title.Length.ToString() : i.Title)}>{i.Page + 1}")) : "none";
            }, "0:First>1 1:Child>2 0:501>3");
            SelfTest.Eq("pdf details", () =>
            {
                s.Client.WantInfo();
                return s.Next() is List<KeyValuePair<string, string>> i ? string.Join(" ", i.Where(k => k.Key is "Title" or "CreationDate" or "Version" or "Protected").Select(k => k.Value)) : "none";
            }, "Sample title D:20260102030405 1.7 No");
            SelfTest.Eq("pdf thumbnail", () => s.Draw(new PdfJob(0, 85, 110, 0, 0, 85, 110, 0, Thumb: true))?.PixelWidth, 85);
            SelfTest.Eq("pdf page drawn ahead of a thumbnail", () =>
            {
                var thumb = new PdfJob(1, 110, 85, 0, 0, 110, 85, 0, Thumb: true);
                s.Client.WantThumbs(new[] { thumb });
                s.Client.Want(new[] { new PdfJob(0, 612, 792, 0, 0, 612, 792, 0) });
                var got = new HashSet<bool>();
                for (int i = 0; i < 2 && s.Next() is (PdfJob j, _); i++) got.Add(j.Thumb);
                return got.Count;
            }, 2);
        }
        using (var s = new Session(locked)) SelfTest.Eq("pdf locked file asks for a password", () => s.Next()?.ToString(), "Password");
        using (var s = new Session(locked, "wrong")) SelfTest.Eq("pdf wrong password", () => s.Next()?.ToString(), "Password");
        using (var s = new Session(locked, "open"))
        {
            SelfTest.Eq("pdf right password opens it", () => s.Next() is (float, float)[] { Length: 1 }, true);
            SelfTest.Eq("pdf locked file's text", () => { s.Client.WantText(new[] { 0 }); return s.Next() is (int, PdfPageText t) ? PdfText.Copy(t.Codes, 0, 99) : null; }, "locked words");
        }
    }
}
