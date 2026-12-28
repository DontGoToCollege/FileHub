namespace FileHub.Core.Settings;

/// <summary>
/// Every keyboard shortcut the owner can rebind (Hub → Shortcuts). A binding is a gesture in
/// ListEditorWindow.FormatGesture's form ("Ctrl+Shift+T", "Alt+Left", "Backspace"); "Win" alone is a tap of the Win key.
/// Only changed bindings are saved (General.Shortcuts); the Hub's is General.HubHotkey, as before.
/// </summary>
public static class Shortcuts
{
    public sealed record Def(string Id, string Group, string Label, string Default);

    public const string Global = "Anywhere in Windows", Window = "Explorer window", List = "File list (Explorer and Hub results)", Hub = "File Hub",
        MediaViewer = "Media viewer (while it has focus or fills the window)",
        Bar = "Taskbar (while it has the keys)";

    public static readonly Def[] All =
    {
        new("start", Global, "FileHub Start menu (when it replaces the Win key)", "Win"),
        new("explorer", Global, "FileHub Explorer (when it replaces Win+E)", "Win+E"),
        new("hub", Global, "File Hub", "Ctrl+Alt+Space"),
        new("keytips", Window, "Key tips: a letter on every button (Alt alone: a tap)", "Alt"),
        new("focus", Global, "Keys to FileHub's taskbar, or the strip under an Open or Save window (again, or Esc: back)", "Win+Alt+Q"),
        new("traymenu", Global, "FileHub's tray icon menu", ""),
        new("newtab", Window, "New tab", "Ctrl+T"),
        new("closetab", Window, "Close tab", "Ctrl+W"),
        new("reopentab", Window, "Reopen closed tab", "Ctrl+Shift+T"),
        new("nexttab", Window, "Next tab", "Ctrl+Tab"),
        new("prevtab", Window, "Previous tab", "Ctrl+Shift+Tab"),
        new("newwindow", Window, "New window", "Ctrl+N"),
        new("address", Window, "Address bar", "Ctrl+L"),
        new("search", Window, "Search box", "Ctrl+F"),
        new("back", Window, "Back", "Alt+Left"),
        new("forward", Window, "Forward", "Alt+Right"),
        new("up", Window, "Up one folder", "Alt+Up"),
        new("refresh", Window, "Refresh", "F5"),
        new("preview", Window, "Preview pane", "Alt+P"),
        new("dual", Window, "Dual pane", "Ctrl+Shift+D"),
        new("copypath", Window, "Copy path", "Ctrl+Shift+C"),
        new("newfolder", Window, "New folder", "Ctrl+Shift+N"),
        new("undo", Window, "Undo the last file action", "Ctrl+Z"),
        new("redo", Window, "Redo the last undone file action", "Ctrl+Y"),
        new("tab1", Window, "Go to tab 1", "Ctrl+1"),
        new("tab2", Window, "Go to tab 2", "Ctrl+2"),
        new("tab3", Window, "Go to tab 3", "Ctrl+3"),
        new("tab4", Window, "Go to tab 4", "Ctrl+4"),
        new("tab5", Window, "Go to tab 5", "Ctrl+5"),
        new("tab6", Window, "Go to tab 6", "Ctrl+6"),
        new("tab7", Window, "Go to tab 7", "Ctrl+7"),
        new("tab8", Window, "Go to tab 8", "Ctrl+8"),
        new("tab9", Window, "Go to tab 9", "Ctrl+9"),
        new("view1", Window, "View: Extra large icons", "Ctrl+Shift+1"),
        new("view2", Window, "View: Large icons", "Ctrl+Shift+2"),
        new("view3", Window, "View: Medium icons", "Ctrl+Shift+3"),
        new("view4", Window, "View: Small icons", "Ctrl+Shift+4"),
        new("view5", Window, "View: List", "Ctrl+Shift+5"),
        new("view6", Window, "View: Details", "Ctrl+Shift+6"),
        new("address2", Window, "Address bar (second key)", "Alt+D"),
        new("search2", Window, "Search box (second key)", ""),
        new("undo2", Window, "Undo (second key)", "Alt+Z"),
        new("back2", Window, "Back (keyboard Back key)", "BrowserBack"),
        new("forward2", Window, "Forward (keyboard Forward key)", "BrowserForward"),
        new("help", Window, "Search syntax help", "F1"),
        new("collapsegroups", Window, "Collapse all groups", "Ctrl+Shift+Up"),
        new("expandgroups", Window, "Expand all groups", "Ctrl+Shift+Down"),
        new("compare", Window, "Compare the two panes' folders", "Shift+F2"),
        new("open", List, "Open", "Enter"),
        new("quickpreview", List, "Quick preview (Explorer)", "Space"),
        new("properties", List, "Properties", "Alt+Enter"),
        new("uplist", List, "Up one folder (in the list)", "Backspace"),
        new("rename", List, "Rename", "F2"),
        new("copy", List, "Copy", "Ctrl+C"),
        new("cut", List, "Cut", "Ctrl+X"),
        new("paste", List, "Paste", "Ctrl+V"),
        new("selectall", List, "Select all", "Ctrl+A"),
        new("delete", List, "Recycle", "Delete"),
        new("permanentdelete", List, "Delete permanently", "Shift+Delete"),
        new("openfolder", Hub, "Open the result's folder", "Ctrl+Enter"),
        new("open2", List, "Open (second key)", "Ctrl+E"),
        new("properties2", List, "Properties (second key)", "Ctrl+Q"),
        new("opentab", List, "Open in new tab", "Ctrl+Shift+E"),
        new("openwith", List, "Open with", "Ctrl+Shift+Q"),
        new("openterminal", List, "Open in Terminal", "Ctrl+G"),
        new("openhub", List, "Search this folder in File Hub", "Ctrl+Shift+G"),
        new("compress", List, "Compress to zip", "Ctrl+B"),
        new("showinexplorer", List, "Show in Windows Explorer (Start menu: open file location)", "Ctrl+Shift+A"),
        new("pin", List, "Pin to or unpin from FileHub Start", "Ctrl+Shift+S"),
        new("barrestore", Bar, "Restore the window", "E"),
        new("barmin", Bar, "Minimize the window", "Z"),
        new("barmax", Bar, "Maximize the window", "A"),
        new("barclose", Bar, "Close the window", "C"),
        new("barcloseall", Bar, "Close all windows of the app", "Shift+C"),
        new("barpin", Bar, "Pin to or unpin from the taskbar", "Shift+S"),
        new("bartaskmgr", Bar, "Task Manager", "T"),
        new("bardesktop", Bar, "Show the desktop", "D"),
        new("barsettings", Bar, "Taskbar settings", "S"),
        // left out of KeyboardHook.SetAppKeys: plain keys keep Windows' normal path while typing (media viewer plan, section 6)
        new("viewerfull", MediaViewer, "Full window (in Full window: fullscreen)", "F"),
        new("viewerframeless", MediaViewer, "Frameless Full window (no title bar or frame)", "T"),
        new("viewerfullscreen", MediaViewer, "True fullscreen", "F11"),
        new("viewerleave", MediaViewer, "Leave fullscreen / Full window", "Esc"),
        new("snapleft", MediaViewer, "Snap left: picture or video to the left, its folder beside it (Full window)", "Ctrl+Shift+Left"),
        new("snapright", MediaViewer, "Snap right: picture or video to the right, its folder beside it (Full window)", "Ctrl+Shift+Right"),
        new("viewernext", MediaViewer, "Next file", "Right"),
        new("viewerprev", MediaViewer, "Previous file", "Left"),
        new("viewerfit", MediaViewer, "Fit the picture (PDF: fit width)", "0"),
        new("viewerfitpage", MediaViewer, "PDF: fit page", "9"),
        new("viewer100", MediaViewer, "Picture at 100%", "1"),
        new("viewerrotate", MediaViewer, "Rotate right", "R"),
        new("viewerrotateleft", MediaViewer, "Rotate left", "Shift+R"),
        new("viewerzoomin", MediaViewer, "Zoom in (+)", "OemPlus"),
        new("viewerzoomin2", MediaViewer, "Zoom in (second key, numpad +)", "Add"),
        new("viewerzoomout", MediaViewer, "Zoom out (-)", "OemMinus"),
        new("viewerzoomout2", MediaViewer, "Zoom out (second key, numpad -)", "Subtract"),
        new("viewerfliph", MediaViewer, "Flip horizontally (Ctrl+;)", "Ctrl+Oem1"),
        new("viewerflipv", MediaViewer, "Flip vertically (Ctrl+')", "Ctrl+OemQuotes"),
        new("viewerprint", MediaViewer, "PDF: print", "Ctrl+P"),
        new("viewersave", MediaViewer, "PDF form: save", "Ctrl+S"),
        new("viewersaveas", MediaViewer, "PDF form: save as", "Ctrl+Shift+S"),
        new("viewerredo", MediaViewer, "PDF form: redo (undo is Ctrl+Z)", "Ctrl+Y"),
        new("viewermarkup", MediaViewer, "PDF: markup tools", "E"),
        new("viewerdelete", MediaViewer, "PDF: delete the selected markup, or pages in the page manager", "Delete"),
        new("viewerslideshow", MediaViewer, "Pictures: slideshow (Space pauses it, Esc ends it)", "P"),
        new("viewerinfo", MediaViewer, "Picture info (PDF: properties)", "I"),
        new("viewerhud", MediaViewer, "Show or hide the on-screen controls (videos and pictures each remember their own)", "H"),
        new("viewercopy", MediaViewer, "Copy image (PDF: selected text)", "Ctrl+C"),
        // videos only: with no video shown the key keeps its picture or list meaning (Space in the list: ExplorerWindow)
        new("viewerplay", MediaViewer, "Video: play/pause", "Space"),
        new("viewerplay2", MediaViewer, "Video: play/pause (second key)", "K"),
        new("viewerseekfwd", MediaViewer, "Video: forward 5 seconds", "Right"),
        new("viewerseekback", MediaViewer, "Video: back 5 seconds", "Left"),
        new("viewerjumpfwd", MediaViewer, "Video: forward 10 seconds", "L"),
        new("viewerjumpback", MediaViewer, "Video: back 10 seconds", "J"),
        new("viewernextfile", MediaViewer, "Video: next file", "Ctrl+Right"),
        new("viewerprevfile", MediaViewer, "Video: previous file", "Ctrl+Left"),
        new("viewervolup", MediaViewer, "Video: volume up", "Up"),
        new("viewervoldown", MediaViewer, "Video: volume down", "Down"),
        new("viewerframe", MediaViewer, "Video: next frame (.)", "OemPeriod"),
        new("viewerframeback", MediaViewer, "Video: previous frame (,)", "OemComma"),
        new("viewerfaster", MediaViewer, "Video: faster (])", "Oem6"),
        new("viewerslower", MediaViewer, "Video: slower ([)", "OemOpenBrackets"),
        new("viewermute", MediaViewer, "Video: mute", "M"),
        new("viewersubs", MediaViewer, "Video: subtitles on/off", "C"),
        new("viewernextsub", MediaViewer, "Video: next subtitle track", "V"),
        new("viewernextaudio", MediaViewer, "Video: next audio track", "A"),
        new("viewershot", MediaViewer, "Video: screenshot (to Pictures\\Screenshots)", "S"),
        new("viewercrop", MediaViewer, "Pictures: crop", "C"),
        new("viewervideocrop", MediaViewer, "Video: crop", "R"),
        new("viewerproperties", MediaViewer, "Video: Windows' properties", "Shift+R"),
        new("vieweropenwith", MediaViewer, "Open the shown file with", "Shift+T"),
        new("viewerfolder", MediaViewer, "Show the shown file in its folder", "Shift+B"),
        new("pdfhighlight", MediaViewer, "PDF: highlight", "G"),
        new("pdfunderline", MediaViewer, "PDF: underline", "V"),
        new("pdfstrike", MediaViewer, "PDF: strikethrough", "Shift+V"),
        new("pdfnote", MediaViewer, "PDF: edit the selected note's text", "Shift+E"),
        new("pdfcopylink", MediaViewer, "PDF: copy the link under the pointer", "Shift+C"),
    };

