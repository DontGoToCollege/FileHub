using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;

namespace FileHub.Core.Pdf;

/// <summary>
/// Markup, in the helper process: what a page has, and adding, moving, recolouring and removing it. Drawn kinds get their
/// appearance written here (in the page's shown points, so turned and cropped pages come out right); text and pictures are
/// stamps holding objects; a highlight's appearance is PDFium's own.
/// </summary>
internal static unsafe partial class PdfHost
{
    private const int TextNote = 1, Square = 5, Circle = 6, Highlight = 9, Underline = 10, Squiggly = 11, Strikeout = 12, Stamp = 13, Ink = 15, Popup = 16;
    private const uint Red = 0xFFE03030;
    private static byte[]? _jpeg;

    private static string Str(IntPtr annot, string key)
    {
        fixed (byte* k = Encoding.ASCII.GetBytes(key + "\0"))
        {
            nint at = (nint)k;
            string s = Utf16((b, n) => PdfNative.AnnotString(annot, (byte*)at, (char*)b, n));
            return s.Length > PdfAnnots.MaxText ? s[..PdfAnnots.MaxText] : s;
        }
    }

    private static void SetStr(IntPtr annot, string key, string value)
    {
        fixed (byte* k = Encoding.ASCII.GetBytes(key + "\0"))
        fixed (char* v = value) PdfNative.SetAnnotString(annot, k, v);
    }

    /// <summary>Page points as shown to the file's units (see PdfAnnots.ToFile).</summary>
    private static double[] ToFileMatrix(IntPtr page, PdfNative.SizeF size)
    {
        Point At(int x, int y)
        {
            double px, py;
            PdfNative.DeviceToPage(page, 0, 0, Unit, Unit, 0, x, y, &px, &py);
            return new(px, py);
        }
        return PdfAnnots.ToFile(size.Width, size.Height, At(0, 0), At(Unit, 0), At(0, Unit));
    }

    private static PdfNative.RectF FileRect(double[] m, Rect shown, float away = 0)
    {
        var r = PdfAnnots.Map(m, shown);   // there the smaller y is the bottom
        return new() { Left = (float)r.Left - away, Bottom = (float)r.Top - away, Right = (float)r.Right - away, Top = (float)r.Bottom - away };
    }

    private static Point ShownPoint(IntPtr page, PdfNative.SizeF size, double x, double y) => Shown(page, size, x, y, x, y).TopLeft;

    // ------------------------------------------------------------------ what a page has

    private static List<PdfMark> Marks(int index, IntPtr page, PdfNative.SizeF size)
    {
        var found = new List<PdfMark>();
        int count = PdfNative.AnnotCount(page);
        for (int k = 0; k < count && found.Count < PdfAnnots.MaxMarks; k++)
        {
            IntPtr a = PdfNative.GetAnnot(page, k);
            if (a == IntPtr.Zero) continue;
            try { if (Mark(index, k, page, size, a) is { } m) found.Add(m); }
            finally { PdfNative.CloseAnnot(a); }
        }
        return found;
    }

