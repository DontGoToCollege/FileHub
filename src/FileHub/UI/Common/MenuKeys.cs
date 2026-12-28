using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FileHub.Core.Keys;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.Platform;

namespace FileHub.UI.Common;

/// <summary>
/// Every right-click and drop-down menu on the key dispatcher: the entries of an open level show their letter, and the
/// letter, or the action's own shortcut, runs one. Arrows, Enter and Esc stay WPF's.
/// </summary>
public static class MenuKeys
{
    /// <summary>The entry's action, where its label doesn't say it (see <see cref="MenuLetters"/>).</summary>
    public static readonly DependencyProperty IdProperty = DependencyProperty.RegisterAttached("Id", typeof(string), typeof(MenuKeys));
    /// <summary>The letter as the menu's template shows it.</summary>
    public static readonly DependencyProperty HintProperty = DependencyProperty.RegisterAttached("Hint", typeof(string), typeof(MenuKeys), new PropertyMetadata(""));
    public static string GetHint(DependencyObject d) => (string)d.GetValue(HintProperty);
    public static void SetHint(DependencyObject d, string value) => d.SetValue(HintProperty, value);

    /// <summary>On a menu: an entry taken out of it whose action it still offers (FileHub's New, where Windows' New stands
    /// for it), so that its submenu's shortcuts keep working.</summary>
    public static readonly DependencyProperty UnshownProperty = DependencyProperty.RegisterAttached("Unshown", typeof(MenuItem), typeof(MenuKeys));

    public static T Id<T>(this T item, string id) where T : MenuItem { item.SetValue(IdProperty, id); return item; }

    /// <summary>The menu opened last (test mode reads it).</summary>
    public static ContextMenu? Current { get; private set; }

