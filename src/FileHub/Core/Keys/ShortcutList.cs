using FileHub.Core.Search;
using FileHub.Core.Settings;

namespace FileHub.Core.Keys;

/// <summary>One row of Hub → Shortcuts. Id: a shortcut id, "sort.&lt;field&gt;" (a sort hotkey) or a fixed action's id, whose
/// keys (FixedKeys) are never rebound; Shown says them shorter.</summary>
public sealed record ShortcutRow(string Id, string Place, string Label, string? FixedKeys = null, string? Shown = null)
{
    /// <summary>A menu entry's own key ("menu:" + MenuCatalog's key): it only counts inside that menu, so it never clashes.</summary>
    public bool Menu => Id.StartsWith("menu:", StringComparison.Ordinal);
}

/// <summary>What Hub → Shortcuts lists, made from the tables, so a new action or place shows by itself. Plain logic.</summary>
public static class ShortcutList
{
    // in the page's order; a place without a name here shows its id, after these
    private static readonly (string Id, string Name)[] PlaceNames =
    {
        ("global", Shortcuts.Global), ("app", "Everywhere in FileHub"), ("explorer", Shortcuts.Window), ("list", Shortcuts.List), ("preview", "Quick preview"),
        ("tree", "Folder tree"), ("viewer", Shortcuts.MediaViewer), ("picture", "Pictures"), ("video", "Video and sound"), ("pdf", "PDF"), ("markup", "PDF markup"),
        ("pdfpages", "PDF page manager"), ("hub", Shortcuts.Hub), ("searchpage", "File Hub search page"), ("settingsresults", "File Hub: found settings"),
        ("start", "Start menu"), ("startlist", "Start menu results"), ("flyout", "Taskbar pop-ups"), ("strip", "Open and Save strip"), ("taskbar", "Taskbar"), ("spacemap", "Space map"), ("tile", "Tiles"),
        ("subtitles", "Subtitle search"), ("crop", "Crop"), ("slideshow", "Slideshow"), ("text", "Text boxes"), ("menu", "Menus"), ("dialog", "Dialogs"),
        (MenuCatalog.CopySend, "Menus: Copy and Send"), (MenuCatalog.Convert, "Menus: Convert to"), (MenuCatalog.Views, "Menus: View, sort and group"),
        (MenuCatalog.Items, "Menus: New, Compress and Colour tag"), (MenuCatalog.Other, "Menus: other entries"),
    };
    // the fixed actions' names; one missing shows its id, and the self-test says so
    private static readonly Dictionary<string, string> FixedNames = new()
    {
        ["closepick"] = "Close a \"Pick in FileHub\" window",
        ["previewclose"] = "Close the quick preview", ["previewprev"] = "Previous file", ["previewnext"] = "Next file", ["previewpageup"] = "Page up", ["previewpagedown"] = "Page down",
        ["previewtop"] = "To the top", ["previewbottom"] = "To the bottom",
        ["markdelete"] = "Delete the selected markup", ["markescape"] = "Drop the markup tool or selection",
        ["pdfsidebar"] = "Move in the sidebar (while it has the keys)", ["pdfselectall"] = "Select the page's text", ["pdfescape"] = "Close markup, properties or find",
        ["pdffindnext"] = "Next match (while finding)", ["pdffindprev"] = "Previous match (while finding)", ["pdflineup"] = "Scroll up a little", ["pdflinedown"] = "Scroll down a little",
        ["pdfpageup"] = "Scroll up a screen", ["pdfpagedown"] = "Scroll down a screen", ["pdftop"] = "To the first page", ["pdfbottom"] = "To the last page",
        ["hubclear"] = "Clear the search", ["settingsopen"] = "Open the setting", ["settingsback"] = "Back to the search box",
        ["startclose"] = "Close the Start menu", ["startopen"] = "Open the selected result", ["starttop"] = "Back up to the search box (from the first result)",
        ["starttype"] = "Typing goes to the search box",
        ["pagesclose"] = "Close the page manager", ["pagesdelete"] = "Delete the selected pages", ["flyoutclose"] = "Close the pop-up",
        ["stripup"] = "Pick the one above", ["stripdown"] = "Pick the one below", ["stripopen"] = "Go to the pick", ["stripclose"] = "Back to the dialog", ["strippick"] = "Pick this folder or file",
        ["flyoutmove"] = "Move around the pop-up", ["flyoutopen"] = "Press the selected one", ["flyoutmenu"] = "Its menu", ["flyoutpage"] = "Page up or down",
        ["barmove"] = "Move along the taskbar", ["barfirst"] = "First button", ["barlast"] = "Last button", ["baropen"] = "Press the button", ["barmenu"] = "Its menu",
        ["barwindowmenu"] = "The window's menu", ["barclose"] = "Close the window", ["barleave"] = "Back to where you were",
        ["spacemove"] = "Move around the space map", ["spaceopen"] = "Open the selected one", ["spacemenu"] = "Its menu",
    };
    private static readonly Dictionary<string, string> Shorter = new() { ["starttype"] = "letters, digits, Space, Backspace", ["markdelete"] = "Delete, Backspace" };

