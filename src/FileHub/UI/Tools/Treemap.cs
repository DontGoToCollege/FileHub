using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileHub.Core.Indexing;
using FileHub.Core.Search;

namespace FileHub.UI.Tools;

/// <summary>
/// The space map's math: which blocks a folder shows (a nested squarified treemap, tiny ones gathered into one) and their
/// cushion-shaded picture. From the index's sizes only, no disk access; made off the UI thread.
/// </summary>
public static class Treemap
{
    /// <summary>A block smaller than this (DIPs²) is gathered into its folder's "smaller items" block.</summary>
    public const double MinArea = 36;
    /// <summary>A folder block at least this large names itself along its top.</summary>
    public const double Header = 16, HeaderMinWidth = 64, HeaderMinHeight = 44;

    public sealed class Cell
    {
        public Rect Rect;
        public Cell? Parent;   // null: one of the shown folder's own
        public string Name = "";
        public long Size;
        public bool IsDir, IsSmall, Expanded, HasHeader;
        public int Kind;
        internal double Ax, Bx, Ay, By;   // the cushion surface: Ax x² + Bx x + Ay y² + By y
        public Cell Top => Parent?.Top ?? this;
        /// <summary>Its path under the shown folder; the "smaller items" block is its folder's.</summary>
        public string PathFrom(string root)
        {
            string folder = Parent?.PathFrom(root) ?? root;
            return IsSmall ? folder : Path.Combine(folder, Name);
        }
    }

    public readonly record struct Child(string Name, long Size, bool IsDir);

    // ------------------------------------------------------------------ colours by type

    public static readonly (string Name, int Rgb)[] Kinds =
    {
        ("Video", 0x8E4EC6), ("Picture", 0x30A46C), ("Audio", 0xF76B15), ("Document", 0x3E8EED), ("Archive", 0xA07553),
        ("Code", 0x12A594), ("Executable", 0xE5484D), ("Other", 0x8B8D98),
    };
    public const int OtherKind = 7, SmallKind = 8, FolderKind = 9;
    private static readonly int[] Colours = [.. Kinds.Select(k => k.Rgb), 0x5A5F6B, 0x6E7C99];
    private static readonly Brush[] Brushes_ = Colours.Select(rgb =>
    {
        var b = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        b.Freeze();
        return (Brush)b;
    }).ToArray();
    public static Brush BrushOf(int kind) => Brushes_[kind];

    public static int KindOf(string name)
    {
        string ext = FileTypes.ExtensionOf(name);
        for (int k = 0; k < OtherKind; k++) if (FileTypes.IsIn(Kinds[k].Name, ext)) return k;
        return OtherKind;
    }

    // ------------------------------------------------------------------ what a folder holds

    private static long SizeOf(FileIndex index, int id)
    {
        ref var e = ref index[id];
        return Math.Max(0, e.IsDirectory ? index.FolderSize(id) : e.Size);
    }

    /// <summary>A folder's own children that take any space, largest first, and their total.</summary>
    public static (List<Child> Children, long Total) ChildrenOf(FileIndex index, int folder)
    {
        var list = new List<Child>();
        long total = 0;
        foreach (int id in index.Children(folder))
        {
            long size = SizeOf(index, id);
            if (size == 0) continue;
            total += size;
            list.Add(new(index.NameOf(id), size, index[id].IsDirectory));
        }
        list.Sort((a, b) => b.Size.CompareTo(a.Size));
        return (list, total);
    }

    // ------------------------------------------------------------------ layout

    /// <summary>The blocks of a folder in a <paramref name="size"/> area, every folder before what's in it. Only folders
    /// with room to show something are opened, and only the blocks that show are given names.</summary>
    public static List<Cell> Layout(FileIndex index, int folder, Size size)
    {
        var cells = new List<Cell>();
        if (size.Width >= 2 && size.Height >= 2) Fill(index, folder, new Rect(size), null, 0.5, cells);
        return cells;
    }

    private static void Fill(FileIndex index, int folder, Rect r, Cell? parent, double ridge, List<Cell> cells)
    {
        var ids = index.Children(folder);
        var sizes = new long[ids.Length];
        long total = 0;
        for (int i = 0; i < ids.Length; i++) total += sizes[i] = SizeOf(index, ids[i]);
        if (total <= 0) return;
        double scale = r.Width * r.Height / total, least = MinArea / scale;

        var items = new List<(int Id, long Size)>();
        long small = 0; int smalls = 0, lone = -1;
        for (int i = 0; i < ids.Length; i++)
        {
            if (sizes[i] >= least) items.Add((ids[i], sizes[i]));
            else if (sizes[i] > 0) { small += sizes[i]; smalls++; lone = i; }
        }
        if (smalls == 1) items.Add((ids[lone], sizes[lone]));
        items.Sort((a, b) => b.Size.CompareTo(a.Size));
        if (smalls > 1)
        {
            int at = items.FindIndex(x => x.Size < small);
            items.Insert(at < 0 ? items.Count : at, (-1, small));
        }

        var rects = Squarify(items.Select(x => x.Size * scale).ToArray(), r);
        for (int i = 0; i < rects.Length; i++)
        {
            var (id, bytes) = items[i];
            var rect = rects[i];
            if (rect.Width <= 0 || rect.Height <= 0) continue;
            var cell = new Cell { Rect = rect, Parent = parent, Size = bytes };
            if (id < 0) { cell.IsSmall = true; cell.Name = $"{smalls:N0} smaller items"; cell.Kind = SmallKind; }
            else
            {
                cell.Name = index.NameOf(id);
                cell.IsDir = index[id].IsDirectory;
                cell.Kind = cell.IsDir ? FolderKind : KindOf(cell.Name);
            }
            if (parent != null) { cell.Ax = parent.Ax; cell.Bx = parent.Bx; cell.Ay = parent.Ay; cell.By = parent.By; }
            Ridge(rect.Left, rect.Right, ridge, ref cell.Ax, ref cell.Bx);
            Ridge(rect.Top, rect.Bottom, ridge, ref cell.Ay, ref cell.By);
            cells.Add(cell);
            if (!cell.IsDir) continue;
            bool header = rect.Width >= HeaderMinWidth && rect.Height >= HeaderMinHeight;
            if (!header && (rect.Width < 8 || rect.Height < 8)) continue;
            var inner = header ? new Rect(rect.X + 2, rect.Y + Header, rect.Width - 4, rect.Height - Header - 2)
                : new Rect(rect.X + 1, rect.Y + 1, rect.Width - 2, rect.Height - 2);
            int before = cells.Count;
            Fill(index, id, inner, cell, ridge * 0.8, cells);
            cell.Expanded = cells.Count > before;
            cell.HasHeader = header && cell.Expanded;
        }
    }

