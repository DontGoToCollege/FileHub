using System.Windows;
using FileHub.Core.Pdf;

namespace FileHub.UI.Controls;

/// <summary>Where the PDF viewer's pages are: stacked top to bottom and centred, in the viewer's DIPs. Plain logic (no
/// controls, no disk), so the self-test can check it: page places, zoom, the pages in view and the pictures to ask for.</summary>
public sealed class PdfLayout
{
    public const double Gap = 10;              // around and between pages
    public const double MinZoom = 0.1, MaxZoom = 6;
    public const double PerPoint = 96.0 / 72;  // DIPs a PDF point takes at 100%
    public const int TileSide = 1024, TileOver = PdfHost.MaxSide, BaseSide = 2048;

    private readonly Rect[] _pages;
    public double Zoom { get; }
    public double Width { get; }
    public double Height { get; }
    public int Count => _pages.Length;
    public Rect this[int page] => _pages[page];

    public PdfLayout(IReadOnlyList<(float W, float H)> points, int rotate, double zoom, double viewWidth)
    {
        Zoom = zoom;
        _pages = new Rect[points.Count];
        double widest = 0;
        for (int i = 0; i < points.Count; i++) widest = Math.Max(widest, Size(points[i], rotate, zoom).Width);
        Width = Math.Max(viewWidth, widest + 2 * Gap);
        double y = Gap;
        for (int i = 0; i < points.Count; i++)
        {
            var s = Size(points[i], rotate, zoom);
            _pages[i] = new Rect((Width - s.Width) / 2, y, s.Width, s.Height);
            y += s.Height + Gap;
        }
        Height = y;
    }

    private static Size Size((float W, float H) p, int rotate, double zoom)
        => rotate % 2 == 0 ? new(p.W * PerPoint * zoom, p.H * PerPoint * zoom) : new(p.H * PerPoint * zoom, p.W * PerPoint * zoom);

    public static double Clamp(double zoom) => double.IsFinite(zoom) ? Math.Clamp(zoom, MinZoom, MaxZoom) : 1;

    /// <summary>The zoom at which the widest page fills the view's width.</summary>
    public static double FitWidth(IReadOnlyList<(float W, float H)> points, int rotate, double viewWidth)
    {
        double widest = 0;
        foreach (var p in points) widest = Math.Max(widest, Size(p, rotate, 1).Width);
        return Clamp((viewWidth - 2 * Gap) / widest);
    }

    /// <summary>The zoom at which one page shows whole.</summary>
    public static double FitPage((float W, float H) page, int rotate, double viewWidth, double viewHeight)
    {
        var s = Size(page, rotate, 1);
        return Clamp(Math.Min((viewWidth - 2 * Gap) / s.Width, (viewHeight - 2 * Gap) / s.Height));
    }

    /// <summary>The first page reaching below <paramref name="y"/> (the last page past the end).</summary>
    public int PageAt(double y)
    {
        int lo = 0, hi = _pages.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (_pages[mid].Bottom > y) hi = mid; else lo = mid + 1;
        }
        return lo;
    }

    /// <summary>The pages showing between <paramref name="top"/> and top + height.</summary>
    public (int First, int Last) Visible(double top, double height)
    {
        int first = PageAt(top), last = first;
        while (last + 1 < _pages.Length && _pages[last + 1].Top < top + height) last++;
        return (first, last);
    }

    /// <summary>The page the page box names: the one crossing a line a third of the way down the view.</summary>
    public int Current(double top, double height) => top + height >= Height - 1 && top > 0 ? _pages.Length - 1 : PageAt(top + height / 3);

    /// <summary>The scroll offset that keeps the spot under <paramref name="pointer"/> (view coordinates) of
    /// <paramref name="before"/> at <paramref name="offset"/> under the pointer in <paramref name="after"/>.</summary>
    public static Point Anchor(PdfLayout before, Point offset, Point pointer, PdfLayout after)
    {
        double x = offset.X + pointer.X, y = offset.Y + pointer.Y;
        int i = before.PageAt(y);
        Rect a = before[i], b = after[i];
        return new(b.X + (x - a.X) / a.Width * b.Width - pointer.X, b.Y + (y - a.Y) / a.Height * b.Height - pointer.Y);
    }

    /// <summary>A point of the page as shown (points, from its top left) after <paramref name="rotate"/> quarter turns of the
    /// view.</summary>
    public static Point Turned(Point p, (float W, float H) page, int rotate) => (rotate & 3) switch
    {
        1 => new(page.H - p.Y, p.X),
        2 => new(page.W - p.X, page.H - p.Y),
        3 => new(p.Y, page.W - p.X),
        _ => p,
    };

    /// <summary>The other way: from the turned page back to the page's own points.</summary>
    public static Point Unturned(Point p, (float W, float H) page, int rotate) => (rotate & 3) switch
    {
        1 => new(p.Y, page.H - p.X),
        2 => new(page.W - p.X, page.H - p.Y),
        3 => new(page.W - p.Y, p.X),
        _ => p,
    };

    /// <summary>A rectangle of the page (points) where it is in the layout.</summary>
    public Rect Place(int page, Rect area, (float W, float H) points, int rotate)
    {
        double s = PerPoint * Zoom;
        Point a = Turned(area.TopLeft, points, rotate), b = Turned(area.BottomRight, points, rotate);
        var r = this[page];
        return new(new Point(r.X + a.X * s, r.Y + a.Y * s), new Point(r.X + b.X * s, r.Y + b.Y * s));
    }

    /// <summary>A point of the layout as a point of that page (points).</summary>
    public Point OnPage(int page, Point at, (float W, float H) points, int rotate)
    {
        double s = PerPoint * Zoom;
        var r = this[page];
        return Unturned(new Point((at.X - r.X) / s, (at.Y - r.Y) / s), points, rotate);
    }

    /// <summary>The pictures to ask the helper for, most wanted first. <paramref name="page"/> is drawn pixels wide/high; a
    /// page over 4,096 px gets a smaller picture of the whole page and 1,024 px tiles where <paramref name="seen"/> (the
    /// part in view, in the page's pixels) falls.</summary>
    public static (PdfJob Whole, List<PdfJob> Tiles) Jobs(int page, int pixelW, int pixelH, Rect seen, int rotate)
    {
        var tiles = new List<PdfJob>();
        if (pixelW <= TileOver && pixelH <= TileOver) return (new(page, pixelW, pixelH, 0, 0, pixelW, pixelH, rotate), tiles);
        double s = (double)BaseSide / Math.Max(pixelW, pixelH);
        int bw = Math.Max(1, (int)(pixelW * s)), bh = Math.Max(1, (int)(pixelH * s));
        if (!seen.IsEmpty)
        {
            int x0 = Math.Max(0, (int)seen.Left / TileSide), x1 = Math.Min((pixelW - 1) / TileSide, (int)Math.Ceiling(seen.Right - 1) / TileSide);
            int y0 = Math.Max(0, (int)seen.Top / TileSide), y1 = Math.Min((pixelH - 1) / TileSide, (int)Math.Ceiling(seen.Bottom - 1) / TileSide);
            for (int ty = y0; ty <= y1; ty++)
                for (int tx = x0; tx <= x1; tx++)
                    tiles.Add(new(page, pixelW, pixelH, tx * TileSide, ty * TileSide, Math.Min(TileSide, pixelW - tx * TileSide), Math.Min(TileSide, pixelH - ty * TileSide), rotate));
        }
        return (new(page, bw, bh, 0, 0, bw, bh, rotate), tiles);
    }
}
