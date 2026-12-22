/// <summary>Where the tiles of an Explorer window go (columns and shares to whole-pixel rectangles), how a divider moves them and where a dragged tile lands. Plain logic, self-tested.</summary>
using System.Windows;

namespace FileHub.UI.Controls;

/// <summary>The line between two columns (Tile -1: after column Column) or between two tiles of one column (after its tile
/// Tile). Vertical: it stands upright and is dragged left and right.</summary>
public readonly record struct DividerPlace(int Column, int Tile, bool Vertical, Rect Bounds);

/// <summary>What letting a dragged tile go does: it goes before or after the folder that opens beside it, or swaps with another tile.</summary>
public enum TileDrop { None, Before, After, Swap, Only }

public sealed class TileLayout
{
    public static readonly Size MinTile = new(240, 160);

    private double[] _across = Array.Empty<double>();     // each column's share
    private double[][] _down = Array.Empty<double[]>();   // each tile's share of its column

    public int Count { get; private set; }
    /// <summary>The axes swapped (for a window taller than wide): the "columns" are rows, their tiles side by side.</summary>
    public bool Rows { get; set; }

    public static bool Upright(Size s) => s.Height > s.Width;

    /// <summary>Tiles per column: ⌈√n⌉ columns, filled evenly, the extra ones in the last (right-hand) columns.</summary>
    public static int[] Columns(int count)
    {
        if (count <= 0) return Array.Empty<int>();
        int cols = (int)Math.Ceiling(Math.Sqrt(count));
        return Enumerable.Range(0, cols).Select(c => count / cols + (c >= cols - count % cols ? 1 : 0)).ToArray();
    }

    /// <summary>Snapping: the snapped tile keeps its place and its folder goes in beside it, so the tile ends up on the left or the right of it.</summary>
    public static void Snap<T>(IList<T> tiles, T from, T folder, bool left) => tiles.Insert(tiles.IndexOf(from) + (left ? 1 : 0), folder);

    /// <summary>Which of a window's video players a pane takes (-1: a new one): its own, else one that shows nothing, else a
    /// new one up to <paramref name="limit"/>, else the one whose pane was used longest ago.</summary>
    public static int PickPlayer(IReadOnlyList<(bool Mine, bool Busy, long Used)> players, int limit)
    {
        int free = -1, oldest = -1;
        for (int i = 0; i < players.Count; i++)
        {
            if (players[i].Mine) return i;
            if (!players[i].Busy && free < 0) free = i;
            if (oldest < 0 || players[i].Used < players[oldest].Used) oldest = i;
        }
        return free >= 0 ? free : players.Count < limit ? -1 : oldest;
    }

    /// <summary>Which tile gets the keys when the one at <paramref name="closed"/> goes and <paramref name="count"/> stay: the one now in its place, else the last.</summary>
    public static int AfterClose(int closed, int count) => Math.Clamp(closed, 0, Math.Max(0, count - 1));

    /// <summary>A number of tiles at even sizes (any divider moves are forgotten).</summary>
    public void Reset(int count)
    {
        Count = count;
        var per = Columns(count);
        _across = Enumerable.Repeat(1.0, per.Length).ToArray();
        _down = per.Select(n => Enumerable.Repeat(1.0, n).ToArray()).ToArray();
    }

    /// <summary>The shares, to put back when a divider drag is cancelled.</summary>
    public (double[], double[][]) Save() => ((double[])_across.Clone(), _down.Select(d => (double[])d.Clone()).ToArray());
    public void Restore((double[] Across, double[][] Down) saved) { if (saved.Down.Length == _down.Length) (_across, _down) = saved; }

    /// <summary>Whether that many even tiles each keep the smallest size.</summary>
    public static bool Fits(int count, Size size, double gap, bool rows)
    {
        var per = Columns(count);
        if (per.Length == 0) return true;
        double across = rows ? size.Height : size.Width, down = rows ? size.Width : size.Height;
        return (across - gap * (per.Length - 1)) / per.Length >= (rows ? MinTile.Height : MinTile.Width)
               && (down - gap * (per.Max() - 1)) / per.Max() >= (rows ? MinTile.Width : MinTile.Height);
    }

    // Edges are whole device pixels rounded from one running total, so neighbours never leave a 1 px gap or overlap.
    private static (int At, int Length)[] Spans(double[] shares, int length, int gap)
    {
        int usable = Math.Max(0, length - gap * (shares.Length - 1));
        double total = shares.Sum(), run = 0;
        var spans = new (int, int)[shares.Length];
        int from = 0;
        for (int i = 0; i < shares.Length; i++)
        {
            run += shares[i];
            int to = total > 0 ? (int)Math.Round(usable * run / total) : 0;
            spans[i] = (from + i * gap, to - from);
            from = to;
        }
        return spans;
    }

    private Rect Box(int across, int acrossLength, int down, int downLength, double scale) =>
        Rows ? new Rect(down / scale, across / scale, downLength / scale, acrossLength / scale)
             : new Rect(across / scale, down / scale, acrossLength / scale, downLength / scale);

    private (int Across, int Down, int Gap) Pixels(Size size, double gap, double scale)
    {
        int w = (int)Math.Round(size.Width * scale), h = (int)Math.Round(size.Height * scale);
        return (Rows ? h : w, Rows ? w : h, (int)Math.Round(gap * scale));
    }

