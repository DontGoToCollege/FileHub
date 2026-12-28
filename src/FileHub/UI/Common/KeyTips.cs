using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using FileHub.Core.Keys;
using FileHub.Core.Settings;
using FileHub.Platform;

namespace FileHub.UI.Common;

/// <summary>
/// Key tips: a tap of Alt (rebindable, id "keytips") puts a badge on every clickable thing in a window, and typing a
/// badge presses it. While they're up they are a wall: no other key does anything; Esc or Alt leaves. The badges are
/// drawn inside the window (no window of their own, so nothing can take the foreground). A window that never has the
/// keyboard can use it too: <see cref="Show"/>, then <see cref="Press"/>.
/// </summary>
public static partial class KeyTips
{
    public const string ActionId = "keytips";

    private sealed record Session(Window Window, AdornerLayer Layer, Badges Badges, List<Target> Targets, string[] Codes);
    private static Session? _on;
    private static (Window Window, int Time, Rect At)? _alt;   // Alt went down alone here, and nothing since
    private static int _otherKeyAt;

    public static bool IsOn => _on != null;

    public static void Install()
    {
        EventManager.RegisterClassHandler(typeof(Window), Keyboard.PreviewKeyUpEvent, new KeyEventHandler((s, e) => { if (s is IKeySurface) Up((Window)s, e); }), true);
        // Alt+click, Alt+drag and Alt+wheel aren't taps, and a click moves on from the badges
        EventManager.RegisterClassHandler(typeof(Window), Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler((_, _) => Cancel()), true);
        EventManager.RegisterClassHandler(typeof(Window), Mouse.PreviewMouseWheelEvent, new MouseWheelEventHandler((_, _) => Cancel()), true);
    }

    private static void Cancel() { _alt = null; Hide(); }
    private static void Disarm(object? sender, EventArgs e) => _alt = null;

    private static Rect Bounds(Window w) => new(w.Left, w.Top, w.ActualWidth, w.ActualHeight);

    private static bool IsAlt(Key key) => key is Key.LeftAlt or Key.RightAlt;

    /// <summary>Every key down of a surface comes here first; true when the key tips used it.</summary>
    public static bool Down(Window window, Key key, ModifierKeys mods, bool repeat, int time)
    {
        if (_on != null && _on.Window != window) Hide();   // typing somewhere else moved on
        if (_on != null)
        {
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return false;
            _alt = null;
            if (!repeat) Take(key, mods);
            return true;
        }
        if (IsAlt(key))
        {
            // AltGr arrives as Ctrl then Alt: not a tap
            if (!repeat) _alt = mods is ModifierKeys.None or ModifierKeys.Alt && Shortcuts.Is(ActionId, "Alt") ? (window, time, Bounds(window)) : null;
            // Alt+Tab keeps the release from us: it mustn't stay armed for a later one
            window.Deactivated -= Disarm;
            window.Deactivated += Disarm;
        }
        else { _alt = null; _otherKeyAt = time; }
        return false;
    }

    private static void Up(Window window, KeyEventArgs e)
    {
        if (!IsAlt(e.Key == Key.System ? e.SystemKey : e.Key)) return;
        var armed = _alt;
        _alt = null;
        // a key the hook posted (Alt+Left) can be read before the Alt that came first: its time still tells. A window that
        // moved or was resized while Alt was down was dragged with it
        if (armed is not { } a || a.Window != window || Spoiled(a.Time, _otherKeyAt) || Spoiled(a.Time, KeyboardHook.AltChordAt)
            || !Bounds(window).Equals(a.At) || Mouse.LeftButton == MouseButtonState.Pressed || Mouse.RightButton == MouseButtonState.Pressed) return;
        if (Show(window)) e.Handled = true;   // else Windows' own Alt (the window menu)
    }

    /// <summary>Did another key go down after Alt did (both message times; 0: none yet)?</summary>
    public static bool Spoiled(int altAt, int otherAt) => otherAt != 0 && unchecked(otherAt - altAt) >= 0;

    /// <summary>A key while the badges are up.</summary>
    private static void Take(Key key, ModifierKeys mods)
    {
        if (IsAlt(key) || key == Key.Escape || Shortcuts.Is(ActionId, ListEditorWindow.FormatGesture(mods, key))) { Hide(); return; }
        if ((mods & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0) return;
        if (key == Key.Back) { if (_on!.Badges.Typed.Length > 0) _on.Badges.Type(""); return; }
        char c = key switch
        {
            >= Key.A and <= Key.Z => (char)('A' + (key - Key.A)),
            >= Key.D0 and <= Key.D9 => (char)('0' + (key - Key.D0)),
            >= Key.NumPad0 and <= Key.NumPad9 => (char)('0' + (key - Key.NumPad0)),
            _ => default,
        };
        if (c != default) Press(c);
    }

    /// <summary>One character of a badge: a whole badge presses its control, a pair's first narrows to that letter's.</summary>
    public static bool Press(char c)
    {
        if (_on is not { } on) return false;
        string typed = on.Badges.Typed + c;
        int i = Array.IndexOf(on.Codes, typed);
        if (i >= 0)
        {
            var target = on.Targets[i];
            var window = on.Window;
            Hide();
            // after this key has run its course: a dialog the press opens must not get it
            window.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Activate(typed, target));
            return true;
        }
        if (!on.Codes.Any(x => x.StartsWith(typed, StringComparison.Ordinal))) return false;
        on.Badges.Type(typed);
        return true;
    }

    /// <summary>Badges every clickable thing the window shows; false when there is none.</summary>
    public static bool Show(Window window)
    {
        Hide();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (window.Content is not FrameworkElement root || AdornerLayer.GetAdornerLayer(root) is not { } layer) return false;
        var targets = Find(root);
        if (targets.Count == 0) return false;
        var codes = KeyTipCodes.For(targets.Count);
        var badges = new Badges(root, targets, codes);
        layer.Add(badges);
        window.Deactivated += Away;
        window.SizeChanged += Away;
        window.LocationChanged += Away;
        window.IsVisibleChanged += Hidden;
        _on = new(window, layer, badges, targets, codes);
        // outside test mode only the count: names can be the owner's files. The test PC's hands check reads it.
        Log.Info(App.TestMode ? $"KeyTips: shown {codes.Length} of {targets.Count} in {window.GetType().Name} in {clock.ElapsedMilliseconds} ms: {string.Join(" | ", codes.Zip(targets, (c, t) => $"{c}={t.Name}"))} |" : $"KeyTips: shown {codes.Length}");
        return true;
    }

    private static void Away(object? sender, EventArgs e) => Hide();
    private static void Hidden(object sender, DependencyPropertyChangedEventArgs e) => Hide();

    public static void Hide()
    {
        if (_on is not { } on) return;
        _on = null;
        on.Layer.Remove(on.Badges);
        on.Window.Deactivated -= Away;
        on.Window.SizeChanged -= Away;
        on.Window.LocationChanged -= Away;
        on.Window.IsVisibleChanged -= Hidden;
        if (App.TestMode) Log.Info("KeyTips: gone");
    }
}
