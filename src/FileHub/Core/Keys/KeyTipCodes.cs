namespace FileHub.Core.Keys;

/// <summary>
/// The key tip badges of what has no action: one key each while they last, left hand first, and two keys for files, folders
/// and drives, starting with a right-hand letter. Never a key an action of the area answers to.
/// </summary>
public static class KeyTipCodes
{
    // left hand (home row, top, bottom, digits), then the right hand's
    public const string Keys = "ASDFGQWERTZXCVB12345" + "JKLHUIOPNMY67890";
    private const string Firsts = "HJKLUIOPNMY", Seconds = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    /// <summary>
    /// Codes for <paramref name="others"/> controls and <paramref name="items"/> files, none the start of another, so a press
    /// never has to wait for a second one. <paramref name="taken"/>: the area's own keys. Past the letters there are, the
    /// lists are shorter than asked.
    /// </summary>
    public static (string[] Others, string[] Items) For(int others, int items, IReadOnlySet<string> taken)
    {
        var pool = Keys.Select(c => c.ToString()).Where(k => !taken.Contains(k)).ToList();
        var firsts = Firsts.Select(c => c.ToString()).Where(pool.Contains).ToList();
        if (firsts.Count == 0) firsts = pool;
        int prefixes = 0;
        // the fewest first letters that leave room for every pair
        while (prefixes < firsts.Count && items + Math.Max(0, others - (pool.Count - prefixes)) > prefixes * Seconds.Length) prefixes++;
        var reserved = firsts.Take(prefixes).ToHashSet();
        var singles = pool.Where(k => !reserved.Contains(k)).ToList();
        var pairs = firsts.Take(prefixes).SelectMany(a => Seconds.Select(b => a + b)).ToList();
        var own = singles.Take(others).ToList();
        var files = pairs.Take(items).ToArray();
        own.AddRange(pairs.Skip(files.Length).Take(others - own.Count));
        return (own.ToArray(), files);
    }
}