    public static void Install()
    {
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler((s, _) => { Current = (ContextMenu)s; Later(Current); }));
        EventManager.RegisterClassHandler(typeof(MenuItem), MenuItem.SubmenuOpenedEvent, new RoutedEventHandler((s, e) => { if (ReferenceEquals(s, e.OriginalSource)) Later((MenuItem)s); }));
    }

    // after the menu's own handlers have filled or trimmed it, before it's drawn
    private static void Later(ItemsControl level) => level.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () => { Label(level); });

    public static string IdOf(MenuItem m) => m.GetValue(IdProperty) as string
        ?? (m.Tag is ShellMenuEntry e ? "win:" + (e.Verb?.ToLowerInvariant() ?? Slug(e.Label)) : Slug(Text(m)));

    private static string Text(MenuItem m) => m.Header as string ?? (m.Header as TextBlock)?.Text ?? "";
    private static string Slug(string label) => new(label.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Gives the level's visible entries their letters.</summary>
    public static List<(MenuItem Item, string Id, string Letter)> Label(ItemsControl level)
    {
        var items = level.Items.OfType<MenuItem>().Where(m => m.Visibility == Visibility.Visible).ToList();
        // tracks and columns come and go: they are lists that vary as a whole
        bool varies = level is MenuItem parent && IdOf(parent) is "subtitles" or "audiotrack" or "columns";
        var ids = items.Select(IdOf).ToList();
        var letters = MenuLetters.Assign(items.Select((m, i) => new MenuLetters.Entry(ids[i], Text(m), varies || ids[i].StartsWith('#'), m.IsEnabled)).ToList());
        for (int i = 0; i < items.Count; i++) SetHint(items[i], letters[i].Replace("Shift+", "⇧"));
        return items.Select((m, i) => (m, ids[i], letters[i])).ToList();
    }

    public static IKeySurface Surface(ContextMenu menu) => new MenuSurface(menu);

    private sealed class MenuSurface(ContextMenu menu) : IKeySurface
    {
        private static readonly string[] Stack = { "menu" };
        public IReadOnlyList<string> KeyStack() => Stack;

        public KeyResult RunKey(KeyAction action, string gesture, bool repeat)
        {
            ItemsControl level = menu;   // the deepest submenu that is open
            while (level.Items.OfType<MenuItem>().FirstOrDefault(m => m.IsSubmenuOpen) is { } open) level = open;
            var entries = Label(level);
            var hit = entries.FirstOrDefault(x => x.Letter.Equals(gesture, StringComparison.OrdinalIgnoreCase));
            // then by the action's own shortcut, in this level or a submenu of it (Ctrl+Shift+N is under New)
            var unshown = level.GetValue(UnshownProperty) is MenuItem gone ? Under(gone) : Enumerable.Empty<MenuItem>();
            var item = hit.Item ?? entries.Select(x => x.Item).Concat(entries.SelectMany(x => Under(x.Item))).Concat(unshown).FirstOrDefault(m => Own(m, IdOf(m), gesture));
            if (item == null) return MenuLetters.Keys.Contains(gesture) ? KeyResult.Used : KeyResult.NotHere;
            if (App.TestMode) Log.Info($"Menu: {gesture} -> {IdOf(item)}{(item.IsEnabled ? "" : " (greyed)")}");
            Run(menu, item);
            return KeyResult.Used;
        }
    }

    private static IEnumerable<MenuItem> Under(MenuItem parent) =>
        parent.Items.OfType<MenuItem>().Where(m => m.Visibility == Visibility.Visible).SelectMany(m => Under(m).Prepend(m));

    /// <summary>The entry's id, where the shortcut's is another.</summary>
    private static readonly Dictionary<string, string> ShortcutOf = new()
    {
        ["pasteinto"] = "paste", ["win:newfolder"] = "newfolder", ["deletemarkup"] = "viewerdelete", ["copyimage"] = "viewercopy", ["find"] = "search", ["markuptools"] = "viewermarkup",
        ["save"] = "viewersave", ["print"] = "viewerprint", ["documentproperties"] = "viewerinfo", ["play"] = "viewerplay", ["pause"] = "viewerplay",
        ["mute"] = "viewermute", ["fullwindow"] = "viewerfull", ["backtofiles"] = "back", ["fullscreen"] = "viewerfullscreen", ["leavefullscreen"] = "viewerfullscreen",
        ["screenshot"] = "viewershot", ["slideshow"] = "viewerslideshow", ["rotateright"] = "viewerrotate", ["rotateleft"] = "viewerrotateleft",
    };

    /// <summary>Does the key mean this entry by its action's own shortcut?</summary>
    private static bool Own(MenuItem item, string id, string gesture)
    {
        if (gesture is "Enter" or "Space" or "Esc" or "Tab" or "Left" or "Right" or "Up" or "Down") return false;   // the menu's own
        string? sort = id.StartsWith("#sort.", StringComparison.Ordinal) ? id[6..] : id == "sortasc" ? "Ascending" : id == "sortdesc" ? "Descending" : null;
        if (sort != null)
            return gesture.Equals(ContextMenuBuilder.SortHotkey(sort), StringComparison.OrdinalIgnoreCase) || gesture.Equals(Shortcuts.Get($"sort.{sort}~2"), StringComparison.OrdinalIgnoreCase);
        var shortcut = ShortcutOf.GetValueOrDefault(id, id);
        return Shortcuts.All.Any(d => d.Id == shortcut) && Shortcuts.Is(shortcut, gesture) || gesture.Equals(item.InputGestureText, StringComparison.OrdinalIgnoreCase);
    }

    private static void Run(ContextMenu menu, MenuItem item)
    {
        if (!item.IsEnabled) return;
        if (item.HasItems)
        {
            item.Focus();
            item.IsSubmenuOpen = true;
            item.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => (item.ItemContainerGenerator.ContainerFromIndex(0) as MenuItem)?.Focus());
        }
        else
        {
            ((IInvokeProvider)new MenuItemAutomationPeer(item)).Invoke();   // as a click: ticks and raises Click
            // closed once the click has run (Invoke queues it), also a menu that never got the keyboard
            if (!item.StaysOpenOnClick) menu.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => menu.IsOpen = false);
        }
    }
}
