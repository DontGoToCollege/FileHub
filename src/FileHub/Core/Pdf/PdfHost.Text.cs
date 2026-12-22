using System.IO;
using System.Text;
using System.Windows;

namespace FileHub.Core.Pdf;

/// <summary>The PDF helper's answers about what's in the file: a page's text and links, search hits, the outline and the
/// document's details. Pages parsed only for these aren't kept, so a search through the whole file doesn't push the pages
/// in view out of the cache.</summary>
internal static unsafe partial class PdfHost
{
    private const int Unit = 1 << 20;   // FPDF_PageToDevice answers in whole numbers: a fine grid, then scaled to points

    /// <summary>Runs <paramref name="use"/> on a page, using the parsed one if it's kept, else closing it again.</summary>
    private static bool OnPage(int index, Action<IntPtr> use)
    {
        int at = Pages.FindIndex(p => p.index == index);
        if (at >= 0) { use(Pages[at].page); return true; }
        IntPtr page = PdfNative.LoadPage(_doc, index);
        if (page == IntPtr.Zero) return false;
        try { use(page); }
        finally { PdfNative.ClosePage(page); }
        return true;
    }

    /// <summary>A rectangle in the page's own units as points of the page as shown (the file's turn and crop applied).</summary>
    private static Rect Shown(IntPtr page, PdfNative.SizeF size, double left, double top, double right, double bottom)
    {
        int x0, y0, x1, y1;
        PdfNative.PageToDevice(page, 0, 0, Unit, Unit, 0, left, top, &x0, &y0);
        PdfNative.PageToDevice(page, 0, 0, Unit, Unit, 0, right, bottom, &x1, &y1);
        double sx = size.Width / Unit, sy = size.Height / Unit;
        return new(new Point(x0 * sx, y0 * sy), new Point(x1 * sx, y1 * sy));
    }

    private static PdfNative.SizeF SizeOf(int index)
    {
        PdfNative.SizeF s;
        if (PdfNative.GetPageSizeByIndex(_doc, index, &s) == 0 || !(s.Width >= 1 && s.Height >= 1)) s = new() { Width = 612, Height = 792 };
        s.Width = Math.Min(s.Width, 14400); s.Height = Math.Min(s.Height, 14400);
        return s;
    }

    private static int[] Codes(IntPtr text)
    {
        var codes = new int[Math.Clamp(PdfNative.TextCountChars(text), 0, PdfText.MaxChars)];
        for (int i = 0; i < codes.Length; i++) codes[i] = (int)PdfNative.TextGetUnicode(text, i);
        return codes;
    }

    private static Rect CharBox(IntPtr page, IntPtr text, PdfNative.SizeF size, int i)
    {
        PdfNative.RectF r;
        if (PdfNative.TextGetLooseCharBox(text, i, &r) == 0 || r.Right - r.Left <= 0 || r.Top - r.Bottom == 0) return new(0, 0, 0, 0);
        return Shown(page, size, r.Left, r.Top, r.Right, r.Bottom);
    }

    private static void Text(int index, bool boxes, BinaryWriter output)
    {
        var answer = new MemoryStream();
        var w = new BinaryWriter(answer, Encoding.UTF8);
        bool ok = OnPage(index, page =>
        {
            var size = SizeOf(index);
            IntPtr text = PdfNative.TextLoadPage(page);
            try
            {
                var codes = text == IntPtr.Zero ? Array.Empty<int>() : Codes(text);
                w.Write(codes.Length);
                for (int i = 0; i < codes.Length; i++)
                {
                    w.Write(codes[i]);
                    if (boxes) PdfText.Write(w, CharBox(page, text, size, i));
                }
                if (!boxes) return;
                var links = Links(index, page, text, size);
                w.Write(links.Count);
                foreach (var l in links)
                {
                    PdfText.Write(w, l.Area); w.Write(l.Page); w.Write(l.Down); w.Write(l.Uri ?? "");
                }
                PdfAnnots.Write(w, Marks(index, page, size));
            }
            finally { if (text != IntPtr.Zero) PdfNative.TextClosePage(text); }
        });
        Send(output, ok, w, answer);
    }

