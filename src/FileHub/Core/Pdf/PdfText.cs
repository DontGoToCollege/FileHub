using System.IO;
using System.Text;
using System.Windows;

namespace FileHub.Core.Pdf;

/// <summary>A link on a page: to a page of the same file (Page, and how far down it) or to a web address.</summary>
public sealed record PdfLink(Rect Area, int Page, float Down, string? Uri);

/// <summary>One page's characters in PDFium's reading order, each with its box in points of the page as shown (before the
/// viewer's own turn; empty for spaces and line breaks PDFium adds), and the page's links.</summary>
public sealed record PdfPageText(int[] Codes, Rect[] Boxes, PdfLink[] Links)
{
    public PdfMark[] Marks { get; init; } = Array.Empty<PdfMark>();
}

/// <summary>A search hit: its characters and where they are on the page.</summary>
public sealed record PdfMatch(int Start, int Count, Rect[] Areas);

public sealed record PdfOutlineItem(int Depth, string Title, int Page, float Down, string? Uri);

/// <summary>
/// Plain logic on a PDF page's text (search, copy, selection, links, dates) and how it crosses the helper's pipe. No
/// PDFium and no controls, so the self-test can check it. Everything read from a file is capped: a PDF is hostile input.
/// </summary>
public static class PdfText
{
    public const int MaxChars = 200_000, MaxLinks = 2_000, MaxAreas = 1_000, MaxPageMatches = 2_000, MaxMatches = 10_000;
    public const int MaxOutline = 5_000, MaxDepth = 32, MaxTitle = 500, MaxUri = 2_048, MaxQuery = 200;
    public const int MaxCopy = 10_000_000;

    private static bool IsHyphen(int c) => c is 0x02 or 0xFFFE;   // PDFium's mark for a word broken at a line's end

    private static void Append(StringBuilder s, int c)
    {
        if (c is > 0 and <= 0xFFFF) s.Append((char)c);
        else if (c is > 0xFFFF and <= 0x10FFFF) s.Append(char.ConvertFromUtf32(c));
    }

    /// <summary>The text of characters [from, to).</summary>
    public static string Copy(IReadOnlyList<int> codes, int from, int to)
    {
        var s = new StringBuilder();
        for (int i = Math.Max(0, from); i < Math.Min(to, codes.Count); i++) Append(s, IsHyphen(codes[i]) ? '-' : codes[i]);
        return s.ToString();
    }

    private static bool IsSpace(int c) => c is <= 0xFFFF and > 0 && char.IsWhiteSpace((char)c);

    /// <summary>The text as searched: runs of spaces and line breaks are one space, a word broken at a line's end is whole.
    /// <paramref name="at"/> gets each character's index in the page.</summary>
    private static string Folded(IReadOnlyList<int> codes, List<int>? at)
    {
        var s = new StringBuilder(codes.Count);
        bool space = false, broken = false;
        for (int i = 0; i < codes.Count; i++)
        {
            int c = codes[i];
            if (IsHyphen(c)) { broken = true; continue; }
            if (broken && c is '\r' or '\n') continue;
            broken = false;
            if (IsSpace(c)) { if (space) continue; space = true; c = ' '; }
            else space = false;
            int before = s.Length;
            Append(s, c);
            for (int k = before; k < s.Length; k++) at?.Add(i);
        }
        return s.ToString();
    }

    private static string FoldQuery(string query) => Folded(query.Select(ch => (int)ch).ToList(), null);

    /// <summary>Where <paramref name="query"/> is in the page's text, ignoring case; hits don't overlap.</summary>
    public static List<(int Start, int Count)> Find(IReadOnlyList<int> codes, string query)
    {
        var found = new List<(int, int)>();
        string wanted = FoldQuery(query);
        if (string.IsNullOrWhiteSpace(wanted)) return found;
        var at = new List<int>(codes.Count);
        string text = Folded(codes, at);
        for (int i = text.IndexOf(wanted, StringComparison.OrdinalIgnoreCase); i >= 0 && found.Count < MaxPageMatches;
             i = text.IndexOf(wanted, i + wanted.Length, StringComparison.OrdinalIgnoreCase))
            found.Add((at[i], at[i + wanted.Length - 1] - at[i] + 1));
        return found;
    }

