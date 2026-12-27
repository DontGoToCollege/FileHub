using FileHub.UI.Common;

namespace FileHub.Core;

/// <summary>Self-checks for the Explorer pane's sizes, at pane widths from 640 to 3440.</summary>
public static partial class SelfTest
{
    private static void SizingPaneChecks()
    {
        double[] widths = [640, 820, 1000, 1280, 1920, 3440];
        Eq("panes: the navigation pane leaves the list most of the room", () => widths.All(w => Sizing.NavPaneMax(w) >= Sizing.NavPaneMin && Sizing.NavPaneMax(w) <= w / 2), true);
        Eq("panes: a navigation pane set wide on a big screen gives way", () => $"{Math.Min(900, Sizing.NavPaneMax(640))} {Math.Min(900, Sizing.NavPaneMax(3440))}", "256 900");
        Eq("panes: navigation names end inside the tree, deep ones keep a width", () => $"{Sizing.NavRowMax(208, 0)} {Sizing.NavRowMax(208, 4)} {Sizing.NavRowMax(208, 12)}", "172 108 100");
        // the bar's three looks as measured with groups on, about
        double[] bar = [1090, 780, 590];
        Eq("panes: command bar look at each width", () => string.Join(" ", widths.Select(w => Sizing.BarLevel(w - 16, 3, l => bar[l]))), "2 1 1 0 0 0");
        Eq("panes: command bar never wider than its room", () => Enumerable.Range(640, 2801).All(w => bar[Sizing.BarLevel(w - 16, 3, l => bar[l])] <= w - 16), true);
        Eq("panes: labels stay while they fit", () => Sizing.BarLevel(800, 3, _ => 790), 0);
        Eq("panes: search box", () => string.Join(" ", widths.Select(w => Sizing.SearchWidth(w, false))) + " tile " + Sizing.SearchWidth(400, true), "170 205 250 280 280 280 tile 120");
        // 225: the two indexing buttons
        Eq("panes: status text keeps room beside the indexing text", () => widths.All(w => w - 24 - Sizing.IndexTextMax(w) - 10 - 225 >= 150), true);
    }
}
