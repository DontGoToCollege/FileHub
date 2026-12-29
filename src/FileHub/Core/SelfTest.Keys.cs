using FileHub.Core.Keys;
using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.Platform;

namespace FileHub.Core;

/// <summary>Self-checks for the hotkeys: every place and key through the resolver, with the default bindings.</summary>
public static partial class SelfTest
{
    private static void KeyChecks()
    {
        ShortcutListChecks();
        static string Default(string id) => id.EndsWith("~2") ? Shortcuts.DefaultSecond(id[..^2]) : Shortcuts.Find(id).Default;
        static IEnumerable<KeyAction> Table(params (string Field, string Keys)[] sorts) => ActionTable.All(sorts.Select(s => KeyValuePair.Create(s.Field, s.Keys))).ToArray();
        var table = Table();
        // the actions a key reaches, in order, without the ones that look at any key (crop, preview, PDF scrolling…)
        string Hits(string stack, string gesture, string? alt = null, IEnumerable<KeyAction>? with = null) =>
            string.Join(" ", Resolver.Resolve(stack.Split(','), gesture, alt, with ?? table, Default).Where(h => !h.Action.Keys.Contains('*')).Select(h => h.Action.Id));

        Eq("keys: the probe lets Alt+Tab and Alt+Esc switch windows", () => string.Join(" ", new[] { (0x09u, true), (0x1Bu, true), (0x09u, false), (0x1Bu, false), (0x41u, true) }.Select(x => KeyboardHook.SwitchesWindows(x.Item1, x.Item2))), "True True False False False");
        // what the hook's list costs, worked out again each time the keys move to another place (App.SendAppKeys). Only told:
        // a busy PC must not fail it. shortcut: not cached while under about 5 ms
        var gestures = Shortcuts.All.Where(d => d.Group != Shortcuts.Global).SelectMany(d => new[] { Shortcuts.Get(d.Id), Shortcuts.Get(d.Id + "~2") }).Where(g => g.Length > 0).Distinct().ToArray();
        var clock = new System.Diagnostics.Stopwatch();
        int taken = 0;
        var cost = new[] { "list,explorer", "video,pdf,viewer,explorer", "searchpage,hub" }.Select(stack =>
        {
            double best = double.MaxValue;
            for (int i = 0; i < 5; i++)   // the first go is the compiler's
            {
                clock.Restart();
                var now = ActionTable.All().ToArray();
                taken = gestures.Count(g => Resolver.Takes(stack.Split(','), g, now, Shortcuts.Get));
                best = Math.Min(best, clock.Elapsed.TotalMilliseconds);
            }
            return $"{stack}: {taken} of {gestures.Length} in {best:0.00} ms";
        }).ToArray();
        Lines.Add("INFO keys: the hook's list, " + string.Join("; ", cost));
        Eq("keys: every action's place exists", () => string.Join(",", table.Select(a => a.Place).Concat(Places.All.Select(p => p.Parent).OfType<string>()).Where(p => Places.All.All(x => x.Id != p))), "");
        Eq("keys: every source is a shortcut", () => string.Join(",", table.SelectMany(a => a.Keys.Split(',')).Where(k => k != "*" && !k.StartsWith('=') && Shortcuts.All.All(d => d.Id != k))), "");
        Eq("keys: every shortcut has a place", () => string.Join(",", Shortcuts.All.Where(d => d.Group != Shortcuts.Hub && ActionTable.PlaceOf(d.Id) == "hub").Select(d => d.Id)), "");
        Eq("keys: defaults unique within a place", () => string.Join(",", Shortcuts.All.Where(d => d.Default.Length > 0).GroupBy(d => (ActionTable.PlaceOf(d.Id), d.Default.ToUpperInvariant())).Where(g => g.Count() > 1).Select(g => g.Key.Item2)), "");
        Eq("keys: a global default is nobody else's", () => string.Join(",", Shortcuts.All.Where(d => d.Group == Shortcuts.Global && d.Default.Length > 0 && Shortcuts.All.Count(x => x.Default == d.Default) > 1).Select(d => d.Id)), "");
        Eq("keys: nested places", () => $"{Places.Nested("video", "explorer")} {Places.Nested("pdf", "markup")} {Places.Nested("list", "viewer")}", "True True False");

        Eq("keys: video seeks before the picture steps", () => Hits("video,pdf,viewer,explorer", "Right"), "viewerseekfwd pdfsidebar viewernext");
        Eq("keys: the list before the window", () => Hits("list,explorer", "F5"), "refresh refresh");
        Eq("keys: Space beside a video", () => Hits("list,explorer", "Space"), "listplay quickpreview");
        Eq("keys: Delete in a list, on a mark, elsewhere", () => $"{Hits("list,explorer", "Delete")}|{Resolver.Resolve(new[] { "markup", "explorer" }, "Delete", null, table, Default).First().Action.Id}|{Hits("tree,explorer", "Delete")}", "delete|markdelete|");
        Eq("keys: Esc on a mark drops it first", () => Resolver.Resolve(new[] { "markup", "explorer" }, "Esc", null, table, Default).First().Action.Id, "markescape");
        Eq("keys: a form's redo, then the files'", () => Hits("pdf,viewer,explorer", "Ctrl+Y"), "pdfredo viewerredo redo");
        Eq("keys: Alt+Left in Full window", () => Hits("video,pdf,viewer,explorer", "Alt+Left"), "viewerback back");
        Eq("keys: a letter in a text box", () => Hits("text,video,pdf,viewer,explorer", "F"), "");
        Eq("keys: AltGr in a text box", () => Hits("text,explorer", "Ctrl+Alt+E"), "");
        Eq("keys: the box's own, and no file undo from it", () => $"{Hits("text,explorer", "Ctrl+Z")}|{Hits("text,explorer", "Alt+Z")}|{Hits("text,explorer", "Ctrl+C")}", "||");
        Eq("keys: the window's from a text box", () => $"{Hits("text,explorer", "Ctrl+T")} {Hits("text,explorer", "F5")} {Hits("text,explorer", "Ctrl+F")} {Hits("text,explorer", "Alt+Left")}", "newtab refresh search back");
        Eq("keys: text keys stay the subtitle search's", () => $"{Hits("subtitles,explorer", "A")}|{Hits("subtitles,explorer", "F5")}|{Hits("subtitles,explorer", "Ctrl+Z")}", "|refresh|undo");
        Eq("keys: a wall", () => Hits("menu,list,explorer", "Delete"), "");
        Eq("keys: numpad digits", () => $"{Hits("explorer", "Ctrl+Num1", "Ctrl+1")} {Hits("viewer,explorer", "Num0", "0")}", "tab1 viewerfit");
        Eq("keys: Esc closes a pick window", () => Hits("explorer", "Esc"), "closepick");
        Eq("keys: a sort hotkey before the window", () => Hits("explorer", "Ctrl+T", with: Table(("Size", "Ctrl+T"))), "sort.Size newtab");
        Eq("keys: an F-key sort doesn't act from a text box", () => $"{Hits("text,explorer", "F7", with: Table(("Name", "F7")))}|{Hits("explorer", "F7", with: Table(("Name", "F7")))}", "|sort.Name");

        KeyAction Of(string id) => table.First(a => a.Id == id);
        Eq("keys: held, what goes again", () => string.Join(" ", new[] { ("viewernext", "Right"), ("viewerzoomin", "OemPlus"), ("pdfpagedown", "Space"), ("back", "Alt+Left") }.Select(x => Resolver.Repeats(Of(x.Item1), x.Item2))), "True True True True");
        Eq("keys: held, what doesn't", () => string.Join(" ", new[] { ("delete", "Delete"), ("delete", "Left"), ("tileleave", "Esc"), ("pdfescape", "Esc"), ("closetab", "Ctrl+W"), ("nexttab", "Ctrl+Tab"), ("paste", "Ctrl+V"), ("open", "Enter") }.Select(x => Resolver.Repeats(Of(x.Item1), x.Item2))), "False False False False False False False False");

        Eq("keys: a mark takes every delete key", () => string.Join(" ", new[] { "Shift+Delete", "Ctrl+Delete", "Ctrl+Shift+Alt+Delete", "Backspace" }.Select(g => Hits("markup,explorer", g))), "markdelete markdelete markdelete markdelete");
        Eq("keys: the PDF's scrolling keys", () => $"{Hits("pdf,viewer,explorer", "Shift+Space")}|{Hits("pdf,viewer,explorer", "Ctrl+A")}|{Hits("video,pdf,viewer,explorer", "Up")}", "pdfpageup|pdfselectall|viewervolup pdfsidebar pdflineup");
        Eq("keys: the Hub, AltGr in a box is typing", () => $"{Hits("text,hub", "Ctrl+Alt+E")}|{Hits("text,hub", "Ctrl+Alt+F")}|{Hits("text,hub", "Ctrl+E")} {Hits("text,hub", "Ctrl+F")} {Hits("text,hub", "F1")}", "|| hubsearch hubhelp");
        Eq("keys: the Hub's Esc, from the search box too", () => $"{Hits("searchpage,text,hub", "Esc")} {Hits("searchpage,text,hub,list", "Ctrl+Enter")}", "hubclear openfolder");
        Eq("keys: the quick preview before the list", () => $"{Hits("preview,list,explorer", "Delete")}|{Hits("preview,markup,pdf,viewer,list,explorer", "Delete")}|{Hits("preview,text,list,explorer", "Esc")}", "previewdelete delete|previewdelete markdelete delete|previewclose");
        Eq("keys: the Start menus", () => $"{Hits("start,text", "Esc")} {Hits("start,startlist", "Shift+A")} {Hits("start,startlist", "Enter")} {Hits("start,startlist", "Up")}", "startclose starttype startopen starttop");
        Eq("keys: page manager, flyout, strip", () => $"{Hits("pdfpages", "Ctrl+Z")} {Hits("pdfpages", "Shift+Delete")} {Hits("flyout", "Esc")} {Hits("strip,text", "Down")}", "pagesundo pagesdelete flyoutclose stripdown");
        Eq("keys: the taskbar, the space map, the pop-ups, the strip's pick", () => $"{Hits("taskbar", "Esc")} {Hits("taskbar", "Delete")} {Hits("spacemap", "Backspace")} {Hits("flyout", "Right")} {Hits("strip,text", "Ctrl+Enter")} {Resolver.Repeats(Of("barclose"), "Delete")} {ActionTable.PlaceOf("focus")}", "barleave barclose spaceup flyoutmove strippick False global");
        Eq("keys: no delete goes again, however it's bound", () => string.Join(" ", new[] { "previewdelete", "pagesdelete", "markdelete" }.Select(id => Resolver.Repeats(Of(id), "PageDown"))), "False False False");
        Eq("keys: places of the moved shortcuts", () => $"{ActionTable.PlaceOf("viewerdelete")} {ActionTable.PlaceOf("openfolder")} {ActionTable.PlaceOf("search")} {ActionTable.PlaceOf("quickpreview")}", "markup hub explorer list");

        bool Takes(string stack, string gesture) => Resolver.Takes(stack.Split(','), gesture, table, Default);
        Eq("keys: the hook takes what means something", () => $"{Takes("list,explorer", "Delete")} {Takes("explorer", "Ctrl+T")} {Takes("explorer", "F11")} {Takes("viewer,explorer", "Ctrl+C")} {Takes("text,explorer", "Delete")}", "True True True True True");
        Eq("keys: and leaves the rest", () => $"{Takes("explorer", "Delete")} {Takes("explorer", "N")} {Takes("menu,list,explorer", "Delete")} {Takes("explorer", "Ctrl+Enter")}", "False False False False");
        Eq("keys: the hook hands the modifiers along", () => $"{KeyboardHook.Handed(0x002E0001 | KeyboardHook.Hand(Native.MOD_CONTROL | Native.MOD_SHIFT))} | {KeyboardHook.Handed(0x002E0001)?.ToString() ?? "as typed"} | {KeyboardHook.Hand(Native.MOD_WIN)}", "Control, Shift | as typed | 0");
        KeyTipChecks();
    }

