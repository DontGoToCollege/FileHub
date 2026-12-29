using FileHub.Core.Settings;

namespace FileHub.Core.Keys;

/// <summary>One surface family the owner thinks of as one thing: its buttons, menus and keys say the same.</summary>
public enum Area { Explorer, Picture, Video, Pdf, Pages, Hub, Start, Taskbar }

/// <summary>
/// One action of an area. <paramref name="Keys"/>: the shortcut ids that press it, the one shown first ("=X": a fixed key).
/// <paramref name="Entries"/>: the menu entry ids that are it. <paramref name="MenuOnly"/>: its "=X" is a letter in menus
/// and on badges, not a key outside them.
/// </summary>
public sealed record AreaAction(string[] Keys, string[] Entries, bool MenuOnly = false);

/// <summary>
/// The one table of what each area's keys are (docs\plans\one-key-per-action.md). Menu letters, Alt badges, tooltips and
/// the on-screen video buttons all read it, so an action says one key everywhere and a rebind changes every place at once.
/// A new button names its action (KeyDispatcher.TipKey, "-" for none); a new menu entry is a row's entry here or is listed
/// in <see cref="NoAction"/>.
/// </summary>
public static class AreaKeys
{
    private static AreaAction A(string keys, string entries = "", bool menuOnly = false) =>
        new(keys.Split(' '), entries.Split(' ', StringSplitOptions.RemoveEmptyEntries), menuOnly);

    // what every viewer has
    private static readonly AreaAction[] Viewer =
    {
        A("viewerfull", "fullwindow"), A("viewerfullscreen~2 viewerfullscreen", "fullscreen leavefullscreen"), A("viewerframeless"),
        A("viewerleave", "backtofiles"), A("snapleft~2 snapleft", "snapleft"), A("snapright~2 snapright", "snapright"),
        A("viewerinfo~2 viewerinfo", "documentproperties"),
        A("vieweropenwith", "openwith"), A("viewerfolder", "showinfolder"),
    };

    // pictures and PDFs step with the arrows' keys; videos seek with them
    private static readonly AreaAction[] Stepping = { A("viewerprev~2 viewerprev"), A("viewernext~2 viewernext") };
    private static readonly AreaAction[] Turning = { A("viewerrotate", "rotateright"), A("viewerrotateleft", "rotateleft") };
    private static readonly AreaAction[] Zooming =
    {
        A("viewerzoomout~2 viewerzoomout viewerzoomout2"), A("viewerzoomin~2 viewerzoomin viewerzoomin2"),
        A("viewerfit~2 viewerfit"), A("viewer100"),
    };