    /// <summary>The tiles' places in their order (down the first column, then the next).</summary>
    public Rect[] Arrange(Size size, double gap, double scale)
    {
        var (a, d, g) = Pixels(size, gap, scale);
        var rects = new List<Rect>(Count);
        var cols = Spans(_across, a, g);
        for (int c = 0; c < cols.Length; c++)
            foreach (var (at, length) in Spans(_down[c], d, g))
                rects.Add(Box(cols[c].At, cols[c].Length, at, length, scale));
        return rects.ToArray();
    }

    public List<DividerPlace> Dividers(Size size, double gap, double scale)
    {
        var (a, d, g) = Pixels(size, gap, scale);
        var list = new List<DividerPlace>();
        var cols = Spans(_across, a, g);
        for (int c = 0; c < cols.Length; c++)
        {
            if (c < cols.Length - 1) list.Add(new(c, -1, !Rows, Box(cols[c].At + cols[c].Length, g, 0, d, scale)));
            var tiles = Spans(_down[c], d, g);
            for (int t = 0; t < tiles.Length - 1; t++)
                list.Add(new(c, t, Rows, Box(cols[c].At, cols[c].Length, tiles[t].At + tiles[t].Length, g, scale)));
        }
        return list;
    }

    /// <summary>Moves a divider so it starts at <paramref name="to"/> (DIPs, along its drag direction). Only the two
    /// neighbours change, and neither goes below <paramref name="min"/> (an empty Size: they may close up).</summary>
    public void Move(DividerPlace divider, double to, Size size, double gap, double scale, Size min)
    {
        var (a, d, g) = Pixels(size, gap, scale);
        bool column = divider.Tile < 0;
        ref double[] shares = ref column ? ref _across : ref _down[divider.Column];
        int i = column ? divider.Column : divider.Tile;
        var spans = Spans(shares, column ? a : d, g);
        int both = spans[i].Length + spans[i + 1].Length;
        // the min along this axis: widths across the columns unless the axes are swapped
        int least = (int)Math.Ceiling((column != Rows ? min.Width : min.Height) * scale);
        if (both <= 0 || both < 2 * least) return;
        int first = Math.Clamp((int)Math.Round(to * scale) - spans[i].At, least, both - least);
        shares = spans.Select(s => (double)s.Length).ToArray();   // shares as pixels: the others stay exactly where they are
        shares[i] = first;
        shares[i + 1] = both - first;
    }

    /// <summary>Half-open, so neighbouring places never share a point (Rect.Contains takes both edges).</summary>
    public static bool Inside(Rect r, Point p) => p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;

    /// <summary>The top middle of the tiles: the middle third of the width, the top 15% of the height.</summary>
    public static Rect OnlyZone(IReadOnlyList<Rect> tiles)
    {
        var all = tiles.Aggregate(Rect.Empty, Rect.Union);
        return new Rect(all.X + all.Width / 3, all.Y, all.Width / 3, all.Height * 0.15);
    }

    /// <summary>A tiled window's own-tile side areas: each this share of the tile's width. The same as the swipe zones, so a
    /// press on a picture or video never starts inside one.</summary>
    public const double Side = 0.25;

    /// <summary>The side area of a tile that has the point (none: Empty).</summary>
    public static Rect SideAt(Rect tile, Point p)
    {
        var left = new Rect(tile.X, tile.Y, tile.Width * Side, tile.Height);
        var right = new Rect(tile.Right - left.Width, tile.Y, left.Width, tile.Height);
        return Inside(left, p) ? left : Inside(right, p) ? right : Rect.Empty;
    }

    /// <summary>Where a drag of tile <paramref name="from"/> lands: the left side of its own tile puts it before the folder
    /// that opens beside it, the right side after it, the middle nowhere; the sides are thirds with one tile (not tiled yet),
    /// else <see cref="Side"/>. Tiled: over another tile the two swap, and the window's top middle (<see cref="OnlyZone"/>)
    /// wins over all: that tile alone stays.</summary>
    /// <paramref name="topCounts"/> false: as if there were no top zone (SnapDrag.TopCounts); <paramref name="sideCounts"/>
    /// false: the pointer is still in the side area it was pressed in (SnapDrag.SideCounts).
    public static (TileDrop Drop, int Target) DropAt(IReadOnlyList<Rect> tiles, int from, Point at, bool topCounts = true, bool sideCounts = true)
    {
        if (topCounts && tiles.Count > 1 && Inside(OnlyZone(tiles), at)) return (TileDrop.Only, from);
        for (int i = 0; i < tiles.Count; i++)
        {
            var r = tiles[i];
            if (at.X < r.Left || at.X >= r.Right || at.Y < r.Top || at.Y >= r.Bottom) continue;
            if (i != from) return (TileDrop.Swap, i);
            if (!sideCounts) break;
            double x = at.X - r.Left, side = tiles.Count > 1 ? r.Width * Side : r.Width / 3;
            return x < side ? (TileDrop.Before, i) : x >= r.Width - side ? (TileDrop.After, i) : (TileDrop.None, -1);
        }
        return (TileDrop.None, -1);
    }
}
