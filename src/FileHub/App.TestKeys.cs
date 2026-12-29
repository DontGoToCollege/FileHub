using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.Platform;
using FileHub.UI.Common;
using FileHub.UI.Explorer;

namespace FileHub;

/// <summary>--press and --focus (test mode): a key sent through the real handlers with no real input.</summary>
public partial class App
{
    /// <summary>--focus list|viewer|search|address|tree|divider|&lt;x:Name&gt;: gives that part of the front Explorer window the keys.
    /// "TitlePart:x:Name" (or TitlePart:window) picks another window, as for --set-text.</summary>
    private static void TestFocus(string what)
    {
        Window? w = ExplorerWindow.Front; var p = (w as ExplorerWindow)?.ActivePane;
        string part = what;
        if (what.IndexOf(':') is int c and > 0)
        {
            w = Current.Windows.Cast<Window>().Reverse().FirstOrDefault(x => x.IsVisible && x.Title.Contains(what[..c], StringComparison.OrdinalIgnoreCase));
            part = what[(c + 1)..]; p = null;
        }
        if (w == null) { Log.Warn("--focus: no window"); return; }
        if (!TestTakeFocus(w)) { Log.Warn("--focus: only on a hidden desktop (tools\\tests\\lib.ps1), the window would take the owner's keys"); return; }
        IInputElement? to = part switch
        {
            "list" when p != null => p.FileList.SelectedItem is { } s && p.FileList.Inner.ItemContainerGenerator.ContainerFromItem(s) is ListViewItem row ? row : p.FileList.Inner,
            "viewer" => p?.Media,
            "preview" => p?.TestPreview,
            "tree" => p?.NavTree,
            "divider" => ExplorerWindow.WindowDividers(w).FirstOrDefault(),
            "window" => w,
            _ => FindVisible<FrameworkElement>(w, part) ?? FindNamed(w, part),
        };
        if (to is ListBox { Focusable: false } items && items.ItemContainerGenerator.ContainerFromIndex(Math.Max(0, items.SelectedIndex)) is ListBoxItem item) to = item;   // its items take the keys
        if (what == "search") p?.FocusSearch();
        else if (what == "address") p?.BeginAddressEdit();
        else if (to != null) Keyboard.Focus(to);
        Log.Info($"Test focus {what}: {Describe(Keyboard.FocusedElement)}");
    }

