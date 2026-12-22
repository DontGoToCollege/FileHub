using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace FileHub.Core.Pdf;

/// <summary>
/// Fixing a typo: one run of a page's own text gets other letters, only ones its font already draws somewhere in the file
/// (a font in a PDF often holds no others), with nothing moved to make room. It's tried on a copy of the document first:
/// the new words must read back, fit, and leave the rest of the page looking exactly as it did.
/// </summary>
internal static unsafe partial class PdfHost
{
    private const int TextObject = 1, FormObject = 5, Invisible = 3;

    private static void RunAt(BinaryReader input, BinaryWriter output)
    {
        int index = input.ReadInt32();
        var at = new Point(input.ReadDouble(), input.ReadDouble());
        if (index < 0 || index >= PdfNative.GetPageCount(_doc)) { Refuse(output, "That page isn't there"); return; }
        IntPtr page = PdfNative.LoadPage(_doc, index);
        if (page == IntPtr.Zero) { Refuse(output, "That page can't be read"); return; }
        IntPtr text = PdfNative.TextLoadPage(page);
        try
        {
            var size = SizeOf(index);
            int k = FindRun(page, size, at, out bool block);
            if (k < 0) { Refuse(output, block ? "That text is part of a block FileHub can't change" : "No text there (it may be a picture)"); return; }
            IntPtr obj = PdfNative.GetObject(page, k);
            if (PdfNative.TextRenderMode(obj) == Invisible) { Refuse(output, "That's a hidden text layer over a picture: changing it would show nothing"); return; }
            var area = ObjectArea(page, size, obj);
            output.Write(Ok);
            output.Write(RunText(obj, text));
            PdfText.Write(output, area);
        }
        finally
        {
            if (text != IntPtr.Zero) PdfNative.TextClosePage(text);
            PdfNative.ClosePage(page);
        }
    }

    /// <summary>The topmost run of text at a point; -1 when there's none (block: a form block is there instead).</summary>
    private static int FindRun(IntPtr page, PdfNative.SizeF size, Point at, out bool block)
    {
        block = false;
        for (int k = PdfNative.CountObjects(page) - 1; k >= 0; k--)
        {
            IntPtr obj = PdfNative.GetObject(page, k);
            int type = PdfNative.ObjectType(obj);
            if (type is not (TextObject or FormObject)) continue;
            var area = ObjectArea(page, size, obj);
            area.Inflate(1, 1);
            if (!area.Contains(at)) continue;
            if (type == TextObject) return k;
            block = true;
        }
        return -1;
    }

    private static Rect ObjectArea(IntPtr page, PdfNative.SizeF size, IntPtr obj)
    {
        float l, b, r, t;
        return PdfNative.ObjectBounds(obj, &l, &b, &r, &t) == 0 ? Rect.Empty : Shown(page, size, l, t, r, b);
    }

    private static string RunText(IntPtr obj, IntPtr text)
    {
        uint bytes = text == IntPtr.Zero ? 0 : PdfNative.ObjectGetText(obj, text, null, 0);
        if (bytes < 2 || bytes > 100_000) return "";
        var chars = new char[bytes / 2];
        fixed (char* p = chars) PdfNative.ObjectGetText(obj, text, p, bytes);
        return new string(chars, 0, chars.Length - 1).TrimEnd();   // with a neighbour after it, PDFium adds a space
    }

    /// <summary>The characters not yet seen drawn in this font, looking at this page and then up to 200 others.</summary>
    private static HashSet<int> Missing(int index, IntPtr font, string wanted)
    {
        var missing = wanted.EnumerateRunes().Select(r => r.Value).ToHashSet();
        int count = PdfNative.GetPageCount(_doc);
        foreach (int i in new[] { index }.Concat(Enumerable.Range(0, Math.Min(count, 200)).Where(i => i != index)))
        {
            if (missing.Count == 0) break;
            IntPtr page = PdfNative.LoadPage(_doc, i);
            if (page == IntPtr.Zero) continue;
            IntPtr text = PdfNative.TextLoadPage(page);
            for (int c = 0, n = text == IntPtr.Zero ? 0 : PdfNative.TextCountChars(text); c < n && missing.Count > 0; c++)
            {
                IntPtr obj = PdfNative.IsGenerated(text, c) == 0 ? PdfNative.CharObject(text, c) : IntPtr.Zero;
                if (obj != IntPtr.Zero && PdfNative.ObjectFont(obj) == font) missing.Remove((int)PdfNative.TextGetUnicode(text, c));
            }
            if (text != IntPtr.Zero) PdfNative.TextClosePage(text);
            PdfNative.ClosePage(page);
        }
        return missing;
    }

