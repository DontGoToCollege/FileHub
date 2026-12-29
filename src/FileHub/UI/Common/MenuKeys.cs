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

    /// <summary>The name the entry's own key is saved under, where its id and label don't say it (a favourite's full path).</summary>
    public static readonly DependencyProperty KeyProperty = DependencyProperty.RegisterAttached("Key", typeof(string), typeof(MenuKeys));
    public static T Key<T>(this T item, string key) where T : MenuItem { item.SetValue(KeyProperty, key); return item; }
    private static string KeyOf(MenuItem m, string id) => m.GetValue(KeyProperty) as string ?? MenuCatalog.KeyFor(id, Text(m));

    /// <summary>The owner's key for an entry: null gives FileHub's own back, "" takes the key off.</summary>
    public static void SetKey(string entry, string? gesture)
    {
        var keys = new Dictionary<string, string>(AppSettings.Current.General.MenuKeys);
        if (gesture == null) keys.Remove(entry); else keys[entry] = gesture;
        AppSettings.Current.General.MenuKeys = keys;
        AppSettings.Current.Save();
        Log.Info($"Menu key: {entry} = {gesture ?? "automatic"}");
    }

    // right-click on an entry: its key. The nearest entry only, not the submenu it sits in
    private static void Rekey(object sender, MouseButtonEventArgs e)
    {
        var item = (MenuItem)sender;
        var at = e.OriginalSource as DependencyObject;
        while (at is not (null or MenuItem)) at = at is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at);
        if (!ReferenceEquals(at, item) || item.Command != null) return;   // a text box's own Cut, Copy and Paste
        DependencyObject? d = item;
        while (d is MenuItem m) d = m.Parent;
        if (d is not ContextMenu menu) return;
        e.Handled = true;
        if (e.RoutedEvent != UIElement.PreviewMouseRightButtonUpEvent) return;
        var row = Label((ItemsControl)item.Parent).FirstOrDefault(x => x.Item == item);
        if (row.Item == null) return;
        var owner = menu.PlacementTarget is { } target ? Window.GetWindow(target) : null;
        menu.IsOpen = false;
        menu.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => MenuKeyWindow.Show(owner, KeyOf(item, row.Id), Text(item), GetHint(item)));
    }

    /// <summary>The area whose keys a menu shows, where its window doesn't say it (a viewer's menu in an Explorer window).</summary>
    public static readonly DependencyProperty AreaProperty = DependencyProperty.RegisterAttached("Area", typeof(Area?), typeof(MenuKeys));
    public static ContextMenu For(this ContextMenu menu, Area area) { menu.SetValue(AreaProperty, (Area?)area); return menu; }

    public static Area? AreaOf(ItemsControl level)
    {
        DependencyObject? d = level;
        while (d is MenuItem m) d = m.Parent;
        if (d is not ContextMenu menu) return null;
        if (menu.GetValue(AreaProperty) is Area set) return set;
        return menu.PlacementTarget is { } at ? Window.GetWindow(at) switch
        {
            Explorer.ExplorerWindow => Area.Explorer,
            Hub.HubWindow => Area.Hub,
            Start.StartMenuWindow or Start.ClassicStartMenu => Area.Start,
            Taskbar.TaskbarWindow => Area.Taskbar,
            Tools.PdfPagesWindow => Area.Pages,
            _ => null,
        } : null;
    }

    /// <summary>The menu opened last (test mode reads it).</summary>
    public static ContextMenu? Current { get; private set; }

    public static void Install()
    {
        foreach (var click in new[] { UIElement.PreviewMouseRightButtonDownEvent, UIElement.PreviewMouseRightButtonUpEvent })
            EventManager.RegisterClassHandler(typeof(MenuItem), click, new MouseButtonEventHandler(Rekey));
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
        // tracks, speeds and columns come and go: they are lists that vary as a whole
        bool varies = level is MenuItem parent && IdOf(parent) is "subtitles" or "audiotrack" or "columns" or "speed" or "timeperpicture" or "positiononthismonitor";
        var ids = items.Select(m => varies && m.GetValue(IdProperty) == null ? "#" + IdOf(m) : IdOf(m)).ToList();
        var area = AreaOf(level);
        var letters = MenuLetters.Assign(items.Select((m, i) => new MenuLetters.Entry(ids[i], Text(m), ids[i].StartsWith('#'), m.IsEnabled, KeyOf(m, ids[i]))).ToList(), area);
        for (int i = 0; i < items.Count; i++)
        {
            SetHint(items[i], AreaKeys.Pretty(letters[i]));
            // beside the letter: the whole key, where the letter leaves Ctrl off; nothing typed in by hand
            if (area is { } a && AreaKeys.ForEntry(a, ids[i]) is { } action)
                items[i].InputGestureText = AreaKeys.Shown(action) is var g && !action.MenuOnly && AreaKeys.Short(a, g) != g ? AreaKeys.KeyName(g) : "";
        }
        return items.Select((m, i) => (m, ids[i], letters[i])).ToList();
    }

    public static IKeySurface Surface(ContextMenu menu) => new MenuSurface(menu);

    private sealed class MenuSurface(ContextMenu menu) : IKeySurface
    {
        private static readonly string[] Stack = { "menu" };
        public IReadOnlyList<string> KeyStack() => Stack;

        public KeyResult RunKey(KeyAction action, string gesture, bool repeat)
        {
            // these stay the menu's own, whatever an action's key is (Esc closes; pressed again it is Back to files)
            if (gesture is "Enter" or "Space" or "Esc" or "Tab" or "Left" or "Right" or "Up" or "Down") return KeyResult.NotHere;
            ItemsControl level = menu;   // the deepest submenu that is open
            while (level.Items.OfType<MenuItem>().FirstOrDefault(m => m.IsSubmenuOpen) is { } open) level = open;
            var entries = Label(level);
            var hit = entries.FirstOrDefault(x => x.Letter.Equals(gesture, StringComparison.OrdinalIgnoreCase));
            // then by the action's own shortcut, in this level or a submenu of it (Ctrl+Shift+N is under New)
            var unshown = level.GetValue(UnshownProperty) is MenuItem gone ? Under(gone) : Enumerable.Empty<MenuItem>();
            var item = hit.Item ?? entries.Select(x => x.Item).Concat(entries.SelectMany(x => Under(x.Item))).Concat(unshown).FirstOrDefault(m => Own(m, IdOf(m), gesture, AreaOf(menu)));   // an entry taken out of the menu has lost its own way up to it
            if (item == null) return MenuLetters.IsMenuKey(gesture) ? KeyResult.Used : KeyResult.NotHere;
            if (App.TestMode) Log.Info($"Menu: {gesture} -> {IdOf(item)}{(item.IsEnabled ? "" : " (greyed)")}");
            Run(menu, item);
            return KeyResult.Used;
        }
    }

    private static IEnumerable<MenuItem> Under(MenuItem parent) =>
        parent.Items.OfType<MenuItem>().Where(m => m.Visibility == Visibility.Visible).SelectMany(m => Under(m).Prepend(m));

    /// <summary>Does the key mean this entry by one of its action's own keys?</summary>
    private static bool Own(MenuItem item, string id, string gesture, Area? at)
    {
        if (MenuLetters.SortField(id) is { } sort)
            return gesture.Equals(ContextMenuBuilder.SortHotkey(sort), StringComparison.OrdinalIgnoreCase) || gesture.Equals(Shortcuts.Get($"sort.{sort}~2"), StringComparison.OrdinalIgnoreCase);
        if (at is { } area && AreaKeys.ForEntry(area, id) is { } action)
            return !action.MenuOnly && action.Keys.Any(k => k.StartsWith('=') ? k[1..] == gesture : Shortcuts.Is(k, gesture));
        return gesture.Equals(item.InputGestureText, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Runs a menu's entry by its id, the menu never shown (an action's key where only its menu knows how).</summary>
    public static bool Invoke(ContextMenu menu, string id)
    {
        var item = menu.Items.OfType<MenuItem>().FirstOrDefault(m => IdOf(m) == id && m.IsEnabled && !m.HasItems);
        if (item == null) return false;
        ((IInvokeProvider)new MenuItemAutomationPeer(item)).Invoke();
        return true;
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
