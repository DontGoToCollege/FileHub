using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;

namespace FileHub.Core.Pdf;

/// <summary>--selftest's checks of redaction, size reduction and typo fixing. A redacted copy is searched here by its own
/// means (every stream unpacked), not with the code that made it: each thing that must be gone holds "SECRET".</summary>
internal static partial class PdfSelfTest
{
    private static string Packed(string dictionary, string content)
        => Stream(dictionary + " /Filter /FlateDecode", Encoding.Latin1.GetString(PdfClean.Deflate(Encoding.Latin1.GetBytes(content))));

    /// <summary>Two pages. Page 1 is to be redacted and holds the secret in every place a PDF can; page 2 stays, shares
    /// page 1's list of resources, and has the word REPEATED that page 1 also has.</summary>
    private static byte[] Secrets()
    {
        const string wide = "<FEFF005300450043005200450054>";   // "SECRET" as UTF-16
        var file = Build(new[]
        {
            /* 1 */ "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [10 0 R] /NeedAppearances true /DR << /Font << /F1 5 0 R >> >> /XFA [(data) 11 0 R] >> /Metadata 12 0 R " +
                    "/Outlines 13 0 R /Names << /Dests << /Names [(SECRETDEST) [3 0 R /Fit]] >> /EmbeddedFiles << /Names [(a.txt) 15 0 R] >> >> /StructTreeRoot 17 0 R /PageLabels << /Nums [0 << /P (SECRETLABEL) >>] >> >>",
            /* 2 */ "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> /XObject << /Fm1 8 0 R /Fm2 20 0 R >> >> >>",
            /* 3 */ "<< /Type /Page /Parent 2 0 R /Contents 6 0 R /Annots [9 0 R 10 0 R] /Thumb 19 0 R >>",
            /* 4 */ "<< /Type /Page /Parent 2 0 R /Contents 7 0 R /Annots [21 0 R] /Metadata 12 0 R >>",
            /* 5 */ "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            /* 6 */ Packed("", "BT /F1 12 Tf 50 700 Td (Account SECRETNUMBER99 REPEATED) Tj ET /Fm1 Do 0 0 0 rg 50 400 100 100 re f"),
            /* 7 */ Packed("", "BT /F1 12 Tf 50 700 Td (Second page stays REPEATED) Tj ET /Fm2 Do"),
            /* 8 */ Packed("/Type /XObject /Subtype /Form /BBox [0 0 612 792]", "BT /F1 12 Tf 50 680 Td (SECRETFORM) Tj ET"),
            /* 9 */ $"<< /Type /Annot /Subtype /Text /Rect [60 690 80 710] /Contents (SECRETNOTE) /T {wide} >>",
            /* 10 */ "<< /Type /Annot /Subtype /Widget /F 4 /FT /Tx /T (acct) /V (SECRETFIELD) /DV (SECRETDEFAULT) /DA (/F1 12 Tf 0 g) /P 3 0 R /Rect [100 600 300 620] >>",
            /* 11 */ Packed("", "<xfa><value>SECRETXFA</value></xfa>"),
            /* 12 */ Packed("/Type /Metadata /Subtype /XML", "<x:xmpmeta><dc:title>SECRETXMP</dc:title></x:xmpmeta>"),
            /* 13 */ "<< /Type /Outlines /First 14 0 R /Last 14 0 R /Count 1 >>",
            /* 14 */ "<< /Title (SECRETBOOKMARK) /Parent 13 0 R /Dest (SECRETDEST) >>",
            /* 15 */ "<< /Type /Filespec /F (a.txt) /Desc (SECRETDESCRIPTION) /EF << /F 16 0 R >> >>",
            /* 16 */ Packed("/Type /EmbeddedFile", "SECRETATTACHMENT"),
            /* 17 */ "<< /Type /StructTreeRoot /K 18 0 R >>",
            /* 18 */ "<< /Type /StructElem /S /P /P 17 0 R /Alt (SECRETALT) /ActualText (SECRETACTUAL) >>",
            /* 19 */ Stream("/Width 10 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8", "SECRETTHMB"),
            /* 20 */ Packed("/Type /XObject /Subtype /Form /BBox [0 0 612 792] /Resources << /XObject << /Hidden 8 0 R >> >>", "0 0 0 rg 300 100 20 20 re f"),
            /* 21 */ "<< /Type /Annot /Subtype /Link /Rect [50 100 200 120] /A << /S /URI /URI (http://example.test/?q=SECRETNUMBER99) >> >>",
            /* 22 */ "<< /Title (SECRETTITLE) /Author <534543524554> >>",
            /* 23 */ Packed("", "SECRETORPHAN"),
        }, "/Info 22 0 R");
        // an earlier revision: the first title stays in the file, under an update that replaces it
        string text = Encoding.Latin1.GetString(file);
        int before = int.Parse(text[(text.LastIndexOf("startxref", StringComparison.Ordinal) + 9)..].Split('%')[0]);
        const string newer = "\n22 0 obj\n<< /Title (SECRETLATER) /Author (SECRETAUTHOR) >>\nendobj\n";
        string update = newer + $"xref\n22 1\n{file.Length + 1:D10} 00000 n \ntrailer\n<< /Size 24 /Root 1 0 R /Info 22 0 R /Prev {before} >>\nstartxref\n{file.Length + newer.Length}\n%%EOF\n";
        return [.. file, .. Encoding.Latin1.GetBytes(update)];
    }