    private static readonly Dictionary<Area, AreaAction[]> All = new()
    {
        [Area.Explorer] = new[]
        {
            A("open2 open~2 open", "open"), A("opentab", "newtab"), A("newwindow~2 newwindow", "newwindow"), A("openwith", "openwith"),
            A("openterminal", "openterminal"), A("openhub", "openhub"),
            A("cut", "cut"), A("copy", "copy"), A("paste", "paste pasteinto"), A("rename~2 rename", "rename"),
            A("delete~2 delete", "delete"), A("permanentdelete~2 permanentdelete"), A("selectall", "selectall"),
            A("compress", "compress"), A("copypath", "copypath"), A("showinexplorer", "showinexplorer"), A("pin", "pin"),
            A("properties2 properties~2 properties", "properties"), A("undo undo2", "undo"), A("redo~2 redo", "redo"),
            A("newfolder~2 newfolder", "newfolder win:newfolder"),
            A("newtab"), A("closetab"), A("reopentab"), A("nexttab"), A("prevtab"),
            A("search search2"), A("address2 address"), A("back~2 back back2"), A("forward~2 forward forward2"), A("up~2 up uplist~2 uplist"),
            A("refresh", "refresh"), A("preview~2 preview"), A("dual"), A("quickpreview"),
            A("tab1 tab1~2"), A("tab2 tab2~2"), A("tab3 tab3~2"), A("tab4 tab4~2"), A("tab5 tab5~2"), A("tab6 tab6~2"), A("tab7 tab7~2"), A("tab8 tab8~2"), A("tab9 tab9~2"),
            A("view1", "view1"), A("view2", "view2"), A("view3", "view3"), A("view4", "view4"), A("view5", "view5"), A("view6~2 view6", "view6"),
            A("collapsegroups~2 collapsegroups", "collapsegroups"), A("expandgroups~2 expandgroups", "expandgroups"), A("compare", "compare"), A("help"),
        },
        [Area.Picture] = Viewer.Concat(Stepping).Concat(Turning).Concat(Zooming).Concat(new[]
        {
            A("viewerhud~2 viewerhud"),
            A("viewercrop", "crop"), A("viewerfliph~2 viewerfliph"), A("viewerflipv~2 viewerflipv"), A("viewercopy", "copyimage"),
            A("viewerslideshow~2 viewerslideshow", "slideshow"), A("=Enter"), A("=Esc"),   // the crop bar's Save and Cancel
        }).ToArray(),
        [Area.Video] = Viewer.Concat(new[]
        {
            A("viewerhud~2 viewerhud"),
            A("viewerplay2 viewerplay", "play pause"), A("viewermute~2 viewermute", "mute"),
            A("viewerseekback~2 viewerseekback"), A("viewerseekfwd~2 viewerseekfwd"), A("viewerjumpback~2 viewerjumpback"), A("viewerjumpfwd~2 viewerjumpfwd"),
            A("viewerprevfile~2 viewerprevfile"), A("viewernextfile~2 viewernextfile"), A("viewervoldown~2 viewervoldown"), A("viewervolup~2 viewervolup"),
            A("viewerframe~2 viewerframe"), A("viewerframeback~2 viewerframeback"), A("viewerfaster~2 viewerfaster"), A("viewerslower~2 viewerslower"),
            A("viewersubs"), A("viewernextsub"), A("viewernextaudio"), A("viewershot", "screenshot"),
            A("viewervideocrop", "crop"), A("viewerproperties", "properties"),
            A("=G", "subtitles", menuOnly: true), A("=Shift+G", "audiotrack", menuOnly: true), A("=D", "speed", menuOnly: true),
            A("=Enter"), A("=Esc"),
        }).ToArray(),
        [Area.Pdf] = Viewer.Concat(Stepping).Concat(Turning).Concat(Zooming).Concat(new[]
        {
            A("viewerhud"),   // H alone: Shift+C is Copy link here
            A("viewerfitpage~2 viewerfitpage"), A("search", "find"), A("=F3"), A("=Shift+F3"), A("=Esc"),
            A("viewermarkup", "markuptools"), A("pdfhighlight", "highlight"), A("pdfunderline", "underline"), A("pdfstrike", "strikethrough"),
            A("pdfnote", "edittext"), A("viewerdelete viewerdelete~2", "deletemarkup"), A("viewercopy", "copy"), A("selectall", "selectall"),
            A("pdfcopylink", "copylinkaddress"), A("viewersave", "save"), A("viewersaveas"), A("undo undo2", "undo"), A("viewerredo~2 viewerredo", "redo"),
            A("viewerprint~2 viewerprint", "print"),
        }).ToArray(),
        [Area.Pages] = Turning.Concat(new[]
        {
            A("viewerdelete viewerdelete~2"), A("selectall"), A("undo undo2"), A("viewerredo~2 viewerredo"), A("=Esc"), A("viewersaveas"),
        }).ToArray(),
        [Area.Hub] = new[]
        {
            A("search search2"), A("help"), A("=Esc"), A("openfolder~2 openfolder", "openfolder opencontainingfolder"),
            A("open2 open~2 open", "open"), A("cut", "cut"), A("copy", "copy"), A("paste", "paste pasteinto"), A("rename~2 rename", "rename"),
            A("delete~2 delete", "delete"), A("permanentdelete~2 permanentdelete"), A("selectall", "selectall"), A("copypath", "copypath"),
            A("properties2 properties~2 properties", "properties"), A("=Enter"),
        },
        [Area.Start] = new[]
        {
            A("open2 open~2 open", "open"), A("showinexplorer", "openfilelocation"), A("pin", "pin pintostart unpinfromstart"),
            A("copy", "copy"), A("copypath", "copypath"), A("openterminal", "openterminal"), A("openwith", "openwith"),
            A("properties2 properties~2 properties", "properties"), A("=Esc"),
        },
        [Area.Taskbar] = new[]
        {
            A("barrestore", "restore"), A("barmin", "minimize"), A("barmax", "maximize"), A("barclose", "closewindow"), A("barcloseall", "closeallwindows"),
            A("barpin", "pintotaskbar unpinfromtaskbar"), A("bartaskmgr", "taskmanager"), A("bardesktop", "showthedesktop"), A("barsettings", "taskbarsettings"),
        },
    };