    /// <summary>One annotation as a mark; null for what isn't markup (links, form fields, popups) or doesn't show.</summary>
    private static PdfMark? Mark(int index, int k, IntPtr page, PdfNative.SizeF size, IntPtr a)
    {
        int type = PdfNative.AnnotSubtype(a);
        if (type is not (TextNote or >= 3 and <= 15)) return null;
        int flags = PdfNative.AnnotFlags(a);
        PdfNative.RectF r;
        if ((flags & (2 | 32)) != 0 || PdfNative.AnnotRect(a, &r) == 0) return null;   // hidden, no view
        var area = Shown(page, size, r.Left, r.Top, r.Right, r.Bottom);
        string contents = Str(a, "Contents"), ours = Str(a, "FHKind");
        var kind = type switch
        {
            TextNote => PdfMarkKind.Note,
            Square => PdfMarkKind.Box,
            Circle => PdfMarkKind.Circle,
            Highlight => PdfMarkKind.Highlight,
            Underline => PdfMarkKind.Underline,
            Squiggly => PdfMarkKind.Squiggly,
            Strikeout => PdfMarkKind.Strikeout,
            Ink => ours == "arrow" ? PdfMarkKind.Arrow : PdfMarkKind.Pen,
            Stamp when ours == "text" => PdfMarkKind.Text,
            Stamp when ours == "picture" => PdfMarkKind.Picture,
            Stamp when ours == "signature" => PdfMarkKind.Signature,
            _ => PdfMarkKind.Other,
        };
        var quads = new List<Rect>();
        if (type is >= Highlight and <= Strikeout)
        {
            int n = (int)Math.Min(PdfNative.QuadCount(a), 5_000);
            for (int i = 0; i < n; i++)
            {
                PdfNative.Quad q;
                if (PdfNative.GetQuad(a, i, &q) == 0) continue;
                var box = Shown(page, size, q.X1, q.Y1, q.X4, q.Y4);
                box.Union(Shown(page, size, q.X2, q.Y2, q.X3, q.Y3));
                quads.Add(box);
            }
            if (quads.Count == 0) quads.Add(area);
        }
        var strokes = new List<Point[]>();
        if (type == Ink)
            for (uint i = 0, n = Math.Min(PdfNative.InkCount(a), 1_000u); i < n; i++)
            {
                uint points = PdfNative.InkPath(a, i, null, 0);
                if (points == 0 || points > PdfAnnots.MaxStroke) continue;
                var raw = new PdfNative.PointF[points];
                fixed (PdfNative.PointF* p = raw) PdfNative.InkPath(a, i, p, points);
                strokes.Add(raw.Select(p => ShownPoint(page, size, p.X, p.Y)).ToArray());
            }
        uint color = 0, red, green, blue, alpha;
        if (uint.TryParse(Str(a, "FHColor"), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var mine)) color = 0xFF000000 | mine;
        else if (PdfNative.GetAnnotColor(a, 0, &red, &green, &blue, &alpha) != 0) color = 0xFF000000 | red << 16 | green << 8 | blue;
        int.TryParse(Str(a, "FHTurn"), out int turn);
        string text = contents.Length > 0 ? contents : Str(a, "FHText");
        string key = string.Create(CultureInfo.InvariantCulture, $"{type}|{area.X:0},{area.Y:0},{area.Width:0},{area.Height:0}|{ours}|{contents}");
        bool editable = kind != PdfMarkKind.Other && (flags & (64 | 128)) == 0;   // read only, locked
        return new(index, k, kind, editable, area, quads.ToArray(), strokes.ToArray(), color, text, turn & 3, key);
    }

    private static void MarkList(int index, BinaryWriter output)
    {
        List<PdfMark>? found = null;
        OnPage(index, page => found = Marks(index, page, SizeOf(index)));
        if (found == null) { output.Write(Failed); return; }
        output.Write(Ok);
        PdfAnnots.Write(output, found);
    }

    /// <summary>What a written copy must have on the pages that were marked up: every annotation but fields and popups.</summary>
    private static string MarkDigest(int[] pages)
    {
        if (pages.Length == 0) return "";
        var text = new StringBuilder();
        int all = PdfNative.GetPageCount(_doc);
        foreach (int i in pages.Where(i => i >= 0 && i < all))
        {
            IntPtr page = Load(i);
            if (page == IntPtr.Zero) { text.Append("!"); continue; }
            int count = PdfNative.AnnotCount(page);
            for (int k = 0; k < count; k++)
            {
                IntPtr a = PdfNative.GetAnnot(page, k);
                if (a == IntPtr.Zero) continue;
                int type = PdfNative.AnnotSubtype(a);
                if (type is not (PdfNative.Widget or Popup))
                    text.Append(i).Append('\u0001').Append(type).Append('\u0001').Append(Str(a, "Contents")).Append('\u0001').Append(Str(a, "FHKind")).Append(Str(a, "FHColor"))
                        .Append('\u0001').Append(type == Ink ? PdfNative.InkCount(a) : 0).Append('\u0001').Append(type is >= Highlight and <= Strikeout ? (int)PdfNative.QuadCount(a) : 0).Append('\u0002');
                PdfNative.CloseAnnot(a);
            }
            Unload(page);
        }
        return $" marks={string.Join(',', pages)}:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..32]}";
    }

