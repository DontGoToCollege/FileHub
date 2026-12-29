namespace FileHub.Core.Search;

/// <summary>One level of a sort (a SortFields key and its order): the first is the sort, later ones break its ties.</summary>
public sealed record SortLevel(string Key, bool Descending)
{
    /// <summary>The levels of a sort: the first, then the others, each column once; never empty.</summary>
    public static SortLevel[] Of(string key, bool descending, IEnumerable<SortLevel>? then = null) =>
        (then ?? Enumerable.Empty<SortLevel>()).Prepend(new SortLevel(key, descending)).Where(l => !string.IsNullOrEmpty(l?.Key))
            .DistinctBy(l => l.Key, StringComparer.OrdinalIgnoreCase).DefaultIfEmpty(new SortLevel("Name", false)).ToArray();

    /// <summary>The levels after the first, as they are saved; null when there is one.</summary>
    public static List<SortLevel>? Then(IReadOnlyList<SortLevel> sort) => sort.Count > 1 ? sort.Skip(1).ToList() : null;

    /// <summary>Shift+click on a column: not yet a level, it is added last in its usual order; already one, it flips where it is.</summary>
    public static SortLevel[] ShiftClick(IReadOnlyList<SortLevel> sort, string key)
    {
        bool has = sort.Any(l => string.Equals(l.Key, key, StringComparison.OrdinalIgnoreCase));
        var levels = sort.Select(l => string.Equals(l.Key, key, StringComparison.OrdinalIgnoreCase) ? l with { Descending = !l.Descending } : l);
        return (has ? levels : levels.Append(new SortLevel(key, SortFields.StartDescending(key)))).ToArray();
    }

    /// <summary>Ascending or Descending: the first level's order; the others stay.</summary>
    public static SortLevel[] Ordered(IReadOnlyList<SortLevel> sort, bool descending) => Of(sort[0].Key, descending, sort.Skip(1));
}
