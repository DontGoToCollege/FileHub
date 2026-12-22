/// <summary>The snap layout's limits: which tile keeps the sound, and when videos dropping frames get one of them paused. Plain logic, self-tested.</summary>
namespace FileHub.UI.Controls;

public static class TileRules
{
    /// <summary>Which tile keeps its sound: of those making any, the one that asked for it last (-1: none makes any).</summary>
    public static int KeepSound(IReadOnlyList<(bool Sounding, long Asked)> tiles)
    {
        int keep = -1;
        for (int i = 0; i < tiles.Count; i++)
            if (tiles[i].Sounding && (keep < 0 || tiles[i].Asked > tiles[keep].Asked)) keep = i;
        return keep;
    }
}

/// <summary>Ticked about once a second with every player's count of dropped frames. More than 30 a second together for 3 s:
/// the playing one used longest ago is to be paused, and again after 3 more. The last one playing is left alone: a single
/// video dropping frames is just that video.</summary>
public sealed class DropGuard
{
    private Dictionary<object, long> _counts = new();
    private int _over;

    public object? Tick(IReadOnlyList<(object Player, long Dropped, bool Playing, long Used)> players, double seconds)
    {
        long dropped = 0;
        // a count that fell started again with a new file
        foreach (var p in players)
            if (_counts.TryGetValue(p.Player, out long was) && p.Dropped > was) dropped += p.Dropped - was;
        _counts = players.ToDictionary(p => p.Player, p => p.Dropped);   // nothing kept of a closed tile
        // a long gap (FileHub or the PC stood still) says nothing about the videos
        if (seconds > 2 || dropped <= 30 * seconds) { _over = 0; return null; }
        if (++_over < 3) return null;
        _over = 0;
        var playing = players.Where(p => p.Playing).ToList();
        return playing.Count < 2 ? null : playing.MinBy(p => p.Used).Player;
    }
}