    // ------------------------------------------------------------------ changes

    private static void Mark(BinaryReader input, BinaryWriter output)
    {
        var e = PdfAnnots.ReadEdit(input);
        var marked = ReadPages(input).ToList();
        ClosePages();
        if (_formType == PdfForms.XfaDynamic) { Refuse(output, "This form can't be changed here"); return; }
        if (e.Kind == PdfMarkKind.Retype)
        {
            if (e.Page < 0 || e.Page >= PdfNative.GetPageCount(_doc)) Refuse(output, "That page isn't there");
            else Retype(e, marked.ToArray(), output);
            return;
        }
        var rules = new Dictionary<(int, int), Rules>();
        Scan(rules);
        int count = PdfNative.GetPageCount(_doc), selectPage = -1, selectIndex = -1;
        var touched = new List<int>();
        string note = "";
        bool textMarkup = e.Op == PdfMarkOp.Add && e.Kind is PdfMarkKind.Highlight or PdfMarkKind.Underline or PdfMarkKind.Strikeout;
        int last = textMarkup ? Math.Min(Math.Min(e.ToPage, count - 1), e.Page + 499) : e.Page;
        if (e.Page < 0 || e.Page >= count) { Refuse(output, "That page isn't there"); return; }
        for (int i = e.Page; i <= last; i++)
        {
            IntPtr page = Load(i);
            if (page == IntPtr.Zero) continue;
            try
            {
                var size = SizeOf(i);
                var m = ToFileMatrix(page, size);
                bool did = false;
                if (e.Op is PdfMarkOp.Delete or PdfMarkOp.Replace)
                {
                    if (!Remove(i, page, size, e)) { Refuse(output, "The page changed meanwhile: try again"); return; }
                    did = true;
                }
                if (e.Op is PdfMarkOp.Add or PdfMarkOp.Replace)
                {
                    int added = textMarkup ? AddMarkup(page, size, m, e, i) : AddMark(page, size, m, e);
                    if (added < 0 && !textMarkup) { Refuse(output, "PDFium couldn't add that"); return; }
                    if (added >= 0) { did = true; if (!textMarkup) (selectPage, selectIndex) = (i, added); }
                }
                if (e.Op == PdfMarkOp.Change)
                {
                    if (!Change(i, page, size, m, e)) { Refuse(output, "The page changed meanwhile: try again"); return; }
                    did = true;
                    (selectPage, selectIndex) = (i, e.Index);
                }
                if (!did) continue;
                // drawing the page once gives a highlight its appearance, which then goes into the file
                IntPtr bitmap = PdfNative.CreateBitmap(4, 4, PdfNative.Bgra, null, 0);
                PdfNative.RenderBitmap(bitmap, page, 0, 0, 4, 4, 0, PdfNative.Annot);
                PdfNative.DestroyBitmap(bitmap);
                touched.Add(i);
            }
            finally { Unload(page); }
        }
        if (touched.Count == 0) { Refuse(output, textMarkup ? "No text there" : "Nothing changed"); return; }
        var after = Scan();
        Reply(output, note, true, after, rules.Values.Any(r => r.Other), marked.Union(touched).Order().ToArray(), selectPage, selectIndex);
    }

