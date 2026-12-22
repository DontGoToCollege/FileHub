namespace FileHub.UI.Common;

/// <summary>A drive's free and total bytes (This PC's Space column), and This PC's two sorts.</summary>
public sealed record DriveSpace(long Free, long Total)
{
    public double FreeShare => Total > 0 ? Math.Clamp((double)Free / Total, 0, 1) : 0;
    public double UsedPercent => 100 * (1 - FreeShare);
    /// <summary>Under 20% of the drive is free.</summary>
    public bool IsLow => Total > 0 && FreeShare < 0.2;

    private static char Letter(string path) => path.Length is 2 or 3 && path[1] == ':' ? char.ToUpperInvariant(path[0]) : '\0';

    /// <summary>By drive letter; what has no letter (a phone) goes last in either order.</summary>
    public static int CompareLetters(string a, string b, bool descending)
    {
        char x = Letter(a), y = Letter(b);
        if (x == 0 || y == 0) return (x == 0 ? 1 : 0) - (y == 0 ? 1 : 0);
        return descending ? y - x : x - y;
    }

    /// <summary>By free share, fullest first; an unknown size goes last in either order.</summary>
    public static int CompareFree(DriveSpace? a, DriveSpace? b, bool descending)
    {
        if (a is not { Total: > 0 } || b is not { Total: > 0 }) return (a is { Total: > 0 } ? 0 : 1) - (b is { Total: > 0 } ? 0 : 1);
        return (descending ? -1 : 1) * a.FreeShare.CompareTo(b.FreeShare);
    }
}