    /// <summary>Where "SECRET" is in a file: its bytes and every stream unpacked, as bytes, UTF-16 and hex.</summary>
    private static string Leaks(byte[] pdf)
    {
        var parts = new List<(string Where, byte[] Data)> { ("file", pdf) };
        string all = Encoding.Latin1.GetString(pdf);
        foreach (Match m in Regex.Matches(all, @"(?s)stream\r?\n(.*?)\r?\nendstream"))
        {
            var raw = Encoding.Latin1.GetBytes(m.Groups[1].Value);
            try
            {
                var o = new MemoryStream();
                using (var z = new ZLibStream(new MemoryStream(raw), CompressionMode.Decompress)) z.CopyTo(o);
                parts.Add(($"stream at {m.Index}", o.ToArray()));
            }
            catch (InvalidDataException) { }
        }
        var found = new List<string>();
        foreach (var (where, data) in parts)
        {
            string s = Encoding.Latin1.GetString(data);
            bool has = s.Contains("SECRET", StringComparison.OrdinalIgnoreCase) || s.Contains("534543524554", StringComparison.OrdinalIgnoreCase)
                || s.Contains("005300450043", StringComparison.OrdinalIgnoreCase)
                || Encoding.BigEndianUnicode.GetString(data).Contains("SECRET") || data.Length > 1 && Encoding.BigEndianUnicode.GetString(data, 1, data.Length - 1).Contains("SECRET");
            if (has) found.Add(where);
        }
        return string.Join(", ", found);
    }

    /// <summary>A redacted page's picture: grey or colour values at points of the page.</summary>
    private static Func<double, double, int> Picture(byte[] pdf)
    {
        string all = Encoding.Latin1.GetString(pdf);
        var m = Regex.Match(all, @"(?s)/Width (\d+) /Height (\d+) /ColorSpace /Device(Gray|RGB).*?/Length (\d+)>>\nstream\n");
        if (!m.Success) return (_, _) => -1;
        int w = int.Parse(m.Groups[1].Value), h = int.Parse(m.Groups[2].Value), colors = m.Groups[3].Value == "Gray" ? 1 : 3;
        var o = new MemoryStream();
        using (var z = new ZLibStream(new MemoryStream(Encoding.Latin1.GetBytes(all.Substring(m.Index + m.Length, int.Parse(m.Groups[4].Value)))), CompressionMode.Decompress)) z.CopyTo(o);
        var rows = o.ToArray();
        var pixels = new byte[w * colors * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w * colors; x++)
                pixels[y * w * colors + x] = (byte)(rows[y * (w * colors + 1) + 1 + x] + (y > 0 ? pixels[(y - 1) * w * colors + x] : 0));
        return (px, py) => pixels[((int)(py * h / 792) * w + (int)(px * w / 612)) * colors];
    }