    public static Def Find(string id) => All.First(d => d.Id == id);

    /// <summary>The second, left-hand keys of the actions whose own key is on the right. Saved as "&lt;id&gt;~2" once changed.
    /// "sort.Ascending" and "sort.Descending" are the order's sort hotkeys (Explorer.SortHotkeys holds their first keys).</summary>
    private static readonly Dictionary<string, string> Seconds = new()
    {
        ["newwindow"] = "Ctrl+Shift+R", ["newfolder"] = "Ctrl+Shift+F", ["back"] = "Alt+A", ["forward"] = "Alt+S", ["up"] = "Alt+W",
        ["preview"] = "Alt+V", ["redo"] = "Ctrl+Shift+Z", ["tab6"] = "Alt+1", ["tab7"] = "Alt+2", ["tab8"] = "Alt+3", ["tab9"] = "Alt+4",
        ["view6"] = "Ctrl+Shift+Oem3", ["collapsegroups"] = "Ctrl+Shift+W", ["expandgroups"] = "Ctrl+Shift+X",
        ["open"] = "Alt+E", ["properties"] = "Alt+Q", ["uplist"] = "Alt+W", ["delete"] = "Ctrl+D", ["permanentdelete"] = "Shift+Alt+D",
        ["openfolder"] = "Ctrl+Shift+E", ["rename"] = "Ctrl+R",
        ["viewerfullscreen"] = "Shift+F", ["snapleft"] = "Ctrl+Shift+Q", ["snapright"] = "Ctrl+Shift+E", ["viewernext"] = "X", ["viewerprev"] = "Z",
        ["viewerfit"] = "Oem3", ["viewerfitpage"] = "Shift+Oem3", ["viewerzoomin"] = "W", ["viewerzoomout"] = "Q",
        ["viewerfliph"] = "Shift+G", ["viewerflipv"] = "Shift+V", ["viewerprint"] = "Ctrl+R", ["viewerredo"] = "Ctrl+Shift+Z",
        ["viewerdelete"] = "Ctrl+D", ["viewerslideshow"] = "G", ["viewerinfo"] = "Shift+Q", ["viewerhud"] = "Shift+C",
        // videos: Z and X seek as they step pictures, Q and W are the volume as they are the zoom
        ["viewerseekfwd"] = "X", ["viewerseekback"] = "Z", ["viewerjumpfwd"] = "Shift+X", ["viewerjumpback"] = "Shift+Z",
        ["viewernextfile"] = "Shift+D", ["viewerprevfile"] = "Shift+A", ["viewervolup"] = "W", ["viewervoldown"] = "Q",
        ["viewerframe"] = "E", ["viewerframeback"] = "Shift+E", ["viewerfaster"] = "Shift+W", ["viewerslower"] = "Shift+S", ["viewermute"] = "B",
        ["sort.Ascending"] = "Ctrl+Alt+Q", ["sort.Descending"] = "Ctrl+Alt+A",
    };

