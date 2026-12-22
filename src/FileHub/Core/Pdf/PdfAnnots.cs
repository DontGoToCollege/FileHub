using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;

namespace FileHub.Core.Pdf;

public enum PdfMarkKind : byte { Other, Highlight, Underline, Strikeout, Squiggly, Pen, Arrow, Box, Circle, Note, Text, Picture, Signature, Redact, Retype }

/// <summary>One piece of markup on a page. Places are points of the page as the file shows it (like text boxes and links).
/// Turn is the view's turn a note, text or picture was made upright in; Key tells a stale Index apart.</summary>
public sealed record PdfMark(int Page, int Index, PdfMarkKind Kind, bool Editable, Rect Area, Rect[] Quads, Point[][] Strokes, uint Color, string Text, int Turn, string Key)
{
    /// <summary>Text markup stays where its text is; everything else of ours can be dragged.</summary>
    public bool Movable => Editable && Kind is not (PdfMarkKind.Highlight or PdfMarkKind.Underline or PdfMarkKind.Strikeout or PdfMarkKind.Squiggly);
    public bool Resizable => Movable && Kind != PdfMarkKind.Note;
    public bool KeepsShape => Kind is PdfMarkKind.Picture or PdfMarkKind.Signature or PdfMarkKind.Text;
    public bool Recolours => Editable && Kind is not (PdfMarkKind.Picture or PdfMarkKind.Signature);
}

public enum PdfMarkOp : byte { Add = 1, Delete = 2, Change = 3, Replace = 4 }

/// <summary>One change to the markup. Add: Kind and what it needs. Delete: Page, Index, Key. Change: plus a new Area
/// (moved or resized), Color or note Text. Replace: Delete, then Add (a text box typed again).</summary>
public sealed record PdfMarkEdit(PdfMarkOp Op, PdfMarkKind Kind, int Page)
{
    public int Index { get; init; } = -1;
    public string Key { get; init; } = "";
    public uint Color { get; init; }
    public string? Text { get; init; }
    public Rect Area { get; init; } = Rect.Empty;
    public Point At { get; init; }               // Note, Text: the top left as seen; Picture, Signature: the middle
    public int Turn { get; init; }
    public double Width { get; init; }           // Picture, Signature, text as a picture: size as seen, in points
    public double Height { get; init; }
    public double Size { get; init; }            // text: font size in points
    public Point[] Points { get; init; } = Array.Empty<Point>();   // Pen: the stroke; Arrow, Box, Circle: two corners
    public int From { get; init; }               // text markup: from (Page, From) to (ToPage, To)
    public int ToPage { get; init; }
    public int To { get; init; }
    public byte[]? Image { get; init; }          // ImageW 0: a JPEG file; else BGRA rows
    public int ImageW { get; init; }
    public int ImageH { get; init; }
}

/// <summary>
/// Markup as plain logic, no PDFium and no controls, so the self-test can check it: how it crosses the helper's pipe, the
/// page-to-file matrix, the drawing instructions of each kind, ink smoothing, moving and resizing, and what a click hits.
/// </summary>
public static class PdfAnnots
{
    public const int MaxMarks = 3_000, MaxStroke = 20_000, MaxText = 20_000, MaxImage = 40 << 20;
    public const double LineWidth = 2, NoteSide = 18, LineSpacing = 1.2;
    /// <summary>Appearances are drawn this far off the page, so that resizing one later scales it (PDFium replaces the box
    /// of a drawing when the new place surrounds it, which would leave it its old size).</summary>
    public const float Away = 40_000;

    // ------------------------------------------------------------------ places

    /// <summary>The unit directions of "right" and "down" as seen, in the page's points, for a view turned
    /// <paramref name="turn"/> quarter turns (see PdfLayout.Turned).</summary>
    public static (Vector Right, Vector Down) Axes(int turn) => (turn & 3) switch
    {
        1 => (new(0, -1), new(1, 0)),
        2 => (new(-1, 0), new(0, -1)),
        3 => (new(0, 1), new(-1, 0)),
        _ => (new(1, 0), new(0, 1)),
    };

