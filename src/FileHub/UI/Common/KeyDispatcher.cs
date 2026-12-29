using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using FileHub.Core.Keys;
using FileHub.Core.Settings;
using FileHub.Platform;

namespace FileHub.UI.Common;

/// <summary>What an action did with a key. Widget: the focused control's own, so nothing further out gets it.</summary>
public enum KeyResult { NotHere, Used, Widget }

/// <summary>A window or menu whose keys go through the <see cref="KeyDispatcher"/>.</summary>
public interface IKeySurface
{
    /// <summary>The places that have the keys now (Core\Keys\Places), innermost first.</summary>
    IReadOnlyList<string> KeyStack();

    /// <summary>Runs one of the table's actions; NotHere lets the key fall on to the next.</summary>
    KeyResult RunKey(KeyAction action, string gesture, bool repeat);

    /// <summary>Something any key ends (a drag); true when this key did only that.</summary>
    bool BeforeKey(Key key) => false;

    /// <summary>The area whose keys the window's badges show now (Core\Keys\AreaKeys); null: none of them.</summary>
    Area? KeyArea() => null;
}

/// <summary>
/// The one place a key becomes an action: builds the gesture, asks the surface for its places, lets the resolver pick and
/// runs what it says. A press belongs to where it started: held down, only the same action goes again, and only if it
/// repeats. Also the key text beside buttons, from the same table.
/// </summary>
public static class KeyDispatcher
{
    private static bool _installed;
    private static (Key Key, string? Action) _held;
    private static string _places = "";

    public static void Install()
    {
        if (_installed) return;
        _installed = true;
        KeyInput.Watch();
        MenuKeys.Install();
        KeyTips.Install();
        foreach (var type in new[] { typeof(Window), typeof(System.Windows.Controls.ContextMenu) })
        {
            EventManager.RegisterClassHandler(type, Keyboard.PreviewKeyDownEvent, new KeyEventHandler((s, e) =>
            {
                if (s is IKeySurface surface) Dispatch(surface, e);
                else if (s is System.Windows.Controls.ContextMenu menu) Dispatch(MenuKeys.Surface(menu), e);
            }));
            EventManager.RegisterClassHandler(type, Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((s, _) => KeysAt(s as IKeySurface)), true);
        }
    }

    /// <summary>A box that reads keys for itself (Hub → Shortcuts): while it has the keyboard, no key is an action.</summary>
    public static IInputElement? Recorder { get; set; }

    public static void Dispatch(IKeySurface surface, KeyEventArgs e)
    {
        if (Recorder?.IsKeyboardFocused == true) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;   // with Alt held WPF reports Key.System
        var mods = KeyInput.Modifiers;
        bool repeat = KeyInput.Repeat(e);
        var window = surface as Window;
        // the key tips see every key first: up, they're a wall
        bool Binds(string g) => Resolver.Binds([.. surface.KeyStack(), "app"], g, ActionTable.All(AppSettings.Current.Explorer.SortHotkeys), Shortcuts.Get);
        if (window != null && KeyTips.Down(window, key, mods, repeat, e.Timestamp, Binds)) { _held = (key, KeyTips.ActionId); e.Handled = true; return; }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return;
        if (surface.BeforeKey(key)) { _held = (key, ""); e.Handled = true; return; }
        if (!repeat) _held = (key, null);
        else if (_held.Key != key || _held.Action == null) return;   // no action took the press: the control's own repeats

        string gesture = ListEditorWindow.FormatGesture(mods, key);
        // a numpad digit is a top-row one too
        string? alt = key is >= Key.NumPad0 and <= Key.NumPad9 ? ListEditorWindow.FormatGesture(mods, Key.D0 + (key - Key.NumPad0)) : null;
        var actions = ActionTable.All(AppSettings.Current.Explorer.SortHotkeys).ToArray();
        var stack = window != null ? [.. surface.KeyStack(), "app"] : surface.KeyStack();   // app: what every window has (key tips)
        foreach (var (action, matched) in Resolver.Resolve(stack, gesture, alt, actions, Shortcuts.Get))
        {
            if (repeat)
            {
                if (action.Id != _held.Action) continue;
                if (!Resolver.Repeats(action, matched)) break;
            }
            else _held = (key, action.Id);   // before it runs: a dialog it opens takes keys of its own
            var result = action.Id != KeyTips.ActionId ? surface.RunKey(action, matched, repeat)
                : window != null && KeyTips.Show(window) ? KeyResult.Used : KeyResult.NotHere;
            if (result == KeyResult.Used)
            {
                e.Handled = true;
                if (App.TestMode) Log.Info($"Keys: {gesture} -> {action.Place} -> {action.Id}");
                return;
            }
            if (!repeat && _held == (key, action.Id)) _held = (key, null);
            if (result == KeyResult.Widget) return;
        }
        if (repeat) e.Handled = true;   // a held key does nothing where it wasn't pressed
        else if (KeyInput.CtrlOnlyHanded) BoxKey(key, e);
    }