    /// <summary>The annotation the change is about, if it's still the one FileHub saw.</summary>
    private static IntPtr Find(int index, IntPtr page, PdfNative.SizeF size, PdfMarkEdit e, out PdfMark? mark)
    {
        mark = null;
        IntPtr a = e.Index >= 0 && e.Index < PdfNative.AnnotCount(page) ? PdfNative.GetAnnot(page, e.Index) : IntPtr.Zero;
        if (a == IntPtr.Zero) return a;
        mark = Mark(index, e.Index, page, size, a);
        if (mark is { Editable: true } && mark.Key == e.Key) return a;
        PdfNative.CloseAnnot(a);
        return IntPtr.Zero;
    }

    private static bool Remove(int index, IntPtr page, PdfNative.SizeF size, PdfMarkEdit e)
    {
        IntPtr a = Find(index, page, size, e, out _);
        if (a == IntPtr.Zero) return false;
        var drop = new List<int> { e.Index };
        fixed (byte* key = "Popup\0"u8)
        {
            IntPtr popup = PdfNative.LinkedAnnot(a, key);
            if (popup != IntPtr.Zero)
            {
                int at = PdfNative.AnnotIndex(page, popup);
                if (at >= 0 && at != e.Index) drop.Add(at);
                PdfNative.CloseAnnot(popup);
            }
        }
        PdfNative.CloseAnnot(a);
        foreach (int i in drop.OrderDescending()) PdfNative.RemoveAnnot(page, i);
        return true;
    }

    /// <summary>Writes a drawn kind's appearance (far off the page, then moved where it goes: see PdfAnnots.Away).</summary>
    private static void Paint(IntPtr a, PdfMarkKind kind, Rect area, Rect[] quads, Point[][] strokes, uint color, int turn, double[] m)
    {
        PdfNative.SetAppearance(a, 0, null);
        var far = FileRect(m, area, PdfAnnots.Away);
        PdfNative.SetAnnotRect(a, &far);
        fixed (char* content = PdfAnnots.Content(kind, area, quads, strokes, color, turn, m)) PdfNative.SetAppearance(a, 0, content);
        var real = FileRect(m, area);
        PdfNative.SetAnnotRect(a, &real);
    }

    private static void SetColor(IntPtr a, uint color)
    {
        PdfNative.SetAnnotColor(a, 0, color >> 16 & 255, color >> 8 & 255, color & 255, 255);
        SetStr(a, "FHColor", (color & 0xFFFFFF).ToString("X6"));
    }

    private static void SetStrokes(IntPtr a, double[] m, Point[][] strokes)
    {
        foreach (var stroke in strokes)
        {
            var points = stroke.Select(p => PdfAnnots.Map(m, p)).Select(p => new PdfNative.PointF { X = (float)p.X, Y = (float)p.Y }).ToArray();
            fixed (PdfNative.PointF* p = points) PdfNative.AddInkStroke(a, p, points.Length);
        }
    }

