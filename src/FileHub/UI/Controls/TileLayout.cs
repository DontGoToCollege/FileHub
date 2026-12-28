/// <summary>Where the tiles of an Explorer window go (a tree of side-by-side and stacked splits to whole-pixel rectangles), how a divider moves them and where a dragged tile lands. Plain logic, self-tested.</summary>
using System.Windows;

namespace FileHub.UI.Controls;

/// <summary>The line after child <c>After</c> of split number <c>Split</c>. Vertical: it stands upright and is dragged left and right.</summary>
public readonly record struct DividerPlace(int Split, int After, bool Vertical, Rect Bounds);

/// <summary>What letting a dragged tile go does: it takes one side of a tile (its own: its folder gets the other half), swaps
/// with another tile, or stays alone.</summary>
public enum TileDrop { None, Edge, Swap, Only }

public enum TileSide { Left, Top, Right, Bottom }

/// <summary>The tiles are numbered in reading order; the caller keeps its own list in step with what Split, Move and Remove say.</summary>
public sealed class TileLayout
{
    public static readonly Size MinTile = new(240, 160);

    private sealed class Node
    {
        public double Share = 1;
        public bool Across;                 // a split's children stand side by side (else stacked)
        public List<Node> Kids = new();     // none: a tile
    }
    private Node _root = new();

    public int Count => Leaves().Count();

    private static IEnumerable<Node> Nodes(Node n) => n.Kids.SelectMany(Nodes).Prepend(n);
    private IEnumerable<Node> Leaves() => Nodes(_root).Where(n => n.Kids.Count == 0);

    public static TileSide Opposite(TileSide s) => (TileSide)(((int)s + 2) % 4);
    private static bool First(TileSide s) => s is TileSide.Left or TileSide.Top;

    /// <summary>A number of tiles side by side at even sizes (any shape and divider moves are forgotten).</summary>
    public void Reset(int count)
    {
        _root = new();
        if (count > 1) { _root.Across = true; _root.Kids = Enumerable.Range(0, count).Select(_ => new Node()).ToList(); }
    }

    public TileLayout Copy() => new() { _root = Clone(_root) };
    private static Node Clone(Node n) => new() { Share = n.Share, Across = n.Across, Kids = n.Kids.Select(Clone).ToList() };

    // a split left with one child becomes that child, and a split inside one of the same direction joins it
    private static Node Tidy(Node n)
    {
        if (n.Kids.Count == 0) return n;
        var kids = new List<Node>();
        foreach (var kid in n.Kids.Select(Tidy))
        {
            if (kid.Kids.Count == 0 || kid.Across != n.Across) { kids.Add(kid); continue; }
            double sum = kid.Kids.Sum(k => k.Share);
            foreach (var k in kid.Kids) { k.Share *= kid.Share / sum; kids.Add(k); }
        }
        if (kids.Count == 1) { kids[0].Share = n.Share; return kids[0]; }
        n.Kids = kids;
        return n;
    }

    // the tile becomes two halves, the new one on that side; nothing else moves
    private int Halve(Node tile, TileSide side)
    {
        var added = new Node();
        tile.Across = side is TileSide.Left or TileSide.Right;
        tile.Kids = First(side) ? new() { added, new() } : new() { new(), added };
        _root = Tidy(_root);
        return Leaves().ToList().IndexOf(added);
    }

    private void Cut(Node tile)
    {
        Nodes(_root).First(n => n.Kids.Contains(tile)).Kids.Remove(tile);
        _root = Tidy(_root);
    }

    /// <summary>A new tile takes that side half of tile <paramref name="at"/>; returns the new tile's number.</summary>
    public int Split(int at, TileSide side) => Halve(Leaves().ElementAt(at), side);

    /// <summary>The tile goes and its space goes to its neighbours.</summary>
    public void Remove(int at) => Cut(Leaves().ElementAt(at));

    /// <summary>Tile <paramref name="from"/> moves to that side half of another tile; returns its new number.</summary>
    public int MoveTile(int from, int to, TileSide side)
    {
        var tiles = Leaves().ToList();
        var target = tiles[to];
        Cut(tiles[from]);
        return Halve(target, side);
    }

    /// <summary>The two tiles that would come of tile <paramref name="from"/> moving to that side of tile <paramref name="to"/>
    /// (-1: a new tile there). Null: one of them would be below the smallest size.</summary>
    public (Rect Moved, Rect Kept)? Trial(int from, int to, TileSide side, Size size, double gap, double scale)
    {
        var l = Copy();
        int i = from < 0 ? l.Split(to, side) : l.MoveTile(from, to, side);
        var r = l.Arrange(size, gap, scale);
        var two = (Moved: r[i], Kept: r[First(side) ? i + 1 : i - 1]);
        static bool Holds(Rect t) => t.Width > MinTile.Width - 1 && t.Height > MinTile.Height - 1;   // a pixel of rounding
        return Holds(two.Moved) && Holds(two.Kept) ? two : null;
    }

