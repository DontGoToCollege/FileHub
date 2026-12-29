using FileHub.Core.Keys;
using FileHub.Core.Search;
using FileHub.Core.Settings;

namespace FileHub.Core;

/// <summary>Self-checks for the one-key table (Core\Keys\AreaKeys): per area no key twice, menus and badges say the key that works, a rebind moves all of them.</summary>
public static partial class SelfTest
{
    // every menu as its entry ids, by area; "#" marks a list that varies, "win:" a Windows entry
    private static readonly (Area Area, string Name, string Ids)[] MenuLevels =
    {
        (Area.Explorer, "file", "open openwith crop cut copy rename delete copysend compress compress.7z compress.lock convertto copypath showinexplorer pin colourtag checksumsandcompare mergepdfs openterminal showmoreoptions properties contextmenu #custom #custom win:edit win:print win:7zip win:sendto win:share"),
        (Area.Explorer, "folder", "open newtab newwindow viewtree sorttree grouptree openterminal openhub cut copy pasteinto rename delete copysend compress compress.7z compress.lock copypath showinexplorer pin colourtag findduplicates spacemap properties contextmenu #custom win:include win:scan"),
        (Area.Explorer, "background", "view viewtree sortby sorttree groupby grouptree refresh new paste openterminal openhub compare copypath copysend findduplicates spacemap properties contextmenu showmoreoptions #custom win:new"),
        (Area.Explorer, "bin", "restore delete restoreall emptybin refresh"), (Area.Explorer, "zip", "open copy pasteinto rename delete zipextract refresh"),
        (Area.Explorer, "phone", "cut copy savedevice devicemore open"), (Area.Explorer, "new", "newfolder newfile"), (Area.Explorer, "history", "undo redo #history #history historylength"),
        (Area.Explorer, "view", "view1 view2 view3 view4 view5 view6 columns showhiddenitems showfileextensions showfiletypeiconsonthumbnails showfullpathinthetitlebar"),
        (Area.Explorer, "sort", "#sort.Name #sort.Date #sort.Modified #sort.Type #sort.Size #sort.Created sortasc sortdesc more sortoptions"),
        (Area.Explorer, "group", "#group. #group.Name #group.Date #group.Type collapsegroups expandgroups"),
        (Area.Explorer, "settings", "settings.newtab settings.copyacross settings.newwindow settings.infilehub settings.zip settings.media settings.all"),
        (Area.Picture, "picture", "copyimage openwith showinfolder rotateright rotateleft crop snapleft snapright slideshow timeperpicture"),
        (Area.Video, "video", "play mute subtitles audiotrack speed fullwindow fullscreen snapleft snapright screenshot crop slideshow timeperpicture showinfolder openwith properties"),
        (Area.Video, "video, filling the window", "pause mute backtofiles leavefullscreen"),
        (Area.Pdf, "pdf", "edittext deletemarkup copy selectall copylinkaddress highlight underline strikethrough find markuptools newsignature save undo redo print documentproperties"),
        (Area.Hub, "results", "open openwith openterminal openhub cut copy rename delete copysend compress copypath showinexplorer pin colourtag openfolder properties contextmenu"),
        (Area.Start, "results", "open openfilelocation openwith openterminal cut copy rename delete copypath showinexplorer pin properties"),
        (Area.Start, "favourites and tags", "fav.choose fav.add fav.addself fav.addprogram fav.remove notag showeverythingwithatag newtag edittags"),
        (Area.Start, "tile", "open openfilelocation movetofront moveearlier movelater unpinfromstart startmenusettings"),
        (Area.Taskbar, "window", "restore minimize maximize closewindow"), (Area.Taskbar, "app", "#category #jump #jump taskbarapp pintotaskbar closeallwindows"),
        (Area.Taskbar, "bar", "autohidethetaskbar lockthetaskbar matchtaskbarsizesacrossmonitors positiononthismonitor windowbuttons showseconds showdate taskmanager showthedesktop taskbarsettings gobacktowindowstaskbar"),
    };