    /// <summary>Highlight, underline or strikeout over the characters selected on one page; its index, -1 with no text.</summary>
    private static int AddMarkup(IntPtr page, PdfNative.SizeF size, double[] m, PdfMarkEdit e, int index)
    {
        IntPtr text = PdfNative.TextLoadPage(page);
        if (text == IntPtr.Zero) return -1;
        List<Rect> areas;
        string covered;
        try
        {
            var codes = Codes(text);
            int from = index == e.Page ? Math.Clamp(e.From, 0, codes.Length) : 0, to = index == e.ToPage ? Math.Clamp(e.To, from, codes.Length) : codes.Length;
            var boxes = new Rect[codes.Length];
            for (int i = from; i < to; i++) boxes[i] = CharBox(page, text, size, i);
            areas = PdfText.Areas(boxes, from, to);
            covered = PdfText.Copy(codes, from, Math.Min(to, from + 200)).ReplaceLineEndings(" ").Trim();
        }
        finally { PdfNative.TextClosePage(text); }
        if (areas.Count == 0) return -1;
        var kind = e.Kind;
        IntPtr a = PdfNative.CreateAnnot(page, kind == PdfMarkKind.Highlight ? Highlight : kind == PdfMarkKind.Underline ? Underline : Strikeout);
        if (a == IntPtr.Zero) return -1;
        try
        {
            var bounds = Rect.Empty;
            foreach (var area in areas)
            {
                bounds.Union(area);
                Point tl = PdfAnnots.Map(m, area.TopLeft), tr = PdfAnnots.Map(m, area.TopRight), bl = PdfAnnots.Map(m, area.BottomLeft), br = PdfAnnots.Map(m, area.BottomRight);
                var quad = new PdfNative.Quad { X1 = (float)tl.X, Y1 = (float)tl.Y, X2 = (float)tr.X, Y2 = (float)tr.Y, X3 = (float)bl.X, Y3 = (float)bl.Y, X4 = (float)br.X, Y4 = (float)br.Y };
                PdfNative.AppendQuad(a, &quad);
            }
            var rect = FileRect(m, bounds);
            PdfNative.SetAnnotRect(a, &rect);
            SetColor(a, e.Color);
            PdfNative.SetAnnotFlags(a, 4);   // printed
            SetStr(a, "FHText", covered);
            if (kind != PdfMarkKind.Highlight) Paint(a, kind, bounds, areas.ToArray(), Array.Empty<Point[]>(), e.Color, 0, m);
            return PdfNative.AnnotIndex(page, a);
        }
        finally { PdfNative.CloseAnnot(a); }
    }

    /// <summary>Kept on the page where it fits, so a signature dropped by the edge isn't cut off.</summary>
    private static Rect OnSheet(Rect r, PdfNative.SizeF size)
    {
        r.X = Math.Max(0, Math.Min(r.X, size.Width - r.Width));
        r.Y = Math.Max(0, Math.Min(r.Y, size.Height - r.Height));
        return r;
    }

