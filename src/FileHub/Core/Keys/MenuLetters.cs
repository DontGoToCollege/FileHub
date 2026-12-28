using FileHub.Core.Settings;

namespace FileHub.Core.Keys;

/// <summary>
/// The letter of every entry in a menu: an action's usual one, else one from its name, left hand only. Never one twice in
/// a level. Ids are the entry's command, or its label without spaces; "#…" marks a list that varies, "win:…" a Windows entry.
/// </summary>
public static class MenuLetters
{
    public sealed record Entry(string Id, string Label, bool Varying = false, bool Enabled = true);

    private const string Left = "QWERTASDFGZXCVB";
    private static readonly string[] Digits = { "1", "2", "3", "4", "5" };
    private static readonly string[] Spare = Left.Select(c => c.ToString()).Concat(Left.Select(c => "Shift+" + c)).Concat(Digits).ToArray();

    /// <summary>Every key a menu takes (a bare one with no entry does nothing).</summary>
    public static readonly HashSet<string> Keys = new(Spare, StringComparer.OrdinalIgnoreCase);

    /// <summary>One action keeps one letter in every menu.</summary>
    private static readonly Dictionary<string, string> Usual = Table(
        ("E", "open view restore markuptools play pause expandgroups"), ("Shift+E", "newtab restoreall edittext"),
        ("W", "newwindow openwith new win:new newsignature"), ("Shift+W", "showmoreoptions devicemore"),
        ("X", "cut zipextract"), ("Shift+X", "contextmenu"),
        ("C", "copy copyimage copyto fav.choose collapsegroups screenshot"), ("Shift+C", "copypath copylinkaddress"),
        ("V", "paste pasteinto"), ("Shift+V", "viewtree"),
        ("Q", "properties documentproperties"), ("Shift+Q", "checksums checksumsandcompare"),
        ("D", "delete deletemarkup view6 tree.view6 sortdesc speed fav.addprogram"), ("Shift+D", "findduplicates"),
        ("R", "rename refresh rotateright underline fav.remove"), ("Shift+R", "rotateleft print"),
        ("S", "copysend sendto subtitles save"), ("Shift+S", "pin pintostart unpinfromstart slideshow"),
        ("T", "openterminal newfile win:.txt mute strikethrough"), ("Shift+T", "timeperpicture"),
        ("F", "openhub convertto newfolder win:newfolder fullwindow backtofiles find"), ("Shift+F", "spacemap fullscreen leavefullscreen"),
        ("B", "compare crop emptybin"), ("Shift+B", "mergepdfs"),
        ("Z", "compress snapleft undo"), ("Shift+Z", "redo"),
        ("A", "showinexplorer sortby selectall sortasc audiotrack fav.add"), ("Shift+A", "sorttree showinfolder openfolder openfilelocation fav.addself"),
        ("G", "colourtag groupby highlight"), ("Shift+G", "grouptree"),
        ("1", "compress.7z view1 tree.view1"), ("2", "compress.lock view2 tree.view2"), ("3", "view3 tree.view3"), ("4", "view4 tree.view4"), ("5", "view5 tree.view5"),
        ("X", "snapright"));

    private static Dictionary<string, string> Table(params (string Letter, string Ids)[] rows)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (letter, ids) in rows) foreach (var id in ids.Split(' ')) map.Add(id, letter);
        return map;
    }

    /// <summary>The letter an action has in every menu: the owner's, else FileHub's usual one; "" when it comes from its name.</summary>
    public static string Get(string id) => AppSettings.Current.General.MenuLetters.TryGetValue(id, out var v) ? v : Usual.GetValueOrDefault(id, "");

    /// <summary>The owner's own letter for an entry ("T", "Shift+T"); null goes back to FileHub's.</summary>
    public static void Set(string id, string? letter)
    {
        var own = AppSettings.Current.General.MenuLetters;
        if (letter == null || letter == Usual.GetValueOrDefault(id, "")) own.Remove(id);
        else own[id] = letter;
    }

    /// <summary>One level's letters, "" for none. Greyed entries keep their usual letter and take no other.</summary>
    public static string[] Assign(IReadOnlyList<Entry> level)
    {
        var got = Enumerable.Repeat("", level.Count).ToArray();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Take(int i, IEnumerable<string> wanted)
        {
            foreach (var k in wanted) if (got[i].Length == 0 && k.Length > 0 && used.Add(k)) got[i] = k;
        }
        IEnumerable<int> Open(Func<Entry, bool> which) => Enumerable.Range(0, level.Count).Where(i => got[i].Length == 0 && level[i].Enabled && which(level[i]));
        static bool Windows(Entry e) => e.Id.StartsWith("win:", StringComparison.Ordinal);

        var own = AppSettings.Current.General.MenuLetters;
        for (int i = 0; i < level.Count; i++) if (own.TryGetValue(level[i].Id, out var k)) Take(i, new[] { k });
        for (int i = 0; i < level.Count; i++) Take(i, new[] { Get(level[i].Id) });
        foreach (int i in Open(e => e.Varying)) Take(i, Digits);
        foreach (int i in Open(e => !e.Varying && !Windows(e))) Take(i, FromName(level[i].Label).Concat(Spare));
        foreach (int i in Open(e => e.Varying)) Take(i, Spare);
        foreach (int i in Open(Windows)) Take(i, FromName(level[i].Label).Concat(Spare));
        return got;
    }

    /// <summary>The first letters of the words, then the other letters, then the same with Shift.</summary>
    private static IEnumerable<string> FromName(string label)
    {
        var words = label.ToUpperInvariant().Split(new[] { ' ', '-', '_', '/', '(', '.' }, StringSplitOptions.RemoveEmptyEntries);
        var letters = words.Select(w => w[0]).Concat(words.SelectMany(w => w)).Where(Left.Contains).Select(c => c.ToString()).Distinct().ToList();
        return letters.Concat(letters.Select(c => "Shift+" + c));
    }
}
