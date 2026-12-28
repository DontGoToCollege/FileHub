using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.Core.Keys;
using FileHub.Core.Settings;
using FileHub.Platform;
using FileHub.UI.Common;

namespace FileHub.UI.Taskbar;

/// <summary>A bar driven by keys, once the "focus" key has lent it the keyboard: an outlined item moves along it, Enter
/// and Apps do what a click and a right-click do, the arrow away from the edge goes into a window's preview, Esc goes back.</summary>
public partial class TaskbarWindow : IKeySurface
{
    static TaskbarWindow() => KeyDispatcher.Install();

    private static readonly string[] BarStack = { "taskbar" };
    private KeyLoan.Was _was;
    private KeyMark? _mark;
    private FrameworkElement? _at;
    private int _atIndex;
    private int _tile = -1;   // 0 and up: the keys are in the thumbnail preview, on that window

    /// <summary>The keys are here (or in a pop-up or menu opened from here).</summary>
    public bool Keyed { get; private set; }

    public IReadOnlyList<string> KeyStack() => Keyed ? BarStack : Array.Empty<string>();

    public void TakeKeys(KeyLoan.Was was)
    {
        TaskList.Refresh();   // the keys walk the windows there are now
        SetFullscreenCovered(false);
        Reveal();
        Keyed = true;   // before the focus moves: the keyboard hook asks for the places as it does
        if (!KeyLoan.Take(this)) { Keyed = false; return; }
        _was = was;
        _tile = -1;
        UpdateLayout();
        var items = KeyItems();
        // the window that was in front, else the first one, else Start
        MoveTo(items.Find(e => e.Tag is TaskItem { IsActive: true }) ?? items.Find(e => e.Tag is TaskItem) ?? items[0], items);
        Log.Info($"Taskbar on {Device}: has the keys");
    }

    public void LeaveKeys(bool giveBack = true)
    {
        if (!Keyed) return;
        Keyed = false;
        _tile = -1;
        KeyMark.Set(ref _mark, null);
        ThumbnailPreview.Dismiss();
        if (giveBack) KeyLoan.GiveBack(_was);
        Flyout.HideOn(this);
        Log.Info($"Taskbar on {Device}: left the keys");
    }

    /// <summary>Back from a pop-up it opened.</summary>
    internal void TakeKeysAgain() { if (Keyed) KeyLoan.Take(this); }

    /// <summary>Something else came to the front (a window switched to, a click elsewhere): the keys went with it.</summary>
    private void LostKeys() { if (Keyed && !IsActive && !Flyout.OpenOn(this)) LeaveKeys(giveBack: false); }

    /// <summary>Start, the window buttons, ^, the tray icons, the clock, the desktop strip: as they stand on the bar.</summary>
    private List<FrameworkElement> KeyItems()
    {
        var list = new List<FrameworkElement> { StartButton };
        for (int i = 0; i < MyTasks.Count; i++)
            if (Tasks.ItemContainerGenerator.ContainerFromIndex(i) is DependencyObject c && VisualTreeHelper.GetChildrenCount(c) > 0 && VisualTreeHelper.GetChild(c, 0) is Button b) list.Add(b);
        list.Add(TrayChevron);
        list.AddRange(TrayPanel.Children.OfType<FrameworkElement>());
        list.Add(ClockButton);
        list.Add(DesktopButton);
        list.RemoveAll(e => !e.IsVisible);
        return list;
    }

    private static string NameOf(FrameworkElement e) => e.Tag switch { TaskItem t => t.Title, TrayItem i => i.Key, _ => e.Name };

    private void MoveTo(FrameworkElement item, List<FrameworkElement> items)
    {
        _at = item;
        _atIndex = items.IndexOf(item);
        KeyMark.Set(ref _mark, item);
        if (App.TestMode) Log.Info("Test taskbar on: " + NameOf(item));
    }