    /// <summary>Where one more tile goes: beside tile <paramref name="at"/> (on <paramref name="side"/>; null: along its longer
    /// side) while both halves keep the smallest size, else in the largest tile that can take it. Null: the window is full.</summary>
    public (int At, TileSide Side)? RoomFor(int at, TileSide? side, Size size, double gap, double scale)
    {
        var rects = Arrange(size, gap, scale);
        TileSide Longer(int i) => rects[i].Width >= rects[i].Height ? TileSide.Right : TileSide.Bottom;
        var tries = new List<(int, TileSide)> { (at, side ?? Longer(at)) };
        foreach (int i in Enumerable.Range(0, rects.Length).OrderByDescending(i => rects[i].Width * rects[i].Height))
        {
            tries.Add((i, Longer(i)));
            tries.Add((i, Longer(i) == TileSide.Right ? TileSide.Bottom : TileSide.Right));
        }
        foreach (var (i, s) in tries) if (Trial(-1, i, s, size, gap, scale) != null) return (i, s);
        return null;
    }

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

    /// <summary>The shares, to put back when a divider drag is cancelled.</summary>
    public double[] Save() => Nodes(_root).Select(n => n.Share).ToArray();
    public void Restore(double[] saved)
    {
        var nodes = Nodes(_root).ToList();
        if (nodes.Count == saved.Length) for (int i = 0; i < saved.Length; i++) nodes[i].Share = saved[i];
    }

    // A child's slot is its tile and the gap after it, so halving a slot moves nothing else, however deep. Edges are whole
    // device pixels rounded from one running total, so neighbours never leave a 1 px gap or overlap.
    private static (int At, int Length)[] Spans(Node split, int length, int gap)
    {
        double total = split.Kids.Sum(k => k.Share), run = 0;
        var spans = new (int, int)[split.Kids.Count];
        int from = 0;
        for (int i = 0; i < spans.Length; i++)
        {
            run += split.Kids[i].Share;
            int end = total > 0 ? (int)Math.Round((length + gap) * run / total - gap) : 0;   // rounded as the tile's edge: two even panes as ever
            spans[i] = (from, Math.Max(0, end - from));
            from = end + gap;
        }
        return spans;
    }

    private static IEnumerable<(Node Node, Int32Rect Area)> Walk(Node n, Int32Rect area, int gap)
    {
        yield return (n, area);
        if (n.Kids.Count == 0) yield break;
        var spans = Spans(n, n.Across ? area.Width : area.Height, gap);
        for (int i = 0; i < spans.Length; i++)
        {
            var (at, length) = spans[i];
            var kid = n.Across ? new Int32Rect(area.X + at, area.Y, length, area.Height) : new Int32Rect(area.X, area.Y + at, area.Width, length);
            foreach (var inner in Walk(n.Kids[i], kid, gap)) yield return inner;
        }
    }

    private static (Int32Rect Area, int Gap) Pixels(Size size, double gap, double scale) =>
        (new Int32Rect(0, 0, (int)Math.Round(size.Width * scale), (int)Math.Round(size.Height * scale)), (int)Math.Round(gap * scale));

    private static Rect Dips(Int32Rect r, double scale) => new(r.X / scale, r.Y / scale, r.Width / scale, r.Height / scale);

    /// <summary>The tiles' places in reading order.</summary>
    public Rect[] Arrange(Size size, double gap, double scale)
    {
        var (area, g) = Pixels(size, gap, scale);
        return Walk(_root, area, g).Where(x => x.Node.Kids.Count == 0).Select(x => Dips(x.Area, scale)).ToArray();
    }

    public List<DividerPlace> Dividers(Size size, double gap, double scale)
    {
        var (area, g) = Pixels(size, gap, scale);
        var list = new List<DividerPlace>();
        int n = 0;
        foreach (var (split, box) in Walk(_root, area, g).Where(x => x.Node.Kids.Count > 0))
        {
            var spans = Spans(split, split.Across ? box.Width : box.Height, g);
            for (int i = 0; i < spans.Length - 1; i++)
            {
                int end = spans[i].At + spans[i].Length;
                var line = split.Across ? new Int32Rect(box.X + end, box.Y, g, box.Height) : new Int32Rect(box.X, box.Y + end, box.Width, g);
                list.Add(new(n, i, split.Across, Dips(line, scale)));
            }
            n++;
        }
        return list;
    }