    /// <summary>This copy runs on a desktop of a test's own, not the owner's.</summary>
    internal static bool OnTestDesktop
    {
        get
        {
            var desktop = new System.Text.StringBuilder(64);
            return GetUserObjectInformationW(GetThreadDesktop(Native.GetCurrentThreadId()), 2 /* UOI_NAME */, desktop, 128, out _) && desktop.ToString() != "Default";
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformationW(IntPtr obj, int index, System.Text.StringBuilder info, int length, out int needed);

    /// <summary>Test windows never activate; on a desktop of the test's own, where nothing can be the owner's, one may take
    /// the keys. False on the owner's desktop.</summary>
    internal static bool TestTakeFocus(Window w)
    {
        if (!OnTestDesktop) return false;
        var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, new IntPtr(Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64() & ~(long)Native.WS_EX_NOACTIVATE));
        SetFocus(h);
        return true;
    }

    /// <summary>A visible button by its accessible name ("Cancel crop"), for the ones without an x:Name.</summary>
    private static FrameworkElement? FindNamed(DependencyObject root, string name)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (c is Button { IsVisible: true } b && System.Windows.Automation.AutomationProperties.GetName(b) == name) return b;
            if (FindNamed(c, name) is { } found) return found;
        }
        return null;
    }

    private static string Describe(IInputElement? e) => e switch
    {
        null => "nothing",
        FrameworkElement { Name.Length: > 0 } f => $"{f.GetType().Name} {f.Name}",
        _ => e.GetType().Name,
    };

    /// <summary>--menu open TitlePart:x:Name (Start:tile and Start:folder: the first such tile): its menu, as a right-click gives it.</summary>
    private static void TestRightClick(string title, string name)
    {
        var w = Current.Windows.Cast<Window>().Reverse().FirstOrDefault(x => x.IsVisible && x.Title.Contains(title, StringComparison.OrdinalIgnoreCase));
        static FrameworkElement? Tile(DependencyObject root, bool folder)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                if (c is Button { IsVisible: true, Tag: UI.Start.PinTile t } b && t.IsFolderShortcut == folder) return b;
                if (Tile(c, folder) is { } found) return found;
            }
            return null;
        }
        var at = w == null ? null : name is "tile" or "folder" ? Tile(w, name == "folder") : FindVisible<FrameworkElement>(w, name);
        if (at == null) { Log.Warn($"--menu: no {name} in a window titled {title}"); return; }
        if (at is ListBox { SelectedIndex: < 0 } list) list.SelectedIndex = 0;
        if (at.ContextMenu is { } menu) { menu.PlacementTarget = at; menu.IsOpen = true; }
        else at.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right) { RoutedEvent = UIElement.MouseRightButtonUpEvent });
    }

    /// <summary>--menu open [background|picture|video|pdf|tree|hub|start|TitlePart:x:Name] | dump &lt;file&gt; | close: a surface's right-click menu (the
    /// front pane's without a name); dump writes every level of whichever menu is open, a line an entry: level, id, letter,
    /// enabled, label, area, and whether the entry is an action, declared none, or neither.</summary>
    private static void TestMenu(string does, string? with)
    {
        if (does == "open") switch (with)
        {
            case "picture" or "video" or "pdf": ExplorerWindow.Front?.ActivePane?.Media.TestOpenMenu(with); break;
            case "tree": ExplorerWindow.Front?.ActivePane?.TestTreeMenu(); break;
            case "hub": Current.Windows.OfType<UI.Hub.HubWindow>().FirstOrDefault()?.TestResultsMenu(); break;
            case "start": Instance._start?.TestResultsMenu(); break;
            case { } at when at.Split(':') is [var title, var name]: TestRightClick(title, name); break;
            default: ExplorerWindow.Front?.ActivePane?.TestContextMenu(with == "background"); break;
        }
        var menu = MenuKeys.Current;
        if (menu is not { IsOpen: true }) { Log.Warn("--menu: no menu open"); return; }
        if (does == "dump" && with != null)
        {
            var lines = new List<string>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            MenuKeys.Label(menu);
            double ms = clock.Elapsed.TotalMilliseconds;
            void Walk(ItemsControl level, string path)
            {
                foreach (var (item, id, letter) in MenuKeys.Label(level))
                {
                    var area = MenuKeys.AreaOf(level);
                    lines.Add(string.Join('\t', path, id, letter, item.IsEnabled ? "1" : "0", (item.Header as string ?? (item.Header as TextBlock)?.Text ?? "").Replace('\t', ' '), area?.ToString() ?? "",
                        area is not { } a ? "" : Core.Keys.AreaKeys.ForEntry(a, id) != null ? "action" : Core.Keys.AreaKeys.Declared(a, id) ? "none" : "UNDECLARED"));
                    if (!item.HasItems || !item.IsEnabled) continue;
                    item.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, item));   // Windows' submenus fill themselves only when opened
                    Walk(item, path + "/" + id);
                }
            }
            Walk(menu, "top");
            System.IO.File.WriteAllLines(with, lines);
            Log.Info($"Test menu dump: {lines.Count} entries, letters in {ms:0.0} ms");
            return;
        }
        // as a right-click on the entry of this id (no real mouse): its key window
        if (does == "rekey" && with != null)
        {
            var hit = MenuKeys.Label(menu).SelectMany(x => x.Item.Items.OfType<MenuItem>().Prepend(x.Item)).FirstOrDefault(m => MenuKeys.IdOf(m) == with);
            if (hit == null) { Log.Warn($"--menu rekey: no {with}"); return; }
            hit.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right) { RoutedEvent = UIElement.PreviewMouseRightButtonUpEvent });
        }
        if (does == "close") menu.IsOpen = false;
        Current.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => Log.Info($"Test menu {does}: open={menu.IsOpen} entries={menu.Items.Count}|"));
    }

    /// <summary>What the typed-in box holds and which windows are up, for the surfaces that aren't an Explorer window.</summary>
    private static string TestWindows() => $"box={(Keyboard.FocusedElement as TextBox)?.Text.ReplaceLineEndings(" ")}; windows={string.Join(",", Current.Windows.Cast<Window>().Where(x => x.IsVisible).Select(x => x.GetType().Name))};";

    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint type);

    /// <summary>--post-key &lt;Key&gt;: a real key-down and key-up posted to FileHub's own focused window, so Windows' message
    /// loop makes the character (--press makes it itself): does a letter that moves the keys still get typed?</summary>
    private static void TestPostKey(string name)
    {
        if (Keyboard.FocusedElement is not Visual at || PresentationSource.FromVisual(at) is not System.Windows.Interop.HwndSource source || !Enum.TryParse(name, out Key key))
        { Log.Warn("--post-key: can't send " + name); return; }
        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key), scan = MapVirtualKeyW(vk, 0);
        PostMessageW(source.Handle, 0x100, (IntPtr)vk, (IntPtr)(1 | scan << 16));
        PostMessageW(source.Handle, 0x101, (IntPtr)vk, unchecked((IntPtr)(int)(0xC0000001 | scan << 16)));
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        t.Tick += (_, _) => { t.Stop(); Log.Info($"Test post {name}: {TestWindows()} keys={Describe(Keyboard.FocusedElement)}|"); };
        t.Start();
    }

    /// <summary>--press &lt;chord&gt; [--repeat]: "Ctrl+Shift+T", "Num1", "Esc"; "Alt" taps it, "AltDown" and "AltUp" are its
    /// halves, "AltGr" is Ctrl with the right one. The key goes to the focused element (else the
    /// front window) through WPF's input manager, so tunnel, bubble and default buttons run as for a real one; a key that
    /// types and that nobody took also gives its character.</summary>
    private static void TestPress(string chord, bool repeat, Action<bool>? done = null)
    {
        var parts = chord.EndsWith("++", StringComparison.Ordinal) ? [.. chord[..^2].Split('+'), "+"] : chord.Split('+');
        var mods = ModifierKeys.None;
        foreach (var m in parts[..^1]) mods |= m switch { "Ctrl" => ModifierKeys.Control, "Shift" => ModifierKeys.Shift, "Alt" => ModifierKeys.Alt, "Win" => ModifierKeys.Windows, _ => ModifierKeys.None };
        string name = parts[^1];
        bool down = name != "AltUp", up = name != "AltDown";
        if (name.StartsWith("Alt", StringComparison.Ordinal)) mods |= name == "AltGr" ? ModifierKeys.Alt | ModifierKeys.Control : ModifierKeys.Alt;
        Key key = name == "AltGr" ? Key.RightAlt : name.StartsWith("Alt", StringComparison.Ordinal) ? Key.LeftAlt : name.Length == 1 && char.IsAsciiDigit(name[0]) ? Key.D0 + (name[0] - '0')
            : name.StartsWith("Num", StringComparison.Ordinal) && name.Length == 4 ? Key.NumPad0 + (name[3] - '0')
            : (Key)(new KeyConverter().ConvertFromInvariantString(name) ?? Key.None);
        // an open menu has the keys; on the test's hidden desktop it isn't handed the focus as a real one is, so it's told directly
        var open = MenuKeys.Current is { IsOpen: true } shown ? shown : null;
        var target = open ?? Keyboard.FocusedElement as UIElement ?? ExplorerWindow.Front;
        if (key == Key.None || target == null || PresentationSource.FromVisual(target) is not { } source) { Log.Warn("--press: can't send " + chord); return; }
        bool used = false;
        // the input manager turns an untaken preview into KeyDown: that one's Handled is only seen from here
        ProcessInputEventHandler watch = (_, a) => { if (a.StagingItem.Input is KeyEventArgs k && (k.Key == key || k.SystemKey == key)) used |= k.Handled; };
        KeyInput.Send(mods, repeat, () =>
        {
            var e = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent, Source = target };
            // Alt without Ctrl arrives as a system key (Key = System), as a real one does
            if (mods.HasFlag(ModifierKeys.Alt) && !mods.HasFlag(ModifierKeys.Control) || key == Key.F10)
                typeof(KeyEventArgs).GetMethod("MarkSystem", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(e, null);
            InputManager.Current.PostProcessInput += watch;
            try
            {
                if (!down) { }
                else if (open == null) InputManager.Current.ProcessInput(e);   // it would send the key to the focused element instead
                else { open.RaiseEvent(e); used = e.Handled; }
            }
            finally { InputManager.Current.PostProcessInput -= watch; }
            string? text = key is >= Key.A and <= Key.Z ? (mods == ModifierKeys.Shift ? name.ToUpperInvariant() : name.ToLowerInvariant()) : key == Key.Space ? " " : key is >= Key.D0 and <= Key.D9 ? name : null;
            if (!used && text != null && mods is ModifierKeys.None or ModifierKeys.Shift && Keyboard.FocusedElement is UIElement at)
                TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, at, text));
            // and the release: a tick box acts on Space's
            if (up && Keyboard.FocusedElement is UIElement held && PresentationSource.FromVisual(held) is { } from)
                InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, from, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyUpEvent, Source = held });
        });
        // what the key did, once what it queued has run: the parity cases read this one line
        Current.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            var w = ExplorerWindow.Front; var p = w?.ActivePane;
            Log.Info($"Test press {chord}{(repeat ? " (held)" : "")}: {(used ? "used" : "passed")} | state={p?.ViewerState} shown={p?.MediaItem?.Name} sel={p?.FileList.SelectedItem?.Name} picked={p?.FileList.SelectedItems.Count} " +
                     $"at={System.IO.Path.GetFileName(p?.Tab.Path)} tabs={w?.Tabs.Count} tiles={(w?.IsTiled == true ? w.Tiles.Shown.Count : 0)} preview={p?.QuickPreviewInfo()?["open"] ?? false} view={p?.Tab.View} sort={p?.Tab.SortBy} {TestWindows()} keys={Describe(Keyboard.FocusedElement)}|");
            done?.Invoke(used);
        });
    }
}