    /// <summary>Menu entries that have no action, by area: they get leftover letters. Lists that vary ("#…") and Windows'
    /// own entries ("win:…") need no line.</summary>
    private static readonly Dictionary<Area, string> Leftover = new()
    {
        [Area.Explorer] = "view viewtree tree.view1 tree.view2 tree.view3 tree.view4 tree.view5 tree.view6 sortby sorttree sorttreecurrent sortasc sortdesc sortadvanced sortname more sortoptions groupby grouptree " +
            "choosesortsandhotkeys remembersortforeachfolder usethesamesortforallfolders resetthisfoldertothedefaultsort new newfile importdevice copysend copyto sendto " +
            "fav.choose fav.add fav.addself fav.addprogram fav.remove compress.7z compress.lock convertto mergepdfs checksumsandcompare findduplicates spacemap crop extract zipextract " +
            "savedevice devicemore copy.device checksums restore restoreall emptybin colourtag newtag edittags contextmenu showmoreoptions columns showhiddenitems showfileextensions " +
            "showfiletypeiconsonthumbnails showfullpathinthetitlebar notag showeverythingwithatag ascending descending settings.newwindow settings.newtab settings.copyacross settings.infilehub settings.zip settings.media settings.all historylength",
        [Area.Picture] = "timeperpicture",
        [Area.Video] = "slideshow timeperpicture",
        [Area.Pdf] = "newsignature",
        [Area.Pages] = "",
        [Area.Hub] = "openwith openhub openterminal newtab newwindow showinexplorer compress compress.7z compress.lock convertto crop copysend copyto sendto pin colourtag " +
            "findduplicates spacemap contextmenu showmoreoptions checksumsandcompare checksums mergepdfs fav.choose fav.add fav.addself fav.addprogram fav.remove notag showeverythingwithatag newtag edittags",
        [Area.Start] = "removefromthislist runasadministrator movetofront moveearlier movelater startmenusettings removefromstart restart sleep signout lock hibernate shutdown " +
            "newtab newwindow viewtree sorttree grouptree openhub cut pasteinto rename delete copysend copyto sendto compress compress.7z compress.lock convertto crop " +
            "showinexplorer colourtag checksumsandcompare mergepdfs findduplicates spacemap contextmenu showmoreoptions savedevice devicemore fav.choose fav.add fav.addself fav.addprogram fav.remove notag showeverythingwithatag newtag edittags",
        [Area.Taskbar] = "autohidethetaskbar lockthetaskbar matchtaskbarsizesacrossmonitors positiononthismonitor windowbuttons showseconds showdate gobacktowindowstaskbar taskbarapp iconandtitle iconsonly groupwindowsofthesameapp onlythismonitorswindows allwindowsoneverytaskbar",
    };

    public static IReadOnlyList<AreaAction> Actions(Area area) => All[area];
    public static IEnumerable<string> NoAction(Area area) => Leftover[area].Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Areas where a bare letter jumps to a name (or is typed): the key is Ctrl+letter, menu and badge show the letter.</summary>
    public static bool Typing(Area area) => area is Area.Explorer or Area.Hub or Area.Start;

    private static string Get(string key) => key.StartsWith('=') ? key[1..] : Shortcuts.Get(key);

    // a button named by a fixed key ("=F3") says the key the owner moved that action to
    private static readonly Dictionary<(Area, string), string> FixedOf = new()
    {
        [(Area.Pdf, "=F3")] = "pdffindnext#0", [(Area.Pdf, "=Shift+F3")] = "pdffindprev#0", [(Area.Pdf, "=Esc")] = "pdfescape#0",
        [(Area.Pages, "=Esc")] = "pagesclose#0", [(Area.Hub, "=Esc")] = "hubclear#0", [(Area.Start, "=Esc")] = "startclose#0",
    };

