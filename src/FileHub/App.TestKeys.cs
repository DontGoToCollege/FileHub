using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FileHub.Platform;
using FileHub.UI.Common;
using FileHub.UI.Explorer;

namespace FileHub;

/// <summary>--press and --focus (test mode): a key sent through the real handlers with no real input.</summary>
public partial class App
{
    /// <summary>--focus list|viewer|search|address|tree|divider|&lt;x:Name&gt;: gives that part of the front Explorer window the keys.</summary>
    private static void TestFocus(string what)
    {
        var w = ExplorerWindow.Front; var p = w?.ActivePane;
        if (w == null || p == null) { Log.Warn("--focus: no window"); return; }
        if (!TestTakeFocus(w)) { Log.Warn("--focus: only on a hidden desktop (tools\\tests\\lib.ps1), the window would take the owner's keys"); return; }
        IInputElement? to = what switch
        {
            "list" => p.FileList.SelectedItem is { } s && p.FileList.Inner.ItemContainerGenerator.ContainerFromItem(s) is ListViewItem row ? row : p.FileList.Inner,
            "viewer" => p.Media,
            "preview" => p.TestPreview,
            "tree" => p.NavTree,
            "divider" => ExplorerWindow.WindowDividers(w).FirstOrDefault(),
            "window" => w,
            _ => FindVisible<FrameworkElement>(w, what) ?? FindNamed(w, what),
        };
        if (to is ListBox { Focusable: false } items && items.ItemContainerGenerator.ContainerFromIndex(Math.Max(0, items.SelectedIndex)) is ListBoxItem item) to = item;   // its items take the keys
        if (what == "search") p.FocusSearch();
        else if (what == "address") p.BeginAddressEdit();
        else if (to != null) Keyboard.Focus(to);
        Log.Info($"Test focus {what}: {Describe(Keyboard.FocusedElement)}");
    }

    [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformationW(IntPtr obj, int index, System.Text.StringBuilder info, int length, out int needed);

    /// <summary>Test windows never activate; on a desktop of the test's own, where nothing can be the owner's, one may take
    /// the keys. False on the owner's desktop.</summary>
    private static bool TestTakeFocus(Window w)
    {
        var desktop = new System.Text.StringBuilder(64);
        if (!GetUserObjectInformationW(GetThreadDesktop(Native.GetCurrentThreadId()), 2 /* UOI_NAME */, desktop, 128, out _) || desktop.ToString() == "Default") return false;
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

    /// <summary>--press &lt;chord&gt; [--repeat]: "Ctrl+Shift+T", "Num1", "Esc". The key goes to the focused element (else the
    /// front window) through WPF's input manager, so tunnel, bubble and default buttons run as for a real one; a key that
    /// types and that nobody took also gives its character.</summary>
    private static void TestPress(string chord, bool repeat, Action<bool>? done = null)
    {
        var parts = chord.EndsWith("++", StringComparison.Ordinal) ? [.. chord[..^2].Split('+'), "+"] : chord.Split('+');
        var mods = ModifierKeys.None;
        foreach (var m in parts[..^1]) mods |= m switch { "Ctrl" => ModifierKeys.Control, "Shift" => ModifierKeys.Shift, "Alt" => ModifierKeys.Alt, "Win" => ModifierKeys.Windows, _ => ModifierKeys.None };
        string name = parts[^1];
        Key key = name.Length == 1 && char.IsAsciiDigit(name[0]) ? Key.D0 + (name[0] - '0')
            : name.StartsWith("Num", StringComparison.Ordinal) && name.Length == 4 ? Key.NumPad0 + (name[3] - '0')
            : (Key)(new KeyConverter().ConvertFromInvariantString(name) ?? Key.None);
        var target = Keyboard.FocusedElement as UIElement ?? ExplorerWindow.Front;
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
            try { InputManager.Current.ProcessInput(e); }
            finally { InputManager.Current.PostProcessInput -= watch; }
            string? text = key is >= Key.A and <= Key.Z ? (mods == ModifierKeys.Shift ? name.ToUpperInvariant() : name.ToLowerInvariant()) : key == Key.Space ? " " : key is >= Key.D0 and <= Key.D9 ? name : null;
            if (!used && text != null && mods is ModifierKeys.None or ModifierKeys.Shift && Keyboard.FocusedElement is UIElement at)
                TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, at, text));
            // and the release: a tick box acts on Space's
            if (Keyboard.FocusedElement is UIElement held && PresentationSource.FromVisual(held) is { } from)
                InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, from, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyUpEvent, Source = held });
        });
        // what the key did, once what it queued has run: the parity cases read this one line
        Current.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            var w = ExplorerWindow.Front; var p = w?.ActivePane;
            Log.Info($"Test press {chord}{(repeat ? " (held)" : "")}: {(used ? "used" : "passed")} | state={p?.ViewerState} shown={p?.MediaItem?.Name} sel={p?.FileList.SelectedItem?.Name} picked={p?.FileList.SelectedItems.Count} " +
                     $"at={System.IO.Path.GetFileName(p?.Tab.Path)} tabs={w?.Tabs.Count} tiles={(w?.IsTiled == true ? w.Tiles.Shown.Count : 0)} preview={p?.QuickPreviewInfo()?["open"] ?? false} view={p?.Tab.View} sort={p?.Tab.SortBy} keys={Describe(Keyboard.FocusedElement)}|");
            done?.Invoke(used);
        });
    }
}