    /// <summary>The second key an action comes with ("" when it has none).</summary>
    public static string DefaultSecond(string id) => Seconds.GetValueOrDefault(id, "");

    private static string Default(string id) => id.EndsWith("~2", StringComparison.Ordinal) ? DefaultSecond(id[..^2]) : Find(id).Default;

    // first keys that arrived with "one key per action": like second keys, they never take a key the owner had given away
    private static readonly HashSet<string> Later = new("open2 properties2 opentab openwith openterminal openhub compress showinexplorer pin barrestore barmin barmax barclose barcloseall barpin bartaskmgr bardesktop barsettings viewercrop viewervideocrop viewerproperties vieweropenwith viewerfolder pdfhighlight pdfunderline pdfstrike pdfnote pdfcopylink".Split(' '));

    /// <summary>The key bound to id; "&lt;id&gt;~2" asks for its second key.</summary>
    public static string Get(string id)
    {
        var g = AppSettings.Current.General;
        if (id == "hub") return g.HubHotkey;
        if (g.Shortcuts.TryGetValue(id, out var v)) return v;
        if (!id.EndsWith("~2", StringComparison.Ordinal) && !Later.Contains(id)) return Find(id).Default;
        // a key the owner has given to something else isn't taken back by a key that arrived later
        var second = Default(id);
        bool taken = second.Length > 0 && (g.HubHotkey.Equals(second, StringComparison.OrdinalIgnoreCase)
            || g.Shortcuts.Values.Any(x => x.Equals(second, StringComparison.OrdinalIgnoreCase))
            || AppSettings.Current.Explorer.SortHotkeys.Values.Any(x => x.Equals(second, StringComparison.OrdinalIgnoreCase)));
        return taken ? "" : second;
    }

    public static void Set(string id, string gesture)
    {
        var g = AppSettings.Current.General;
        if (id == "hub") g.HubHotkey = gesture;
        else if (gesture == Default(id)) g.Shortcuts.Remove(id);
        else g.Shortcuts[id] = gesture;
    }

    /// <summary>True when the pressed gesture is one of the two bound to id.</summary>
    public static bool Is(string id, string gesture) => gesture.Length > 0 &&
        (string.Equals(Get(id), gesture, StringComparison.OrdinalIgnoreCase) || string.Equals(Get(id + "~2"), gesture, StringComparison.OrdinalIgnoreCase));

    /// <summary>The first of ids bound to the gesture, or null.</summary>
    public static string? Match(string gesture, params string[] ids)
    {
        foreach (var id in ids) if (Is(id, gesture)) return id;
        return null;
    }
}
