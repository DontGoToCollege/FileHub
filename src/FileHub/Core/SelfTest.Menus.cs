using System.Windows.Input;
using FileHub.Core.Keys;
using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.UI.Common;

namespace FileHub.Core;

/// <summary>Self-checks for menu letters (no letter twice in a level) and the second, left-hand keys.</summary>
public static partial class SelfTest
{
    private static void MenuChecks()
    {
        // every menu level as its ids; "#" marks a list that varies, "win:" a Windows entry
        const string varying = " #custom #custom #custom", windows = " win:edit win:print win:7zip win:sendto win:share win:include win:restore win:troubleshoot win:scan";
        var levels = new (string Name, string Ids)[]
        {
            ("file", "open openwith crop cut copy rename delete copysend compress compress.7z compress.lock convertto copypath showinexplorer pin colourtag checksumsandcompare mergepdfs openterminal openfolder showmoreoptions properties contextmenu" + varying + windows),
            ("folder", "open newtab newwindow viewtree sorttree grouptree openterminal openhub cut copy pasteinto rename delete copysend compress compress.7z compress.lock copypath showinexplorer pin colourtag findduplicates spacemap properties contextmenu" + varying + windows),
            ("background", "view viewtree sortby sorttree groupby grouptree refresh new paste openterminal openhub compare copypath copysend findduplicates spacemap properties contextmenu showmoreoptions" + varying + windows),
            ("phone", "cut copy savedevice devicemore open"), ("bin", "restore delete restoreall emptybin refresh"),
            ("zip", "open copy pasteinto rename delete zipextract refresh"), ("zip empty", "paste newfolder zipextract refresh"),
            ("video", "play mute subtitles audiotrack speed fullwindow fullscreen snapleft snapright screenshot crop slideshow timeperpicture showinfolder openwith properties"),
            ("picture", "copyimage openwith showinfolder rotateright rotateleft crop snapleft snapright slideshow timeperpicture"),
            ("pdf", "edittext deletemarkup copy selectall copylinkaddress highlight underline strikethrough find markuptools newsignature save undo redo print documentproperties"),
            ("sort", "#sort.Name #sort.Date #sort.Modified #sort.Type #sort.Size #sort.Created #sort.Extension sortasc sortdesc more sortoptions groupby"),
            ("view", "view1 view2 view3 view4 view5 view6 columns showhiddenitems showfileextensions showfiletypeiconsonthumbnails showfullpathinthetitlebar"),
            ("group", "#group. #group.Name #group.Date #group.Type #group.Size collapsegroups expandgroups"),
            ("copy/send", "copyto sendto"), ("copy to", "#fav #fav #fav #fav #fav #fav #fav fav.choose fav.add fav.remove"),
            ("send to", "#fav #fav #fav fav.choose fav.add fav.addprogram fav.addself"), ("new", "newfolder newfile"),
        };
        static List<MenuLetters.Entry> Level(string ids) => ids.Split(' ').Select(id => new MenuLetters.Entry(id, id.Replace("win:", "").Replace("#", ""), id.StartsWith('#'))).ToList();
        static bool Twice(string[] letters) => letters.Where(l => l.Length > 0).GroupBy(l => l, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1);

        Eq("menus: no letter twice in a level", () => string.Join(",", levels.Where(l => Twice(MenuLetters.Assign(Level(l.Ids)))).Select(l => l.Name)), "");
        Eq("menus: an action keeps its letter in every menu", () => string.Join(",", levels.SelectMany(l =>
        {
            var level = Level(l.Ids); var got = MenuLetters.Assign(level);
            // an archive's item menu has both Rename and Refresh: Rename keeps R
            return level.Select((e, i) => MenuLetters.Get(e.Id) is { Length: > 0 } usual && got[i] != usual && !(l.Name == "zip" && e.Id == "refresh") ? $"{l.Name}:{e.Id}={got[i]}" : null).OfType<string>();
        })), "");
        Eq("menus: every usual letter is a menu key", () => string.Join(",", levels.SelectMany(l => l.Ids.Split(' ')).Select(MenuLetters.Get).Where(k => k.Length > 0 && !MenuLetters.Keys.Contains(k))), "");
        Eq("menus: the plan's letters", () => string.Join(" ", "open newtab newwindow openwith cut copy copypath paste pasteinto properties crop compress showinexplorer view sortby new newfolder newfile delete rename refresh copysend pin openterminal openhub convertto compare colourtag groupby sorttree grouptree".Split(' ').Select(MenuLetters.Get)),
            "E Shift+E W W X C Shift+C V V Q B Z A E A W F T D R R S Shift+S T F F B G G Shift+A Shift+G");
        Eq("menus: varying lists take 1-5, then spare letters, FileHub's own first", () => string.Join(" ", MenuLetters.Assign(Level("#a #b #c #d #e #f copy compress.7z"))), "2 3 4 5 Q W C 1");
        Eq("menus: from the name, Shift next", () => string.Join(" ", MenuLetters.Assign(Level("compress win:7zip win:7zip"))), "Z Shift+Z Q");
        Eq("menus: past the keys, none", () =>
        {
            var many = Level(string.Join(" ", Enumerable.Range(0, 25).Select(i => "#t" + i).Concat(Enumerable.Range(0, 25).Select(i => "win:entry" + i))));
            var got = MenuLetters.Assign(many);
            return $"{got.Count(k => k.Length > 0)} {MenuLetters.Keys.Count} {Twice(got)}";
        }, "35 35 False");
        Eq("menus: a greyed entry keeps its letter and takes no other", () => string.Join("|", MenuLetters.Assign(new[] { new MenuLetters.Entry("paste", "Paste", Enabled: false), new MenuLetters.Entry("savedsearches", "Saved searches", Enabled: false) })), "V|");
        Eq("menus: the owner's own letter wins", () =>
        {
            MenuLetters.Set("win:7zip", "C");
            var got = string.Join(" ", MenuLetters.Assign(Level("copy win:7zip")));
            MenuLetters.Set("win:7zip", null);
            return got;
        }, "Shift+C C");

        // second keys
        const string left = " 1 2 3 4 5 Q W E R T A S D F G Z X C V B Oem3 Tab Esc Space F1 F2 F3 F4 F5 Alt Win ";
        static bool LeftHand(string gesture) => gesture.Length == 0 || left.Contains(" " + gesture[(gesture.LastIndexOf('+') + 1)..] + " ", StringComparison.Ordinal);
        // these have their left-hand key in another action (address2) or are a keyboard's own second keys
        const string covered = " address back2 forward2 viewerplay2 viewerzoomin2 viewerzoomout2 ";
        var seconds = Shortcuts.All.Select(d => d.Id).Append("sort.Ascending").Append("sort.Descending").Where(id => Shortcuts.DefaultSecond(id).Length > 0).ToList();
        Eq("keys: every right-hand default has a second key", () => string.Join(",", Shortcuts.All.Where(d => !LeftHand(d.Default) && !covered.Contains($" {d.Id} ") && Shortcuts.DefaultSecond(d.Id).Length == 0).Select(d => d.Id)), "");
        Eq("keys: second keys are left-hand", () => string.Join(",", seconds.Where(id => !LeftHand(Shortcuts.DefaultSecond(id)))), "");
        Eq("keys: a second key is nobody else's in its place or around it", () =>
        {
            var taken = Shortcuts.All.Select(d => (d.Id, Key: d.Default)).Concat(seconds.Where(id => !id.StartsWith("sort.")).Select(id => (Id: id, Key: Shortcuts.DefaultSecond(id))))
                .Concat(SortFields.DefaultHotkeys().Select(h => (Id: "sort", Key: h.Value))).ToList();
            string Place(string id) => id == "sort" ? "explorer" : ActionTable.PlaceOf(id);
            return string.Join(",", seconds.Where(id => !id.StartsWith("sort.")).SelectMany(id => taken.Where(t => t.Id != id && t.Key.Equals(Shortcuts.DefaultSecond(id), StringComparison.OrdinalIgnoreCase)
                && (Place(t.Id) == Place(id) || Places.Nested(Place(t.Id), Place(id)) && Shortcuts.All.Any(d => d.Default == t.Key))).Select(t => $"{id}={t.Id}")));
        }, "");
        Eq("keys: second keys are written as a press is", () => string.Join(" ", new[] { (ModifierKeys.None, Key.Oem3), (ModifierKeys.Control | ModifierKeys.Shift, Key.Oem3), (ModifierKeys.Shift | ModifierKeys.Alt, Key.D), (ModifierKeys.Alt, Key.D1) }.Select(k => ListEditorWindow.FormatGesture(k.Item1, k.Item2))),
            "Oem3 Ctrl+Shift+Oem3 Shift+Alt+D Alt+1");
        Eq("keys: a second key reaches its action", () =>
        {
            var table = ActionTable.All(SortFields.DefaultHotkeys()).ToArray();
            string Hit(string stack, string gesture) => Resolver.Resolve(stack.Split(','), gesture, null, table, Shortcuts.Get).FirstOrDefault(h => !h.Action.Keys.Contains('*')).Action?.Id ?? "";
            return $"{Hit("list,explorer", "Ctrl+D")} {Hit("list,explorer", "Alt+E")} {Hit("explorer", "Alt+A")} {Hit("video,pdf,viewer,explorer", "X")} {Hit("viewer,explorer", "X")} {Hit("explorer", "Ctrl+Alt+Q")} {Hit("text,explorer", "Ctrl+Shift+Z")}|";
        }, "delete open back viewerseekfwd viewernext sort.Ascending |");
        Eq("keys: on a mark every list delete key is the mark's", () =>
        {
            var table = ActionTable.All().ToArray();
            return string.Join(" ", new[] { "Ctrl+D", "Shift+Alt+D" }.Select(g => Resolver.Resolve(new[] { "markup", "explorer" }, g, null, table, Shortcuts.Get).First().Action.Place));
        }, "markup markup");
        Eq("keys: the owner's rebinding beats a second key", () =>
        {
            Shortcuts.Set("newtab", "Ctrl+D");
            string got = $"{Shortcuts.Is("delete", "Ctrl+D")} {Shortcuts.Is("delete", "Delete")}";
            Shortcuts.Set("newtab", Shortcuts.Find("newtab").Default);
            return got;
        }, "False True");
    }
}
