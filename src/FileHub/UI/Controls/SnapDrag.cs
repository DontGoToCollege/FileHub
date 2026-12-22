/// <summary>The drag that snaps a picture or video beside its folder: whether a press may become one, when it does, and where letting go puts it. Plain logic, self-tested.</summary>
using System.Windows;

namespace FileHub.UI.Controls;

public sealed class SnapDrag
{
    /// <summary>How far (DIP) a press has to travel before it's a drag, so a click or a shaky hand never snaps.</summary>
    public const double Start = 24;

    /// <summary>Armed: pressed, not yet a drag. Cancelled: it was one; the button's release still belongs to it.</summary>
    public enum Phase { Idle, Armed, Dragging, Cancelled }
    public Phase State { get; private set; }
    private Point _from;
    private Rect _top, _side;
    /// <summary>The top-middle "only this one" zone counts: a press that started in it has to leave it once first, so a
    /// short drag there never closes the other tiles. Stays after the release, for the drop.</summary>
    public bool TopCounts { get; private set; } = true;
    /// <summary>The same for the own tile's side areas (tiled): a press that started in one adds no tile there.</summary>
    public bool SideCounts { get; private set; } = true;

    /// <summary>A single press in the middle (not an edge zone, not uosc's controls or an open menu of its) can become a
    /// drag; on a picture zoomed past its tile only with Alt, so dragging it still pans.</summary>
    public static bool CanArm(int clicks, bool inMiddle, bool menuOpen, bool zoomed, bool alt) => clicks == 1 && inMiddle && !menuOpen && (!zoomed || alt);

    /// <param name="top">The top-middle zone, in the points' units (none: not tiled).</param>
    /// <param name="tile">The pressed tile, in the same units (none: not tiled).</param>
    public void Arm(Point at, Rect? top = null, Rect? tile = null)
    {
        _from = at; State = Phase.Armed;
        _top = top ?? Rect.Empty;
        TopCounts = !TileLayout.Inside(_top, at);
        _side = tile is { } t ? TileLayout.SideAt(t, at) : Rect.Empty;
        SideCounts = _side.IsEmpty;
    }
    public void Reset() => State = Phase.Idle;

    /// <summary>True when the move is the drag's (the press's own handling leaves it alone). It starts sideways; a way up
    /// or down only counts once the pointer is over another tile (<paramref name="overOther"/>), where it can swap.</summary>
    public bool Move(Point at, double scale, bool overOther)
    {
        if (State != Phase.Idle && !TileLayout.Inside(_top, at)) TopCounts = true;
        if (State != Phase.Idle && !TileLayout.Inside(_side, at)) SideCounts = true;
        if (State == Phase.Armed)
        {
            var by = at - _from;
            if (Math.Abs(by.X) >= Start * scale || overOther && by.Length >= Start * scale) State = Phase.Dragging;
        }
        return State is Phase.Dragging or Phase.Cancelled;
    }

    /// <summary>Esc, a right click, the file or the layout changing.</summary>
    public void Cancel() => State = State is Phase.Dragging or Phase.Cancelled ? Phase.Cancelled : Phase.Idle;

    /// <summary>The release: true when the press had become a drag (so it's no click).</summary>
    public bool Up()
    {
        bool dragged = State is Phase.Dragging or Phase.Cancelled;
        State = Phase.Idle;
        return dragged;
    }

    /// <summary>Where letting go lands (TileLayout.DropAt); beside its folder only while the window has room for one more tile.</summary>
    public static (TileDrop Drop, int Target) Target(IReadOnlyList<Rect> tiles, int from, Point at, bool roomForOne, bool topCounts = true, bool sideCounts = true)
    {
        var d = TileLayout.DropAt(tiles, from, at, topCounts, sideCounts);
        return !roomForOne && d.Drop is TileDrop.Before or TileDrop.After ? (TileDrop.None, -1) : d;
    }
}
