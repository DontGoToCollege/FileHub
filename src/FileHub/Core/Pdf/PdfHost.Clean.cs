using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FileHub.Core.Pdf;

/// <summary>
/// A redacted or a smaller copy, made in a helper of its own. Redaction: each marked page is drawn at 300 dpi as it looks,
/// the areas are painted black in the pixels, and the file is written afresh by <see cref="PdfRewrite.Copy"/> with that
/// picture in the page's place. The result is read back and searched; a page that would look different refuses the lot.
/// Nothing here writes a file.
/// </summary>
internal static unsafe partial class PdfHost
{
    private const int RemoveSecurity = 3, RedactDpi = 300, MaxPagePixels = 40_000_000, WidgetType = 20, LinkType = 2;

    private static void Clean(BinaryReader input, BinaryWriter output)
    {
        string password = input.ReadString();
        var bytes = input.ReadBytes(input.ReadInt32());
        bool comments = input.ReadBoolean(), attachments = input.ReadBoolean(), details = input.ReadBoolean(), shrink = input.ReadBoolean();
        var areas = new List<PdfRedaction>();
        for (int i = 0, n = Math.Clamp(input.ReadInt32(), 0, 100_000); i < n; i++)
            areas.Add(new(input.ReadInt32(), new Rect(input.ReadDouble(), input.ReadDouble(), input.ReadDouble(), input.ReadDouble())));
        try
        {
            _key = Encoding.UTF8.GetBytes(password + "\0");
            if (!Use(Native(bytes), bytes.Length)) throw new InvalidDataException("The file can't be opened");
            if (_formType == PdfForms.XfaDynamic) throw new InvalidDataException("This is an Adobe XFA form: FileHub can't make a copy of it");
            _signatures = Math.Max(0, PdfNative.GetSignatureCount(_doc));
            var result = areas.Count > 0
                ? Redact(bytes, areas, new PdfRewrite.Rules { Clean = true, RemoveComments = comments, RemoveAttachments = attachments, RemoveDetails = details })
                : Reduce(bytes, shrink);
            output.Write(Ok);
            output.Write(result.Bytes?.Length ?? 0);
            if (result.Bytes != null) output.Write(result.Bytes);
            foreach (var list in new[] { result.Searched, result.Left, result.Notes })
            {
                output.Write(list.Length);
                foreach (var s in list) output.Write(s);
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException or FormatException or OverflowException or ArgumentException or KeyNotFoundException or InvalidOperationException or OutOfMemoryException or NotSupportedException)
        {
            Refuse(output, e.Message);
        }
    }

    private static PdfCleanResult Redact(byte[] bytes, List<PdfRedaction> areas, PdfRewrite.Rules rules)
    {
        int count = PdfNative.GetPageCount(_doc);
        var marked = areas.Where(a => a.Page >= 0 && a.Page < count && a.Area.Width > 0 && a.Area.Height > 0).ToLookup(a => a.Page, a => a.Area);
        if (marked.Count == 0) throw new InvalidDataException("Nothing is marked");
        var notes = new List<string>();
        if (_formType != 0) notes.Add("The copy's form can't be filled in any more.");
        if (_signatures > 0) notes.Add("The signature isn't in the copy.");
        if (PdfNative.BookmarkFirstChild(_doc, IntPtr.Zero) != IntPtr.Zero) notes.Add("Bookmarks are left out of the copy.");

        // the marked pages as they look, and what notes and fields under the boxes hold
        var runs = new List<string>();
        var widgets = Scan();
        foreach (var group in marked)
        {
            int i = group.Key;
            var size = SizeOf(i);
            double scale = RedactDpi / 72.0;
            if ((double)size.Width * size.Height * scale * scale > MaxPagePixels)
            {
                scale = Math.Sqrt(MaxPagePixels / ((double)size.Width * size.Height));
                notes.Add($"Page {i + 1} is very large: its picture is {scale * 72:0} dpi.");
            }
            int w = Math.Max(1, (int)Math.Round(size.Width * scale)), h = Math.Max(1, (int)Math.Round(size.Height * scale));
            byte* pixels = (byte*)NativeMemory.Alloc((nuint)w * (nuint)h * 4);
            IntPtr bitmap = PdfNative.CreateBitmap(w, h, PdfNative.Bgra, pixels, w * 4), page = Load(i);
            try
            {
                if (bitmap == IntPtr.Zero || page == IntPtr.Zero) throw new InvalidDataException($"Page {i + 1} can't be drawn");
                PdfNative.FillRect(bitmap, 0, 0, w, h, 0xFFFFFFFF);
                // comments and markup being removed mustn't be painted into the picture either; field values are drawn below
                PdfNative.RenderBitmap(bitmap, page, 0, 0, w, h, 0, rules.RemoveComments ? 0 : PdfNative.Annot);
                if (_form != IntPtr.Zero) PdfNative.DrawForms(_form, bitmap, page, 0, 0, w, h, 0, PdfNative.Annot);
                foreach (var area in group)
                {
                    // a pixel more on each side: smoothed edges of letters don't stick out
                    int x0 = Math.Max(0, (int)Math.Floor(area.Left * w / size.Width) - 1), x1 = Math.Min(w, (int)Math.Ceiling(area.Right * w / size.Width) + 1);
                    int y0 = Math.Max(0, (int)Math.Floor(area.Top * h / size.Height) - 1), y1 = Math.Min(h, (int)Math.Ceiling(area.Bottom * h / size.Height) + 1);
                    if (x1 > x0 && y1 > y0) PdfNative.FillRect(bitmap, x0, y0, x1 - x0, y1 - y0, 0xFF000000);
                }
                var (data, grey) = PdfClean.PagePicture(pixels, w, h);
                rules.Pictures[i] = new(size.Width, size.Height, w, h, grey, data);

                for (int k = 0, n = PdfNative.AnnotCount(page); k < n; k++)
                {
                    IntPtr a = PdfNative.GetAnnot(page, k);
                    if (a == IntPtr.Zero) continue;
                    PdfNative.RectF r;
                    if (PdfNative.AnnotRect(a, &r) != 0 && Under(Shown(page, size, r.Left, r.Top, r.Right, r.Bottom), group)) runs.Add(Str(a, "Contents"));
                    PdfNative.CloseAnnot(a);
                }
                foreach (var f in widgets.Where(f => f.Page == i))
                {
                    IntPtr a = PdfNative.GetAnnot(page, f.Index);
                    if (a == IntPtr.Zero) continue;
                    PdfNative.RectF r;
                    if (PdfNative.AnnotRect(a, &r) != 0 && Under(Shown(page, size, r.Left, r.Top, r.Right, r.Bottom), group)) runs.Add(f.Value);
                    PdfNative.CloseAnnot(a);
                }
            }
            finally
            {
                if (page != IntPtr.Zero) Unload(page);
                if (bitmap != IntPtr.Zero) PdfNative.DestroyBitmap(bitmap);
                NativeMemory.Free(pixels);
            }
        }

        // fields (and, on marked pages, notes) become part of their pages, so the words under the boxes can be read
        var flat = FlattenSome(bytes, i => marked.Contains(i), rules.RemoveComments);
        if (!Use(Native(flat), flat.Length)) throw new InvalidDataException("The new file couldn't be read back");
        foreach (var group in marked) runs.AddRange(Covered(group.Key, group));
        var terms = PdfClean.Terms(runs);
        rules.Words = terms;
        var looks = Enumerable.Range(0, count).Select(i => marked.Contains(i) ? null : Look(i)).ToArray();

        var made = PdfRewrite.Copy(flat, rules);
        if (made.Length > InMemoryMax) throw new InvalidDataException("The result would be over 512 MB");
        if (!Use(Native(made), made.Length)) throw new InvalidDataException("The new file couldn't be read back");
        if (PdfNative.GetPageCount(_doc) != count) throw new InvalidDataException("The copy would lose pages; nothing was written");

        var where = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < count; i++)
        {
            IntPtr page = Load(i);
            if (page == IntPtr.Zero) throw new InvalidDataException($"Page {i + 1} wouldn't come out; nothing was written");
            IntPtr text = PdfNative.TextLoadPage(page);
            try
            {
                if (marked.Contains(i))
                {
                    if (PdfNative.CountObjects(page) != 1 || PdfNative.AnnotCount(page) != 0 || text != IntPtr.Zero && PdfNative.TextCountChars(text) != 0)
                        throw new InvalidDataException($"Page {i + 1} still holds more than its picture; nothing was written");
                }
                else if (text != IntPtr.Zero)
                {
                    string says = PdfClean.OneLine(string.Concat(Codes(text).Select(Char)));
                    foreach (var t in terms)
                        if (says.Contains(t, StringComparison.OrdinalIgnoreCase)) (where.TryGetValue(t, out var l) ? l : where[t] = new()).Add(i + 1);
                }
            }
            finally
            {
                if (text != IntPtr.Zero) PdfNative.TextClosePage(text);
                Unload(page);
            }
            if (looks[i] is { } before && !before.AsSpan().SequenceEqual(Look(i))) throw new InvalidDataException($"Page {i + 1} wouldn't look as it does now; nothing was written");
        }

        var (found, unread) = PdfRewrite.Find(made, terms);
        var left = terms.Where(t => where.ContainsKey(t) || found.Contains(t))
            .Select(t => $"“{t}” ({(where.TryGetValue(t, out var pages) ? "page " + string.Join(", ", pages.Take(8)) : "inside the file")})").ToArray();
        if (unread > 0) notes.Add("Some parts of the file are packed in a way that couldn't be searched.");
        return new(made, terms, left, notes.ToArray(), "");
    }

