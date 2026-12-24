using System.IO;
using System.Windows;
using FileHub.UI.Controls;
using FileHub.UI.Tools;

namespace FileHub.Core.Pdf;

/// <summary>--selftest's checks of markup: places on turned pages, strokes, clicking and the slimmed update as plain
/// logic, then every kind added, moved, recoloured and removed through the real helper on a plain, a turned and a
/// cropped page, saved, read back and flattened.</summary>
internal static partial class PdfSelfTest
{
    private static void MarkLogic()
    {
        static string P(Point p) => $"{p.X:0.#},{p.Y:0.#}";
        static string R(Rect r) => $"{r.X:0},{r.Y:0} {r.Width:0}x{r.Height:0}";
        var page = (600f, 800f);
        SelfTest.Eq("pdf mark: right and down as seen match the viewer's turn", () => Enumerable.Range(0, 4).All(turn =>
        {
            var (right, down) = PdfAnnots.Axes(turn);
            var at = new Point(100, 200);
            var seen = PdfLayout.Turned(at, page, turn);
            return PdfLayout.Turned(at + right * 10, page, turn) == seen + new Vector(10, 0) && PdfLayout.Turned(at + down * 10, page, turn) == seen + new Vector(0, 10);
        }), true);
        SelfTest.Eq("pdf mark: a box as seen", () => string.Join(" | ", Enumerable.Range(0, 4).Select(turn =>
        {
            var r = PdfAnnots.Box(new Point(100, 200), 30, 10, turn);
            var s = PdfAnnots.Seen(r, turn);
            return $"{R(r)} {P(PdfAnnots.Origin(r, turn))} {s.Width:0}x{s.Height:0}";
        })), "100,200 30x10 100,200 30x10 | 100,170 10x30 100,200 30x10 | 70,190 30x10 100,200 30x10 | 90,200 10x30 100,200 30x10");
        // a page 600 × 800 shown from a file whose page is turned: top left (0,0), top right (0,600), bottom left (800,0)
        var m = PdfAnnots.ToFile(600, 800, new Point(0, 0), new Point(0, 600), new Point(800, 0));
        SelfTest.Eq("pdf mark: page to file", () => $"{P(PdfAnnots.Map(m, new Point(600, 0)))} {P(PdfAnnots.Map(m, new Point(0, 800)))} {R(PdfAnnots.Map(m, new Rect(10, 20, 30, 40)))}", "0,600 800,0 20,10 40x30");
        SelfTest.Eq("pdf mark: moving and resizing points", () => P(PdfAnnots.Remap(new Point(15, 20), new Rect(10, 10, 10, 20), new Rect(100, 100, 40, 20))), "120,110");
        SelfTest.Eq("pdf ink smoothing keeps the ends and drops doubles", () =>
        {
            var s = PdfAnnots.Smooth(new[] { new Point(0, 0), new Point(0.1, 0), new Point(10, 4), new Point(20, 0), new Point(20.2, 0) });
            return $"{s.Length} {P(s[0])} {P(s[1])} {P(s[^1])}";
        }, "3 0,0 10.1,2 20.2,0");
        SelfTest.Eq("pdf ink of one click is one point", () => PdfAnnots.Smooth(new[] { new Point(5, 5), new Point(5.1, 5) }).Length, 2);
        SelfTest.Eq("pdf arrow", () => { var a = PdfAnnots.Arrow(new Point(0, 0), new Point(100, 0)); return $"{a.Length} {P(a[1][0])} {P(a[1][1])} {P(a[1][2])}"; }, "2 88,-6.6 100,0 88,6.6");

        static PdfMark Mark(PdfMarkKind kind, Rect area, int index = 0, params Point[] stroke)
            => new(0, index, kind, true, area, new[] { area }, stroke.Length > 0 ? new[] { stroke } : Array.Empty<Point[]>(), 0, "", 0, "");
        var box = Mark(PdfMarkKind.Box, new Rect(100, 100, 100, 50));
        SelfTest.Eq("pdf hit: a box by its edge, inside it only where there's no text", () =>
            $"{PdfAnnots.Hits(box, new Point(100, 120), 4, true)} {PdfAnnots.Hits(box, new Point(150, 125), 4, true)} {PdfAnnots.Hits(box, new Point(150, 125), 4, false)} {PdfAnnots.Hits(box, new Point(90, 125), 4, false)}", "True False True False");
        var circle = Mark(PdfMarkKind.Circle, new Rect(0, 0, 100, 100));
        SelfTest.Eq("pdf hit: a circle isn't its corners", () => $"{PdfAnnots.Hits(circle, new Point(3, 3), 4, false)} {PdfAnnots.Hits(circle, new Point(50, 1), 4, true)} {PdfAnnots.Hits(circle, new Point(50, 50), 4, true)}", "False True False");
        var line = Mark(PdfMarkKind.Pen, new Rect(0, 0, 100, 100), 1, new Point(0, 0), new Point(100, 100));
        SelfTest.Eq("pdf hit: a line near it, not anywhere in its box", () => $"{PdfAnnots.Hits(line, new Point(52, 48), 4, false)} {PdfAnnots.Hits(line, new Point(90, 10), 4, false)}", "True False");
        var mark = Mark(PdfMarkKind.Highlight, new Rect(0, 0, 100, 20), 2);
        var note = Mark(PdfMarkKind.Note, new Rect(10, 0, 18, 18), 0);
        SelfTest.Eq("pdf hit: a highlight gives way to what's on it", () => $"{PdfAnnots.Hit(new[] { note, mark }, new Point(15, 5), 4, true)?.Index} {PdfAnnots.Hit(new[] { note, mark }, new Point(60, 5), 4, true)?.Index}", "0 2");
        SelfTest.Eq("pdf added text: what the built-in font writes", () => $"{PdfAnnots.Plain("Café €5 “ok”\n")} {PdfAnnots.Plain("Привет")} {PdfAnnots.Plain("✓")} {PdfAnnots.Plain("שלום")}", "True False False False");
        SelfTest.Eq("pdf signature: white paper clears, ink stays, cut to the ink", () =>
        {
            var px = Enumerable.Repeat((byte)255, 4 * 3 * 4).ToArray();
            px[(1 * 4 + 2) * 4] = px[(1 * 4 + 2) * 4 + 1] = px[(1 * 4 + 2) * 4 + 2] = 20;
            PdfAnnots.ClearPaper(px);
            var cut = PdfAnnots.Inked(px, 4, 3);
            return $"{px[3]} {px[(1 * 4 + 2) * 4 + 3]} {cut.X},{cut.Y} {cut.Width}x{cut.Height}";
        }, "0 255 2,1 1x1");
        SelfTest.Eq("pdf marks cross the pipe", () =>
        {
            var s = new MemoryStream();
            var e = new PdfMarkEdit(PdfMarkOp.Change, PdfMarkKind.Pen, 3) { Index = 2, Key = "k", Color = 5, Text = "t", Area = new Rect(1, 2, 3, 4), Points = new[] { new Point(7, 8) }, Image = new byte[] { 9 } };
            PdfAnnots.Write(new BinaryWriter(s), e);
            PdfAnnots.Write(new BinaryWriter(s), new[] { line });
            s.Position = 0;
            var r = new BinaryReader(s);
            var back = PdfAnnots.ReadEdit(r);
            var marks = PdfAnnots.ReadMarks(r);
            return $"{back.Op} {back.Index} {back.Key} {back.Text} {R(back.Area)} {P(back.Points[0])} {back.Image![0]} {marks[0].Kind} {marks[0].Strokes[0].Length}";
        }, "Change 2 k t 1,2 3x4 7,8 9 Pen 2");
        SelfTest.Eq("pdf checked pages are read from the fingerprint", () => $"{string.Join("+", PdfAnnots.Marked("type=0 pages=3 fields=AB marks=0,2:CD"))} {PdfAnnots.Marked("type=0 pages=3 fields=AB").Length}", "0+2 0");
        SelfTest.Eq("pdf slimming an update with an index stream", () =>
        {
            var encoding = System.Text.Encoding.Latin1;
            string big = new('A', 3000), was = $"%PDF-1.7\n5 0 obj\r<</Length 3000>>stream\r\n{big}\r\nendstream\rendobj\r";
            int first = was.Length;
            string same = $"5 0 obj\r\n<</Length 3000>>stream\r\n{big}\r\nendstream\r\nendobj\r\n", changed = "6 0 obj\r\n<</X 1>>\r\nendobj\r\n";
            static string Four(int v) => new(new[] { (char)(v >> 24 & 255), (char)(v >> 16 & 255), (char)(v >> 8 & 255), (char)(v & 255), '\0' });
            string index = $"7 0 obj <</Type/XRef/Size 8/W[0 4 1]/Index[5 1 6 1]/Length 10>>stream\r\n{Four(first)}{Four(first + same.Length)}\r\nendstream\r\nendobj\r\n";
            var pdf = encoding.GetBytes(was + same + changed + index + $"startxref\r\n{first + same.Length + changed.Length}\r\n%%EOF\r\n");
            var slim = encoding.GetString(PdfAnnots.Slim(pdf, first));
            int at = slim.IndexOf("6 0 obj", StringComparison.Ordinal), table = slim.IndexOf("7 0 obj", StringComparison.Ordinal);
            return $"{at == first} {slim.Contains("/Index[6 1]/Length 5>>stream\r\n" + Four(first) + "\r\nendstream", StringComparison.Ordinal)} {slim.EndsWith($"startxref\r\n{table}\r\n%%EOF\r\n", StringComparison.Ordinal)} {pdf.Length - slim.Length > 3000}";
        }, "True True True True");
        SelfTest.Eq("pdf slimming keeps a shortened stream and a form with a box", () =>
        {
            var encoding = System.Text.Encoding.Latin1;
            string big = new('A', 3000);
            bool Kept(string before, string dictionary)
            {
                string was = $"%PDF-1.7\n5 0 obj\r<<{dictionary}>>stream\r\n{before}\r\nendstream\rendobj\r", now = $"5 0 obj\r\n<<{dictionary}>>stream\r\n{big}\r\nendstream\r\nendobj\r\n";
                var pdf = encoding.GetBytes(was + now + $"xref\r\n5 1\r\n{was.Length:D10} 00000 n\r\ntrailer\r\n<<>>\r\nstartxref\r\n{was.Length + now.Length}\r\n%%EOF\r\n");
                return ReferenceEquals(PdfAnnots.Slim(pdf, was.Length), pdf);
            }
            return $"{Kept(big + "B", "/Length 3000")} {Kept(big, "/BBox[0 0 1 1]")} {Kept(big, "/Length 3000")}";
        }, "True True False");
        SelfTest.Eq("pdf slimming leaves what it doesn't understand", () => { var odd = System.Text.Encoding.ASCII.GetBytes("%PDF\nxref\njunk\nstartxref\n5\n%%EOF"); return ReferenceEquals(PdfAnnots.Slim(odd, 3), odd) && ReferenceEquals(PdfAnnots.Slim(odd, 0), odd); }, true);
    }