    public static string PlaceName(string place) => PlaceNames.FirstOrDefault(p => p.Id == place).Name ?? char.ToUpperInvariant(place[0]) + place[1..];

    /// <summary>A button's x:Name on the page. Ids and places hold dots, colons and folder paths, which WPF refuses in a name.</summary>
    public static string ElementName(string kind, string id) => kind + "_" + new string(id.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());

    private static int Order(string place) => Array.FindIndex(PlaceNames, p => p.Id == place) is var i && i < 0 ? int.MaxValue : i;

    /// <summary>Every row, "Anywhere in Windows" first, then place by place.</summary>
    public static List<ShortcutRow> Rows(IEnumerable<string> sortFields, IEnumerable<MenuCatalog.Entry>? menus = null) =>
        Shortcuts.All.Select(d => new ShortcutRow(d.Id, ActionTable.PlaceOf(d.Id), d.Label))
            .Concat(sortFields.Select(f => new ShortcutRow("sort." + f, "explorer", f is "Ascending" or "Descending" ? "Sort " + f.ToLowerInvariant() : "Sort by " + SortFields.Label(f).ToLowerInvariant())))
            // fixed keys, also of an action that a shortcut calls too (Esc closes the quick preview)
            .Concat(ActionTable.Defaults
                .Select(a => (a.Id, a.Place, Keys: string.Join(", ", a.Keys.Split(',').Where(k => k.StartsWith('=')).Select(k => k[1..]))))
                .Where(a => a.Keys.Length > 0).Select(a => new ShortcutRow(a.Id, a.Place, FixedNames.GetValueOrDefault(a.Id, a.Id), a.Keys, Shorter.GetValueOrDefault(a.Id))))
            .Concat((menus ?? []).Select(e => new ShortcutRow("menu:" + e.Key, e.Place, e.Label)))
            .OrderBy(r => Order(r.Place)).ThenBy(r => r.Place, StringComparer.Ordinal).ToList();

    /// <summary>Every word typed is in the action's name, its place or its keys.</summary>
    public static bool Matches(ShortcutRow row, IEnumerable<string> keys, string query)
    {
        var text = $"{row.Label} {PlaceName(row.Place)} {string.Join(" ", keys)}";
        return query.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The rows a key reaches; <paramref name="alt"/>: the gesture with a numpad digit as a top-row one.</summary>
    public static IEnumerable<ShortcutRow> Does(IEnumerable<(ShortcutRow Row, string[] Keys)> rows, string gesture, string? alt = null) =>
        rows.Where(r => r.Keys.Any(k => k.Equals(gesture, StringComparison.OrdinalIgnoreCase) || k.Equals(alt, StringComparison.OrdinalIgnoreCase))).Select(r => r.Row);

    /// <summary>What else a row's key does, among the shortcuts (the "=" keys share on purpose; <paramref name="fixedToo"/>: a moved one counts them). A clash: two actions
    /// in one place (a global key beats every place). Shared: one place inside the other, where the inner one just wins.</summary>
    public static (string[] Clash, string[] Shared) Others(ShortcutRow row, string gesture, IEnumerable<(ShortcutRow Row, string[] Keys)> rows, bool fixedToo = false)
    {
        var others = Does(rows, gesture).Where(o => !row.Menu && !o.Menu && o != row && (fixedToo || o.FixedKeys == null)).ToList();
        bool Clashes(ShortcutRow o) => o.Place == row.Place || o.Place == "global" || row.Place == "global";
        return (others.Where(Clashes).Select(o => o.Label).ToArray(), others.Where(o => !Clashes(o) && Places.Nested(o.Place, row.Place)).Select(o => o.Label).ToArray());
    }
}
