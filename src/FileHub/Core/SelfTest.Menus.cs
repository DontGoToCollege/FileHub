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
        AreaChecks();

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
            // a PDF reuses letters that only mean something on a picture ("areas: no two actions…" checks each area whole)
            var pdfs = new[] { "viewerflipv=pdfstrike", "viewerslideshow=pdfhighlight", "viewerhud=pdfcopylink" };
            return string.Join(",", seconds.Where(id => !id.StartsWith("sort.")).SelectMany(id => taken.Where(t => t.Id != id && t.Key.Equals(Shortcuts.DefaultSecond(id), StringComparison.OrdinalIgnoreCase)
                && (Place(t.Id) == Place(id) || Places.Nested(Place(t.Id), Place(id)) && Shortcuts.All.Any(d => d.Default == t.Key && d.Group != Shortcuts.Bar))).Select(t => $"{id}={t.Id}")).Except(pdfs));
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