    /// <summary>The hook took Ctrl+C from other programs and Ctrl was up again before the window got it: the box would see a
    /// bare C, so it is told what was pressed.</summary>
    private static void BoxKey(Key key, KeyEventArgs e)
    {
        RoutedUICommand? command = key switch
        {
            Key.C => ApplicationCommands.Copy, Key.X => ApplicationCommands.Cut, Key.V => ApplicationCommands.Paste,
            Key.A => ApplicationCommands.SelectAll, Key.Z => ApplicationCommands.Undo, Key.Y => ApplicationCommands.Redo, _ => null,
        };
        if (command == null || Keyboard.FocusedElement is not TextBoxBase box) return;
        command.Execute(null, box);
        e.Handled = true;
    }

    /// <summary>The keys moved: the hook takes from other programs only what means something where they are now.</summary>
    private static void KeysAt(IKeySurface? surface)
    {
        var stack = surface?.KeyStack();
        string now = stack == null ? "" : string.Join(",", stack);
        if (now == _places) return;
        _places = now;
        App.KeysAt(stack);
    }

    // ------------------------------------------------------------------ key text

    /// <summary>"Back (Alt+A)", with the key the action says now in the control's area; just the name when there is none.</summary>
    public static string? Tip(string? name, string id, Area? area = null)
    {
        var action = area is { } a ? AreaKeys.ForButton(a, id) : null;
        var keys = area is { } at && AreaKeys.Moved(at, id) is { } moved ? moved : action != null ? AreaKeys.Shown(action) : id.StartsWith('=') ? id[1..] : Shortcuts.Get(id);
        return keys.Length > 0 ? $"{name} ({keys.Replace("OemPlus", "+").Replace("OemMinus", "-").Replace("OemQuotes", "'").Replace("Oem3", "`").Replace("Oem1", ";")})" : name;
    }

    /// <summary>TipKey of a button that has no action: its badge is a leftover letter.</summary>
    public const string None = "-";

    /// <summary>Every button names its action here: the shortcut id (or "=Esc"), whose key is its badge and ends its tooltip.</summary>
    public static readonly DependencyProperty TipKeyProperty = DependencyProperty.RegisterAttached("TipKey", typeof(string), typeof(KeyDispatcher),
        new PropertyMetadata(null, (d, e) =>
        {
            if (d is not FrameworkElement f || e.NewValue is not string id || id == None) return;
            string? name = null;
            f.ToolTipOpening += (_, _) => { name ??= f.ToolTip as string; f.ToolTip = Tip(name, id, (Window.GetWindow(f) as IKeySurface)?.KeyArea() ?? Area.Explorer); };
        }));
    public static void SetTipKey(DependencyObject d, string value) => d.SetValue(TipKeyProperty, value);
    public static string GetTipKey(DependencyObject d) => (string)d.GetValue(TipKeyProperty);
}