    private static int AddMark(IntPtr page, PdfNative.SizeF size, double[] m, PdfMarkEdit e)
    {
        var kind = e.Kind;
        if (kind is PdfMarkKind.Text or PdfMarkKind.Picture or PdfMarkKind.Signature) return AddStamp(page, size, m, e);
        Rect area;
        var strokes = Array.Empty<Point[]>();
        switch (kind)
        {
            case PdfMarkKind.Pen when e.Points.Length > 0:
                strokes = new[] { e.Points };
                area = PdfAnnots.Bounds(e.Points, PdfAnnots.LineWidth + 1);
                break;
            case PdfMarkKind.Arrow when e.Points.Length == 2:
                strokes = PdfAnnots.Arrow(e.Points[0], e.Points[1]);
                area = PdfAnnots.Bounds(strokes.SelectMany(s => s), PdfAnnots.LineWidth + 1);
                break;
            case PdfMarkKind.Box or PdfMarkKind.Circle when e.Points.Length == 2:
                area = new Rect(e.Points[0], e.Points[1]);
                break;
            case PdfMarkKind.Note:
                area = OnSheet(PdfAnnots.Box(e.At, PdfAnnots.NoteSide, PdfAnnots.NoteSide, e.Turn), size);
                break;
            default: return -1;
        }
        IntPtr a = PdfNative.CreateAnnot(page, kind == PdfMarkKind.Box ? Square : kind == PdfMarkKind.Circle ? Circle : kind == PdfMarkKind.Note ? TextNote : Ink);
        if (a == IntPtr.Zero) return -1;
        try
        {
            var rect = FileRect(m, area);
            PdfNative.SetAnnotRect(a, &rect);
            SetColor(a, e.Color);
            PdfNative.SetAnnotFlags(a, 4);
            if (kind is PdfMarkKind.Pen or PdfMarkKind.Arrow) { SetStr(a, "FHKind", kind == PdfMarkKind.Arrow ? "arrow" : "pen"); SetStrokes(a, m, strokes); }
            if (kind == PdfMarkKind.Note) { SetStr(a, "Contents", e.Text ?? ""); SetStr(a, "FHTurn", (e.Turn & 3).ToString()); }
            Paint(a, kind, area, Array.Empty<Rect>(), strokes, e.Color, e.Turn, m);
            return PdfNative.AnnotIndex(page, a);
        }
        finally { PdfNative.CloseAnnot(a); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int ReadJpeg(IntPtr param, uint position, byte* buffer, uint size)
    {
        if (_jpeg == null || (long)position + size > _jpeg.Length) return 0;
        new ReadOnlySpan<byte>(_jpeg, (int)position, (int)size).CopyTo(new Span<byte>(buffer, (int)size));
        return 1;
    }

    /// <summary>Text or a picture: a stamp holding objects. Text that the built-in font has every letter of stays text;
    /// anything else arrives as a picture of itself (PdfAnnots.Plain).</summary>
    private static int AddStamp(IntPtr page, PdfNative.SizeF size, double[] m, PdfMarkEdit e)
    {
        var (right, down) = PdfAnnots.Axes(e.Turn);
        var objects = new List<IntPtr>();
        Rect area;
        // where the unit square (right, up) or a line of text (right, up from its baseline) goes
        void Place(IntPtr obj, Point origin, Vector across, Vector up)
        {
            Point o = PdfAnnots.Map(m, origin), x = PdfAnnots.Map(m, origin + across), y = PdfAnnots.Map(m, origin + up);
            PdfNative.TransformObject(obj, x.X - o.X, x.Y - o.Y, y.X - o.X, y.Y - o.Y, o.X - PdfAnnots.Away, o.Y - PdfAnnots.Away);
        }
        if (e.Image == null)
        {
            var lines = (e.Text ?? "").Replace("\r", "").Split('\n');
            double font = Math.Clamp(e.Size, 2, 500), widest = 0;
            var made = new List<(IntPtr Obj, int Line)>();
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Length == 0) continue;
                IntPtr obj;
                fixed (byte* name = "Helvetica\0"u8) obj = PdfNative.NewTextObject(_doc, name, (float)font);
                if (obj == IntPtr.Zero) return -1;
                fixed (char* t = lines[i]) PdfNative.SetObjectText(obj, t);
                PdfNative.SetFillColor(obj, e.Color >> 16 & 255, e.Color >> 8 & 255, e.Color & 255, 255);
                float left, bottom, end, top;
                if (PdfNative.ObjectBounds(obj, &left, &bottom, &end, &top) != 0) widest = Math.Max(widest, end);
                made.Add((obj, i));
            }
            if (made.Count == 0) return -1;
            area = OnSheet(PdfAnnots.Box(e.At, widest + font * 0.2, lines.Length * PdfAnnots.LineSpacing * font, e.Turn), size);
            var origin = PdfAnnots.Origin(area, e.Turn);
            foreach (var (obj, i) in made)
            {
                Place(obj, origin + right * (font * 0.1) + down * (font * (i * PdfAnnots.LineSpacing + 0.92)), right, -down);
                objects.Add(obj);
            }
        }
        else
        {
            double w = Math.Clamp(e.Width, 4, 14400), h = Math.Clamp(e.Height, 4, 14400);
            var from = e.Kind == PdfMarkKind.Text ? e.At : e.At - right * (w / 2) - down * (h / 2);
            area = OnSheet(PdfAnnots.Box(from, w, h, e.Turn), size);
            IntPtr obj = PdfNative.NewImageObject(_doc);
            if (obj == IntPtr.Zero) return -1;
            if (e.ImageW == 0)
            {
                _jpeg = e.Image;
                var access = new PdfNative.FileAccessInfo { Length = (uint)e.Image.Length, GetBlock = &ReadJpeg };
                int ok = PdfNative.LoadJpegInline(null, 0, obj, &access);
                _jpeg = null;
                if (ok == 0) return -1;
            }
            else
            {
                if (e.ImageH <= 0 || e.ImageW > 10_000 || e.Image.Length != (long)e.ImageW * e.ImageH * 4) return -1;
                fixed (byte* pixels = e.Image)
                {
                    IntPtr bitmap = PdfNative.CreateBitmap(e.ImageW, e.ImageH, PdfNative.Bgra, pixels, e.ImageW * 4);
                    int ok = bitmap == IntPtr.Zero ? 0 : PdfNative.SetImageBitmap(null, 0, obj, bitmap);
                    if (bitmap != IntPtr.Zero) PdfNative.DestroyBitmap(bitmap);
                    if (ok == 0) return -1;
                }
            }
            Place(obj, PdfAnnots.Origin(area, e.Turn) + down * h, right * w, -down * h);
            objects.Add(obj);
        }
        IntPtr a = PdfNative.CreateAnnot(page, Stamp);
        if (a == IntPtr.Zero) return -1;
        try
        {
            var far = FileRect(m, area, PdfAnnots.Away);
            PdfNative.SetAnnotRect(a, &far);
            foreach (var obj in objects) if (PdfNative.AppendObject(a, obj) == 0) return -1;
            var rect = FileRect(m, area);
            PdfNative.SetAnnotRect(a, &rect);
            PdfNative.SetAnnotFlags(a, 4);
            SetStr(a, "FHKind", e.Kind == PdfMarkKind.Text ? "text" : e.Kind == PdfMarkKind.Picture ? "picture" : "signature");
            SetStr(a, "FHTurn", (e.Turn & 3).ToString());
            if (e.Kind == PdfMarkKind.Text) { SetStr(a, "Contents", e.Text ?? ""); SetStr(a, "FHColor", (e.Color & 0xFFFFFF).ToString("X6")); }
            return PdfNative.AnnotIndex(page, a);
        }
        finally { PdfNative.CloseAnnot(a); }
    }

