using FileHub.Core.Settings;

namespace FileHub.Core.Keys;

/// <summary>
/// One thing a key does in one place. <paramref name="Keys"/>: what calls it, comma-separated: a shortcut id (its bound
/// keys), "=Esc" a fixed key, "*" any key (the surface looks and may pass). <paramref name="Also"/>: the same action
/// reached from a second place; it doesn't count for the Shortcuts page's clashes.
/// </summary>
public sealed record KeyAction(string Id, string Place, string Keys, bool Repeats = false, bool Also = false);

/// <summary>
/// Every action of every surface (the Explorer window, file lists, viewer, video, PDF, quick preview, the Hub, the Start
/// menus, the PDF page manager, FileHub's taskbar and its flyouts, the space map and the Open/Save strip). Within a
/// place, the first that takes the key wins. A new action: a row here (and a Shortcuts.Def if it can be rebound), and a
/// case in its surface's RunKey.
/// </summary>
public static class ActionTable
{
    private static KeyAction A(string id, string place, string? keys = null, bool repeats = false, bool also = false) => new(id, place, keys ?? id, repeats, also);

    // a delete key is a PDF mark's whatever is held with it, never the file's
    private static readonly string AnyDelete = string.Join(",", from ctrl in new[] { "", "Ctrl+" } from shift in new[] { "", "Shift+" } from alt in new[] { "", "Alt+" } select "=" + ctrl + shift + alt + "Delete");
    // typed in the Springboard results list, these belong to its search box
    private static readonly string TypingKeys = string.Join(",", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789".Select(c => c.ToString()).Append("Backspace").Append("Space").SelectMany(k => new[] { "=" + k, "=Shift+" + k }));

    // the order of the old handlers, which decides between two actions bound to the same keys
    private static readonly KeyAction[] Fixed =
    {
        A("keytips", "app"),   // rebound to a key; a tap of Alt is KeyTips' own
        A("menu.key", "menu", "*"),   // a menu's letters and its entries' shortcuts (MenuKeys)
        A("subtitles.key", "subtitles", "*", repeats: true),
        A("crop.key", "crop", "*"), A("slideshow.key", "slideshow", "*", repeats: true),
        // the quick preview: the shown file's ids are the list's and the viewer's ("preview" + the command)
        A("previewclose", "preview", "=Esc,quickpreview", also: true), A("previewopen", "preview", "open,open2", also: true),
        A("previewdelete", "preview", "delete", also: true), A("previewpermanentdelete", "preview", "permanentdelete", also: true), A("previewrename", "preview", "rename", also: true),
        A("previewprev", "preview", "=Left,=Up"), A("previewnext", "preview", "=Right,=Down"),
        A("previewpageup", "preview", "=PageUp"), A("previewpagedown", "preview", "=PageDown"), A("previewtop", "preview", "=Home"), A("previewbottom", "preview", "=End"),
        A("markdelete", "markup", "viewerdelete,delete,permanentdelete," + AnyDelete + ",=Backspace"),   // the list's delete keys too: none reaches a file
        A("markescape", "markup", "=Esc"),
        A("tileleave", "tile", "viewerleave", also: true), A("tilefullscreen", "tile", "viewerfullscreen", also: true),
        A("pdfundo", "pdf", "undo,undo2", also: true), A("pdfredo", "pdf", "redo", also: true), A("pdffind", "pdf", "search", also: true),
        A("pdfsidebar", "pdf", "=Up,=Down,=Left,=Right,=PageUp,=PageDown,=Home,=End,=Space,=Enter", repeats: true),
        A("pdfselectall", "pdf", "=Ctrl+A"), A("pdfescape", "pdf", "=Esc"), A("pdffindnext", "pdf", "=F3", repeats: true), A("pdffindprev", "pdf", "=Shift+F3", repeats: true),
        A("pdflineup", "pdf", "=Up"), A("pdflinedown", "pdf", "=Down"), A("pdfpageup", "pdf", "=PageUp,=Shift+Space", repeats: true), A("pdfpagedown", "pdf", "=PageDown,=Space", repeats: true),
        A("pdftop", "pdf", "=Home", repeats: true), A("pdfbottom", "pdf", "=End", repeats: true),

        // video before pictures: with a video shown ← → seek, with a picture they step
        A("viewerplay", "video"), A("viewerplay2", "video"), A("viewerseekfwd", "video", repeats: true), A("viewerseekback", "video", repeats: true),
        A("viewerjumpfwd", "video", repeats: true), A("viewerjumpback", "video", repeats: true), A("viewernextfile", "video", repeats: true), A("viewerprevfile", "video", repeats: true),
        A("viewervolup", "video", repeats: true), A("viewervoldown", "video", repeats: true), A("viewerframe", "video", repeats: true), A("viewerframeback", "video", repeats: true),
        A("viewerfaster", "video"), A("viewerslower", "video"), A("viewermute", "video"), A("viewersubs", "video"), A("viewernextsub", "video"),
        A("viewernextaudio", "video"), A("viewershot", "video"), A("viewervideocrop", "video"), A("viewerproperties", "video"),

        A("pdfhighlight", "pdf"), A("pdfunderline", "pdf"), A("pdfstrike", "pdf"), A("pdfnote", "pdf"), A("pdfcopylink", "pdf"),
        A("viewerfitpage", "pdf"), A("viewerprint", "pdf"), A("viewersave", "pdf"), A("viewersaveas", "pdf"), A("viewerredo", "pdf"), A("viewermarkup", "pdf"),

        // in Full window and fullscreen Back leaves the viewer instead of the folder
        A("viewerback", "viewer", "back,back2", also: true),
        A("snapleft", "viewer"), A("snapright", "viewer"), A("viewerfull", "viewer"), A("viewerfullscreen", "viewer"), A("viewerframeless", "viewer"),
        A("viewerleave", "viewer"), A("viewernext", "viewer", repeats: true), A("viewerprev", "viewer", repeats: true), A("viewerfit", "viewer"), A("viewer100", "viewer"),
        A("viewerrotate", "viewer"), A("viewerrotateleft", "viewer"), A("viewerinfo", "viewer"), A("viewercopy", "viewer"), A("viewerhud", "viewer"),
        A("viewerzoomin", "viewer", repeats: true), A("viewerzoomin2", "viewer", repeats: true), A("viewerzoomout", "viewer", repeats: true), A("viewerzoomout2", "viewer", repeats: true),
        A("viewerfliph", "viewer"), A("viewerflipv", "viewer"), A("viewerslideshow", "viewer"),
        A("viewercrop", "viewer"), A("vieweropenwith", "viewer"), A("viewerfolder", "viewer"),

        // Space in the list beside a playing video or sound is play/pause, before it is the quick preview
        A("listplay", "list", "viewerplay", also: true),
        A("quickpreview", "list"), A("properties", "list", "properties,properties2"), A("open", "list", "open,open2"),
        A("opentab", "list"), A("openwith", "list"), A("openterminal", "list"), A("openhub", "list"), A("compress", "list"), A("showinexplorer", "list"), A("pin", "list"), A("permanentdelete", "list"), A("delete", "list"), A("rename", "list"),
        A("refresh", "list", also: true), A("uplist", "list"), A("copy", "list"), A("cut", "list"), A("paste", "list"), A("selectall", "list"),
        A("newfolder", "list", also: true), A("copypath", "list", also: true), A("up", "list", also: true), A("back", "list", also: true), A("forward", "list", also: true),

        // the Hub; "searchpage" is apart so its Esc also clears from the search box
        A("hubclear", "searchpage", "=Esc"),
        A("hubsearch", "hub", "search,search2", also: true), A("hubhelp", "hub", "help", also: true), A("openfolder", "hub"),
        A("settingsopen", "settingsresults", "=Enter"), A("settingsback", "settingsresults", "=Esc"),

        // both Start menus
        A("startclose", "start", "=Esc"), A("startopen", "startlist", "=Enter,open,open2", also: true), A("startlocation", "startlist", "showinexplorer", also: true), A("startpin", "startlist", "pin", also: true),
        A("startcopy", "startlist", "copy", also: true), A("startopenwith", "startlist", "openwith", also: true), A("startproperties", "startlist", "properties,properties2", also: true), A("startcopypath", "startlist", "copypath", also: true), A("startterminal", "startlist", "openterminal", also: true), A("starttop", "startlist", "=Up"), A("starttype", "startlist", TypingKeys),

        // the PDF page manager
        A("pagesclose", "pdfpages", "=Esc"), A("pagesdelete", "pdfpages", "viewerdelete,=Delete,=Shift+Delete", also: true),
        A("pagesundo", "pdfpages", "undo,undo2", also: true), A("pagesredo", "pdfpages", "viewerredo", also: true), A("pagesselectall", "pdfpages", "selectall", also: true),
        A("pagesrotate", "pdfpages", "viewerrotate", also: true), A("pagesrotateleft", "pdfpages", "viewerrotateleft", also: true),
        A("pagessaveas", "pdfpages", "viewersaveas", also: true),

        // taskbar pop-ups: what a pop-up doesn't use (Tab and Enter in the calendar) stays WPF's
        A("flyoutclose", "flyout", "=Esc"), A("flyoutmove", "flyout", "=Left,=Right,=Up,=Down,=Tab,=Shift+Tab", repeats: true),
        A("flyoutopen", "flyout", "=Enter,=Space"), A("flyoutmenu", "flyout", "=Apps,=Shift+F10"), A("flyoutpage", "flyout", "=PageUp,=PageDown", repeats: true),
        // FileHub's taskbar and its thumbnail previews, once the "focus" key has lent them the keyboard
        A("barmove", "taskbar", "=Left,=Right,=Up,=Down,=Tab,=Shift+Tab", repeats: true), A("barfirst", "taskbar", "=Home"), A("barlast", "taskbar", "=End"),
        A("baropen", "taskbar", "=Enter,=Space"), A("barmenu", "taskbar", "=Apps,=Shift+F10"), A("barwindowmenu", "taskbar", "=Shift+Apps"),
        A("barclose", "taskbar", "barclose,=Delete"), A("barleave", "taskbar", "=Esc"),
        A("barrestore", "taskbar"), A("barmin", "taskbar"), A("barmax", "taskbar"), A("barcloseall", "taskbar"), A("barpin", "taskbar"),
        A("bartaskmgr", "taskbar"), A("bardesktop", "taskbar"), A("barsettings", "taskbar"),
        // the space map's blocks
        A("spacemove", "spacemap", "=Left,=Right,=Up,=Down", repeats: true), A("spaceopen", "spacemap", "=Enter"), A("spacemenu", "spacemap", "=Apps,=Shift+F10"),
        A("spaceup", "spacemap", "uplist,up", also: true), A("spaceback", "spacemap", "back,back2", also: true), A("spaceaddress", "spacemap", "address,address2", also: true),
        A("stripup", "strip", "=Up", repeats: true), A("stripdown", "strip", "=Down", repeats: true), A("stripopen", "strip", "=Enter"), A("stripclose", "strip", "=Esc"), A("strippick", "strip", "=Ctrl+Enter"),
    };

    private static readonly KeyAction[] Window = new[]
    {
        "reopentab", "newtab", "closetab", "nexttab", "prevtab", "undo", "redo", "dual", "newfolder", "newwindow", "address", "search", "preview", "copypath",
        "refresh", "back", "forward", "up", "tab1", "tab2", "tab3", "tab4", "tab5", "tab6", "tab7", "tab8", "tab9", "view1", "view2", "view3", "view4", "view5", "view6",
        "address2", "search2", "undo2", "back2", "forward2", "help", "collapsegroups", "expandgroups", "compare",
    }.Select(id => A(id, "explorer")).Append(A("closepick", "explorer", "=Esc")).ToArray();   // Esc closes a "Pick in FileHub" window

    /// <summary>The table with the owner's sort hotkeys (Sort options), which come before the window's shortcuts.</summary>
    public static IEnumerable<KeyAction> All(IEnumerable<KeyValuePair<string, string>>? sortHotkeys = null)
    {
        var all = Fixed.Concat((sortHotkeys ?? []).Where(h => h.Value.Length > 0).Select(h => new KeyAction("sort." + h.Key, "explorer",
            "=" + h.Value + (Shortcuts.DefaultSecond("sort." + h.Key).Length > 0 ? ",sort." + h.Key + "~2" : "")))).Concat(Window);
        var own = AppSettings.Current.General.FixedKeys;
        return own.Count == 0 ? all : all.Select(a => Rebound(a, own));
    }

    /// <summary>The table as FileHub comes, without the owner's keys.</summary>
    public static IEnumerable<KeyAction> Defaults => Fixed.Concat(Window);

    /// <summary>The "=" keys that stay as they are, and why.</summary>
    public static readonly Dictionary<string, string> Unchangeable = new()
    {
        ["starttype"] = "it is the typing into the search box",
        ["pdfsidebar"] = "it is the sidebar list's own moving",
        ["markdelete"] = "so that a delete key on selected markup never deletes the file",
    };

    // "=Left" the owner moved to H becomes "=H>Left": H calls it, and the surface is still told "Left"
    private static KeyAction Rebound(KeyAction a, IReadOnlyDictionary<string, string> own)
    {
        if (Unchangeable.ContainsKey(a.Id) || !a.Keys.Contains('=')) return a;
        var parts = a.Keys.Split(',');
        for (int i = 0, slot = 0; i < parts.Length; i++)
            if (parts[i].StartsWith('=') && own.TryGetValue($"{a.Id}#{slot++}", out var g)) parts[i] = $"={g}>{parts[i][1..]}";
        return a with { Keys = string.Join(",", parts) };
    }

    /// <summary>The place a shortcut id belongs to, for the Shortcuts page.</summary>
    public static string PlaceOf(string shortcutId)
    {
        var d = Shortcuts.Find(shortcutId);
        if (d.Group == Shortcuts.Global) return "global";
        var own = Defaults.Where(a => !a.Also).ToArray();
        // the action named like the shortcut first: a mark's delete also listens to the list's delete keys
        return (own.FirstOrDefault(a => a.Id == shortcutId) ?? own.FirstOrDefault(a => a.Keys.Split(',').Contains(shortcutId)))?.Place ?? "hub";
    }

    /// <summary>One of the "Media viewer" keys (crop mode swallows them).</summary>
    public static bool IsMediaGesture(string gesture) => Shortcuts.All.Any(d => d.Group == Shortcuts.MediaViewer && d.Id != "viewerdelete" && Shortcuts.Is(d.Id, gesture));
}
