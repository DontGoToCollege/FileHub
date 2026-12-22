namespace FileHub.UI.Common;

/// <summary>Copy/Send's favourite folders as plain logic: what "Add to favourites" adds and how the paths are shown.</summary>
public static class Favourites
{
    /// <summary>One folder or several right-clicked: those. A file among them, or empty space: the current folder.
    /// Virtual places ("::…") are never added.</summary>
    public static List<string> Targets(IReadOnlyList<(string Path, bool IsDir, bool Real)> items, string? folder)
    {
        IEnumerable<string> picked = items.Count > 0 && items.All(i => i.IsDir)
            ? items.Where(i => i.Real).Select(i => i.Path)
            : folder != null ? new[] { folder } : Array.Empty<string>();
        return picked.Where(p => !p.StartsWith("::")).ToList();
    }

    public static string AddText(IReadOnlyList<string> targets, IReadOnlyList<string> fresh, Func<string, string> name)
    {
        if (targets.Count == 0) return "Add this folder to favourites";
        if (fresh.Count == 0) return targets.Count == 1 ? $"{name(targets[0])} is already a favourite" : "These folders are already favourites";
        if (targets.Count == 1) return $"Add {name(targets[0])} to favourites";
        int had = targets.Count - fresh.Count;
        return (fresh.Count == 1 ? $"Add {name(fresh[0])} to favourites" : $"Add {fresh.Count} folders to favourites") + (had > 0 ? $" ({had} already there)" : "");
    }

    /// <summary>A menu header: WPF reads "_" as an access key, so it's doubled.</summary>
    public static string Header(string text) => text.Replace("_", "__");

    /// <summary>Path → how to show it. Two that would shorten to the same text are both shown whole.</summary>
    public static Dictionary<string, string> Labels(IEnumerable<string> paths, int max = 60)
    {
        var all = paths.Distinct(StringComparer.OrdinalIgnoreCase).Select(p => (Path: p, Short: Shorten(p, max))).ToList();
        var clash = all.GroupBy(x => x.Short, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return all.ToDictionary(x => x.Path, x => clash.Contains(x.Short) ? x.Path : x.Short, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>"C:\\…\\last\\folders": the drive (or \\\\server\\share) and as many of the last folders as fit, one at least.</summary>
    public static string Shorten(string path, int max)
    {
        if (path.Length <= max) return path;
        bool unc = path.StartsWith(@"\\");
        var parts = path.TrimStart('\\').TrimEnd('\\').Split('\\');
        int head = unc ? 2 : 1;
        if (parts.Length <= head + 1) return path;
        string start = (unc ? @"\\" : "") + string.Join('\\', parts.Take(head)) + @"\…";
        string tail = @"\" + parts[^1];
        for (int i = parts.Length - 2; i > head && start.Length + tail.Length + parts[i].Length + 1 <= max; i--) tail = @"\" + parts[i] + tail;
        return start.Length + tail.Length < path.Length ? start + tail : path;
    }
}