    private static void AreaChecks()
    {
        static List<MenuLetters.Entry> Level(string ids) => ids.Split(' ').Select(id => new MenuLetters.Entry(id, id.Replace("win:", "").Replace("#", ""), id.StartsWith('#'), Key: id)).ToList();
        static string Menu(Area area, string ids) => string.Join(" ", MenuLetters.Assign(Level(ids), area));
        static string Letter(Area area, string id) => AreaKeys.ForButton(area, id) is { } a ? AreaKeys.Letter(area, a) : "none";
        var areas = Enum.GetValues<Area>();

        // the keys of every action as typed, both keys of each shortcut it names; Enter and Esc are the crop bar's and a mode's own
        static IEnumerable<(int Action, string Key)> KeysOf(Area area) => AreaKeys.Actions(area).SelectMany((a, i) => a.Keys
            .SelectMany(k => k.StartsWith('=') || k.EndsWith("~2", StringComparison.Ordinal) ? new[] { k } : new[] { k, k + "~2" })
            .Select(k => AreaKeys.Short(area, k.StartsWith('=') ? k[1..] : Shortcuts.Get(k))).Where(g => g.Length > 0 && g is not ("Enter" or "Esc")).Select(g => (i, g.ToUpperInvariant())));
        Eq("areas: no two actions of an area answer to one key", () => string.Join(",", areas.SelectMany(area => KeysOf(area).GroupBy(x => x.Key).Where(g => g.Select(x => x.Action).Distinct().Count() > 1 && !(area == Area.Pdf && g.Key == "SHIFT+C")).Select(g => $"{area}:{g.Key}"))), "");
        Eq("areas: every action names real shortcuts and has a key", () => string.Join(",", areas.SelectMany(area => AreaKeys.Actions(area)
            .Where(a => a.Keys.Any(k => !k.StartsWith('=') && Shortcuts.All.All(d => d.Id != (k.EndsWith("~2", StringComparison.Ordinal) ? k[..^2] : k))) || AreaKeys.Shown(a).Length == 0).Select(a => $"{area}:{a.Keys[0]}"))), "");
        var all = ActionTable.All().ToArray();
        Eq("areas: every key a badge or menu says reaches an action there", () => string.Join(",", areas.SelectMany(area =>
        {
            var stack = (area switch
            {
                Area.Explorer => "list,explorer", Area.Picture => "viewer", Area.Video => "video,viewer", Area.Pdf => "markup,pdf,viewer",
                Area.Pages => "pdfpages", Area.Hub => "searchpage,hub,list", Area.Start => "startlist,start", _ => "taskbar",
            }).Split(',');
            return AreaKeys.Actions(area).Where(a => !a.MenuOnly && !a.Keys.All(k => k.StartsWith('='))
                && !Resolver.Resolve(stack, AreaKeys.Shown(a), null, all, Shortcuts.Get).Any(h => !h.Action.Keys.Contains('*'))).Select(a => $"{area}:{AreaKeys.Shown(a)}");
        })), "");
        Eq("areas: every menu entry is an action or declared none", () => string.Join(",", MenuLevels.SelectMany(l => l.Ids.Split(' ').Where(id => !AreaKeys.Declared(l.Area, id)).Select(id => $"{l.Area}:{id}"))), "");
        Eq("areas: no entry is both", () => string.Join(",", areas.SelectMany(area => AreaKeys.NoAction(area).Where(id => AreaKeys.ForEntry(area, id) != null).Select(id => $"{area}:{id}"))), "");
        Eq("areas: no letter twice in a menu", () => string.Join(",", MenuLevels.Where(l => MenuLetters.Assign(Level(l.Ids), l.Area).Where(k => k.Length > 0).GroupBy(k => k, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1)).Select(l => l.Name)), "");
        Eq("areas: a menu letter is the action's key, the one its button's badge shows, and a press of it reaches the action", () => string.Join(",", MenuLevels.SelectMany(l =>
        {
            var level = Level(l.Ids); var got = MenuLetters.Assign(level, l.Area);
            return level.Select((e, i) => AreaKeys.ForEntry(l.Area, e.Id) is { } a && got[i] != AreaKeys.Short(l.Area, AreaKeys.Shown(a)) ? $"{l.Area}:{e.Id}={got[i]}" : null).OfType<string>();
        })), "");
        Eq("areas: any other entry's letter does nothing in the area", () => string.Join(",", MenuLevels.SelectMany(l =>
        {
            var level = Level(l.Ids); var got = MenuLetters.Assign(level, l.Area); var taken = AreaKeys.Taken(l.Area);
            return level.Select((e, i) => !e.Varying && e.Id != "fav.choose" && AreaKeys.ForEntry(l.Area, e.Id) == null && MenuLetters.SortField(e.Id) == null && taken.Contains(got[i]) ? $"{l.Area}:{e.Id}={got[i]}" : null).OfType<string>();
        })), "");

        Eq("menus: favourites and Choose folder are numbered", () => Menu(Area.Explorer, "#fav #fav #fav fav.choose"), "1 2 3 4");
        Eq("menus: past five, still numbers", () => Menu(Area.Explorer, "#fav #fav #fav #fav #fav #fav #fav"), "1 2 3 4 5 6 7");

        Eq("menus: an entry's own key, by destination and not by place", () =>
        {
            var general = AppSettings.Current.General;
            var was = general.MenuKeys;
            general.MenuKeys = new() { ["#fav:b"] = "K", ["copy"] = "Y", ["rename"] = "" };
            string got = $"{Menu(Area.Explorer, "#fav:a #fav:b #fav:c copy rename")}|{Menu(Area.Explorer, "#fav:b #fav:a")}";
            var at = new AppSettings(); at.General.MenuKeys["#copy:E:\\x"] = "K"; at.General.MenuKeys["#tag:Red"] = "R";
            DriveMove.Apply(at, "E:\\", "F:\\");
            general.MenuKeys = was;
            return $"{got}|{string.Join(" ", at.General.MenuKeys.Keys.Order(StringComparer.Ordinal))}";
        }, "1 K 2 Y |K 1|#copy:F:\\x #tag:Red");

        // the plan's table (docs\plans\one-key-per-action.md), as badges and menus write it
        static string Said(Area area, string ids) => string.Join(" ", ids.Split(' ').Select(id => AreaKeys.Pretty(Letter(area, id))));
        Eq("areas: File Explorer's keys", () => Said(Area.Explorer, "open opentab newwindow openwith openterminal openhub cut copy paste rename delete permanentdelete selectall compress copypath showinexplorer pin properties"),
            "E ⇧E ⇧R ⇧Q G ⇧G X C V R D ⇧Alt+D A B ⇧C ⇧A ⇧S Q");
        Eq("areas: File Explorer's keys, the window's", () => Said(Area.Explorer, "undo redo newfolder newtab closetab reopentab search address back forward up refresh preview dual quickpreview tab1 view1 view6 collapsegroups expandgroups compare"),
            "Z ⇧Z ⇧F T W ⇧T F Alt+D Alt+A Alt+S Alt+W F5 Alt+V ⇧D Space 1 ⇧1 ⇧` ⇧W ⇧X ⇧F2");
        Eq("areas: pictures", () => Said(Area.Picture, "viewerprev viewernext viewerzoomout viewerzoomin viewerfit viewer100 viewerrotate viewerrotateleft viewercrop viewerfliph viewerflipv viewerinfo viewercopy vieweropenwith viewerfolder viewerslideshow viewerfull viewerfullscreen viewerframeless viewerleave snapleft snapright viewerhud"),
            "Z X Q W ` 1 R ⇧R C ⇧G ⇧V ⇧Q ^C ⇧T ⇧B G F ⇧F T Esc ^⇧Q ^⇧E ⇧C");
        Eq("areas: video and audio", () => Said(Area.Video, "viewerplay viewermute viewerseekback viewerseekfwd viewerjumpback viewerjumpfwd viewerprevfile viewernextfile viewervolup viewervoldown viewerframe viewerframeback viewerfaster viewerslower viewersubs viewernextsub viewernextaudio viewershot viewervideocrop vieweropenwith viewerfolder viewerproperties viewerinfo viewerfull viewerfullscreen viewerleave =G =Shift+G =D"),
            "K B Z X ⇧Z ⇧X ⇧A ⇧D W Q E ⇧E ⇧W ⇧S C V A S R ⇧T ⇧B ⇧R ⇧Q F ⇧F Esc G ⇧G D");
        Eq("areas: PDF", () => Said(Area.Pdf, "viewerprev viewernext viewerzoomout viewerzoomin viewer100 viewerfit viewerfitpage viewerrotate search viewermarkup pdfhighlight pdfunderline pdfstrike pdfnote viewerdelete viewercopy selectall pdfcopylink viewersave viewersaveas undo viewerredo viewerprint viewerinfo viewerhud"),
            "Z X Q W 1 ` ⇧` R ^F E G V ⇧V ⇧E Del ^C ^A ⇧C ^S ^⇧S ^Z ^⇧Z ^R ⇧Q H");
        Eq("areas: page manager, Hub, Start, taskbar", () => $"{Said(Area.Pages, "viewerrotate viewerrotateleft viewerdelete selectall undo viewerredo =Esc viewersaveas")}|{Said(Area.Hub, "search help openfolder open rename")}|{Said(Area.Start, "open showinexplorer pin copy copypath openterminal")}|{Said(Area.Taskbar, "barrestore barmin barmax barclose barcloseall barpin bartaskmgr bardesktop barsettings")}",
            "R ⇧R Del ^A ^Z ^⇧Z Esc ^⇧S|F F1 ⇧E E R|E ⇧A ⇧S C ⇧C G|E Z A C ⇧C ⇧S T D S");
        Eq("areas: a sort's letter is its Ctrl+Alt key", () =>
        {
            var hot = AppSettings.Current.Explorer.SortHotkeys;
            var was = new Dictionary<string, string>(hot);
            foreach (var (k, v) in SortFields.DefaultHotkeys()) hot[k] = v;
            string got = Menu(Area.Explorer, "#sort.Name #sort.Date sortasc sortdesc");
            hot.Clear(); foreach (var (k, v) in was) hot[k] = v;
            return got;
        }, "1 2 Q A");

        // one rebind per area: the key, the menu letter and the badge move together
        string Rebound(Area area, string id, string key, string entry, string stack)
        {
            Shortcuts.Set(id, key);
            var table = ActionTable.All().ToArray();
            string menu = entry.Length > 0 ? Menu(area, entry) : "";
            string hit = Resolver.Resolve(stack.Split(','), key, null, table, Shortcuts.Get).FirstOrDefault(h => !h.Action.Keys.Contains('*')).Action?.Id ?? "";
            string got = $"{menu}/{Letter(area, id)}/{hit}";
            Shortcuts.Set(id, id == "hub" ? key : Shortcuts.Find(id).Default);
            return got;
        }
        Eq("rebind: File Explorer", () => Rebound(Area.Explorer, "copy", "Ctrl+K", "copy", "list,explorer"), "K/K/copy");
        Eq("rebind: pictures", () => Rebound(Area.Picture, "viewercrop", "K", "crop", "viewer,explorer"), "K/K/viewercrop");
        Eq("rebind: video, over its second key", () => Rebound(Area.Video, "viewermute", "N", "mute", "video,viewer,explorer"), "N/N/viewermute");
        Eq("rebind: PDF", () => Rebound(Area.Pdf, "pdfunderline", "U", "underline", "pdf,viewer,explorer"), "U/U/pdfunderline");
        Eq("rebind: page manager", () => Rebound(Area.Pages, "viewerrotate", "T", "", "pdfpages"), "/T/pagesrotate");
        Eq("rebind: Hub", () => Rebound(Area.Hub, "openfolder", "Ctrl+J", "openfolder", "hub"), "J/J/openfolder");
        Eq("rebind: Start menu", () => Rebound(Area.Start, "pin", "Ctrl+K", "pin", "startlist,start"), "K/K/startpin");
        Eq("rebind: taskbar", () => Rebound(Area.Taskbar, "barclose", "X", "closewindow", "taskbar"), "X/X/barclose");
        Eq("rebind: a key the owner had given away isn't taken by a new default", () =>
        {
            Shortcuts.Set("newtab", "Ctrl+E"); Shortcuts.Set("viewerrotate", "C");
            string got = $"{Shortcuts.Get("open2")}|{Shortcuts.Get("viewercrop")}|{Letter(Area.Explorer, "open")}";
            Shortcuts.Set("newtab", Shortcuts.Find("newtab").Default); Shortcuts.Set("viewerrotate", "R");
            return got;
        }, "||Alt+E");
    }
}
