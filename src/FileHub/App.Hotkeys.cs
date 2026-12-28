using System.Windows.Input;
using FileHub.Core.Keys;
using FileHub.Core.Settings;
using FileHub.Platform;
using FileHub.UI.Common;
using FileHub.UI.OpenSave;
using FileHub.UI.Taskbar;

namespace FileHub;

/// <summary>The keyboard hook and hotkeys: what FileHub takes from other programs, shortcut recording and the Start menu's key capture.</summary>
public partial class App
{
    public static bool HubHotkeyRegistered { get; private set; }
    private KeyboardHook? _hook;
    private HotkeyManager? _hotkeys;
    private int _hubHotkeyId;

    /// <summary>Hands plain key presses to the Classic Start menu while it is open but not active (null stops it).</summary>
    public static void SetStartKeyCapture(Action<uint, string>? capture) { if (Instance._hook != null) Instance._hook.KeyCapture = capture; }

    /// <summary>Hub → Shortcuts: the next key combination pressed anywhere (Win ones too) goes to record, through the
    /// keyboard hook (installed for the recording if no setting needs it); null stops recording.</summary>
    public static void RecordShortcut(Action<System.Windows.Input.ModifierKeys, System.Windows.Input.Key>? record, bool probing = false)
    {
        var hook = Instance._hook;
        if (hook == null || TestMode) return;   // a test copy never installs the hook; its --press keys reach the page itself
        hook.Probing = probing;
        hook.Record = record;
        if (record != null) hook.Install();
        else if (!Instance._hookWanted) hook.Uninstall();
    }
    private bool _hookWanted;
    private void HookToFront(object? sender, EventArgs e) => _hook?.MoveToFront();

    private List<(uint Mods, uint Vk, string Gesture)> _appKeys = new();
    private IReadOnlyList<string>? _keyStack;   // the places that have the keys, null in a window not on the dispatcher

    /// <summary>FileHub's own shortcuts beat every other program while a FileHub window is in front (owner's rule, 2026-12-14).
    /// Media viewer keys and the quick preview's (Space) stay out (plain letters must type), except bare F1-F24, which never
    /// type (F11 went to AutoHotkey).</summary>
    private List<(uint Mods, uint Vk, string Gesture)> ReadAppKeys(AppSettings s) => _appKeys =
        Shortcuts.All.Where(d => d.Group != Shortcuts.Global).SelectMany(d => new[] { Shortcuts.Get(d.Id), Shortcuts.Get(d.Id + "~2") }
                .Select(g => (Group: d.Id == "quickpreview" ? Shortcuts.MediaViewer : d.Group, Gesture: g)))
            .Concat(s.Explorer.SortHotkeys.SelectMany(h => new[] { h.Value, Shortcuts.Get("sort." + h.Key + "~2") }).Select(g => (Group: Shortcuts.Window, Gesture: g)))
            .Select(g => HotkeyManager.TryParse(g.Gesture, out uint m, out uint v) && (g.Group != Shortcuts.MediaViewer || (m == 0 && v is >= 0x70 and <= 0x87)) ? (Mods: m, Vk: v, g.Gesture) : (Mods: 0u, Vk: 0u, g.Gesture))
            .Where(k => k.Vk != 0).DistinctBy(k => (k.Mods, k.Vk)).ToList();

    /// <summary>The hook gets the ones that mean something where the keys are now.</summary>
    private void SendAppKeys()
    {
        if (_hook == null || TestMode) return;
        var actions = ActionTable.All(Settings.Explorer.SortHotkeys).ToArray();
        _hook.SetAppKeys(_appKeys.Where(k => _keyStack == null || Resolver.Takes(_keyStack, k.Gesture, actions, Shortcuts.Get)).Select(k => (k.Mods, k.Vk)));
    }

    public static void KeysAt(IReadOnlyList<string>? stack)
    {
        Instance._keyStack = stack;
        Instance.SendAppKeys();
    }

    /// <summary>A shortcut or sort hotkey changed: the hook's list with it.</summary>
    public static void RefreshAppKeys()
    {
        Instance.ReadAppKeys(Settings);
        Instance.SendAppKeys();
    }