    /// <summary>The page area of something <paramref name="w"/> × <paramref name="h"/> as seen, from its top left as seen.</summary>
    public static Rect Box(Point origin, double w, double h, int turn)
    {
        var (right, down) = Axes(turn);
        return new Rect(origin, origin + right * w + down * h);
    }

    /// <summary>The corner of an area that's its top left as seen.</summary>
    public static Point Origin(Rect area, int turn) => (turn & 3) switch
    {
        1 => area.BottomLeft,
        2 => area.BottomRight,
        3 => area.TopRight,
        _ => area.TopLeft,
    };

    /// <summary>The area's size as seen.</summary>
    public static Size Seen(Rect area, int turn) => turn % 2 == 0 ? new(area.Width, area.Height) : new(area.Height, area.Width);

    /// <summary>A PDF matrix taking page points (from the top left, down) to the file's own units, given where the page's
    /// top left, top right and bottom left corners are in them.</summary>
    public static double[] ToFile(double width, double height, Point topLeft, Point topRight, Point bottomLeft) => new[]
    {
        (topRight.X - topLeft.X) / width, (topRight.Y - topLeft.Y) / width,
        (bottomLeft.X - topLeft.X) / height, (bottomLeft.Y - topLeft.Y) / height, topLeft.X, topLeft.Y,
    };

    public static Point Map(double[] m, Point p) => new(m[0] * p.X + m[2] * p.Y + m[4], m[1] * p.X + m[3] * p.Y + m[5]);

    public static Rect Map(double[] m, Rect r) => new(Map(m, r.TopLeft), Map(m, r.BottomRight));

    /// <summary>A point of <paramref name="from"/> as the same spot of <paramref name="to"/>.</summary>
    public static Point Remap(Point p, Rect from, Rect to) => new(
        to.X + (from.Width > 0 ? (p.X - from.X) / from.Width * to.Width : 0),
        to.Y + (from.Height > 0 ? (p.Y - from.Y) / from.Height * to.Height : 0));

    // ------------------------------------------------------------------ strokes

    /// <summary>Drops points on top of each other, then takes the mouse's jitter out. The ends stay.</summary>
    public static Point[] Smooth(IReadOnlyList<Point> points, double apart = 0.8)
    {
        var kept = new List<Point>();
        foreach (var p in points)
            if (kept.Count == 0 || (p - kept[^1]).Length >= apart) kept.Add(p);
        if (points.Count > 0 && kept[^1] != points[^1]) { if (kept.Count > 1) kept[^1] = points[^1]; else kept.Add(points[^1]); }
        if (kept.Count > MaxStroke) kept = kept.Where((_, i) => i % (kept.Count / MaxStroke + 1) == 0 || i == kept.Count - 1).ToList();
        var smooth = kept.ToArray();
        for (int i = 1; i < kept.Count - 1; i++)
            smooth[i] = new((kept[i - 1].X + 2 * kept[i].X + kept[i + 1].X) / 4, (kept[i - 1].Y + 2 * kept[i].Y + kept[i + 1].Y) / 4);
        return smooth;
    }

    /// <summary>An arrow as two strokes: the shaft, and the head at its end.</summary>
    public static Point[][] Arrow(Point from, Point to)
    {
        var back = from - to;
        double length = back.Length;
        if (length < 0.001) return new[] { new[] { from, to } };
        back *= Math.Min(12, length / 2) / length;
        var side = new Vector(-back.Y, back.X) * 0.55;
        return new[] { new[] { from, to }, new[] { to + back + side, to, to + back - side } };
    }

    public static Rect Bounds(IEnumerable<Point> points, double pad)
    {
        var r = Rect.Empty;
        foreach (var p in points) r.Union(p);
        if (!r.IsEmpty) r.Inflate(pad, pad);
        return r;
    }

    // ------------------------------------------------------------------ drawing instructions

