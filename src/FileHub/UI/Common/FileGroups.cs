namespace FileHub.UI.Common;

/// <summary>Explorer's "Group by": which group a file falls in, and the groups' order (rank, then label).</summary>
public static class FileGroups
{
    public static readonly (string Key, string Label)[] All =
    {
        ("Name", "Name"), ("Modified", "Date modified"), ("Created", "Date created"), ("Type", "Type"), ("Size", "Size"), ("Extension", "Extension"),
    };

    public static bool IsKnown(string? key) => All.Any(a => string.Equals(a.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>The grouping for a key, or null for none / an unknown key.</summary>
    public static Func<FileItem, (int Rank, string Label)>? For(string? key)
    {
        if (!IsKnown(key)) return null;
        var now = DateTime.Now;
        return key!.ToLowerInvariant() switch
        {
            "name" => i => ByName(i.Name),
            "modified" => i => ByDate(i.ModifiedUtc.ToLocalTime(), now),
            "created" => i => ByDate(i.CreatedUtc.ToLocalTime(), now),
            "type" => i => (0, string.IsNullOrEmpty(i.TypeName) ? "Unknown" : i.TypeName),
            "size" => i => BySize(i),
            _ => i => i.IsDirectory ? (0, "Folders") : string.IsNullOrEmpty(i.Extension) ? (2, "No extension") : (1, i.Extension.TrimStart('.').ToUpperInvariant()),
        };
    }

    private static (int, string) ByName(string name)
    {
        char c = name.Length > 0 ? char.ToUpperInvariant(name[0]) : ' ';
        if (char.IsDigit(c)) return (0, "0–9");
        if (char.IsLetter(c)) return (1, c.ToString());
        return (2, "Other");
    }

    internal static (int, string) ByDate(DateTime t, DateTime now)
    {
        var today = now.Date;
        var weekStart = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));   // Monday
        var monthStart = new DateTime(today.Year, today.Month, 1);
        if (t >= today.AddDays(1)) return (0, "In the future");
        if (t >= today) return (1, "Today");
        if (t >= today.AddDays(-1)) return (2, "Yesterday");
        if (t >= weekStart) return (3, "Earlier this week");
        if (t >= weekStart.AddDays(-7)) return (4, "Last week");
        if (t >= monthStart) return (5, "Earlier this month");
        if (t >= monthStart.AddMonths(-1)) return (6, "Last month");
        if (t >= new DateTime(today.Year, 1, 1)) return (7, "Earlier this year");
        return (8, "A long time ago");
    }

    private static (int, string) BySize(FileItem i)
    {
        if (i.IsDirectory || i.IsVirtual) return (0, "Folders");
        long s = i.Size;
        return s switch
        {
            0 => (1, "Empty"),
            < 16L << 10 => (2, "Tiny (under 16 KB)"),
            < 1L << 20 => (3, "Small (16 KB – 1 MB)"),
            < 128L << 20 => (4, "Medium (1 – 128 MB)"),
            < 1L << 30 => (5, "Large (128 MB – 1 GB)"),
            < 4L << 30 => (6, "Huge (1 – 4 GB)"),
            _ => (7, "Gigantic (over 4 GB)"),
        };
    }
}
