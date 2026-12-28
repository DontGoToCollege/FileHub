namespace FileHub.UI.Common;

/// <summary>The Explorer pane's sizes at any window width: the navigation pane and its rows, the search box, the command and status bars.</summary>
public static partial class Sizing
{
    public const double NavPaneMin = 140, NavPaneShare = 0.4;

    /// <summary>The widest the navigation pane shows in a pane this wide: the file list keeps the rest.</summary>
    public static double NavPaneMax(double pane) => pane > 0 && double.IsFinite(pane) ? Math.Max(NavPaneMin, pane * NavPaneShare) : double.PositiveInfinity;

    /// <summary>A navigation row's widest (icon, name, sleep mark) in a tree showing <paramref name="view"/>. 36 is the expander and
    /// margins and 16 one level's indent (the TreeViewItem style). Deep folders keep 100, and the tree scrolls sideways to them.</summary>
    public static double NavRowMax(double view, int depth) => view > 0 ? Math.Max(100, view - 36 - 16 * depth) : double.PositiveInfinity;

    public static double SearchWidth(double pane, bool tile) => tile ? Math.Clamp(pane * 0.3, 60, 170) : Math.Clamp(pane * 0.25, 170, 280);

    /// <summary>The indexing text's widest on the status bar: the folder's own status keeps room beside it and its buttons.</summary>
    public static double IndexTextMax(double pane) => Math.Max(0, pane * 0.3);

    /// <summary>The first of the command bar's looks (0 = the fullest) that fits, else the last. <paramref name="need"/> puts a look on
    /// and returns its width; the look returned is the one left on.</summary>
    public static int BarLevel(double room, int levels, Func<int, double> need)
    {
        int level = 0;
        while (need(level) > room && level < levels - 1) level++;
        return level;
    }

    /// <summary>The space map's side list: a bit over a quarter of the window, leaving the map most of it.</summary>
    public static double SpaceMapList(double window) => Math.Clamp(Math.Round(window * 0.28), 220, 340);
}
