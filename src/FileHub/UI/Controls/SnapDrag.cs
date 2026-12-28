/// <summary>The drag of a tile (or of a lone picture or video, which snaps it beside its folder): whether a press may become one, when it does, and which zones count. Plain logic, self-tested.</summary>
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
    private Rect _top, _tile;
    private TileSide? _side;
    /// <summary>The top "only this one" strip counts: a press that started in it has to leave it once first, so a
    /// short drag there never closes the other tiles. Stays after the release, for the drop.</summary>
    public bool TopCounts { get; private set; } = true;
    /// <summary>The sides of the pressed tile: a press that started at one counts once the pointer leaves it or has gone
    /// <see cref="Start"/> further toward that side (moving along it or away adds no tile there).</summary>
    public bool SideCounts { get; private set; } = true;

    /// <summary>A single press in the middle (not an edge zone, not uosc's controls or an open menu of its) can become a
    /// drag; on a picture zoomed past its tile only with Alt, so dragging it still pans.</summary>
    public static bool CanArm(int clicks, bool inMiddle, bool menuOpen, bool zoomed, bool alt) => clicks == 1 && inMiddle && !menuOpen && (!zoomed || alt);

    /// <param name="top">The top strip, in the points' units (none: not tiled).</param>
    /// <param name="tile">The pressed tile, in the same units.</param>
    public void Arm(Point at, Rect? top = null, Rect? tile = null)
    {
        _from = at; State = Phase.Armed;
        _top = top ?? Rect.Empty;
        TopCounts = !TileLayout.Inside(_top, at);
        _tile = tile ?? Rect.Empty;
        _side = TileLayout.SideAt(_tile, at);
        SideCounts = _side == null;
    }
    public void Reset() => State = Phase.Idle;

    /// <summary>True when the move is the drag's (the press's own handling leaves it alone).</summary>
    public bool Move(Point at, double scale)
    {
        if (State != Phase.Idle && !TileLayout.Inside(_top, at)) TopCounts = true;
        double toward = _side switch { TileSide.Left => _from.X - at.X, TileSide.Right => at.X - _from.X, TileSide.Top => _from.Y - at.Y, TileSide.Bottom => at.Y - _from.Y, _ => 0 };
        if (State != Phase.Idle && (TileLayout.SideAt(_tile, at) != _side || toward >= Start * scale)) SideCounts = true;
        if (State == Phase.Armed && (at - _from).Length >= Start * scale) State = Phase.Dragging;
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
}
