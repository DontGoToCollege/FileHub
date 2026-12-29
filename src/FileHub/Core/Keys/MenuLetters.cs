using FileHub.Core.Settings;

namespace FileHub.Core.Keys;

/// <summary>
/// The letter of every entry in a menu: an action's is its key in the menu's area (<see cref="AreaKeys"/>), any other
/// entry's comes from its name, never one an action of the area answers to. Never one twice in a level. Ids are the
/// entry's command, or its label without spaces; "#…" marks a list that varies, "win:…" a Windows entry.
/// </summary>
public static class MenuLetters
{
    public sealed record Entry(string Id, string Label, bool Varying = false, bool Enabled = true, string? Key = null);

    private const string Left = "QWERTASDFGZXCVB", Right = "YUIOPHJKLNM", Digits = "12345";
    private const string ListDigits = "1234567890";

    private static readonly string[] Spare = Left.Select(c => c.ToString()).Concat(Left.Select(c => "Shift+" + c))
        .Concat((Right + Digits).Select(c => c.ToString())).Concat(Right.Select(c => "Shift+" + c)).ToArray();

    /// <summary>A bare letter or digit, or one with Shift: a menu takes these even with no entry for them.</summary>
    public static bool IsMenuKey(string gesture)
    {
        var key = gesture.StartsWith("Shift+", StringComparison.Ordinal) ? gesture[6..] : gesture;
        return key.Length == 1 && char.IsAsciiLetterOrDigit(key[0]) || key == "Oem3";
    }

    /// <summary>The letter of a sort (or "Ascending", "Descending") in Sort by: the key its Ctrl+Alt hotkey ends with.</summary>
    public static string Sort(string field)
    {
        var keys = new[] { AppSettings.Current.Explorer.SortHotkeys.GetValueOrDefault(field, ""), Shortcuts.Get($"sort.{field}~2") };
        foreach (var k in keys) if (k.StartsWith("Ctrl+Alt+", StringComparison.Ordinal) && k.Length == 10) return k[9..];
        return keys.FirstOrDefault(k => k.Length > 0) ?? "";
    }

    /// <summary>The field a sort entry sorts by, or null.</summary>
    public static string? SortField(string id) => id.StartsWith("#sort.", StringComparison.Ordinal) ? id[6..] : id == "sortasc" ? "Ascending" : id == "sortdesc" ? "Descending" : null;

    /// <summary>One level's letters as gestures, "" for none. A greyed action keeps its letter; other greyed entries have none.</summary>
    public static string[] Assign(IReadOnlyList<Entry> level, Area? area)
    {
        var got = Enumerable.Repeat("", level.Count).ToArray();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Take(int i, IEnumerable<string> wanted)
        {
            foreach (var k in wanted) if (got[i].Length == 0 && k.Length > 0 && used.Add(k)) got[i] = k;
        }
        // the owner's own keys first; "" means none
        var set = new bool[level.Count];
        var owner = AppSettings.Current.General.MenuKeys;
        for (int i = 0; i < level.Count; i++)
        {
            if (!owner.TryGetValue(level[i].Key ?? MenuCatalog.KeyFor(level[i].Id, level[i].Label), out var k)) continue;
            Take(i, new[] { k });
            set[i] = k.Length == 0 || got[i] == k;   // two entries of a level given the same key: the second keeps its usual one
        }
        for (int i = 0; i < level.Count; i++)
        {
            if (set[i]) continue;
            if (area is { } a && AreaKeys.ForEntry(a, level[i].Id) is { } action) Take(i, new[] { AreaKeys.Letter(a, action) });
            else if (SortField(level[i].Id) is { } field) Take(i, new[] { Sort(field) });
        }
        // the leftover letters: none that does something in the area
        var taken = area is { } x ? AreaKeys.Taken(x) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<string> Free(IEnumerable<string> keys) => keys.Where(k => !taken.Contains(k));
        bool Own(Entry e) => area is { } a && AreaKeys.ForEntry(a, e.Id) != null || SortField(e.Id) != null;
        IEnumerable<int> Open(Func<Entry, bool> which) => Enumerable.Range(0, level.Count).Where(i => !set[i] && got[i].Length == 0 && level[i].Enabled && !Own(level[i]) && which(level[i]));
        static bool Numbered(Entry e) => e.Varying || e.Id == "fav.choose";
        static bool Windows(Entry e) => e.Id.StartsWith("win:", StringComparison.Ordinal);

        // the owner's own lists (and "Choose folder" among the destinations) are numbered, also where a digit is an action's
        // key outside menus: a menu lets nothing outside it run
        foreach (int i in Open(Numbered)) Take(i, ListDigits.Select(c => c.ToString()));
        foreach (int i in Open(e => !e.Varying && !Windows(e))) Take(i, Free(FromName(level[i].Label).Concat(Spare)));
        foreach (int i in Open(e => e.Varying)) Take(i, Free(Spare));
        foreach (int i in Open(Windows)) Take(i, Free(FromName(level[i].Label).Concat(Spare)));
        return got;
    }

    /// <summary>The first letters of the words, then the other letters, then the same with Shift; left hand before right.</summary>
    private static IEnumerable<string> FromName(string label)
    {
        var words = label.ToUpperInvariant().Split(new[] { ' ', '-', '_', '/', '(', '.' }, StringSplitOptions.RemoveEmptyEntries);
        var letters = words.Select(w => w[0]).Concat(words.SelectMany(w => w)).Where(char.IsAsciiLetterUpper).Distinct().ToList();
        var ordered = letters.Where(Left.Contains).Concat(letters.Where(Right.Contains)).Select(c => c.ToString()).ToList();
        return ordered.Concat(ordered.Select(c => "Shift+" + c));
    }
}