    private static string Char(int code) => code is > 0 and <= 0x10FFFF and not (>= 0xD800 and <= 0xDFFF) ? char.ConvertFromUtf32(code) : " ";

    private static bool Under(Rect what, IEnumerable<Rect> areas) => areas.Any(a => a.IntersectsWith(what));

    /// <summary>The text under a page's boxes: each covered run, and the whole of every word a box touches.</summary>
    private static List<string> Covered(int index, IEnumerable<Rect> areas)
    {
        var runs = new List<string>();
        IntPtr page = Load(index);
        if (page == IntPtr.Zero) return runs;
        IntPtr text = PdfNative.TextLoadPage(page);
        try
        {
            if (text == IntPtr.Zero) return runs;
            var size = SizeOf(index);
            var codes = Codes(text);
            var run = new StringBuilder();
            var word = new StringBuilder();
            bool wordHit = false;
            for (int i = 0; i <= codes.Length; i++)
            {
                string c = i < codes.Length ? Char(codes[i]) : "\n";
                bool space = string.IsNullOrWhiteSpace(c);
                var box = i < codes.Length ? CharBox(page, text, size, i) : default;
                bool hit = box.Width > 0 && Under(box, areas);
                if (space)
                {
                    if (wordHit) runs.Add(word.ToString());
                    word.Clear(); wordHit = false;
                }
                else { word.Append(c); wordHit |= hit; }
                if (c is "\n" or "\r" || !hit && !space) { if (run.Length > 0) runs.Add(run.ToString()); run.Clear(); }
                else if (hit || run.Length > 0) run.Append(c);
            }
        }
        finally
        {
            if (text != IntPtr.Zero) PdfNative.TextClosePage(text);
            Unload(page);
        }
        return runs;
    }