    private static void Send(BinaryWriter output, bool ok, BinaryWriter w, MemoryStream answer)
    {
        if (!ok) { output.Write(Failed); return; }
        w.Flush();
        output.Write(Ok);
        output.Write(answer.GetBuffer(), 0, (int)answer.Length);
    }

    /// <summary>The page's link annotations, then web addresses written out in its text.</summary>
    private static List<PdfLink> Links(int index, IntPtr page, IntPtr text, PdfNative.SizeF size)
    {
        var links = new List<PdfLink>();
        int at = 0;
        IntPtr link;
        while (links.Count < PdfText.MaxLinks && PdfNative.LinkEnumerate(page, &at, &link) != 0)
        {
            PdfNative.RectF r;
            if (PdfNative.LinkGetAnnotRect(link, &r) == 0) continue;
            var (to, down, uri) = Target(PdfNative.LinkGetDest(_doc, link), PdfNative.LinkGetAction(link));
            if (to >= 0 || uri != null) links.Add(new(Shown(page, size, r.Left, r.Top, r.Right, r.Bottom), to, down, uri));
        }
        IntPtr web = text == IntPtr.Zero ? IntPtr.Zero : PdfNative.WebLinksLoad(text);
        if (web == IntPtr.Zero) return links;
        try
        {
            int count = PdfNative.WebLinksCount(web), annotations = links.Count;
            var buffer = new char[PdfText.MaxUri + 1];
            for (int i = 0; i < count && links.Count < PdfText.MaxLinks; i++)
            {
                int length;
                fixed (char* b = buffer) length = PdfNative.WebLinksUrl(web, i, b, buffer.Length);
                if (length <= 1 || length > buffer.Length) continue;
                string url = new(buffer, 0, length - 1);
                for (int k = 0, rects = Math.Min(PdfNative.WebLinksCountRects(web, i), 8); k < rects && links.Count < PdfText.MaxLinks; k++)
                {
                    double left, top, right, bottom;
                    if (PdfNative.WebLinksRect(web, i, k, &left, &top, &right, &bottom) == 0) continue;
                    var area = Shown(page, size, left, top, right, bottom);
                    var middle = new Point(area.X + area.Width / 2, area.Y + area.Height / 2);
                    if (links.Take(annotations).Any(l => l.Area.Contains(middle))) continue;   // the file's own link wins
                    links.Add(new(area, -1, 0, url));
                }
            }
        }
        finally { PdfNative.WebLinksClose(web); }
        return links;
    }

    /// <summary>Where a link or outline entry goes: a page here (and how far down it) or a web address. Anything else
    /// (running a program, opening another file) is nothing.</summary>
    private static (int Page, float Down, string? Uri) Target(IntPtr dest, IntPtr action)
    {
        if (dest == IntPtr.Zero && action != IntPtr.Zero)
        {
            uint type = PdfNative.ActionGetType(action);
            if (type == PdfNative.ActionGoTo) dest = PdfNative.ActionGetDest(_doc, action);
            else if (type == PdfNative.ActionUri)
            {
                uint length = PdfNative.ActionGetUri(_doc, action, null, 0);
                if (length <= 1 || length > PdfText.MaxUri + 1) return (-1, 0, null);
                var bytes = new byte[length];
                fixed (byte* b = bytes) PdfNative.ActionGetUri(_doc, action, b, length);
                return (-1, 0, Encoding.UTF8.GetString(bytes, 0, (int)length - 1));
            }
        }
        if (dest == IntPtr.Zero) return (-1, 0, null);
        int page = PdfNative.DestGetPageIndex(_doc, dest);
        if (page < 0) return (-1, 0, null);
        int hasX, hasY, hasZoom;
        float x, y, zoom, down = 0;
        // shortcut: the height is taken as unturned and uncropped, which lands near the spot on the right page otherwise;
        // use FPDF_PageToDevice on the target page if links into turned pages ever miss badly
        if (PdfNative.DestGetLocation(dest, &hasX, &hasY, &hasZoom, &x, &y, &zoom) != 0 && hasY != 0)
        {
            float at = 1 - y / SizeOf(page).Height;
            if (at is > 0 and < 1) down = at;
        }
        return (page, down, null);
    }