    /// <summary>The global actions for what keys can't otherwise reach (also --global in a test).</summary>
    private static void RunGlobal(string id)
    {
        if (id == "traymenu") Instance._tray?.ShowMenu();
        else if (id == "focus") FocusThis();
    }

    /// <summary>The strip under the Open or Save window in front, then the taskbar; on the taskbar, back where the keys were.</summary>
    private static void FocusThis()
    {
        if (TaskbarManager.Keyed is { } bar) { bar.LeaveKeys(); return; }
        var was = KeyLoan.Now();
        var strip = OpenSaveStrips.Keyed;
        if (strip == null && OpenSaveStrips.Under(was.Window) is { } under) { under.TakeKeys(was); return; }
        if (!TaskbarManager.TakeKeys(strip?.Back ?? was) && strip != null) strip.RunKey(new KeyAction("stripclose", "strip", "=Esc"), "Esc", false);
    }

    /// <summary>The taskbar or an Open/Save strip came or went without a whole ApplySettings.</summary>
    public static void RefreshHotkeys() => Instance.ApplyHotkeys(Settings);

    /// <summary>Settings side effect (ApplySettings): the hook's chords and app keys, and the Hub's hotkey.</summary>
    private void ApplyHotkeys(AppSettings s)
    {
        var app = this;
        // The Hub hotkey is captured by the low-level hook so it wins over apps that registered the
        // same combination (e.g. Claude desktop owns Ctrl+Alt+Space). RegisterHotKey is only a fallback.
        // Hub → Shortcuts rebinds all three; the Start menu's "Win" is a tap of the key, anything else a combination like the others.
        bool hubParsed = HotkeyManager.TryParse(s.General.HubHotkey, out uint hubMods, out uint hubVk);
        string startKeys = Shortcuts.Get("start");
        bool startTap = s.StartMenu.ReplaceWinKey && string.Equals(startKeys, "Win", StringComparison.OrdinalIgnoreCase);
        var chords = new List<(uint, uint, Action)>();
        if (hubParsed) chords.Add((hubMods, hubVk, () => ShowHub()));
        if (s.StartMenu.ReplaceWinE && HotkeyManager.TryParse(Shortcuts.Get("explorer"), out uint exMods, out uint exVk)) chords.Add((exMods, exVk, () => ShowExplorer()));
        if (s.StartMenu.ReplaceWinKey && !startTap && HotkeyManager.TryParse(startKeys, out uint stMods, out uint stVk)) chords.Add((stMods, stVk, ToggleStartMenu));
        // only while there is something it can reach; the tray menu has no key until it is given one
        if ((s.Taskbar.Enabled || OpenSaveStrips.Any) && HotkeyManager.TryParse(Shortcuts.Get("focus"), out uint fMods, out uint fVk)) chords.Add((fMods, fVk, () => RunGlobal("focus")));
        if (HotkeyManager.TryParse(Shortcuts.Get("traymenu"), out uint tMods, out uint tVk)) chords.Add((tMods, tVk, () => RunGlobal("traymenu")));
        bool hookActive = false;
        if (app._hook != null && !TestMode)   // a test copy must never take the owner's Win key or hotkeys
        {
            app._hook.ReplaceStartMenu = startTap;
            app._hook.SetChords(chords);
            var appKeys = app.ReadAppKeys(s);
            app.Activated -= app.HookToFront; app.Activated += app.HookToFront;
            app._hookWanted = startTap || chords.Count > 0 || appKeys.Count > 0;
            if (app._hookWanted || app._hook.Record != null) app._hook.Install(); else app._hook.Uninstall();
            hookActive = app._hook.IsInstalled;
        }
        if (app._hotkeys != null && !TestMode)
        {
            app._hotkeys.Unregister(app._hubHotkeyId);
            app._hubHotkeyId = 0;
            if (hubParsed && hookActive) HubHotkeyRegistered = true;
            else
            {
                HubHotkeyRegistered = hubParsed && app._hotkeys.Register(s.General.HubHotkey, () => ShowHub(), out app._hubHotkeyId);
                if (!HubHotkeyRegistered && !string.IsNullOrWhiteSpace(s.General.HubHotkey)) Log.Warn("Could not register hub hotkey " + s.General.HubHotkey);
            }
        }
    }
}