    /// <summary>The marked item, or the one now in its place when it has gone.</summary>
    private FrameworkElement Current(List<FrameworkElement> items) =>
        _at != null && items.Contains(_at) ? _at : items[Math.Clamp(_atIndex, 0, items.Count - 1)];

    /// <summary>The buttons changed under the keys: the outline goes back on.</summary>
    private void Remark()
    {
        if (!Keyed) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!Keyed) return;
            var items = KeyItems();
            var item = Current(items);
            if (item != _at) MoveTo(item, items);
            else if (_mark == null || System.Windows.Documents.AdornerLayer.GetAdornerLayer(item) == null) KeyMark.Set(ref _mark, item);
        }, DispatcherPriority.Loaded);
    }

    public Area? KeyArea() => Area.Taskbar;

    /// <summary>A menu's action by its own key, on the outlined window (or the preview's). Null: not one of these.</summary>
    private KeyResult? Act(string id, TaskItem? t)
    {
        // a group button is several windows: which one a single-window key means isn't known, so none
        var window = t is { IsPin: false } && (t.Members == null || _tile >= 0) ? t : null;
        void Send(TaskItem w, int command)
        {
            if (App.TestMode) Log.Info($"Test taskbar: {id} {w.Title}");
            else TaskList.Command(w.Hwnd, command);
        }
        switch (id)
        {
            case "barrestore" or "barmin" or "barmax" or "barclose":
                if (window == null) return KeyResult.NotHere;
                if (_tile >= 0 && id == "barclose") ClosePreview();
                Send(window, id == "barrestore" ? 0xF120 : id == "barmin" ? 0xF020 : id == "barmax" ? 0xF030 : 0xF060);
                break;
            case "barcloseall":
                var same = t is { IsPin: false } ? TaskList.Items.Where(w => string.Equals(w.Exe, t.Exe, StringComparison.OrdinalIgnoreCase)).ToList() : new();
                if (same.Count < 2) return KeyResult.NotHere;   // the menu has no Close all for one window
                foreach (var w in same) Send(w, 0xF060);
                break;
            case "barpin":
                if (t == null) return KeyResult.NotHere;
                if (Pins.PinFor(t) is { } pin) Pins.Remove(pin);
                else if ((t.IsPin ? t.PinPath : Pins.PathFor(t)) is { Length: > 0 } path) Pins.Add(path, Pins.All.Count);
                else return KeyResult.NotHere;
                break;
            case "bartaskmgr": if (App.TestMode) Log.Info("Test taskbar: Task Manager"); else TaskbarManager.Run("taskmgr.exe"); break;
            case "bardesktop": if (App.TestMode) Log.Info("Test taskbar: show the desktop"); else TaskbarManager.ShowDesktop(); break;
            case "barsettings": TaskbarSettingsWindow.Open(); break;
            default: return null;
        }
        return KeyResult.Used;
    }

    public KeyResult RunKey(KeyAction action, string gesture, bool repeat)
    {
        if (_tile >= 0 && !ThumbnailPreview.IsOpen) _tile = -1;   // the pointer closed it
        var items = KeyItems();
        if (items.Count == 0) return KeyResult.NotHere;
        var at = Current(items);
        int step = gesture == "Shift+Tab" || gesture == (Vertical ? "Up" : "Left") ? -1 : gesture == "Tab" || gesture == (Vertical ? "Down" : "Right") ? 1 : 0;
        // the arrow that points from the bar into the screen, where previews open
        bool away = gesture == Edge switch { TaskbarEdge.Bottom => "Up", TaskbarEdge.Top => "Down", TaskbarEdge.Left => "Right", _ => "Left" };
        if (Act(action.Id, _tile >= 0 ? ThumbnailPreview.At(_tile) : at.Tag as TaskItem) is { } did) return did;
        if (_tile >= 0) return PreviewKey(action.Id, step, away);
        switch (action.Id)
        {
            case "barmove":
                if (step != 0) MoveTo(items[(items.IndexOf(at) + step + items.Count) % items.Count], items);
                else if (away) OpenPreview(at);
                break;
            case "barfirst": MoveTo(items[0], items); break;
            case "barlast": MoveTo(items[^1], items); break;
            case "baropen": Open(at); break;
            case "barmenu": Menu(at); break;
            case "barwindowmenu":
                if (at.Tag is TaskItem { IsPin: false } w) FromKeys(at, () => TaskMenu(at, w, windowMenu: true));
                break;
            case "barleave": LeaveKeys(); break;
            default: return KeyResult.NotHere;
        }
        return KeyResult.Used;
    }

    /// <summary>Enter or Space: what a click does, except that a window is switched to, never minimized.</summary>
    private void Open(FrameworkElement at)
    {
        if (at == StartButton) App.ToggleStartMenu();
        else if (at == DesktopButton) TaskbarManager.ShowDesktop();
        else if (at == ClockButton) OpenFlyout<CalendarFlyout>(at);
        else if (at == TrayChevron) OpenFlyout<TrayOverflowFlyout>(at);
        else if (at.Tag is TrayItem) TrayView.KeyClick(at, right: false);
        else if (at.Tag is TaskItem t)
        {
            if (t.IsPin) TaskbarManager.Run(t.PinPath);
            else if (t.Members != null) OpenPreview(at);   // which of them: Windows shows the group's previews too
            else SwitchTo(t);
        }
    }

    private void OpenFlyout<T>(FrameworkElement at) where T : Flyout, new()
    {
        Flyout.Toggle<T>(this, at);
        if (Flyout.Current<T>() is { } f) KeyLoan.Take(f);
    }

    /// <summary>Apps or Shift+F10: what a right-click there does.</summary>
    private void Menu(FrameworkElement at)
    {
        if (at == StartButton) TaskbarManager.Chord(0x5B, 0x58);   // Win+X
        else if (at.Tag is TrayItem) TrayView.KeyClick(at, right: true);
        else FromKeys(at, () => { if (at.Tag is TaskItem t) TaskMenu(at, t, windowMenu: false); else ShowBarMenu(); });
    }

    /// <summary>A menu opened by key stands at the marked item, not at the pointer.</summary>
    private void FromKeys(FrameworkElement at, Action open)
    {
        _menuAt = at;
        try { open(); }
        finally { _menuAt = null; }
    }

    private void SwitchTo(TaskItem t)
    {
        // a test copy's switch must not send the Alt that raising another window can take
        if (App.TestMode) Log.Info("Test taskbar: switch to " + t.Title);
        else TaskList.Activate(t.Hwnd);
    }

    private void OpenPreview(FrameworkElement at)
    {
        if (at.Tag is not TaskItem { IsPin: false } t) return;
        ThumbnailPreview.ShowForKeys(this, at, t);
        if (!ThumbnailPreview.IsOpen) return;
        _tile = 0;
        ThumbnailPreview.Mark(_tile);
    }

    private void ClosePreview()
    {
        _tile = -1;
        ThumbnailPreview.Dismiss();
    }

    private KeyResult PreviewKey(string id, int step, bool away)
    {
        int count = ThumbnailPreview.Count;
        var on = ThumbnailPreview.At(_tile);
        switch (id)
        {
            case "barmove":
                if (step != 0) ThumbnailPreview.Mark(_tile = (_tile + step + count) % count);
                else if (!away) ClosePreview();   // the arrow back towards the bar
                break;
            case "barfirst": ThumbnailPreview.Mark(_tile = 0); break;
            case "barlast": ThumbnailPreview.Mark(_tile = count - 1); break;
            case "baropen": if (on != null) { ClosePreview(); SwitchTo(on); } break;
            case "barleave": ClosePreview(); break;
            default: return KeyResult.NotHere;
        }
        return KeyResult.Used;
    }
}