    /// <summary>The file, unprotected, with the pages that have form fields (and those wanted) flattened.</summary>
    private static byte[] FlattenSome(byte[] bytes, Func<int, bool> wanted, bool dropComments)
    {
        fixed (byte* key = _key)
        {
            var password = _key.Length <= 1 ? null : key;
            var pushed = PushedDown(bytes, password);
            fixed (byte* data = pushed)
            {
                IntPtr doc = PdfNative.LoadMemDocument(data, pushed.Length, password);
                if (doc == IntPtr.Zero) throw new InvalidDataException("The file can't be opened");
                var info = NativeMemory.AllocZeroed(1024);
                *(int*)info = 1;
                IntPtr form = PdfNative.InitForms(doc, info);
                try
                {
                    for (int i = 0, n = PdfNative.GetPageCount(doc); i < n; i++)
                    {
                        IntPtr page = PdfNative.LoadPage(doc, i);
                        if (page == IntPtr.Zero) throw new InvalidDataException($"Page {i + 1} is damaged");
                        try
                        {
                            var types = Enumerable.Range(0, PdfNative.AnnotCount(page)).Select(k =>
                            {
                                IntPtr a = PdfNative.GetAnnot(page, k);
                                if (a == IntPtr.Zero) return 0;
                                int type = PdfNative.AnnotSubtype(a);
                                PdfNative.CloseAnnot(a);
                                return type;
                            }).ToArray();
                            bool redacted = wanted(i);
                            if (!redacted && !types.Contains(WidgetType)) continue;
                            if (!redacted && dropComments)
                                for (int k = types.Length - 1; k >= 0; k--)
                                    if (types[k] is not (WidgetType or LinkType)) PdfNative.RemoveAnnot(page, k);
                            // loading it in the form module gives fields that have no stored appearance one
                            PdfNative.FormAfterLoadPage(page, form); PdfNative.FormBeforeClosePage(page, form);
                            if (PdfNative.FlattenPage(page, 0 /* FLAT_NORMALDISPLAY */) == 0) throw new InvalidDataException($"Page {i + 1}'s form fields couldn't be made part of it");
                        }
                        finally { PdfNative.ClosePage(page); }
                    }
                    return Save(doc, RemoveSecurity) ?? throw new InvalidDataException("PDFium couldn't write the file");
                }
                finally
                {
                    PdfNative.ExitForms(form);
                    PdfNative.CloseDocument(doc);
                    NativeMemory.Free(info);
                }
            }
        }
    }