    /// <summary>What Hub → Shortcuts lists, finds and warns about, with the default bindings.</summary>
    private static void ShortcutListChecks()
    {
        var list = ShortcutList.Rows(SortFields.DefaultHotkeys().Keys);
        static string[] Defaults(ShortcutRow r) => r.FixedKeys?.Split(", ") ?? new[]
            { r.Id.StartsWith("sort.", StringComparison.Ordinal) ? SortFields.DefaultHotkeys()[r.Id[5..]] : Shortcuts.Find(r.Id).Default, Shortcuts.DefaultSecond(r.Id) }.Where(k => k.Length > 0).ToArray();
        var rows = list.Select(r => (Row: r, Keys: Defaults(r))).ToArray();
        ShortcutRow Row(string id) => list.First(r => r.Id == id);
        string Ids(IEnumerable<ShortcutRow> found) => string.Join(" ", found.Select(r => r.Id));

        // 0.3.263 didn't open: "ResetPlace_menu.copysend" isn't a name WPF takes
        Eq("shortcuts page: ids and places make element names", () => string.Join(" ", ShortcutList.Rows(SortFields.DefaultHotkeys().Keys, [new(MenuCatalog.CopySend, @"#fav:C:\My Files\a.b", "x")])
            .SelectMany(r => new[] { r.Id, r.Place }).Select(x => ShortcutList.ElementName("Reset", x)).Where(n => !System.Text.RegularExpressions.Regex.IsMatch(n, @"^[\p{L}_][\p{L}\p{Nd}_]*$"))), "");
        Eq("shortcuts page: every shortcut once", () => string.Join(",", Shortcuts.All.Where(d => list.Count(r => r.Id == d.Id && r.FixedKeys == null) != 1).Select(d => d.Id)), "");
        Eq("shortcuts page: every fixed action has a name", () => Ids(list.Where(r => r.FixedKeys != null && r.Label == r.Id)), "");
        Eq("shortcuts page: by place, the global ones first", () => $"{list[0].Place} {list.Select(r => r.Place).Distinct().Count() == list.Select((r, i) => i == 0 || r.Place != list[i - 1].Place ? 1 : 0).Sum()}", "global True");
        Eq("shortcuts page: sorts and fixed keys have rows", () => $"{Row("sort.Name").Label}|{Row("sort.Ascending").Label}|{Row("closepick").FixedKeys}|{Row("previewclose").FixedKeys}", "Sort by name|Sort ascending|Esc|Esc");
        Eq("shortcuts page: search by name, place or keys", () => $"{ShortcutList.Matches(Row("newtab"), ["Ctrl+T"], "new tab")} {ShortcutList.Matches(Row("newtab"), ["Ctrl+T"], "explorer ctrl+t")} {ShortcutList.Matches(Row("newtab"), ["Ctrl+T"], "video")}", "True True False");
        Eq("shortcuts page: what a key does", () => Ids(ShortcutList.Does(rows, "ctrl+t")), "newtab");
        Eq("shortcuts page: second keys too", () => Ids(ShortcutList.Does(rows, "Ctrl+D")), "delete viewerdelete");
        Eq("shortcuts page: a numpad digit too", () => Ids(ShortcutList.Does(rows, "Num1", "1")), "viewer100 starttype");
        Eq("shortcuts page: the defaults clash nowhere", () => Ids(rows.Where(r => r.Row.FixedKeys == null && r.Keys.Any(k => ShortcutList.Others(r.Row, k, rows).Clash.Length > 0)).Select(r => r.Row)), "");
        Eq("shortcuts page: a second key can clash", () =>
        {
            var two = rows.Select(r => r.Row.Id == "closetab" ? (r.Row, Keys: new[] { "Ctrl+W", "Ctrl+T" }) : r).ToArray();
            return string.Join(",", ShortcutList.Others(Row("newtab"), "Ctrl+T", two).Clash);
        }, "Close tab");
        Eq("shortcuts page: a place inside another only shares", () => { var o = ShortcutList.Others(Row("viewerseekfwd"), "Right", rows); return $"{o.Clash.Length} {string.Join(",", o.Shared)}"; }, "0 Next file");
    }
}