    private static void Cleaning(string dir)
    {
        var secrets = Secrets();
        SelfTest.Eq("pdf the test file does hold its secrets", () => Leaks(secrets).Length > 0, true);
        // over the line of text and over the field, in points from the page's top left
        var areas = new[] { new PdfRedaction(0, new Rect(40, 75, 420, 40)), new PdfRedaction(0, new Rect(90, 165, 230, 35)) };
        var made = PdfClient.Clean(secrets, "", new(areas));
        SelfTest.Eq("pdf redaction makes a file", () => made.Error, "");
        if (made.Bytes is { } copy)
        {
            string path = Path.Combine(dir, "redacted.pdf");
            File.WriteAllBytes(path, copy);
            SelfTest.Eq("pdf nothing redacted is left anywhere in the file", () => Leaks(copy), "");
            SelfTest.Eq("pdf the other page keeps its words and the redacted one has none", () => Holds(path).Split('|')[0].Trim(), "612x792 ; 612x792 Second page stays REPEATED");
            SelfTest.Eq("pdf a word that is also elsewhere is reported", () => string.Join(" ", made.Left), "“REPEATED” (page 2)");
            SelfTest.Eq("pdf the covered words are the ones looked for", () => $"{made.Searched.Contains("SECRETNUMBER99")} {made.Searched.Contains("SECRETFIELD")} {made.Searched.Contains("Account")}", "True True True");
            var at = Picture(copy);
            SelfTest.Eq("pdf the areas are black in the picture and the rest is as it was", () => $"{at(60, 95)} {at(200, 182)} {at(100, 342)} {at(500, 500)}", "0 0 0 255");
        }
        var kept = PdfClient.Clean(secrets, "", new(areas) { RemoveDetails = false, RemoveAttachments = false, RemoveComments = false });
        SelfTest.Eq("pdf what was asked to be kept is kept and searched", () =>
        {
            if (kept.Bytes is not { } k) return kept.Error;
            var s = Encoding.Latin1.GetString(k);
            return $"{s.Contains("SECRETLATER")} {s.Contains("/EmbeddedFiles")} {s.Contains("SECRETTITLE")} {s.Contains("SECRETORPHAN")} {s.Contains("SECRETBOOKMARK")}";
        }, "True True False False False");
        SelfTest.Eq("pdf redacting nothing is refused", () => PdfClient.Clean(secrets, "", new(new[] { new PdfRedaction(7, new Rect(0, 0, 10, 10)) })).Error, "Nothing is marked");
        SelfTest.Eq("pdf a password file is not copied", () => PdfClient.Clean(LockedSample(), "open", new(areas)).Error.Contains("password"), true);
        SelfTest.Eq("pdf and the protection comes off cleanly where there's no password to keep", () =>
        {
            var r = PdfClient.CleanUnchecked(LockedSample(), "open", new(new[] { new PdfRedaction(0, new Rect(0, 0, 20, 20)) }), why => new(null, [], [], [], why));
            return r.Bytes == null ? r.Error : Encoding.Latin1.GetString(r.Bytes).Contains("/Encrypt").ToString();
        }, "False");

        // a smaller copy: loose data packed, old revisions and unused objects gone, the pages the same
        var loose = Build(new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            Stream("", "BT /F1 12 Tf 50 700 Td (small words) Tj ET\n" + string.Concat(Enumerable.Repeat("% padding that packs well\n", 2000))),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>", Stream("", new string('z', 30000)),
        });
        var small = PdfClient.Clean(loose, "", new(Array.Empty<PdfRedaction>()) { ShrinkPictures = true });
        SelfTest.Eq("pdf a smaller copy is smaller and says the same", () =>
        {
            if (small.Bytes is not { } b) return small.Error;
            string path = Path.Combine(dir, "small.pdf");
            File.WriteAllBytes(path, b);
            return $"{b.Length < loose.Length / 10} {Holds(path).Split('|')[0].Trim()}";
        }, "True 612x792 small words");
        SelfTest.Eq("pdf and a file with nothing to gain is left", () => { var r = PdfClient.Clean(small.Bytes!, "", new(Array.Empty<PdfRedaction>())); return $"{r.Bytes == null} {r.Error}"; }, "True ");