    /// <summary>One rectangle per stretch of a line covering characters [from, to), for highlighting.</summary>
    public static List<Rect> Areas(IReadOnlyList<Rect> boxes, int from, int to)
    {
        var areas = new List<Rect>();
        Rect run = Rect.Empty;
        for (int i = Math.Max(0, from); i < Math.Min(to, boxes.Count); i++)
        {
            var b = boxes[i];
            if (b.IsEmpty || b.Width <= 0 || b.Height <= 0) continue;
            if (!run.IsEmpty && Math.Min(run.Bottom, b.Bottom) - Math.Max(run.Top, b.Top) > Math.Min(run.Height, b.Height) / 2
                && Math.Max(run.Left, b.Left) - Math.Min(run.Right, b.Right) < 2 * b.Height) run.Union(b);
            else
            {
                if (!run.IsEmpty) areas.Add(run);
                run = b;
            }
        }
        if (!run.IsEmpty) areas.Add(run);
        return areas;
    }

    private static bool IsRightToLeft(int c) => c is >= 0x0590 and <= 0x08FF or >= 0xFB1D and <= 0xFDFF or >= 0xFE70 and <= 0xFEFF;

    /// <summary>The place between two characters nearest a point of the page (0 … count); the line counts far more than
    /// the distance along it, so a click beside a line stays on that line, and in its own column.</summary>
    public static int Caret(IReadOnlyList<int> codes, IReadOnlyList<Rect> boxes, Point at)
    {
        int best = -1;
        double score = double.MaxValue;
        for (int i = 0; i < boxes.Count; i++)
        {
            var b = boxes[i];
            if (b.IsEmpty || b.Width <= 0 || b.Height <= 0 || codes[i] is '\r' or '\n') continue;
            double dx = Math.Max(0, Math.Max(b.Left - at.X, at.X - b.Right)), dy = Math.Max(0, Math.Max(b.Top - at.Y, at.Y - b.Bottom));
            double s = dx * dx + 16 * dy * dy;
            if (s < score) { score = s; best = i; if (s == 0) break; }
        }
        if (best < 0) return 0;
        bool after = at.X > boxes[best].X + boxes[best].Width / 2;
        if (IsRightToLeft(codes[best])) after = !after;
        return after ? best + 1 : best;
    }

    private static int Kind(int c) => IsSpace(c) ? 0 : c is <= 0xFFFF && (char.IsLetterOrDigit((char)c) || c is '_' or '\'' or 0x2019) || c > 0xFFFF || IsHyphen(c) ? 1 : 2;

    /// <summary>The word (or run of spaces) around character <paramref name="i"/>; a punctuation mark is on its own.</summary>
    public static (int From, int To) Word(IReadOnlyList<int> codes, int i)
    {
        if (codes.Count == 0) return (0, 0);
        i = Math.Clamp(i, 0, codes.Count - 1);
        int kind = Kind(codes[i]), from = i, to = i + 1;
        if (kind == 2) return (from, to);
        bool Same(int k) => Kind(codes[k]) == kind && codes[k] is not ('\r' or '\n');
        while (from > 0 && Same(from - 1)) from--;
        while (to < codes.Count && Same(to)) to++;
        return (from, to);
    }

    public static (int From, int To) Line(IReadOnlyList<int> codes, int i)
    {
        if (codes.Count == 0) return (0, 0);
        int from = Math.Clamp(i, 0, codes.Count - 1), to = from;
        while (from > 0 && codes[from - 1] is not ('\r' or '\n')) from--;
        while (to < codes.Count && codes[to] is not ('\r' or '\n')) to++;
        return (from, to);
    }

