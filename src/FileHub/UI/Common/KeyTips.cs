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

    private sealed record Session(Window Window, AdornerLayer Layer, Badges Badges, List<Target> Targets, string[] Codes, bool[] Own);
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
    public static bool Down(Window window, Key key, ModifierKeys mods, bool repeat, int time, Func<string, bool> binds)
    {
        if (_on != null && _on.Window != window) Hide();   // typing somewhere else moved on
        if (_on != null)
        {
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return false;
            _alt = null;
            return repeat || Take(key, mods, binds);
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

    /// <summary>A key while the badges are up; false: it is an action's own key, which runs as ever.</summary>
    private static bool Take(Key key, ModifierKeys mods, Func<string, bool> binds)
    {
        if (_on is not { } on) return false;
        string gesture = ListEditorWindow.FormatGesture(mods, key >= Key.NumPad0 && key <= Key.NumPad9 ? Key.D0 + (key - Key.NumPad0) : key);
        if (IsAlt(key) || key == Key.Escape || Shortcuts.Is(ActionId, gesture)) { Hide(); return true; }
        if (key == Key.Back && on.Badges.Typed.Length > 0) { on.Badges.Type(""); return true; }
        // a badge that is an action's key, typed whole ("C", "Shift+Q", "Ctrl+C", "F5")
        if (on.Badges.Typed.Length == 0)
        {
            int own = Enumerable.Range(0, on.Codes.Length).FirstOrDefault(i => on.Own[i] && on.Codes[i].Equals(gesture, StringComparison.OrdinalIgnoreCase), -1);
            if (own >= 0) { Choose(own); return true; }
            // an action's key with a modifier is that action, whatever letter it has
            if (mods != ModifierKeys.None && binds(gesture)) { Hide(); return false; }
        }
        char c = key switch
        {
            >= Key.A and <= Key.Z => (char)('A' + (key - Key.A)),
            >= Key.D0 and <= Key.D9 => (char)('0' + (key - Key.D0)),
            >= Key.NumPad0 and <= Key.NumPad9 => (char)('0' + (key - Key.NumPad0)),
            _ => default,
        };
        if (c != default && mods == ModifierKeys.None && Press(c)) return true;   // Shift+W isn't W: Shift badges matched above
        if (on.Badges.Typed.Length == 0 && binds(gesture)) { Hide(); return false; }
        return true;
    }

    /// <summary>One character of a badge: a whole badge presses its control, a pair's first narrows to that letter's.</summary>
    public static bool Press(char c)
    {
        if (_on is not { } on) return false;
        string typed = on.Badges.Typed + c;
        int i = Array.IndexOf(on.Codes, typed);
        if (i >= 0) { Choose(i); return true; }
        if (!Enumerable.Range(0, on.Codes.Length).Any(n => !on.Own[n] && on.Codes[n].StartsWith(typed, StringComparison.Ordinal))) return false;
        on.Badges.Type(typed);
        return true;
    }

    private static void Choose(int i)
    {
        var on = _on!;
        var target = on.Targets[i];
        var code = on.Codes[i];
        var window = on.Window;
        Hide();
        // after this key has run its course: a dialog the press opens must not get it
        window.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Activate(code, target));
    }

    /// <summary>A badge for each target: its action's key where it has one in the window's area (two buttons of an action
    /// share it), else a leftover letter; files, folders and drives get two.</summary>
    private static (string[] Codes, bool[] Own) CodesFor(Window window, Area? area, List<Target> targets)
    {
        var codes = new string[targets.Count];
        var own = new bool[targets.Count];
        var used = new Dictionary<string, AreaAction>(StringComparer.OrdinalIgnoreCase);
        if (area is { } a)
            // a mode's own fixed keys first: while cropping, Esc is Cancel's, not Back to files'
            foreach (int i in Enumerable.Range(0, targets.Count).OrderBy(i => targets[i].Key?.StartsWith('=') != true))
                if (targets[i].Key is { } key && key != KeyDispatcher.None && AreaKeys.ForButton(a, key) is { } action && (window as IKeyTipHost)?.Elsewhere(targets[i].Element) != true
                    && AreaKeys.Letter(a, action) is { Length: > 0 } letter && (!used.TryGetValue(letter, out var other) || other == action))
                {
                    used[letter] = action;
                    codes[i] = letter;
                    own[i] = true;
                }
        var taken = area is { } x ? AreaKeys.Taken(x) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        taken.UnionWith(used.Keys);
        var rest = Enumerable.Range(0, targets.Count).Where(i => codes[i] == null).ToList();
        var files = rest.Where(i => targets[i].File).ToList();
        var others = rest.Where(i => !targets[i].File).ToList();
        var (forOthers, forFiles) = KeyTipCodes.For(others.Count, files.Count, taken);
        for (int n = 0; n < others.Count; n++) codes[others[n]] = n < forOthers.Length ? forOthers[n] : "";
        for (int n = 0; n < files.Count; n++) codes[files[n]] = n < forFiles.Length ? forFiles[n] : "";
        return (codes, own);
    }

    /// <summary>Badges every clickable thing the window shows; false when there is none.</summary>
    public static bool Show(Window window)
    {
        Hide();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (window.Content is not FrameworkElement root || AdornerLayer.GetAdornerLayer(root) is not { } layer) return false;
        var targets = Find(root);
        var area = (window as IKeySurface)?.KeyArea();
        var drawn = (window as IKeyTipHost)?.Drawer();   // a video's own buttons are badged by the player
        if (drawn != null) targets.AddRange(drawn.Buttons().Select(b => new Target(drawn.Element, Rect.Empty, "uosc " + b.Name, b.Key, false, b.Press, b.Name)));
        if (targets.Count == 0) return false;
        var (codes, own) = CodesFor(window, area, targets);
        var badges = new Badges(root, targets, codes, own);
        layer.Add(badges);
        window.Deactivated += Away;
        window.SizeChanged += Away;
        window.LocationChanged += Away;
        window.IsVisibleChanged += Hidden;
        _on = new(window, layer, badges, targets, codes, own);
        if (drawn != null) { _drawer = drawn; drawn.Show(targets.Select((t, i) => (t.Drawn, Code: codes[i])).Where(t => t.Drawn != null).GroupBy(t => t.Drawn!).ToDictionary(g => g.Key, g => AreaKeys.Pretty(g.First().Code))); }
        // outside test mode only the count: names can be the owner's files. The test PC's hands check reads it.
        Log.Info(App.TestMode ? $"KeyTips: shown {codes.Count(c => c.Length > 0)} of {targets.Count} in {window.GetType().Name} area {area} in {clock.ElapsedMilliseconds} ms: {string.Join(" | ", codes.Zip(targets, (c, t) => $"{c}={t.Name} [{t.Key}]"))} |" : $"KeyTips: shown {codes.Length}");
        return true;
    }

    private static IKeyTipDrawer? _drawer;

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
        _drawer?.Show(null);
        _drawer = null;
        if (App.TestMode) Log.Info("KeyTips: gone");
    }
}
