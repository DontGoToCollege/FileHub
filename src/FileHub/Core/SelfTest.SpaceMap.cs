/// <summary>Self-checks of the space map's math: the squarified layout, gathering tiny blocks, nesting, the side list and the cushion picture.</summary>
using System.IO;
using System.Windows;
using FileHub.Core.Indexing;
using FileHub.UI.Common;
using FileHub.UI.Tools;

namespace FileHub.Core;

public static partial class SelfTest
{
    private static void SpaceMapChecks()
    {
        // a 600 x 400 map of: big\ (two videos), one document, 2000 tiny logs
        var ix = new FileIndex(16);
        int root = ix.AddRoot(@"C:\"), big = ix.Add("big", root, 0, 0, 0, FileAttributes.Directory);
        ix.Add("a.mkv", big, 500_000, 0, 0, FileAttributes.Normal);
        ix.Add("b.MP4", big, 200_000, 0, 0, FileAttributes.Normal);
        ix.Add("doc.pdf", root, 299_998, 0, 0, FileAttributes.Normal);
        ix.Add("empty.txt", root, 0, 0, 0, FileAttributes.Normal);
        for (int i = 0; i < 2000; i++) ix.Add($"t{i}.log", root, 1, 0, 0, FileAttributes.Normal);
        var cells = Treemap.Layout(ix, root, new Size(600, 400));
        var own = cells.Where(c => c.Parent == null).ToList();
        static double Area(IEnumerable<Treemap.Cell> of) => of.Sum(c => c.Rect.Width * c.Rect.Height);
        static int Overlaps(List<Treemap.Cell> of) => of.SelectMany((a, i) => of.Skip(i + 1), (a, b) => Rect.Intersect(a.Rect, b.Rect))
            .Count(x => !x.IsEmpty && x.Width > 0.01 && x.Height > 0.01);

        Eq("space map: tiny files are one block, empty ones none", () => string.Join(", ", own.Select(c => $"{c.Name} {c.Size}")), "big 700000, doc.pdf 299998, 2,000 smaller items 2000");
        Eq("space map: blocks fill the area by size, none overlapping", () => $"{Math.Round(Area(own))} {Math.Round(Area(own.Take(1)) / Area(own), 3)} {Overlaps(own)}", "240000 0.699 0");
        Eq("space map: what's in a folder stays inside it, under its name", () =>
        {
            var folder = own[0]; var inside = cells.Where(c => c.Parent == folder).ToList();
            var room = new Rect(folder.Rect.X, folder.Rect.Y + Treemap.Header - 0.01, folder.Rect.Width + 0.01, folder.Rect.Height - Treemap.Header + 0.02);
            return $"{folder.Expanded} {inside.Count} {inside.All(c => room.Contains(c.Rect) && c.Top == folder)} {Overlaps(inside)} {inside[0].PathFrom(@"C:\")}";
        }, @"True 2 True 0 C:\big\a.mkv");
        Eq("space map: the smaller items block stands for its folder", () => own[2].PathFrom(@"C:\"), @"C:\");
        Eq("space map: a single tiny file keeps its own block", () =>
        {
            var one = new FileIndex(16);
            int r = one.AddRoot(@"D:\");
            one.Add("huge", r, 1_000_000, 0, 0, FileAttributes.Normal);
            one.Add("speck", r, 100, 0, 0, FileAttributes.Normal);
            return string.Join(", ", Treemap.Layout(one, r, new Size(600, 400)).Select(c => c.Name));
        }, "huge, speck");
        Eq("space map: colours by type", () => string.Join(",", new[] { "a.MKV", "b.jpg", "c.flac", "d.pdf", "e.7z", "f.cs", "g.exe", "noext" }.Select(n => Treemap.KindOf(n))), "0,1,2,3,4,5,6,7");
        Eq("space map: the side list, largest first", () =>
        {
            var (children, total) = Treemap.ChildrenOf(ix, root);
            return $"{children.Count} {total} {children[0].Name} {children[1].Name} {children[2].Size}";
        }, "2002 1001998 big doc.pdf 1");
        Eq("space map: a cushion is lit from the upper left, darkest away from it", () =>
        {
            var one = new FileIndex(16);
            int r = one.AddRoot(@"D:\");
            one.Add("only.mkv", r, 100, 0, 0, FileAttributes.Normal);
            var px = Treemap.Pixels(Treemap.Layout(one, r, new Size(100, 100)), 100, 100, 1, true);
            int Blue(int x, int y) => px[y * 100 + x] & 255;
            return $"{Blue(30, 30) > Blue(70, 70)} {Blue(50, 50) > Blue(99, 99)} {px.Count(p => p == 0x202020)}";
        }, "True True 0");
        // the header, drives, footer and title take about 220 DIPs of the height
        Eq("space map: room for the map and the list on every screen", () => string.Join(" ", Sizing.TestScreens.Where(s =>
        {
            double w = Math.Min(1180, s.Work.Width / s.Scale), h = Math.Min(760, s.Work.Height / s.Scale);
            return w - 24 - 8 - Sizing.SpaceMapList(w) < 300 || h - 220 < 250;
        }).Select(s => $"{s.Width}x{s.Height}@{s.Scale}")), "");
    }
}