    /// <summary>The address to hand to the browser, or null: only web and mail links open; file, program and script
    /// addresses are ignored.</summary>
    public static Uri? Allowed(string? address)
    {
        if (address == null || address.Length > MaxUri || address.Any(char.IsControl)) return null;
        return Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" ? uri : null;
    }

    /// <summary>A PDF date (D:YYYYMMDDHHmmSS+01'00') for the properties card; anything else as it is.</summary>
    public static string Date(string pdf)
    {
        string s = pdf.StartsWith("D:", StringComparison.Ordinal) ? pdf[2..] : pdf;
        int digits = 0;
        while (digits < s.Length && digits < 14 && char.IsAsciiDigit(s[digits])) digits++;
        if (digits < 8) return pdf;
        string full = s[..digits] + "000000"[..(14 - digits)];
        return DateTime.TryParseExact(full, "yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
            ? d.ToString("g") : pdf;
    }

    // ------------------------------------------------------------------ the pipe (the helper writes, FileHub reads)

    /// <summary>A count from the helper, refused when it's out of range (a helper a PDF has taken over could send anything).</summary>
    public static int Count(BinaryReader r, int max)
    {
        int n = r.ReadInt32();
        return n >= 0 && n <= max ? n : throw new InvalidDataException("the helper sent a bad count");
    }

    public static void Write(BinaryWriter w, Rect r)
    {
        w.Write((float)r.X); w.Write((float)r.Y); w.Write((float)r.Width); w.Write((float)r.Height);
    }

    public static Rect ReadRect(BinaryReader r)
    {
        float x = r.ReadSingle(), y = r.ReadSingle(), width = r.ReadSingle(), height = r.ReadSingle();
        return width >= 0 && height >= 0 && float.IsFinite(x + y + width + height) ? new(x, y, width, height) : new(0, 0, 0, 0);
    }

    public static PdfPageText ReadPage(BinaryReader r, bool boxes)
    {
        var codes = new int[Count(r, MaxChars)];
        var areas = new Rect[boxes ? codes.Length : 0];
        for (int i = 0; i < codes.Length; i++)
        {
            codes[i] = r.ReadInt32();
            if (boxes) areas[i] = ReadRect(r);
        }
        var links = new PdfLink[boxes ? Count(r, MaxLinks) : 0];
        for (int i = 0; i < links.Length; i++)
        {
            var area = ReadRect(r);
            int page = r.ReadInt32();
            float down = r.ReadSingle();
            string uri = r.ReadString();
            links[i] = new(area, page, down, uri.Length == 0 ? null : uri);
        }
        return new(codes, areas, links) { Marks = boxes ? PdfAnnots.ReadMarks(r) : Array.Empty<PdfMark>() };
    }

    public static PdfMatch[] ReadMatches(BinaryReader r)
    {
        var matches = new PdfMatch[Count(r, MaxPageMatches)];
        for (int i = 0; i < matches.Length; i++)
        {
            int start = Count(r, MaxChars), count = Count(r, MaxChars);
            var areas = new Rect[Count(r, MaxAreas)];
            for (int k = 0; k < areas.Length; k++) areas[k] = ReadRect(r);
            matches[i] = new(start, count, areas);
        }
        return matches;
    }

    public static List<PdfOutlineItem> ReadOutline(BinaryReader r)
    {
        var items = new List<PdfOutlineItem>();
        for (int n = Count(r, MaxOutline); n > 0; n--)
        {
            int depth = Count(r, MaxDepth);
            string title = r.ReadString();
            int page = r.ReadInt32();
            float down = r.ReadSingle();
            string uri = r.ReadString();
            items.Add(new(depth, title, page, down, uri.Length == 0 ? null : uri));
        }
        return items;
    }

    public static List<KeyValuePair<string, string>> ReadInfo(BinaryReader r)
    {
        var info = new List<KeyValuePair<string, string>>();
        for (int n = Count(r, 32); n > 0; n--) info.Add(new(r.ReadString(), r.ReadString()));
        return info;
    }
}
