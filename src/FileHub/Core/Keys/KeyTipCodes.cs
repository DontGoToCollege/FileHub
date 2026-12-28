namespace FileHub.Core.Keys;

/// <summary>What the key tip badges say: one key each while they last, left hand first, then two keys.</summary>
public static class KeyTipCodes
{
    // left hand (home row, top, bottom, digits), then the right hand's
    public const string Keys = "ASDFGQWERTZXCVB12345" + "JKLHUIOPNMY67890";

    /// <summary>
    /// <paramref name="count"/> codes, none the start of another, so a press never has to wait for a second one. When 36
    /// single keys aren't enough, the last (right-hand) ones become the first letter of pairs. At most 36 × 36.
    /// </summary>
    public static string[] For(int count)
    {
        int n = Keys.Length;
        count = Math.Clamp(count, 0, n * n);
        int firsts = count <= n ? 0 : (count - n + n - 2) / (n - 1);
        var singles = Keys[..(n - firsts)].Select(c => c.ToString());
        var pairs = Keys[(n - firsts)..].SelectMany(a => Keys.Select(b => $"{a}{b}"));
        return singles.Concat(pairs).Take(count).ToArray();
    }
}