    private static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    private static string F(Point p) => F(p.X) + " " + F(p.Y);

    /// <summary>The appearance of a drawn kind, in page points, mapped by <paramref name="m"/> into the drawing's box.
    /// Empty for kinds drawn otherwise (highlight by PDFium, text and pictures as objects).</summary>
    public static string Content(PdfMarkKind kind, Rect area, Rect[] quads, Point[][] strokes, uint color, int turn, double[] m)
    {
        var s = new StringBuilder("q ");
        s.Append(string.Join(' ', m.Select((v, i) => F(i < 4 ? v : v - Away)))).Append(" cm ");
        string rgb = $"{F((color >> 16 & 255) / 255.0)} {F((color >> 8 & 255) / 255.0)} {F((color & 255) / 255.0)}";
        s.Append(rgb).Append(" RG ").Append(F(LineWidth)).Append(" w 1 J 1 j ");
        switch (kind)
        {
            case PdfMarkKind.Underline or PdfMarkKind.Strikeout or PdfMarkKind.Squiggly:
                foreach (var q in quads)
                {
                    double y = q.Top + q.Height * (kind == PdfMarkKind.Strikeout ? 0.55 : 0.92);
                    s.Append(F(Math.Clamp(q.Height / 14, 0.5, 4))).Append(" w ").Append(F(new Point(q.Left, y))).Append(" m ").Append(F(new Point(q.Right, y))).Append(" l S ");
                }
                break;
            case PdfMarkKind.Pen:
                foreach (var p in strokes)
                {
                    if (p.Length == 0) continue;
                    s.Append(F(p[0])).Append(" m ");
                    if (p.Length == 1) s.Append(F(p[0] + new Vector(0.01, 0))).Append(" l ");
                    for (int i = 0; i + 1 < p.Length; i++)
                    {
                        Point a = p[Math.Max(0, i - 1)], b = p[i], c = p[i + 1], d = p[Math.Min(p.Length - 1, i + 2)];
                        s.Append(F(b + (c - a) / 6)).Append(' ').Append(F(c - (d - b) / 6)).Append(' ').Append(F(c)).Append(" c ");
                    }
                    s.Append("S ");
                }
                break;
            case PdfMarkKind.Arrow:
                foreach (var p in strokes)
                    for (int i = 0; i < p.Length; i++) s.Append(F(p[i])).Append(i == 0 ? " m " : i == p.Length - 1 ? " l S " : " l ");
                break;
            case PdfMarkKind.Box:
            {
                var r = Inside(area);
                s.Append(F(r.TopLeft)).Append(' ').Append(F(r.Width)).Append(' ').Append(F(r.Height)).Append(" re S ");
                break;
            }
            case PdfMarkKind.Circle:
            {
                var r = Inside(area);
                double x = r.X + r.Width / 2, y = r.Y + r.Height / 2, rx = r.Width / 2, ry = r.Height / 2, kx = rx * 0.5523, ky = ry * 0.5523;
                s.Append($"{F(x + rx)} {F(y)} m {F(x + rx)} {F(y + ky)} {F(x + kx)} {F(y + ry)} {F(x)} {F(y + ry)} c ")
                 .Append($"{F(x - kx)} {F(y + ry)} {F(x - rx)} {F(y + ky)} {F(x - rx)} {F(y)} c {F(x - rx)} {F(y - ky)} {F(x - kx)} {F(y - ry)} {F(x)} {F(y - ry)} c ")
                 .Append($"{F(x + kx)} {F(y - ry)} {F(x + rx)} {F(y - ky)} {F(x + rx)} {F(y)} c h S ");
                break;
            }
            case PdfMarkKind.Note:
            {
                var (right, down) = Axes(turn);
                var o = Origin(area, turn);
                var side = Seen(area, turn);
                Point At(double u, double v) => o + right * (u * side.Width) + down * (v * side.Height);
                s.Append(rgb).Append(" rg 0.2 0.2 0.2 RG 0.8 w ")
                 .Append($"{F(At(0.05, 0.05))} m {F(At(0.95, 0.05))} l {F(At(0.95, 0.7))} l {F(At(0.5, 0.7))} l {F(At(0.25, 0.95))} l {F(At(0.28, 0.7))} l {F(At(0.05, 0.7))} l h B ");
                foreach (double v in new[] { 0.23, 0.38, 0.53 }) s.Append($"{F(At(0.2, v))} m {F(At(0.8, v))} l S ");
                break;
            }
            default: return "";
        }
        return s.Append('Q').ToString();
    }

