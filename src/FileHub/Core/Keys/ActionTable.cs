using FileHub.Core.Settings;

namespace FileHub.Core.Keys;

/// <summary>
/// One thing a key does in one place. <paramref name="Keys"/>: what calls it, comma-separated: a shortcut id (its bound
/// keys), "=Esc" a fixed key, "*" any key (the surface looks and may pass). <paramref name="Also"/>: the same action
/// reached from a second place; it doesn't count for the Shortcuts page's clashes.
/// </summary>
public sealed record KeyAction(string Id, string Place, string Keys, bool Repeats = false, bool Also = false);

/// <summary>
/// Every action of the surfaces moved onto the dispatcher (the Explorer window, file lists, the viewer and video). Within a
/// place, the first that takes the key wins. A new action: a row here (and a Shortcuts.Def if it can be rebound), and a
/// case in its surface's RunKey.
/// </summary>
public static class ActionTable
{
    private static KeyAction A(string id, string place, string? keys = null, bool repeats = false, bool also = false) => new(id, place, keys ?? id, repeats, also);

    // the order of the old handlers, which decides between two actions bound to the same keys
    private static readonly KeyAction[] Fixed =
    {
        A("subtitles.key", "subtitles", "*", repeats: true),
        A("crop.key", "crop", "*"), A("slideshow.key", "slideshow", "*", repeats: true), A("preview.key", "preview", "*"),
        A("markup.key", "markup", "viewerdelete,*"),
        A("tileleave", "tile", "viewerleave", also: true), A("tilefullscreen", "tile", "viewerfullscreen", also: true),
        A("pdfundo", "pdf", "undo,undo2", also: true), A("pdfredo", "pdf", "redo", also: true), A("pdffind", "pdf", "search", also: true),
        A("pdfsidebar", "pdf", "*", repeats: true), A("pdfscroll", "pdf", "*", repeats: true),

        // video before pictures: with a video shown ← → seek, with a picture they step
        A("viewerplay", "video"), A("viewerplay2", "video"), A("viewerseekfwd", "video", repeats: true), A("viewerseekback", "video", repeats: true),
        A("viewerjumpfwd", "video", repeats: true), A("viewerjumpback", "video", repeats: true), A("viewernextfile", "video", repeats: true), A("viewerprevfile", "video", repeats: true),
        A("viewervolup", "video", repeats: true), A("viewervoldown", "video", repeats: true), A("viewerframe", "video", repeats: true), A("viewerframeback", "video", repeats: true),
        A("viewerfaster", "video"), A("viewerslower", "video"), A("viewermute", "video"), A("viewersubs", "video"), A("viewernextsub", "video"),
        A("viewernextaudio", "video"), A("viewershot", "video"),

        A("viewerfitpage", "pdf"), A("viewerprint", "pdf"), A("viewersave", "pdf"), A("viewersaveas", "pdf"), A("viewerredo", "pdf"), A("viewermarkup", "pdf"),

        // in Full window and fullscreen Back leaves the viewer instead of the folder
        A("viewerback", "viewer", "back,back2", also: true),
        A("snapleft", "viewer"), A("snapright", "viewer"), A("viewerfull", "viewer"), A("viewerfullscreen", "viewer"), A("viewerframeless", "viewer"),
        A("viewerleave", "viewer"), A("viewernext", "viewer", repeats: true), A("viewerprev", "viewer", repeats: true), A("viewerfit", "viewer"), A("viewer100", "viewer"),
        A("viewerrotate", "viewer"), A("viewerrotateleft", "viewer"), A("viewerinfo", "viewer"), A("viewercopy", "viewer"), A("viewerhud", "viewer"),
        A("viewerzoomin", "viewer", repeats: true), A("viewerzoomin2", "viewer", repeats: true), A("viewerzoomout", "viewer", repeats: true), A("viewerzoomout2", "viewer", repeats: true),
        A("viewerfliph", "viewer"), A("viewerflipv", "viewer"), A("viewerslideshow", "viewer"),

        // Space in the list beside a playing video or sound is play/pause, before it is the quick preview
        A("listplay", "list", "viewerplay", also: true),
        A("quickpreview", "list"), A("properties", "list"), A("open", "list"), A("permanentdelete", "list"), A("delete", "list"), A("rename", "list"),
        A("refresh", "list", also: true), A("uplist", "list"), A("copy", "list"), A("cut", "list"), A("paste", "list"), A("selectall", "list"),
        A("newfolder", "list", also: true), A("up", "list", also: true), A("back", "list", also: true), A("forward", "list", also: true),
    };

    private static readonly KeyAction[] Window = new[]
    {
        "reopentab", "newtab", "closetab", "nexttab", "prevtab", "undo", "redo", "dual", "newfolder", "newwindow", "address", "search", "preview", "copypath",
        "refresh", "back", "forward", "up", "tab1", "tab2", "tab3", "tab4", "tab5", "tab6", "tab7", "tab8", "tab9", "view1", "view2", "view3", "view4", "view5", "view6",
        "address2", "search2", "undo2", "back2", "forward2", "help", "collapsegroups", "expandgroups", "compare",
    }.Select(id => A(id, "explorer")).Append(A("closepick", "explorer", "=Esc")).ToArray();   // Esc closes a "Pick in FileHub" window

    /// <summary>The table with the owner's sort hotkeys (Sort options), which come before the window's shortcuts.</summary>
    public static IEnumerable<KeyAction> All(IEnumerable<KeyValuePair<string, string>>? sortHotkeys = null) =>
        Fixed.Concat((sortHotkeys ?? []).Where(h => h.Value.Length > 0).Select(h => new KeyAction("sort." + h.Key, "explorer", "=" + h.Value))).Concat(Window);

    /// <summary>The place a shortcut id belongs to, for the Shortcuts page.</summary>
    public static string PlaceOf(string shortcutId)
    {
        var d = Shortcuts.Find(shortcutId);
        if (d.Group == Shortcuts.Global) return "global";
        return All().FirstOrDefault(a => !a.Also && a.Keys.Split(',').Contains(shortcutId))?.Place ?? "hub";
    }

    /// <summary>One of the "Media viewer" keys (crop mode swallows them).</summary>
    public static bool IsMediaGesture(string gesture) => Shortcuts.All.Any(d => d.Group == Shortcuts.MediaViewer && d.Id != "viewerdelete" && Shortcuts.Is(d.Id, gesture));
}