    private static void Find(int index, string query, BinaryWriter output)
    {
        var answer = new MemoryStream();
        var w = new BinaryWriter(answer, Encoding.UTF8);
        bool ok = OnPage(index, page =>
        {
            IntPtr text = PdfNative.TextLoadPage(page);
            try
            {
                var found = text == IntPtr.Zero ? new List<(int, int)>() : PdfText.Find(Codes(text), query);
                var size = SizeOf(index);
                w.Write(found.Count);
                foreach (var (start, count) in found)
                {
                    var boxes = new Rect[count];
                    for (int i = 0; i < count; i++) boxes[i] = CharBox(page, text, size, start + i);
                    var areas = PdfText.Areas(boxes, 0, count);
                    int n = Math.Min(areas.Count, PdfText.MaxAreas);
                    w.Write(start); w.Write(count); w.Write(n);
                    for (int i = 0; i < n; i++) PdfText.Write(w, areas[i]);
                }
            }
            finally { if (text != IntPtr.Zero) PdfNative.TextClosePage(text); }
        });
        Send(output, ok, w, answer);
    }

    /// <summary>A UTF-16 string PDFium hands out through a buffer, cut to <paramref name="max"/> characters.</summary>
    private static string Wide(Func<IntPtr, uint, uint> get, int max)
    {
        uint bytes = get(IntPtr.Zero, 0);
        if (bytes <= 2 || bytes > 1 << 20) return "";
        var buffer = new byte[bytes];
        fixed (byte* b = buffer) get((IntPtr)b, bytes);
        string s = Encoding.Unicode.GetString(buffer, 0, (int)bytes - 2);
        if (s.Length > max) s = s[..max] + "…";
        return string.Concat(s.Select(c => char.IsControl(c) ? ' ' : c)).Trim();
    }

    private static void Outline(BinaryWriter output)
    {
        var items = new List<PdfOutlineItem>();
        var seen = new HashSet<IntPtr>();   // a damaged or hostile file can loop
        void Walk(IntPtr parent, int depth)
        {
            for (IntPtr mark = PdfNative.BookmarkFirstChild(_doc, parent); mark != IntPtr.Zero; mark = PdfNative.BookmarkNextSibling(_doc, mark))
            {
                if (items.Count >= PdfText.MaxOutline || !seen.Add(mark)) return;
                IntPtr m = mark;
                string title = Wide((b, n) => PdfNative.BookmarkTitle(m, (void*)b, n), PdfText.MaxTitle);
                var (page, down, uri) = Target(PdfNative.BookmarkDest(_doc, mark), PdfNative.BookmarkAction(mark));
                items.Add(new(depth, title, page, down, uri));
                if (depth < PdfText.MaxDepth) Walk(mark, depth + 1);
            }
        }
        Walk(IntPtr.Zero, 0);
        output.Write(Ok);
        output.Write(items.Count);
        foreach (var i in items)
        {
            output.Write(i.Depth); output.Write(i.Title); output.Write(i.Page); output.Write(i.Down); output.Write(i.Uri ?? "");
        }
    }

    private static void Info(BinaryWriter output)
    {
        var info = new List<(string, string)>();
        foreach (string tag in new[] { "Title", "Author", "Subject", "Keywords", "Creator", "Producer", "CreationDate", "ModDate" })
        {
            byte[] name = Encoding.ASCII.GetBytes(tag + "\0");
            string value = Wide((b, n) => { fixed (byte* t = name) return PdfNative.GetMetaText(_doc, t, (void*)b, n); }, PdfText.MaxTitle);
            if (value.Length > 0) info.Add((tag, value));
        }
        int version;
        if (PdfNative.GetFileVersion(_doc, &version) != 0) info.Add(("Version", $"{version / 10}.{version % 10}"));
        info.Add(("Size", _length.ToString()));
        info.Add(("Protected", PdfNative.GetSecurityRevision(_doc) >= 0 ? "Yes" : "No"));
        output.Write(Ok);
        output.Write(info.Count);
        foreach (var (key, value) in info) { output.Write(key); output.Write(value); }
    }
}