    private static Rect Inside(Rect r)
    {
        var inner = new Rect(r.X, r.Y, r.Width, r.Height);
        inner.Inflate(-Math.Min(LineWidth / 2, r.Width / 2), -Math.Min(LineWidth / 2, r.Height / 2));
        return inner;
    }

    // ------------------------------------------------------------------ clicking

    private static double Distance(Point p, Point a, Point b)
    {
        var ab = b - a;
        double t = ab.LengthSquared > 0 ? Math.Clamp(Vector.Multiply(p - a, ab) / ab.LengthSquared, 0, 1) : 0;
        return (p - (a + ab * t)).Length;
    }

    private static bool Near(Rect r, Point p, double tolerance)
    {
        var wide = r; wide.Inflate(tolerance, tolerance);
        return wide.Contains(p);
    }

    /// <summary>Whether a click at <paramref name="p"/> is on a mark. A box or circle counts inside too, except over text,
    /// which is there to be selected.</summary>
    public static bool Hits(PdfMark m, Point p, double tolerance, bool overText)
    {
        switch (m.Kind)
        {
            case PdfMarkKind.Highlight or PdfMarkKind.Underline or PdfMarkKind.Strikeout or PdfMarkKind.Squiggly:
                return m.Quads.Any(q => q.Contains(p));
            case PdfMarkKind.Pen or PdfMarkKind.Arrow:
                return m.Strokes.Any(s => s.Length == 1 ? (p - s[0]).Length <= tolerance + LineWidth
                    : Enumerable.Range(0, s.Length - 1).Any(i => Distance(p, s[i], s[i + 1]) <= tolerance + LineWidth / 2));
            case PdfMarkKind.Box:
                var inner = m.Area; inner.Inflate(-Math.Min(tolerance, m.Area.Width / 2), -Math.Min(tolerance, m.Area.Height / 2));
                return Near(m.Area, p, tolerance) && (!overText || !inner.Contains(p));
            case PdfMarkKind.Circle:
                double rx = m.Area.Width / 2, ry = m.Area.Height / 2;
                if (rx <= 0 || ry <= 0) return Near(m.Area, p, tolerance);
                double d = Math.Sqrt(Math.Pow((p.X - m.Area.X - rx) / rx, 2) + Math.Pow((p.Y - m.Area.Y - ry) / ry, 2));
                double slack = tolerance / Math.Min(rx, ry);
                return d <= 1 + slack && (!overText || d >= 1 - slack);
            case PdfMarkKind.Other: return false;
            default: return m.Area.Contains(p);
        }
    }

    /// <summary>The mark a click takes: the topmost; a highlight or underline only when nothing else is there.</summary>
    public static PdfMark? Hit(IReadOnlyList<PdfMark> marks, Point p, double tolerance, bool overText)
        => marks.LastOrDefault(m => m.Editable && m.Movable && Hits(m, p, tolerance, overText))
           ?? marks.LastOrDefault(m => m.Editable && !m.Movable && Hits(m, p, tolerance, overText));

    // ------------------------------------------------------------------ a signature from a picture