    // the least length along one axis at which every tile inside keeps the smallest size (the shares stay as they are)
    private static double Need(Node n, bool across, Size min, int gap)
    {
        if (n.Kids.Count == 0) return across ? min.Width : min.Height;
        if (n.Across != across) return n.Kids.Max(k => Need(k, across, min, gap));
        double sum = n.Kids.Sum(k => k.Share);
        return n.Kids.Max(k => (Need(k, across, min, gap) + gap) * sum / k.Share) - gap;
    }

    /// <summary>Moves a divider so it starts at <paramref name="to"/> (DIPs, along its drag direction). Only the two
    /// neighbours change, and no tile in them goes below <paramref name="min"/> (an empty Size: they may close up).</summary>
    public void Move(DividerPlace divider, double to, Size size, double gap, double scale, Size min)
    {
        var (area, g) = Pixels(size, gap, scale);
        var (split, box) = Walk(_root, area, g).Where(x => x.Node.Kids.Count > 0).ElementAt(divider.Split);
        int i = divider.After;
        var spans = Spans(split, split.Across ? box.Width : box.Height, g);
        var least = min.IsEmpty ? default : new Size(Math.Ceiling(min.Width * scale), Math.Ceiling(min.Height * scale));
        int both = spans[i].Length + spans[i + 1].Length + 2 * g;   // the two slots
        int low = (int)Math.Ceiling(Need(split.Kids[i], split.Across, least, g)) + g;
        int high = both - (int)Math.Ceiling(Need(split.Kids[i + 1], split.Across, least, g)) - g;
        if (both <= 0 || low > high) return;
        int first = Math.Clamp((int)Math.Round(to * scale) - (split.Across ? box.X : box.Y) - spans[i].At + g, low, high);
        for (int k = 0; k < spans.Length; k++) split.Kids[k].Share = spans[k].Length + g;   // shares as pixels: the others stay exactly where they are
        split.Kids[i].Share = first;
        split.Kids[i + 1].Share = both - first;
    }

    /// <summary>Half-open, so neighbouring places never share a point (Rect.Contains takes both edges).</summary>
    public static bool Inside(Rect r, Point p) => p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;

    /// <summary>The thin strip at the very top of the tiles, the middle third of the width.</summary>
    public static Rect OnlyZone(IReadOnlyList<Rect> tiles)
    {
        var all = tiles.Aggregate(Rect.Empty, Rect.Union);
        return new Rect(all.X + all.Width / 3, all.Y, all.Width / 3, Math.Min(32, all.Height));
    }

    /// <summary>How near a side (a share of the tile's width or height) still counts as that side.</summary>
    private const double Near = 0.3;

    /// <summary>The side of a tile the point is at: the nearest one, if near enough (null: the middle, or outside).</summary>
    public static TileSide? SideAt(Rect tile, Point p)
    {
        if (!Inside(tile, p)) return null;
        double x = (p.X - tile.X) / tile.Width, y = (p.Y - tile.Y) / tile.Height;
        var (far, side) = new[] { (x, TileSide.Left), (1 - x, TileSide.Right), (y, TileSide.Top), (1 - y, TileSide.Bottom) }.MinBy(s => s.Item1);
        return far < Near ? side : null;
    }

    /// <summary>Where a drag of tile <paramref name="from"/> lands: a side of its own tile (its folder takes the other half), a
    /// side of another (it moves there) or another's middle (they swap). Its own middle: nowhere. The strip at the top
    /// (<see cref="OnlyZone"/>, with two tiles or more) wins over all: that tile alone stays.</summary>
    /// <param name="topCounts">False: as if there were no top strip (SnapDrag.TopCounts).</param>
    /// <param name="sideCounts">False: a press at a side of its own tile hasn't left it or pushed further yet (SnapDrag.SideCounts).</param>
    public static (TileDrop Drop, int Target, TileSide Side) DropAt(IReadOnlyList<Rect> tiles, int from, Point at, bool topCounts = true, bool sideCounts = true)
    {
        if (topCounts && tiles.Count > 1 && Inside(OnlyZone(tiles), at)) return (TileDrop.Only, from, default);
        for (int i = 0; i < tiles.Count; i++)
        {
            if (!Inside(tiles[i], at)) continue;
            if (SideAt(tiles[i], at) is { } side) { if (i != from || sideCounts) return (TileDrop.Edge, i, side); }
            else if (i != from) return (TileDrop.Swap, i, default);
            break;
        }
        return (TileDrop.None, -1, default);
    }
}