    /// <summary>Three pages with a line of text: plain (with a big picture), turned 90° in the file, and cropped.</summary>
    private static byte[] MarkSample()
    {
        const string font = "/Resources << /Font << /F 7 0 R >> >>";
        // compressed, as pictures in real files are (PDFium compresses what isn't on the way out, which is then "changed")
        var random = new Random(1);
        var raw = new byte[120 * 120 * 3];
        random.NextBytes(raw);
        var packed = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.Fastest, true)) z.Write(raw);
        string noise = System.Text.Encoding.Latin1.GetString(packed.ToArray());
        return Build(new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 6 0 R /Resources << /Font << /F 7 0 R >> /XObject << /P 8 0 R >> >> >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Rotate 90 /Contents 9 0 R {font} >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /CropBox [50 100 450 700] /Contents 10 0 R {font} >>",
            Stream("", "BT /F 24 Tf 100 700 Td (Hello markup world) Tj ET q 100 0 0 100 450 50 cm /P Do Q"),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            Stream("/Type /XObject /Subtype /Image /Width 120 /Height 120 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode", noise),
            Stream("", "BT /F 24 Tf 0 1 -1 0 100 100 Tm (Turned words here) Tj ET"),
            Stream("", "BT /F 24 Tf 100 600 Td (Cropped page words) Tj ET"),
        });
    }

    private static (string Colour, int Dark) Look(Session s, int page, (float W, float H) size, int x, int y, int w = 1, int h = 1)
    {
        var b = s.Draw(new PdfJob(page, (int)size.W, (int)size.H, 0, 0, (int)size.W, (int)size.H, 0));
        return (Colour(b, x, y), Dark(b, x, y, w, h));
    }

    private static PdfPageText? PageText(Session s, int page)
    {
        s.Client.WantText(new[] { page });
        while (s.Next() is { } e)
            if (e is ValueTuple<int, PdfPageText?> (var at, var text) && at == page) return text;
        return null;
    }

    private static PdfFormState? Mark(Session s, PdfMarkEdit edit)
    {
        s.Client.Mark(edit);
        return s.NextForm();
    }

    private static string Kinds(Session s, int page) => PageText(s, page) is { } t ? string.Join(",", t.Marks.Select(x => x.Kind)) : "no answer";

    private static void Markup(string dir)
    {
        PdfDrafts.TestRoot = Path.Combine(dir, "mark data");
        try { MarkPages(dir); MarkForm(dir); MarkScan(dir); MarkLocked(dir); }
        finally { PdfDrafts.TestRoot = null; }
    }

    private static void MarkPages(string dir)
    {
        string file = Path.Combine(dir, "marks.pdf"), flat = Path.Combine(dir, "marks flat.pdf");
        var sample = MarkSample();
        File.WriteAllBytes(file, sample);
        var sizes = new (float W, float H)[] { (612, 792), (792, 612), (400, 600) };
        const uint red = 0xFFFF0000, blue = 0xFF0000FF, yellow = 0xFFFFD400;
        using (var s = new Session(file))
        {
            s.Next();
            var f = s.NextForm();
            SelfTest.Eq("pdf markup: a file without a form can be marked up", () => f != null && f.FormType == 0, true);
            for (int page = 0; page < 3; page++)
            {
                int n = page;
                f = Mark(s, new(PdfMarkOp.Add, PdfMarkKind.Box, n) { Points = new[] { new Point(100, 200), new Point(200, 260) }, Color = red });
                SelfTest.Eq($"pdf box is drawn where it was dragged (page {n + 1})", () => $"{Look(s, n, sizes[n], 150, 200).Colour} {Look(s, n, sizes[n], 100, 230).Colour} {Look(s, n, sizes[n], 150, 230).Colour}", "ff0000 ff0000 ffffff");
            }
            SelfTest.Eq("pdf markup is selected after adding", () => $"{f!.SelectPage} {f.SelectIndex}", "2 0");
            SelfTest.Eq("pdf the update leaves unchanged pictures out", () => { var d = PdfDocs.Find(file)!; lock (d) return d.Bytes().Length - sample.Length < 30_000; }, true);

            // text markup on each page's own words
            for (int page = 0; page < 3; page++)
            {
                int n = page;
                var t = PageText(s, n)!;
                var area = t.Boxes[0];
                for (int i = 1; i < 6; i++) area.Union(t.Boxes[i]);
                f = Mark(s, new(PdfMarkOp.Add, PdfMarkKind.Highlight, n) { From = 0, ToPage = n, To = 6, Color = yellow });
                SelfTest.Eq($"pdf highlight lies over its words (page {n + 1})", () =>
                {
                    var h = PageText(s, n)!.Marks.Last();
                    var both = Rect.Intersect(h.Area, area);
                    var bitmap = s.Draw(new PdfJob(n, (int)sizes[n].W, (int)sizes[n].H, 0, 0, (int)sizes[n].W, (int)sizes[n].H, 0));
                    return $"{h.Kind} {both.Width * both.Height > 0.8 * area.Width * area.Height} {Colour(bitmap, (int)area.X + 1, (int)area.Y + 1)}";
                }, "Highlight True ffd400");
            }
            f = Mark(s, new(PdfMarkOp.Add, PdfMarkKind.Underline, 0) { From = 6, ToPage = 1, To = 6, Color = blue });
            SelfTest.Eq("pdf underline across two pages", () => $"{Kinds(s, 0)} | {Kinds(s, 1)}", "Box,Highlight,Underline | Box,Highlight,Underline");
            s.Client.Undo(); f = s.NextForm();
            SelfTest.Eq("pdf one undo takes both pages back", () => $"{Kinds(s, 0)} | {Kinds(s, 1)}", "Box,Highlight | Box,Highlight");
            s.Client.Redo(); f = s.NextForm();
            f = Mark(s, new(PdfMarkOp.Add, PdfMarkKind.Strikeout, 2) { From = 0, ToPage = 2, To = 4, Color = red });
            SelfTest.Eq("pdf strikeout", () => Kinds(s, 2), "Box,Highlight,Strikeout");

            f = Mark(s, new(PdfMarkOp.Add, PdfMarkKind.Circle, 1) { Points = new[] { new Point(300, 300), new Point(400, 360) }, Color = blue });
            f = Mark(s, new(PdfMarkOp.Add, PdfMarkKind.Pen, 1) { Points = new[] { new Point(500, 300), new Point(550, 300), new Point(600, 300) }, Color = red });
            f = Mark(s, new(PdfMarkOp.Add, PdfMarkKind.Arrow, 1) { Points = new[] { new Point(500, 400), new Point(600, 400) }, Color = red });
            SelfTest.Eq("pdf circle, pen and arrow on a turned page", () => $"{Look(s, 1, sizes[1], 350, 301).Colour} {Look(s, 1, sizes[1], 550, 300).Colour} {Look(s, 1, sizes[1], 550, 400).Colour} {Look(s, 1, sizes[1], 350, 330).Colour}", "0000ff ff0000 ff0000 ffffff");
            f = Mark(s, new(PdfMarkOp.Add, PdfMarkKind.Note, 1) { At = new Point(50, 450), Text = "A note ✓", Color = yellow });
            f = Mark(s, new(PdfMarkOp.Add, PdfMarkKind.Text, 1) { At = new Point(100, 500), Text = "Added text é", Color = 0xFF000000, Size = 20 });
            SelfTest.Eq("pdf added text is drawn upright on a turned page", () => Look(s, 1, sizes[1], 100, 500, 130, 24).Dark > 60 && Look(s, 1, sizes[1], 100, 530, 20, 40).Dark == 0, true);
            var mark = PageText(s, 1)!.Marks.Last();
            SelfTest.Eq("pdf added text knows its size and words", () => $"{mark.Kind} {mark.Text} {mark.Area.Height:0} {mark.Area.Width > mark.Area.Height}", "Text Added text é 24 True");
            var red2x2 = new byte[] { 0, 0, 255, 255, 0, 0, 255, 0, 0, 0, 255, 255, 0, 0, 255, 0 };
            f = Mark(s, new(PdfMarkOp.Add, PdfMarkKind.Signature, 2) { At = new Point(200, 400), Width = 80, Height = 40, Image = red2x2, ImageW = 2, ImageH = 2 });
            SelfTest.Eq("pdf signature on a cropped page, see-through where it should be", () => $"{Look(s, 2, sizes[2], 170, 400).Colour} {Look(s, 2, sizes[2], 232, 400).Colour}", "ff0000 ffffff");
            var picture = PdfPicture.OfText("Привет שלום", 14, 0xFF000000);
            f = Mark(s, new(PdfMarkOp.Add, PdfMarkKind.Text, 0) { At = new Point(100, 300), Text = "Привет שלום", Color = 0xFF000000, Size = 14, Image = picture.Data, ImageW = picture.RawWidth, ImageH = picture.RawHeight, Width = picture.Width, Height = picture.Height });
            SelfTest.Eq("pdf other scripts go in as a picture and keep their words", () => $"{Look(s, 0, sizes[0], 100, 300, 90, 16).Dark > 20} {PageText(s, 0)!.Marks.Last().Text}", "True Привет שלום");
            var rows = new byte[64 * 4];
            var jpeg = new System.Windows.Media.Imaging.JpegBitmapEncoder();
            for (int i = 0; i < rows.Length; i += 4) { rows[i] = 255; rows[i + 3] = 255; }
            jpeg.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(8, 8, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, rows, 32)));
            var bytes = new MemoryStream(); jpeg.Save(bytes);
            f = Mark(s, new(PdfMarkOp.Add, PdfMarkKind.Picture, 0) { At = new Point(400, 300), Width = 60, Height = 60, Image = bytes.ToArray() });
            SelfTest.Eq("pdf photo", () => { var c = Look(s, 0, sizes[0], 400, 300).Colour; return c.EndsWith("fd", StringComparison.Ordinal) || c.EndsWith("fe", StringComparison.Ordinal) || c.EndsWith("ff", StringComparison.Ordinal) ? c.StartsWith("00", StringComparison.Ordinal) : false; }, true);

            // move, resize, recolour, delete
            PdfMark At(int page, PdfMarkKind kind) => PageText(s, page)!.Marks.Last(x => x.Kind == kind);
            var sign = At(2, PdfMarkKind.Signature);
            f = Mark(s, new(PdfMarkOp.Change, sign.Kind, 2) { Index = sign.Index, Key = sign.Key, Area = new Rect(100, 450, 160, 80) });
            SelfTest.Eq("pdf signature moved and made bigger", () => $"{Look(s, 2, sizes[2], 120, 460).Colour} {Look(s, 2, sizes[2], 120, 520).Colour} {Look(s, 2, sizes[2], 240, 500).Colour} {Look(s, 2, sizes[2], 170, 400).Colour}", "ff0000 ff0000 ffffff ffffff");
            var again = At(2, PdfMarkKind.Signature);
            SelfTest.Eq("pdf where it says it is", () => $"{again.Area.X:0},{again.Area.Y:0} {again.Area.Width:0}x{again.Area.Height:0}", "100,450 160x80");
            f = Mark(s, new(PdfMarkOp.Change, again.Kind, 2) { Index = again.Index, Key = again.Key, Area = new Rect(20, 100, 80, 40) });
            SelfTest.Eq("pdf and smaller again", () => $"{Look(s, 2, sizes[2], 30, 110).Colour} {Look(s, 2, sizes[2], 80, 110).Colour} {Look(s, 2, sizes[2], 120, 460).Colour}", "ff0000 ffffff ffffff");
            var pen = At(1, PdfMarkKind.Pen);
            f = Mark(s, new(PdfMarkOp.Change, pen.Kind, 1) { Index = pen.Index, Key = pen.Key, Area = new Rect(pen.Area.X, pen.Area.Y + 250, pen.Area.Width, pen.Area.Height) });
            SelfTest.Eq("pdf pen line moved", () => $"{Look(s, 1, sizes[1], 550, 550).Colour} {Look(s, 1, sizes[1], 550, 300).Colour} {At(1, PdfMarkKind.Pen).Strokes[0][0].Y:0}", "ff0000 ffffff 550");
            pen = At(1, PdfMarkKind.Pen);
            f = Mark(s, new(PdfMarkOp.Change, pen.Kind, 1) { Index = pen.Index, Key = pen.Key, Color = blue });
            SelfTest.Eq("pdf recoloured", () => $"{Look(s, 1, sizes[1], 550, 550).Colour} {At(1, PdfMarkKind.Pen).Color:X8}", "0000ff FF0000FF");
            var marked = At(0, PdfMarkKind.Highlight);
            f = Mark(s, new(PdfMarkOp.Change, marked.Kind, 0) { Index = marked.Index, Key = marked.Key, Color = 0xFF35B84A });
            SelfTest.Eq("pdf highlight recoloured", () => Look(s, 0, sizes[0], (int)marked.Area.X + 1, (int)marked.Area.Y + 1).Colour, "35b84a");
            var text = At(1, PdfMarkKind.Text);
            f = Mark(s, new(PdfMarkOp.Replace, PdfMarkKind.Text, 1) { Index = text.Index, Key = text.Key, At = PdfAnnots.Origin(text.Area, 0), Text = "Two\nlines", Color = red, Size = 20 });
            SelfTest.Eq("pdf text typed again", () => { var t = At(1, PdfMarkKind.Text); return $"{t.Text.Replace('\n', '/')} {t.Area.Height:0} {PageText(s, 1)!.Marks.Count(x => x.Kind == PdfMarkKind.Text)}"; }, "Two/lines 48 1");
            var note = At(1, PdfMarkKind.Note);
            f = Mark(s, new(PdfMarkOp.Change, note.Kind, 1) { Index = note.Index, Key = note.Key, Text = "Changed note" });
            SelfTest.Eq("pdf note retyped", () => At(1, PdfMarkKind.Note).Text, "Changed note");
            var box = At(1, PdfMarkKind.Box);
            var stale = Mark(s, new(PdfMarkOp.Delete, box.Kind, 1) { Index = box.Index, Key = "not it" });
            SelfTest.Eq("pdf a stale pick deletes nothing", () => $"{stale!.Refused.Length > 0} {PageText(s, 1)!.Marks.Count(x => x.Kind == PdfMarkKind.Box)}", "True 1");
            f = Mark(s, new(PdfMarkOp.Delete, box.Kind, 1) { Index = box.Index, Key = box.Key });
            SelfTest.Eq("pdf deleted", () => $"{PageText(s, 1)!.Marks.Count(x => x.Kind == PdfMarkKind.Box)} {Look(s, 1, sizes[1], 100, 230).Colour}", "0 ffffff");

            var before = string.Join(" / ", Enumerable.Range(0, 3).Select(n => Kinds(s, n)));
            SelfTest.Eq("pdf markup saves", () => SaveNow(s, file), (PdfSaveResult.Saved, ""));
            SelfTest.Eq("pdf the saved file starts with the original", () => File.ReadAllBytes(file).AsSpan().StartsWith(sample), true);
            using var t2 = new Session(file);
            t2.Next(); t2.NextForm();
            SelfTest.Eq("pdf markup reads back", () => string.Join(" / ", Enumerable.Range(0, 3).Select(n => Kinds(t2, n))), before);
            SelfTest.Eq("pdf and draws from the saved file", () => $"{Look(t2, 0, sizes[0], 150, 200).Colour} {Look(t2, 1, sizes[1], 550, 550).Colour}", "ff0000 0000ff");
            var done = new System.Collections.Concurrent.BlockingCollection<PdfSaveResult>();
            t2.Client.Flatten(flat, (r, _) => done.Add(r));
            SelfTest.Eq("pdf flattened copy", () => done.TryTake(out var r, SelfTest.Stuck) ? r : PdfSaveResult.Failed, PdfSaveResult.Saved);
        }
        using (var s = new Session(flat))
        {
            s.Next(); s.NextForm();
            SelfTest.Eq("pdf flattening keeps the drawings and drops the annotations", () => $"{Look(s, 0, sizes[0], 150, 200).Colour} {Look(s, 1, sizes[1], 550, 550).Colour} {Look(s, 2, sizes[2], 30, 110).Colour} {Kinds(s, 0)}", "ff0000 0000ff ff0000 ");
        }
    }

    private static void MarkForm(string dir)
    {
        string file = Path.Combine(dir, "mark form.pdf");
        File.WriteAllBytes(file, FormSample(xfa: true));
        using (var s = new Session(file))
        {
            s.Next();
            var f = s.NextForm()!;
            f = Mark(s, new(PdfMarkOp.Add, PdfMarkKind.Box, 0) { Points = new[] { new Point(400, 100), new Point(450, 150) }, Color = 0xFFFF0000 })!;
            SelfTest.Eq("pdf markup on a hybrid form", () => f.Refused, "");
            f = Type(s, f, "name", "after a box")!;
            SelfTest.Eq("pdf then a field", () => Field(f, "name").Value, "after a box");
            var box = PageText(s, 0)!.Marks.Single(x => x.Kind == PdfMarkKind.Box);
            f = Mark(s, new(PdfMarkOp.Delete, box.Kind, 0) { Index = box.Index, Key = box.Key })!;
            f = Type(s, f, "name", "after the delete")!;
            SelfTest.Eq("pdf fields still line up after a delete", () => $"{Field(f, "name").Value} {Field(f, "comb").Value}", "after the delete ");
            SelfTest.Eq("pdf a mixed history saves", () => SaveNow(s, file), (PdfSaveResult.Saved, ""));
        }
        using var again = new Session(file);
        again.Next();
        var back = again.NextForm()!;
        SelfTest.Eq("pdf form and markup read back", () => $"{Field(back, "name").Value} {back.FormType} {Kinds(again, 0)}", "after the delete 1 ");
    }

    private static void MarkLocked(string dir)
    {
        string file = Path.Combine(dir, "mark locked.pdf");
        File.WriteAllBytes(file, LockedForm());
        using (var s = new Session(file, "open"))
        {
            s.Next(); s.NextForm();
            var f = Mark(s, new(PdfMarkOp.Add, PdfMarkKind.Text, 0) { At = new Point(100, 100), Text = "secret mark", Color = 0xFF000000, Size = 12 });
            SelfTest.Eq("pdf markup on a password file", () => $"{f?.Refused} {SaveNow(s, file).Result}", " Saved");
        }
        using var again = new Session(file, "open");
        again.Next(); again.NextForm();
        SelfTest.Eq("pdf and it reads back, still locked", () => $"{PageText(again, 0)?.Marks.LastOrDefault()?.Text} {System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(file)).Contains("secret mark", StringComparison.Ordinal)}", "secret mark False");
    }

    private static void MarkScan(string dir)
    {
        string file = Path.Combine(dir, "marks.pdf");
        using var s = new Session(file);
        s.Next(); s.NextForm();
        var listed = new System.Collections.Concurrent.BlockingCollection<(int, int, bool)>();
        s.Client.Listed = (_, page, marks, end) => listed.Add((page, marks.Length, end));
        s.Client.ListMarks(1);
        SelfTest.Eq("pdf the comments list goes through every page", () =>
        {
            int count = 0, last = -1;
            while (listed.TryTake(out var a, SelfTest.Stuck)) { count += a.Item2; last = a.Item1; if (a.Item3) break; }
            return $"{count > 8} {last}";
        }, "True 2");
    }
}