    /// <summary>Moved, resized, recoloured or (a note) retyped, where it is in the page's list.</summary>
    private static bool Change(int index, IntPtr page, PdfNative.SizeF size, double[] m, PdfMarkEdit e)
    {
        IntPtr a = Find(index, page, size, e, out var mark);
        if (a == IntPtr.Zero) return false;
        try
        {
            var area = mark!.Area;
            var strokes = mark.Strokes;
            uint color = mark.Color != 0 ? mark.Color : Red;
            bool drawn = mark.Kind is PdfMarkKind.Pen or PdfMarkKind.Arrow or PdfMarkKind.Box or PdfMarkKind.Circle;
            if (!e.Area.IsEmpty && mark.Movable)
            {
                bool resized = Math.Abs(e.Area.Width - area.Width) > 0.5 || Math.Abs(e.Area.Height - area.Height) > 0.5;
                strokes = strokes.Select(s => s.Select(p => PdfAnnots.Remap(p, area, e.Area)).ToArray()).ToArray();
                area = e.Area;
                if (mark.Kind is PdfMarkKind.Pen or PdfMarkKind.Arrow && strokes.Length > 0) { PdfNative.RemoveInkList(a); SetStrokes(a, m, strokes); }
                if (resized && drawn) Paint(a, mark.Kind, area, mark.Quads, strokes, color, mark.Turn, m);
                else { var rect = FileRect(m, area); PdfNative.SetAnnotRect(a, &rect); }
            }
            if (e.Color != 0 && mark.Recolours && mark.Kind != PdfMarkKind.Text)
            {
                PdfNative.SetAppearance(a, 0, null);   // PDFium only takes a colour while there's no appearance
                SetColor(a, e.Color);
                if (mark.Kind != PdfMarkKind.Highlight) Paint(a, mark.Kind, area, mark.Quads, strokes, e.Color, mark.Turn, m);
            }
            if (e.Text != null && mark.Kind == PdfMarkKind.Note) SetStr(a, "Contents", e.Text);
            return true;
        }
        finally { PdfNative.CloseAnnot(a); }
    }
}