        // a large photo is made smaller (the helper decodes and re-encodes it)
        var grain = new Random(1);
        var dots = new byte[2600 * 1800 * 3];
        for (int i = 0; i < dots.Length; i++) dots[i] = (byte)(i / 3 % 2600 / 11 + grain.Next(24));
        var encoder = new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = 98 };
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(2600, 1800, 96, 96, System.Windows.Media.PixelFormats.Bgr24, null, dots, 2600 * 3)));
        var jpeg = new MemoryStream();
        encoder.Save(jpeg);
        var photo = Build(new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /XObject << /P 5 0 R >> >> >>",
            Stream("", "q 612 0 0 424 0 184 cm /P Do Q"),
            Stream("/Type /XObject /Subtype /Image /Width 2600 /Height 1800 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode", Encoding.Latin1.GetString(jpeg.ToArray())),
        });
        SelfTest.Eq("pdf a large photo is shrunk", () =>
        {
            var r = PdfClient.Clean(photo, "", new(Array.Empty<PdfRedaction>()) { ShrinkPictures = true });
            return r.Bytes is { } b ? $"{b.Length < photo.Length / 2} {Encoding.Latin1.GetString(b).Contains("/Width 2200")}" : r.Error;
        }, "True True");

        // a typo: only with letters the font already shows, only where it fits
        string typo = Path.Combine(dir, "typo.pdf");
        File.WriteAllBytes(typo, Build(new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            Stream("", "BT /F1 12 Tf 50 700 Td (Teh cat) Tj ET BT /F1 12 Tf 100 700 Td (next) Tj ET BT /F1 12 Tf 50 600 Td (other words) Tj ET"),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        }));
        PdfDrafts.TestRoot = Path.Combine(dir, "data typo");
        try
        {
            using var s = new Session(typo);
            s.Next(); s.NextForm();
            var at = new Point(60, 88);
            var run = new System.Collections.Concurrent.BlockingCollection<string>();
            string Run(Point p) { s.Client.RunAt(0, p, (t, _, why) => run.Add(t ?? why)); return run.TryTake(out var a, SelfTest.Stuck) ? a : "no answer"; }
            string Retype(string to)
            {
                s.Client.Mark(new(PdfMarkOp.Change, PdfMarkKind.Retype, 0) { At = at, Key = "Teh cat", Text = to });
                var f = s.NextForm();
                return f == null ? "no answer" : f.Refused.Length > 0 ? f.Refused : "changed";
            }
            SelfTest.Eq("pdf the run under the pointer", () => $"{Run(at)}; {Run(new Point(400, 400))}", "Teh cat; No text there (it may be a picture)");
            SelfTest.Eq("pdf a letter the font doesn't show is refused", () => Retype("The cat Q").Contains("has no “Q”"), true);
            SelfTest.Eq("pdf words that don't fit are refused", () => Retype("The cat on the rotor").Contains("too long"), true);
            SelfTest.Eq("pdf a typo is fixed", () => Retype("The cat"), "changed");
            SelfTest.Eq("pdf and reads back", () => Run(at), "The cat");
            SelfTest.Eq("pdf and saves", () => SaveNow(s, typo).Result, PdfSaveResult.Saved);
            Close(s, typo);
            SelfTest.Eq("pdf the saved file has the fix and its neighbours", () => Holds(typo).Split('|')[0].Trim(), "612x792 The cat next other words");
        }
        finally { PdfDrafts.TestRoot = null; }
    }
}