    private static void Retype(PdfMarkEdit e, int[] marked, BinaryWriter output)
    {
        string wanted = (e.Text ?? "").Replace("\r", "").Replace("\n", "");
        if (wanted.Trim().Length == 0) { Refuse(output, "Typing nothing would leave the space empty: use Redact to remove text"); return; }
        IntPtr page = PdfNative.LoadPage(_doc, e.Page);
        if (page == IntPtr.Zero) { Refuse(output, "That page can't be read"); return; }
        int k;
        try
        {
            var size = SizeOf(e.Page);
            k = FindRun(page, size, e.At, out _);
            IntPtr text = PdfNative.TextLoadPage(page);
            string old = k < 0 ? "" : RunText(PdfNative.GetObject(page, k), text);
            if (text != IntPtr.Zero) PdfNative.TextClosePage(text);
            if (k < 0 || old != e.Key) { Refuse(output, "The page changed meanwhile: try again"); return; }
            IntPtr font = PdfNative.ObjectFont(PdfNative.GetObject(page, k));
            var missing = Missing(e.Page, font, wanted);
            if (missing.Count > 0)
            {
                string which = string.Join(", ", missing.Take(6).Select(c => c == ' ' ? "a space" : $"“{Char(c)}”"));
                Refuse(output, $"Not changed: the font here has no {which} (FileHub only uses letters this file already shows in it)");
                return;
            }
        }
        finally { PdfNative.ClosePage(page); }

        if (Trial(e.Page, k, wanted) is { } why) { Refuse(output, "Not changed: " + why); return; }
        page = Load(e.Page);
        try
        {
            fixed (char* p = wanted)
                if (PdfNative.SetObjectText(PdfNative.GetObject(page, k), p) == 0 || PdfNative.GenerateContent(page) == 0) { Refuse(output, "PDFium couldn't change that"); return; }
        }
        finally { Unload(page); }
        var rules = new Dictionary<(int, int), Rules>();
        var after = Scan(rules);
        Reply(output, "Changed. The old wording stays inside the file: redact it if it must not be found.", true, after, rules.Values.Any(r => r.Other), marked, -1, -1);
    }