    /// <summary>The owner's key for a button named <paramref name="id"/>, or null.</summary>
    public static string? Moved(Area area, string id) => FixedOf.TryGetValue((area, id), out var slot) ? AppSettings.Current.General.FixedKeys.GetValueOrDefault(slot) : null;

    /// <summary>The key an action says: the owner's own if they set one, else FileHub's left-hand one. "" when unbound.</summary>
    public static string Shown(AreaAction a)
    {
        var own = AppSettings.Current.General.Shortcuts;
        foreach (var k in a.Keys) if (own.ContainsKey(k) && Get(k) is { Length: > 0 } g) return g;
        foreach (var k in a.Keys) if (Get(k) is { Length: > 0 } g) return g;
        return "";
    }

    /// <summary>A key as it is typed on a badge or in a menu of the area: Ctrl is left off where letters are typed.</summary>
    public static string Short(Area area, string gesture) =>
        Typing(area) && gesture.StartsWith("Ctrl+", StringComparison.Ordinal) && !gesture.Contains("Alt+", StringComparison.Ordinal) && gesture.Length > 5 ? gesture[5..] : gesture;

    /// <summary>The action's letter in a menu of the area, and its badge.</summary>
    public static string Letter(Area area, AreaAction a) => Short(area, Shown(a));

    /// <summary>The action a button's TipKey (a shortcut id, or "=Esc") names, or null.</summary>
    public static AreaAction? ForButton(Area area, string id) => All[area].FirstOrDefault(a => a.Keys.Contains(id)) ?? All[area].FirstOrDefault(a => a.Keys.Contains(id + "~2"));

    public static AreaAction? ForEntry(Area area, string entry) => All[area].FirstOrDefault(a => a.Entries.Contains(entry));

    public static bool Declared(Area area, string entry) =>
        entry.StartsWith('#') || entry.StartsWith("win:", StringComparison.Ordinal) || ForEntry(area, entry) != null || NoAction(area).Contains(entry);

    /// <summary>Every key an action of the area answers to, as typed on a badge or in a menu: no leftover letter may be one.</summary>
    public static HashSet<string> Taken(Area area)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in All[area])
        {
            foreach (var k in a.Keys)
                foreach (var key in k.StartsWith('=') || k.EndsWith("~2", StringComparison.Ordinal) ? new[] { k } : new[] { k, k + "~2" })
                    if (Get(key) is { Length: > 0 } g) taken.Add(Short(area, g));
        }
        return taken;
    }

    /// <summary>A gesture as a badge, a menu or a tooltip writes it.</summary>
    public static string Pretty(string gesture)
    {
        if (gesture.Length == 0) return "";
        int cut = gesture.Length < 2 ? -1 : gesture.LastIndexOf('+', gesture.Length - 2);
        string mods = gesture[..(cut + 1)], key = gesture[(cut + 1)..];
        key = key switch { "Add" => "+", "Subtract" => "-", "Delete" => "Del", "PageUp" => "PgUp", "PageDown" => "PgDn", _ => KeyName(key) };
        return mods.Replace("Ctrl+", "^").Replace("Shift+", "⇧") + key;
    }

    /// <summary>A gesture as it is read: "Ctrl+OemPeriod" is "Ctrl+.".</summary>
    public static string KeyName(string gesture)
    {
        int cut = gesture.Length < 2 ? -1 : gesture.LastIndexOf('+', gesture.Length - 2);
        string key = gesture[(cut + 1)..] switch
        {
            "Oem3" => "`", "OemPlus" => "+", "Add" => "Num +", "OemMinus" => "-", "Subtract" => "Num -", "OemPeriod" => ".", "OemComma" => ",", "Oem1" => ";",
            "OemQuotes" => "'", "Oem6" => "]", "OemOpenBrackets" => "[", "Oem2" or "OemQuestion" => "/", "Oem5" => "\\", var k => k,
        };
        return gesture[..(cut + 1)] + key;
    }
}