    /// <summary>A small grey picture of a page's own content, for telling whether a copy still looks the same.</summary>
    private static byte[] Look(int index)
    {
        var size = SizeOf(index);
        double scale = Math.Min(0.5, 800 / Math.Max(1.0, Math.Max(size.Width, size.Height)));
        int w = Math.Max(1, (int)(size.Width * scale)), h = Math.Max(1, (int)(size.Height * scale));
        var pixels = new byte[w * h * 4];
        IntPtr page = PdfNative.LoadPage(_doc, index);
        if (page == IntPtr.Zero) throw new InvalidDataException($"Page {index + 1} is damaged");
        fixed (byte* p = pixels)
        {
            IntPtr bitmap = PdfNative.CreateBitmap(w, h, PdfNative.Bgra, p, w * 4);
            PdfNative.FillRect(bitmap, 0, 0, w, h, 0xFFFFFFFF);
            PdfNative.RenderBitmap(bitmap, page, 0, 0, w, h, 0, 0);
            PdfNative.DestroyBitmap(bitmap);
        }
        PdfNative.ClosePage(page);
        var grey = new byte[w * h];
        for (int i = 0; i < grey.Length; i++) grey[i] = (byte)((pixels[i * 4] + pixels[i * 4 + 1] * 2 + pixels[i * 4 + 2]) / 4);
        return grey;
    }

    // ------------------------------------------------------------------ a smaller copy

    private static PdfCleanResult Reduce(byte[] bytes, bool shrink)
    {
        int count = PdfNative.GetPageCount(_doc), type = _formType;
        var sums = Enumerable.Range(0, count).Select(PageSum).ToArray();
        var fields = PdfForms.Digest(type, count, Scan());
        var looks = Enumerable.Range(0, count).Select(Look).ToArray();
        var whole = Save(_doc, PdfNative.FullSave) ?? throw new InvalidDataException("PDFium couldn't write the file");
        var made = PdfRewrite.Copy(whole, new PdfRewrite.Rules { Shrink = shrink ? Smaller : null });
        var none = Array.Empty<string>();
        if (made.Length >= bytes.Length - bytes.Length / 50) return new(null, none, none, none, "");   // not worth a second file
        if (!Use(Native(made), made.Length)) throw new InvalidDataException("The new file couldn't be read back");
        bool same = PdfNative.GetPageCount(_doc) == count && PdfForms.Digest(PdfNative.GetFormType(_doc), count, Scan()) == fields;
        for (int i = 0; i < count && same; i++)
        {
            var now = Look(i);
            same = PageSum(i) == sums[i] && now.Length == looks[i].Length
                   && (shrink ? now.Zip(looks[i], (a, b) => (long)Math.Abs(a - b)).Sum() <= 6L * now.Length : now.AsSpan().SequenceEqual(looks[i]));
        }
        if (!same) throw new InvalidDataException("The smaller copy wouldn't be the same as this file; nothing was written");
        return new(made, none, none, _signatures > 0 ? new[] { "The signature isn't valid in the smaller copy." } : none, "");
    }

    /// <summary>A JPEG no wider or taller than 2200 pixels at quality 75, when that saves a fifth or more.</summary>
    private static (byte[] Data, int Width, int Height)? Smaller(byte[] jpeg, bool grey)
    {
        try
        {
            var decoder = new JpegBitmapDecoder(new MemoryStream(jpeg), BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            BitmapSource picture = decoder.Frames[0];
            bool fits = grey ? picture.Format == PixelFormats.Gray8 : picture.Format == PixelFormats.Bgr24 || picture.Format == PixelFormats.Bgr32;
            if (!fits) return null;
            double scale = Math.Min(1, 2200.0 / Math.Max(picture.PixelWidth, picture.PixelHeight));
            if (scale < 1) picture = new TransformedBitmap(picture, new ScaleTransform(scale, scale));
            var encoder = new JpegBitmapEncoder { QualityLevel = 75 };
            encoder.Frames.Add(BitmapFrame.Create(picture));
            var o = new MemoryStream();
            encoder.Save(o);
            return o.Length < jpeg.Length * 4 / 5 ? (o.ToArray(), picture.PixelWidth, picture.PixelHeight) : null;
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or ArgumentException or IOException or OverflowException or COMException) { return null; }
    }
}