    /// <summary>The change made to a copy of the document and looked at; why it won't do, or null.</summary>
    private static string? Trial(int index, int k, string wanted)
    {
        var now = Save(_doc, PdfNative.FullSave);
        if (now == null) return "PDFium couldn't copy the file";
        var size = SizeOf(index);
        double scale = Math.Min(2, 2000 / Math.Max(1.0, Math.Max(size.Width, size.Height)));
        int w = Math.Max(1, (int)(size.Width * scale)), h = Math.Max(1, (int)(size.Height * scale));
        byte[] before = new byte[w * h * 4], after = new byte[w * h * 4];
        Rect was = default, becomes = default;
        var others = new List<Rect>();
        string read = "";

        byte[]? Open(byte[] file, Func<IntPtr, IntPtr, byte[]?> use)
        {
            fixed (byte* key = _key)
            fixed (byte* data = file)
            {
                IntPtr doc = PdfNative.LoadMemDocument(data, file.Length, _key.Length <= 1 ? null : key);
                if (doc == IntPtr.Zero) return null;
                IntPtr page = PdfNative.LoadPage(doc, index);
                try { return page == IntPtr.Zero ? null : use(doc, page); }
                finally
                {
                    if (page != IntPtr.Zero) PdfNative.ClosePage(page);
                    PdfNative.CloseDocument(doc);
                }
            }
        }
        void Draw(IntPtr page, byte[] into)
        {
            fixed (byte* p = into)
            {
                IntPtr bitmap = PdfNative.CreateBitmap(w, h, PdfNative.Bgra, p, w * 4);
                PdfNative.FillRect(bitmap, 0, 0, w, h, 0xFFFFFFFF);
                PdfNative.RenderBitmap(bitmap, page, 0, 0, w, h, 0, PdfNative.Annot);
                PdfNative.DestroyBitmap(bitmap);
            }
        }

        int count = 0;
        var changed = Open(now, (doc, page) =>
        {
            Draw(page, before);
            count = PdfNative.CountObjects(page);
            IntPtr obj = PdfNative.GetObject(page, k);
            was = ObjectArea(page, size, obj);
            fixed (char* p = wanted)
                return PdfNative.SetObjectText(obj, p) != 0 && PdfNative.GenerateContent(page) != 0 ? Save(doc, PdfNative.FullSave) : null;
        });
        if (changed == null) return "PDFium couldn't change that";
        bool sameCount = false;
        if (Open(changed, (_, page) =>
        {
            Draw(page, after);
            sameCount = PdfNative.CountObjects(page) == count;
            if (!sameCount) return changed;
            IntPtr text = PdfNative.TextLoadPage(page), obj = PdfNative.GetObject(page, k);
            read = RunText(obj, text);
            becomes = ObjectArea(page, size, obj);
            for (int i = 0; i < count; i++)
                if (i != k && PdfNative.GetObject(page, i) is var o && PdfNative.ObjectType(o) == TextObject) others.Add(ObjectArea(page, size, o));
            if (text != IntPtr.Zero) PdfNative.TextClosePage(text);
            return changed;
        }) == null || !sameCount) return "the page wouldn't come out right";
        if (PdfClean.OneLine(read) != PdfClean.OneLine(wanted)) return "the font can't write those words so they read back";
        if (becomes.Right > size.Width + 0.5 || becomes.Bottom > size.Height + 0.5 || becomes.Left < -0.5 || becomes.Top < -0.5
            || others.Any(o => Overlap(o, becomes) && !Overlap(o, was))) return "the new words are too long for the space";

        var touched = Rect.Union(was, becomes);
        touched.Inflate(2, 2);
        int x0 = (int)(touched.Left * w / size.Width), x1 = (int)Math.Ceiling(touched.Right * w / size.Width);
        int y0 = (int)(touched.Top * h / size.Height), y1 = (int)Math.Ceiling(touched.Bottom * h / size.Height), differ = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (x >= x0 && x <= x1 && y >= y0 && y <= y1) continue;
                int i = (y * w + x) * 4;
                if (Math.Abs(before[i] - after[i]) + Math.Abs(before[i + 1] - after[i + 1]) + Math.Abs(before[i + 2] - after[i + 2]) > 48) differ++;
            }
        return differ > 8 ? "changing it would disturb the rest of the page" : SharedPages(now, changed, index);
    }

    /// <summary>Pages can share a piece of content: the first 40 others must look as they did too.</summary>
    private static string? SharedPages(byte[] now, byte[] changed, int index)
    {
        List<byte[]> Looks(byte[] file)
        {
            var found = new List<byte[]>();
            var mine = _doc;
            fixed (byte* key = _key)
            fixed (byte* data = file)
            {
                _doc = PdfNative.LoadMemDocument(data, file.Length, _key.Length <= 1 ? null : key);
                try
                {
                    for (int i = 0, n = _doc == IntPtr.Zero ? 0 : Math.Min(PdfNative.GetPageCount(_doc), 41); i < n; i++)
                        if (i != index) found.Add(Look(i));
                }
                finally
                {
                    if (_doc != IntPtr.Zero) PdfNative.CloseDocument(_doc);
                    _doc = mine;
                }
            }
            return found;
        }
        var was = Looks(now);
        var becomes = Looks(changed);
        return was.Count == becomes.Count && was.Zip(becomes).All(p => p.First.AsSpan().SequenceEqual(p.Second)) ? null : "changing it would disturb another page";
    }

    private static bool Overlap(Rect a, Rect b)
    {
        var both = Rect.Intersect(a, b);
        return !both.IsEmpty && both.Width > 1 && both.Height > 1;
    }
}