    /// <summary>A photographed or scanned signature's white paper becomes clear (soft at the edges of the ink), so it
    /// doesn't blot out the line it's put on. Pixels are BGRA.</summary>
    public static void ClearPaper(byte[] bgra)
    {
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            int light = (bgra[i] * 11 + bgra[i + 1] * 59 + bgra[i + 2] * 30) / 100;
            if (light >= 170) bgra[i + 3] = (byte)(bgra[i + 3] * Math.Max(0, 215 - light) / 45);
        }
    }

    /// <summary>The part of a BGRA picture that shows anything; empty when nothing does.</summary>
    public static Int32Rect Inked(byte[] bgra, int width, int height)
    {
        int left = width, top = height, right = -1, bottom = -1;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                if (bgra[(y * width + x) * 4 + 3] > 8) { left = Math.Min(left, x); right = Math.Max(right, x); top = Math.Min(top, y); bottom = Math.Max(bottom, y); }
        return right < 0 ? Int32Rect.Empty : new Int32Rect(left, top, right - left + 1, bottom - top + 1);
    }

    // ------------------------------------------------------------------ text

    private const string WinAnsiExtras = "€‚ƒ„…†‡ˆ‰Š‹ŒŽ‘’“”•–—˜™š›œžŸ";

    /// <summary>Whether the PDF's built-in Helvetica has every letter; other text is added as a picture of itself, drawn by
    /// Windows (any script, right to left too), so it can't come out as boxes and no font file goes into the PDF.</summary>
    public static bool Plain(string text) => text.All(c => c is >= ' ' and <= '~' or >= '\u00A0' and <= '\u00FF' or '\n' or '\r' || WinAnsiExtras.Contains(c));

    // ------------------------------------------------------------------ the pipe

    private static void Write(BinaryWriter o, Point p) { o.Write(p.X); o.Write(p.Y); }
    private static Point ReadPoint(BinaryReader i) => new(i.ReadDouble(), i.ReadDouble());
    private static void Write(BinaryWriter o, Rect r)
    {
        o.Write(r.IsEmpty);
        if (!r.IsEmpty) { Write(o, r.TopLeft); Write(o, r.BottomRight); }
    }
    private static Rect ReadRect(BinaryReader i) => i.ReadBoolean() ? Rect.Empty : new Rect(ReadPoint(i), ReadPoint(i));

    private static int Count(BinaryReader i, int max)
    {
        int n = i.ReadInt32();
        return n < 0 || n > max ? throw new InvalidDataException("bad markup count") : n;
    }

    public static void Write(BinaryWriter o, IReadOnlyList<PdfMark> marks)
    {
        o.Write(marks.Count);
        foreach (var m in marks)
        {
            o.Write(m.Page); o.Write(m.Index); o.Write((byte)m.Kind); o.Write(m.Editable); Write(o, m.Area);
            o.Write(m.Quads.Length); foreach (var q in m.Quads) Write(o, q);
            o.Write(m.Strokes.Length);
            foreach (var s in m.Strokes) { o.Write(s.Length); foreach (var p in s) Write(o, p); }
            o.Write(m.Color); o.Write(m.Text); o.Write(m.Turn); o.Write(m.Key);
        }
    }

    public static PdfMark[] ReadMarks(BinaryReader i)
    {
        var marks = new PdfMark[Count(i, MaxMarks)];
        for (int n = 0; n < marks.Length; n++)
        {
            int page = i.ReadInt32(), index = i.ReadInt32();
            var kind = (PdfMarkKind)i.ReadByte();
            bool editable = i.ReadBoolean();
            var area = ReadRect(i);
            var quads = new Rect[Count(i, MaxStroke)];
            for (int k = 0; k < quads.Length; k++) quads[k] = ReadRect(i);
            var strokes = new Point[Count(i, 1_000)][];
            for (int k = 0; k < strokes.Length; k++)
            {
                strokes[k] = new Point[Count(i, MaxStroke)];
                for (int j = 0; j < strokes[k].Length; j++) strokes[k][j] = ReadPoint(i);
            }
            marks[n] = new(page, index, kind, editable, area, quads, strokes, i.ReadUInt32(), i.ReadString(), i.ReadInt32(), i.ReadString());
        }
        return marks;
    }

    public static void Write(BinaryWriter o, PdfMarkEdit e)
    {
        o.Write((byte)e.Op); o.Write((byte)e.Kind); o.Write(e.Page); o.Write(e.Index); o.Write(e.Key); o.Write(e.Color);
        o.Write(e.Text != null); o.Write(e.Text ?? "");
        Write(o, e.Area); Write(o, e.At); o.Write(e.Turn); o.Write(e.Width); o.Write(e.Height); o.Write(e.Size);
        o.Write(e.Points.Length); foreach (var p in e.Points) Write(o, p);
        o.Write(e.From); o.Write(e.ToPage); o.Write(e.To);
        o.Write(e.Image?.Length ?? 0); if (e.Image != null) o.Write(e.Image);
        o.Write(e.ImageW); o.Write(e.ImageH);
    }

    public static PdfMarkEdit ReadEdit(BinaryReader i)
    {
        var op = (PdfMarkOp)i.ReadByte(); var kind = (PdfMarkKind)i.ReadByte();
        int page = i.ReadInt32(), index = i.ReadInt32(); string key = i.ReadString(); uint color = i.ReadUInt32();
        bool hasText = i.ReadBoolean(); string text = i.ReadString();
        var area = ReadRect(i); var at = ReadPoint(i); int turn = i.ReadInt32();
        double width = i.ReadDouble(), height = i.ReadDouble(), size = i.ReadDouble();
        var points = new Point[Count(i, MaxStroke + 1)];
        for (int k = 0; k < points.Length; k++) points[k] = ReadPoint(i);
        int from = i.ReadInt32(), toPage = i.ReadInt32(), to = i.ReadInt32(), length = Count(i, MaxImage);
        byte[]? image = length > 0 ? i.ReadBytes(length) : null;
        return new(op, kind, page)
        {
            Index = index, Key = key, Color = color, Text = hasText ? text : null, Area = area, At = at, Turn = turn, Width = width, Height = height,
            Size = size, Points = points, From = from, ToPage = toPage, To = to, Image = image, ImageW = i.ReadInt32(), ImageH = i.ReadInt32(),
        };
    }

    // ------------------------------------------------------------------ the save check

    /// <summary>The pages whose markup a written copy is checked for: those an expected fingerprint names.</summary>
    public static int[] Marked(string expected)
    {
        int at = expected.IndexOf(" marks=", StringComparison.Ordinal);
        if (at < 0) return Array.Empty<int>();
        string list = expected[(at + 7)..].Split(':')[0];
        return list.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
    }

    // ------------------------------------------------------------------ slimming PDFium's update

    /// <summary>
    /// PDFium's incremental save writes every object it has loaded, so a scanned file would grow by all its pictures at
    /// each save. Streams in the update (after <paramref name="from"/>) that are byte for byte what the file already has
    /// under the same number are left out and the update's index rewritten; the earlier copy then stays in force. Anything
    /// not exactly as PDFium writes it: the bytes come back untouched.
    /// </summary>
    public static byte[] Slim(byte[] pdf, int from, int atLeast = 2048)
    {
        try { return Slimmed(pdf, from, atLeast) ?? pdf; }
        catch (Exception e) when (e is FormatException or OverflowException or ArgumentException or IndexOutOfRangeException) { return pdf; }
    }

    private sealed class Entry { public int Number, Generation; public long Value; public int Type; public bool Dropped; }

    private static byte[]? Slimmed(byte[] pdf, int from, int atLeast)
    {
        var all = pdf.AsSpan();
        int tail = all.LastIndexOf("startxref"u8);
        if (tail < 0 || from <= 0 || from >= tail) return null;
        static int Int(ReadOnlySpan<byte> b) => int.Parse(Encoding.ASCII.GetString(b).Trim(), CultureInfo.InvariantCulture);
        int digits = tail + 9;
        while (digits < pdf.Length && pdf[digits] is 10 or 13 or 32) digits++;
        int end = digits;
        while (end < pdf.Length && pdf[end] is >= (byte)'0' and <= (byte)'9') end++;
        int xref = Int(all[digits..end]);
        if (xref < from || xref >= tail) return null;
        bool table = all[xref..].StartsWith("xref"u8);
        var entries = new List<Entry>();
        string dictionary;
        int[] widths = Array.Empty<int>();
        if (table)
        {
            int trailer = all[xref..tail].IndexOf("trailer"u8);
            if (trailer < 0) return null;
            var words = Encoding.ASCII.GetString(all.Slice(xref + 4, trailer - 4)).Split(new[] { ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int w = 0; w + 1 < words.Length;)
            {
                int first = int.Parse(words[w], CultureInfo.InvariantCulture), count = int.Parse(words[w + 1], CultureInfo.InvariantCulture);
                w += 2;
                for (int i = 0; i < count; i++, w += 3)
                    entries.Add(new() { Number = first + i, Value = long.Parse(words[w], CultureInfo.InvariantCulture), Generation = int.Parse(words[w + 1], CultureInfo.InvariantCulture), Type = words[w + 2] == "n" ? 1 : 0 });
            }
            dictionary = Encoding.Latin1.GetString(all[(xref + trailer)..tail]);
        }
        else
        {
            int stream = all[xref..tail].IndexOf("stream"u8);
            if (stream < 0) return null;
            dictionary = Encoding.Latin1.GetString(all.Slice(xref, stream));
            if (dictionary.Contains("/Filter", StringComparison.Ordinal)) return null;
            widths = Numbers(dictionary, "/W");
            var index = Numbers(dictionary, "/Index");
            if (widths.Length != 3 || index.Length == 0 || index.Length % 2 != 0) return null;
            int at = xref + stream + 6;
            if (pdf[at] == 13) at++;
            if (pdf[at] == 10) at++;
            long Field(int width) { long v = 0; for (int i = 0; i < width; i++) v = v << 8 | pdf[at++]; return v; }
            for (int k = 0; k < index.Length; k += 2)
                for (int i = 0; i < index[k + 1]; i++)
                {
                    int type = widths[0] == 0 ? 1 : (int)Field(widths[0]);
                    long value = Field(widths[1]);
                    entries.Add(new() { Number = index[k] + i, Type = type, Value = value, Generation = (int)Field(widths[2]) });
                }
        }
        // the objects the update holds, in file order: each runs to the next one (or to the index)
        var objects = entries.Where(e => e.Type == 1 && e.Value >= from && e.Value <= xref).OrderBy(e => e.Value).ToList();
        if (objects.Count == 0) return null;
        int Stop(int i) => i + 1 < objects.Count ? (int)objects[i + 1].Value : table ? xref : pdf.Length;
        var earlier = all[..from];
        var defined = Defined(earlier);   // one pass: a big scan has hundreds of objects to look up
        bool any = false;
        for (int i = 0; i < objects.Count; i++)
        {
            var e = objects[i];
            if (e.Value == xref) continue;
            var body = all[(int)e.Value..Math.Min(Stop(i), xref)];
            int open = body.IndexOf("stream"u8), close = body.LastIndexOf("endstream"u8);
            if (open < 0 || close <= open) continue;
            int start = open + 6;
            if (body[start] == 13) start++;
            if (body[start] == 10) start++;
            var data = body[start..close].TrimEnd("\r\n"u8);
            // a form's box and matrix are in the dictionary, not the data: a moved one must keep its new copy
            if (data.Length < atLeast || body[..open].IndexOf("/BBox"u8) >= 0) continue;
            if (!defined.TryGetValue((e.Number, e.Generation), out int was)) continue;
            var then = earlier[was..];
            int found = then[..(int)Math.Min(then.Length, data.Length + 8192L)].IndexOf(data);
            if (found < 0 || found > 4096 || then[..found].IndexOf("endobj"u8) >= 0) continue;
            // the whole of it, not the start of a longer stream
            var after = then[(found + data.Length)..];
            if (!after[..Math.Min(after.Length, 32)].TrimStart("\r\n"u8).StartsWith("endstream"u8)) continue;
            e.Dropped = any = true;
        }
        if (!any) return null;
        var result = new MemoryStream(pdf.Length);
        result.Write(all[..(int)objects[0].Value]);
        for (int i = 0; i < objects.Count; i++)
        {
            var e = objects[i];
            if (e.Dropped) continue;
            long was = e.Value;
            e.Value = result.Position;
            if (was != xref) result.Write(all[(int)was..Math.Min(Stop(i), xref)]);
        }
        void Text(string s) => result.Write(Encoding.Latin1.GetBytes(s));
        var kept = entries.Where(e => !e.Dropped).ToList();
        // runs of consecutive numbers
        var runs = new List<(int First, List<Entry> Items)>();
        foreach (var e in kept)
        {
            if (runs.Count > 0 && runs[^1].First + runs[^1].Items.Count == e.Number) runs[^1].Items.Add(e);
            else runs.Add((e.Number, new List<Entry> { e }));
        }
        long index2 = result.Position;
        if (table)
        {
            Text("xref\r\n");
            foreach (var (first, items) in runs)
            {
                Text($"{first} {items.Count}\r\n");
                foreach (var e in items) Text($"{e.Value:D10} {e.Generation:D5} {(e.Type == 1 ? 'n' : 'f')}\r\n");
            }
            Text(dictionary);
        }
        else
        {
            // the index is an object of its own, at index2; PDFium leaves it out of its own list
            var data = new MemoryStream();
            void Field(long v, int width) { for (int i = width - 1; i >= 0; i--) data.WriteByte((byte)(v >> (8 * i))); }
            foreach (var e in kept) { Field(e.Type, widths[0]); Field(e.Value, widths[1]); Field(e.Generation, widths[2]); }
            string head = System.Text.RegularExpressions.Regex.Replace(dictionary, @"/Index\s*\[[^\]]*\]", "/Index[" + string.Join(' ', runs.Select(r => $"{r.First} {r.Items.Count}")) + "]");
            head = System.Text.RegularExpressions.Regex.Replace(head, @"/Length\s+\d+", "/Length " + data.Length);
            Text(head + "stream\r\n");
            data.WriteTo(result);
            Text("\r\nendstream\r\nendobj\r\n");
        }
        Text($"startxref\r\n{index2}\r\n%%EOF\r\n");
        return result.ToArray();
    }

    /// <summary>Where each "n g obj" of the file begins; the last one of a number wins, as in an updated file.</summary>
    private static Dictionary<(int, int), int> Defined(ReadOnlySpan<byte> pdf)
    {
        var found = new Dictionary<(int, int), int>();
        static bool Digit(byte b) => b is >= (byte)'0' and <= (byte)'9';
        static int Back(ReadOnlySpan<byte> pdf, ref int at)
        {
            int value = 0, scale = 1;
            while (at >= 0 && Digit(pdf[at]) && scale <= 100_000_000) { value += (pdf[at--] - '0') * scale; scale *= 10; }
            return scale == 1 ? -1 : value;
        }
        for (int from = 0; ;)
        {
            int hit = pdf[from..].IndexOf(" obj"u8);
            if (hit < 0) return found;
            int at = from + hit - 1;
            from += hit + 4;
            int generation = Back(pdf, ref at);
            if (generation < 0 || at < 0 || pdf[at--] != ' ') continue;
            int number = Back(pdf, ref at);
            if (number >= 0 && (at < 0 || pdf[at] is 10 or 13 or 32)) found[(number, generation)] = at + 1;
        }
    }

    private static int[] Numbers(string dictionary, string key)
    {
        var m = System.Text.RegularExpressions.Regex.Match(dictionary, System.Text.RegularExpressions.Regex.Escape(key) + @"\s*\[([^\]]*)\]");
        return m.Success ? m.Groups[1].Value.Split(new[] { ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(v => int.Parse(v, CultureInfo.InvariantCulture)).ToArray() : Array.Empty<int>();
    }
}