    private static void Ridge(double from, double to, double height, ref double a, ref double b)
    {
        b += 4 * height * (from + to) / (to - from);
        a -= 4 * height / (to - from);
    }

    /// <summary>Bruls-Huizing-van Wijk squarified layout of areas (largest first, adding up to the rect's): rows along the
    /// short side, added to while the worst aspect ratio improves. A block with no room left gets an empty rect.</summary>
    public static Rect[] Squarify(double[] areas, Rect r)
    {
        var rects = new Rect[areas.Length];
        int i = 0;
        while (i < areas.Length && r.Width > 0.01 && r.Height > 0.01)
        {
            double side = Math.Min(r.Width, r.Height), sum = 0, worst = double.MaxValue;
            int j = i;
            while (j < areas.Length)
            {
                double s = sum + areas[j];
                double w = Math.Max(side * side * areas[i] / (s * s), s * s / (side * side * areas[j]));
                if (j > i && w > worst) break;
                worst = w; sum = s; j++;
            }
            bool column = r.Width >= r.Height;
            double thick = Math.Min(sum / side, column ? r.Width : r.Height), pos = column ? r.Y : r.X;
            for (int k = i; k < j; k++)
            {
                double len = areas[k] / sum * side;
                rects[k] = column ? new Rect(r.X, pos, thick, len) : new Rect(pos, r.Y, len, thick);
                pos += len;
            }
            r = column ? new Rect(r.X + thick, r.Y, Math.Max(0, r.Width - thick), r.Height) : new Rect(r.X, r.Y + thick, r.Width, Math.Max(0, r.Height - thick));
            i = j;
        }
        return rects;
    }

    // ------------------------------------------------------------------ picture

    /// <summary>The picture's pixels (0x00RRGGBB): opened folders are flat frames, everything else is a cushion lit from
    /// the upper left.</summary>
    public static int[] Pixels(List<Cell> cells, int width, int height, double scale, bool dark)
    {
        var px = new int[width * height];
        Array.Fill(px, dark ? 0x202020 : 0xF3F3F3);
        int frame = dark ? 0x343A46 : 0xD5DBE6, edge = dark ? 0x14161B : 0x8D97A8;
        (int X0, int Y0, int X1, int Y1) Bounds(Rect r) => (Math.Clamp((int)Math.Round(r.Left * scale), 0, width), Math.Clamp((int)Math.Round(r.Top * scale), 0, height),
            Math.Clamp((int)Math.Round(r.Right * scale), 0, width), Math.Clamp((int)Math.Round(r.Bottom * scale), 0, height));
        foreach (var c in cells)   // a folder comes before what's in it
        {
            if (!c.Expanded) continue;
            var (x0, y0, x1, y1) = Bounds(c.Rect);
            for (int y = y0; y < y1; y++)
            {
                var row = px.AsSpan(y * width + x0, x1 - x0);
                row.Fill(y == y0 || y == y1 - 1 ? edge : frame);
                if (row.Length > 0) row[0] = row[^1] = edge;
            }
        }
        Parallel.ForEach(cells, c =>   // the rest don't overlap
        {
            if (c.Expanded) return;
            var (x0, y0, x1, y1) = Bounds(c.Rect);
            int rgb = Colours[c.Kind], red = rgb >> 16, green = rgb >> 8 & 255, blue = rgb & 255;
            const double Lx = -0.09759, Ly = -0.19518, Lz = 0.9759;
            for (int y = y0; y < y1; y++)
            {
                double ny = -(2 * c.Ay * (y + 0.5) / scale + c.By);
                for (int x = x0; x < x1; x++)
                {
                    double nx = -(2 * c.Ax * (x + 0.5) / scale + c.Bx);
                    double light = 0.28 + 0.86 * Math.Max(0, (nx * Lx + ny * Ly + Lz) / Math.Sqrt(nx * nx + ny * ny + 1));
                    px[y * width + x] = Math.Min(255, (int)(red * light)) << 16 | Math.Min(255, (int)(green * light)) << 8 | Math.Min(255, (int)(blue * light));
                }
            }
        });
        return px;
    }

    public static BitmapSource Paint(List<Cell> cells, Size size, double scale, bool dark)
    {
        int width = Math.Max(1, (int)Math.Round(size.Width * scale)), height = Math.Max(1, (int)Math.Round(size.Height * scale));
        var image = BitmapSource.Create(width, height, 96 * scale, 96 * scale, PixelFormats.Bgr32, null, Pixels(cells, width, height, scale, dark), width * 4);
        image.Freeze();
        return image;
    }
}
