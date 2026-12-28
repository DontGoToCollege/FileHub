using System.Windows;
using System.Windows.Controls;
using FileHub.Core.Settings;
using FileHub.Core.Shell;

namespace FileHub.UI.Common;

/// <summary>The owner's menu layouts ("Context menu…"): which entries show and in what order, per kind of thing.</summary>
public static partial class ContextMenuBuilder
{
    // ---------------------------------------------------------------- owner's menu layouts

    /// <summary>Which layouts can apply to this menu, most specific first (a file type before all files).</summary>
    private static (string Key, string Label)[] MenuScopes(IReadOnlyList<FileItem> items, bool background)
    {
        if (background) return new[] { ("background", "Empty space in a folder") };
        if (items.All(i => i.IsDirectory)) return new[] { ("folders", "Folders") };
        if (items.Any(i => i.IsDirectory)) return new[] { ("mixed", "Files and folders together") };
        var exts = items.Select(i => i.Extension.ToLowerInvariant()).Distinct().ToList();
        return exts.Count == 1 && exts[0].Length > 0
            ? new[] { ("ext:" + exts[0], "." + exts[0] + " files"), ("files", "All files") }
            : new[] { ("files", "All files") };
    }

    /// <summary>Stable names for the menu's top-level entries: the label (access-key marks removed), separators "---1", "---2"…</summary>
    private static List<string> EntryIds(ItemsControl menu)
    {
        var ids = new List<string>();
        int sep = 0;
        foreach (var o in menu.Items) ids.Add(o is Separator ? "---" + (++sep) : o is MenuItem mi ? (mi.Header?.ToString() ?? "").Replace("_", "") : "");
        return ids;
    }

    private static void ApplyLayout(ItemsControl menu, MenuLayout layout)
    {
        var items = menu.Items.Cast<object>().ToList();
        var ids = EntryIds(menu);
        var rank = new Dictionary<string, int>();
        for (int i = 0; i < layout.Order.Count; i++) rank.TryAdd(layout.Order[i], i);
        var hidden = new HashSet<string>(layout.Hidden);
        // an entry the layout doesn't know yet (a new FileHub entry, a new shell item) goes right after the entry it was built
        // next to, so a saved layout doesn't send it to the bottom; with no known entry before it, after the ordered ones
        double RankOf(int i)
        {
            for (int j = i - 1; j >= 0; j--) if (rank.TryGetValue(ids[j], out var k)) return k + (i - j) * 0.001;
            return layout.Order.Count + i;
        }
        var placed = items.Select((o, i) => (o, id: ids[i], r: rank.TryGetValue(ids[i], out var k) ? k : RankOf(i))).ToList();
        // separators the owner added in the editor
        placed.AddRange(layout.Order.Select((id, i) => (id, i)).Where(x => x.id.StartsWith(ListEditorWindow.AddedSeparatorPrefix))
            .Select(x => ((object)new Separator(), x.id, (double)x.i)));
        var kept = placed.Where(x => !hidden.Contains(x.id)).OrderBy(x => x.r).Select(x => x.o).ToList();
        menu.Items.Clear();
        foreach (var o in kept)
        {
            if (o is Separator && (menu.Items.Count == 0 || menu.Items[^1] is Separator)) continue;
            menu.Items.Add(o);
        }
        while (menu.Items.Count > 0 && menu.Items[^1] is Separator) menu.Items.RemoveAt(menu.Items.Count - 1);
    }

    /// <summary>Which program each top-level entry comes from (FileHub, Windows, WinRAR…) and its icon, by entry id.</summary>
    private static Dictionary<string, (string From, System.Windows.Media.ImageSource? Icon)> Sources(List<string> ids, List<object> items, List<string> paths, string? backgroundFolder)
    {
        var result = new Dictionary<string, (string, System.Windows.Media.ImageSource?)>();
        Dictionary<string, string>? shell = null;
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] is not MenuItem mi) continue;
            string from;
            if (mi.Tag is ShellMenuEntry e)
            {
                shell ??= ShellMenuSources.Resolve(paths, backgroundFolder);
                from = e.Verb != null && shell.TryGetValue("verb:" + e.Verb.ToLowerInvariant(), out var p) || shell.TryGetValue(ShellMenuSources.Norm(e.Label), out p) ? p : ShellMenuSources.Windows;
            }
            else from = mi.Tag as string ?? "FileHub";
            result.TryAdd(ids[i], (from, (mi.Icon as System.Windows.Controls.Image)?.Source));
        }
        return result;
    }

    /// <summary>The "Context menu…" window: show/hide and reorder this menu's entries for this kind of thing.</summary>
    private static void EditLayout(FrameworkElement owner, (string Key, string Label)[] scopes, List<string> full,
        Dictionary<string, (string From, System.Windows.Media.ImageSource? Icon)> sources)
    {
        var s = AppSettings.Current.ContextMenu;
        EditRow Row(string id, bool shown = true)
        {
            bool sep = id.StartsWith("---");
            var src = sources.GetValueOrDefault(id);
            return new EditRow { Id = id, Label = sep ? ListEditorWindow.SeparatorLabel : id, Shown = shown, From = sep ? "" : src.From ?? "FileHub", Icon = src.Icon };
        }
        List<EditRow> Defaults(string? _) => full.Select(id => Row(id)).ToList();
        List<EditRow> Load(string? scope)
        {
            if (scope == null || !s.Layouts.TryGetValue(scope, out var l)) return Defaults(scope);
            var rank = l.Order.Select((id, i) => (id, i)).GroupBy(x => x.id).ToDictionary(g => g.Key, g => g.First().i);
            var ids = full.Concat(l.Order.Where(id => id.StartsWith(ListEditorWindow.AddedSeparatorPrefix)).Distinct()).ToList();   // + separators added here
            double RankOf(int i)   // as in ApplyLayout: an entry the layout doesn't know follows the one it was built next to
            {
                for (int j = i - 1; j >= 0; j--) if (rank.TryGetValue(ids[j], out var k)) return k + (i - j) * 0.001;
                return l.Order.Count + i;
            }
            return ids.Select((id, i) => (id, r: rank.TryGetValue(id, out var k) ? k : RankOf(i))).OrderBy(x => x.r)
                .Select(x => Row(x.id, !l.Hidden.Contains(x.id))).ToList();
        }
        // open on the most specific scope that already has a layout, else the most specific one
        string start = scopes.FirstOrDefault(sc => s.Layouts.ContainsKey(sc.Key)).Key ?? scopes[0].Key;
        var win = new ListEditorWindow("Context menu", "Tick the entries to show in this menu and put them in the order you want. "
            + "\"From\" is the program that added each entry. Entries that appear later (new programs) go at the end.", scopes, start, Load, Defaults, hotkeys: false, separators: true)
        { Owner = Window.GetWindow(owner) };
        if (win.ShowDialog() != true || win.Scope == null) return;
        var rows = win.Rows;
        bool isDefault = rows.All(r => r.Shown) && rows.Select(r => r.Id).SequenceEqual(full);
        if (isDefault) s.Layouts.Remove(win.Scope);
        else s.Layouts[win.Scope] = new MenuLayout { Order = rows.Select(r => r.Id).ToList(), Hidden = rows.Where(r => !r.Shown).Select(r => r.Id).ToList() };
        AppSettings.Current.Save();
    }
}
