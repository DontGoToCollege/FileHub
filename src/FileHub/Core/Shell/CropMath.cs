using System.IO;

namespace FileHub.Core.Shell;

/// <summary>A crop rectangle in whole picture pixels.</summary>
public readonly record struct CropBox(int X, int Y, int W, int H)
{
    public override string ToString() => $"{X},{Y},{W}x{H}";
}

/// <summary>The sides a crop handle moves; None moves the whole rectangle.</summary>
[Flags] public enum CropEdge { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8 }

/// <summary>Cropping's plain logic (self-tested): moving and resizing the rectangle, screen and picture pixels, turned and
/// flipped pictures, even sizes for video, and the name of a cropped copy.</summary>
public static class CropMath
{
    public const int MinSize = 8;

    public static CropBox Move(CropBox b, int dx, int dy, int w, int h)
        => b with { X = Math.Clamp(b.X + dx, 0, w - b.W), Y = Math.Clamp(b.Y + dy, 0, h - b.H) };

    /// <summary>A handle dragged by dx, dy from where it started (<paramref name="b"/> is the box at the press).
    /// <paramref name="keep"/>: on a corner, hold the whole picture's proportions.</summary>
    public static CropBox Drag(CropBox b, CropEdge edge, int dx, int dy, int w, int h, bool keep = false)
    {
        if (edge == CropEdge.None) return Move(b, dx, dy, w, h);
        int minW = Math.Min(MinSize, w), minH = Math.Min(MinSize, h);
        int l = b.X, t = b.Y, r = b.X + b.W, bt = b.Y + b.H;
        if (edge.HasFlag(CropEdge.Left)) l = Math.Clamp(l + dx, 0, r - minW);
        if (edge.HasFlag(CropEdge.Right)) r = Math.Clamp(r + dx, l + minW, w);
        if (edge.HasFlag(CropEdge.Top)) t = Math.Clamp(t + dy, 0, bt - minH);
        if (edge.HasFlag(CropEdge.Bottom)) bt = Math.Clamp(bt + dy, t + minH, h);
        bool corner = (edge & (CropEdge.Left | CropEdge.Right)) != 0 && (edge & (CropEdge.Top | CropEdge.Bottom)) != 0;
        if (keep && corner)
        {
            // the side left bigger leads, as far as the opposite corner leaves room
            int roomW = edge.HasFlag(CropEdge.Left) ? r : w - l, roomH = edge.HasFlag(CropEdge.Top) ? bt : h - t;
            double s = Math.Max((r - l) / (double)w, (bt - t) / (double)h);
            s = Math.Min(s, Math.Min(roomW / (double)w, roomH / (double)h));
            int nw = Math.Max(minW, (int)Math.Round(w * s)), nh = Math.Max(minH, (int)Math.Round(h * s));
            if (edge.HasFlag(CropEdge.Left)) l = r - nw; else r = l + nw;
            if (edge.HasFlag(CropEdge.Top)) t = bt - nh; else bt = t + nh;
        }
        return new(l, t, r - l, bt - t);
    }

    /// <summary>A video's rectangle: even place and size (4:2:0 colour), inside an even part of the frame.</summary>
    public static CropBox Even(CropBox b, int w, int h)
    {
        int ew = Math.Clamp(b.W & ~1, 2, Math.Max(2, w & ~1)), eh = Math.Clamp(b.H & ~1, 2, Math.Max(2, h & ~1));
        return new(Math.Clamp(b.X & ~1, 0, (w - ew) & ~1), Math.Clamp(b.Y & ~1, 0, (h - eh) & ~1), ew, eh);
    }

    /// <summary>The handle under a point, in screen units: <paramref name="x"/>..<paramref name="bottom"/> is the rectangle
    /// on screen. Null outside it and its handles.</summary>
    public static CropEdge? Hit(double px, double py, double x, double y, double right, double bottom, double grab)
    {
        if (px < x - grab || px > right + grab || py < y - grab || py > bottom + grab) return null;
        var e = CropEdge.None;
        double gx = Math.Min(grab, (right - x) / 3), gy = Math.Min(grab, (bottom - y) / 3);   // a small box keeps a middle to move it by
        if (px <= x + gx) e |= CropEdge.Left; else if (px >= right - gx) e |= CropEdge.Right;
        if (py <= y + gy) e |= CropEdge.Top; else if (py >= bottom - gy) e |= CropEdge.Bottom;
        return e;
    }

    /// <summary>Where a picture of w×h sits fitted in the area (never enlarged past <paramref name="max"/>): screen = offset + pixel × scale.</summary>
    public static (double scale, double x, double y) Fit(int w, int h, double areaW, double areaH, double max)
    {
        double s = Math.Max(0.0001, Math.Min(max, Math.Min(areaW / w, areaH / h)));
        return (s, (areaW - w * s) / 2, (areaH - h * s) / 2);
    }

    /// <summary>The picture on screen is the source (<paramref name="w"/>×<paramref name="h"/>) flipped in its own axes, then
    /// turned <paramref name="rot"/> degrees clockwise: this is the same rectangle in the source's pixels.</summary>
    public static CropBox ToSource(CropBox b, int w, int h, int rot, bool flipX, bool flipY)
    {
        var s = (((rot % 360) + 360) % 360) switch
        {
            90 => new CropBox(b.Y, h - b.X - b.W, b.H, b.W),
            180 => new CropBox(w - b.X - b.W, h - b.Y - b.H, b.W, b.H),
            270 => new CropBox(w - b.Y - b.H, b.X, b.H, b.W),
            _ => b,
        };
        if (flipX) s = s with { X = w - s.X - s.W };
        if (flipY) s = s with { Y = h - s.Y - s.H };
        return s;
    }

    /// <summary>The rectangle <paramref name="b"/> of a w×h picture, after the picture is turned <paramref name="deg"/>
    /// degrees clockwise (quarter turns, either way).</summary>
    public static CropBox Turned(CropBox b, int w, int h, int deg)
    {
        bool swaps = deg % 180 != 0;
        return ToSource(b, swaps ? h : w, swaps ? w : h, -deg, false, false);
    }

    /// <summary>"name (cropped).ext", then "(cropped 2)" and on: never a name that's taken.</summary>
    public static string CopyName(string path, string ext, Func<string, bool> taken)
    {
        string dir = Path.GetDirectoryName(path) ?? "", stem = Path.GetFileNameWithoutExtension(path);
        for (int n = 1; ; n++)
        {
            string p = Path.Combine(dir, $"{stem} (cropped{(n == 1 ? "" : " " + n)}){ext}");
            if (!taken(p)) return p;
        }
    }
}
