using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FileHub.Core.Settings;
using FileHub.Platform;
using FileHub.UI.Common;
using PlacementMode = System.Windows.Controls.Primitives.PlacementMode;

namespace FileHub.UI.Taskbar;

/// <summary>The window buttons of a bar (order, grouping, dragging, their right-click menus) and the bar's menus.</summary>
public partial class TaskbarWindow
{
    // ------------------------------------------------------------------ window buttons

    /// <summary>Shows the windows that belong on this bar (this monitor's, or all), keeping their order.</summary>
    public void SyncTasks(IReadOnlyList<TaskItem> all)
    {
        bool every = S.WindowsShown == TaskbarWindowsShown.AllMonitors;
        var windows = all.Where(t => every || t.Monitor == Monitor).ToList();
        // each pin in its place, replaced by its windows while it has any here; then the other windows
        var want = new List<TaskItem>();
        foreach (var pin in Pins.All)
        {
            var mine = windows.Where(w => Pins.PinFor(w) == pin).ToList();
            if (mine.Count == 0) want.Add(pin); else want.AddRange(mine);
        }
        want.AddRange(windows.Where(w => !want.Contains(w)));
        // pins and other apps share one order, so either can be dragged anywhere (as on Windows' taskbar); a pin never
        // dragged stays in front, another app never dragged goes last (OrderBy keeps their order among themselves)
        want = want.OrderBy(w => S.TaskOrder.FindIndex(k => string.Equals(k, OrderKey(w), StringComparison.OrdinalIgnoreCase)) is var r && r >= 0 ? r : Pins.PinFor(w) != null ? -1 : int.MaxValue).ToList();
        if (S.GroupWindows) want = Grouped(want);
        else if (_groups.Count > 0) { foreach (var g in _groups.Values) g.SetMembers(new()); _groups.Clear(); }
        for (int i = MyTasks.Count - 1; i >= 0; i--) if (!want.Contains(MyTasks[i])) MyTasks.RemoveAt(i);
        for (int i = 0; i < want.Count; i++)
        {
            int at = MyTasks.IndexOf(want[i]);
            if (at < 0) MyTasks.Insert(i, want[i]);
            else if (at != i) MyTasks.Move(at, i);
        }
        Remark();
    }

    private readonly Dictionary<object, TaskItem> _groups = new();

    /// <summary>A button's place in the bar's order: its pin's, else its app's.</summary>
    private static string OrderKey(TaskItem w) => Pins.PinFor(w) is { } p ? Pins.OrderKey(p.PinPath) : TaskList.Key(w);

    /// <summary>Two or more windows of one app become one button, in the first one's place (the same button object
    /// each time, so it doesn't flicker); a lone window keeps its own.</summary>
    private List<TaskItem> Grouped(List<TaskItem> items)
    {
        static object Key(TaskItem w) => (object?)Pins.PinFor(w) ?? (w.AppId.Length > 0 ? w.AppId : w.Exe).ToLowerInvariant();
        var byKey = items.Where(w => !w.IsPin).GroupBy(Key).Where(g => g.Count() > 1).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var k in _groups.Keys.Where(k => !byKey.ContainsKey(k)).ToList()) { _groups[k].SetMembers(new()); _groups.Remove(k); }
        var result = new List<TaskItem>();
        foreach (var w in items)
        {
            if (w.IsPin || !byKey.TryGetValue(Key(w), out var members)) { result.Add(w); continue; }
            if (members[0] != w) continue;
            if (!_groups.TryGetValue(Key(w), out var g)) _groups[Key(w)] = g = new TaskItem { Exe = w.Exe, AppId = w.AppId };
            g.Title = $"{Pins.PinFor(w)?.Title ?? Pins.AppName(w.Exe)} ({members.Count})";
            g.SetMembers(members);
            result.Add(g);
        }
        return result;
    }

    private void Task_Click(object sender, RoutedEventArgs e)
    {
        ThumbnailPreview.Dismiss();
        if (((FrameworkElement)sender).Tag is not TaskItem t) return;
        if (t.IsPin) TaskbarManager.Run(t.PinPath);
        else if (t.Members is { } m)
        {
            // the app in front: on to its next window; otherwise back to the one used last
            int i = m.ToList().FindIndex(x => x.IsActive);
            TaskList.Activate((i >= 0 ? m[(i + 1) % m.Count] : m.MaxBy(x => x.ActivatedAt)!).Hwnd);
        }
        else TaskList.Click(t);
    }

    private void Task_MouseEnter(object sender, MouseEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is TaskItem { IsPin: false } t && !Dragging && !MenuOpen) ThumbnailPreview.HoverStart(this, (FrameworkElement)sender, t);
    }

    private void Task_MouseLeave(object sender, MouseEventArgs e) => ThumbnailPreview.HoverEnd();

    // drag a window button along the bar to reorder (the order is shared by every bar)
    private Point? _taskDownAt;
    private void Task_MouseDown(object sender, MouseButtonEventArgs e) => _taskDownAt = e.GetPosition(this);

    private void Task_MouseMove(object sender, MouseEventArgs e)
    {
        if (_taskDownAt is not { } d || e.LeftButton != MouseButtonState.Pressed) { _taskDownAt = null; return; }
        if ((e.GetPosition(this) - d).Length < 8 || ((FrameworkElement)sender).Tag is not TaskItem t) return;
        _taskDownAt = null;
        ThumbnailPreview.Dismiss();
        Dragging = true;
        var b = (UIElement)sender;
        b.Opacity = 0.35;   // faded while it moves, so it's clear what's being dragged
        try { Platform.UiWatchdog.Drag(() => DragDrop.DoDragDrop(b, new DataObject(typeof(TaskItem), t), DragDropEffects.Move)); }
        finally { Dragging = false; b.Opacity = 1; AppSettings.Current.Save(); }
    }

    private void Tasks_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effects = DragDropEffects.Link; e.Handled = true; return; }   // a program or shortcut to pin
        if (e.Data.GetData(typeof(TaskItem)) is not TaskItem dragged) return;
        dragged = dragged.Members?[0] ?? dragged;   // a group moves as its first window
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        for (int i = 0; i < MyTasks.Count; i++)
        {
            if (Tasks.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement c) continue;
            var p = e.GetPosition(c);
            if (p.X < 0 || p.Y < 0 || p.X >= c.ActualWidth || p.Y >= c.ActualHeight) continue;
            var target = MyTasks[i].Members?[0] ?? MyTasks[i];
            if (target == dragged) return;
            string key = OrderKey(dragged), to = OrderKey(target);
            if (key == to)
            {
                // two windows of one app (not grouped): they swap places within the app's spot
                int from = TaskList.Items.IndexOf(dragged), at = TaskList.Items.IndexOf(target);
                if (from >= 0 && at >= 0) { TaskList.Items.Move(from, at); TaskbarManager.SyncTasksNow(); }
                return;
            }
            // the app (pinned or not) takes the target's spot; the bar's order is saved by app, apps not on this bar keep theirs
            var keys = MyTasks.Select(t => OrderKey(t.Members?[0] ?? t)).Distinct().ToList();
            int slot = keys.IndexOf(to);   // dragged right it lands after the target, left before it
            keys.Remove(key);
            keys.Insert(slot, key);
            keys.AddRange(S.TaskOrder.Where(k => !keys.Contains(k, StringComparer.OrdinalIgnoreCase)));
            S.TaskOrder = keys;
            TaskbarManager.SyncTasksNow();
            return;
        }
    }

    /// <summary>Programs and shortcuts dropped on the window buttons are pinned.</summary>
    private void Tasks_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        e.Handled = true;
        foreach (var f in files.Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))) Pins.Add(f);
    }

    /// <summary>Right-click: the app's jump list (its own tasks, recent items) and the app itself, as on Windows' taskbar;
    /// Shift+right-click: the window's Restore / Minimize / Maximize / Close.</summary>
    private void Task_RightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (((FrameworkElement)sender).Tag is TaskItem t) TaskMenu((FrameworkElement)sender, t, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && !t.IsPin);
    }

    private void TaskMenu(FrameworkElement button, TaskItem t, bool windowMenu)
    {
        var m = new ContextMenu();
        if (windowMenu)
        {
            Add(m, "Restore", () => TaskList.Command(t.Hwnd, 0xF120));
            Add(m, "Minimize", () => TaskList.Command(t.Hwnd, 0xF020));
            Add(m, "Maximize", () => TaskList.Command(t.Hwnd, 0xF030));
            m.Items.Add(new Separator());
            Add(m, "Close window", () => TaskList.Command(t.Hwnd, 0xF060));
            OpenMenu(m, button);
            return;
        }
        ThumbnailPreview.Dismiss();
        var pin = Pins.PinFor(t);
        foreach (var (category, items) in t.IsPin ? JumpList.For(t) : JumpList.For(t.Hwnd))
        {
            if (category.Length > 0) m.Items.Add(new MenuItem { Header = category, IsEnabled = false, FontWeight = FontWeights.SemiBold }.Id("#category"));
            foreach (var j in items)
            {
                if (j.Separator) { m.Items.Add(new Separator()); continue; }
                var mi = Add(m, j.Title, j.Launch).Id("#jump");
                if (j.Icon != null) mi.Icon = new Image { Source = j.Icon, Width = 16, Height = 16 };
            }
            m.Items.Add(new Separator());
        }
        // the app itself (another window of it), pin or unpin, close
        string target = t.IsPin ? t.PinPath : Pins.PathFor(t);
        if (target.Length > 0)
        {
            var app = Add(m, pin?.Title ?? Pins.AppName(t.Exe), () => TaskbarManager.Run(target)).Id("taskbarapp");
            if (t.Icon != null) app.Icon = new Image { Source = t.Icon, Width = 16, Height = 16 };
        }
        if (pin != null) Add(m, "Unpin from taskbar", () => Pins.Remove(pin));
        else if (target.Length > 0) Add(m, "Pin to taskbar", () => Pins.Add(target, Pins.All.Count));
        if (!t.IsPin)
        {
            var same = TaskList.Items.Where(w => string.Equals(w.Exe, t.Exe, StringComparison.OrdinalIgnoreCase)).ToList();
            if (same.Count > 1) Add(m, "Close all windows", () => { foreach (var w in same) TaskList.Command(w.Hwnd, 0xF060); });
            else Add(m, "Close window", () => TaskList.Command(t.Hwnd, 0xF060));
        }
        OpenMenu(m, button);
    }

    // ------------------------------------------------------------------ menus

    private static MenuItem Add(ItemsControl m, string header, Action click, bool? check = null)
    {
        var i = new MenuItem { Header = header, IsCheckable = false };
        if (check != null) i.IsChecked = check.Value;
        i.Click += (_, _) => click();
        m.Items.Add(i);
        return i;
    }

    private FrameworkElement? _menuAt;   // set while a key opens a menu

    /// <summary>Opens a menu with the bar in front, so a click anywhere else closes it (and the bar stays up meanwhile).</summary>
    internal void OpenMenu(ContextMenu m, FrameworkElement at)
    {
        if (!App.TestMode) Native.ForceForeground(_hwnd);
        MenuOpen = true;
        m.Closed += (_, _) => MenuOpen = false;
        // at the pointer along the bar but clear of it, like the ^ pop-up (at the pointer it covered the bar), and kept within
        // the bar's length: WPF only keeps a menu on *a* screen, so near the bar's end it spilled onto the next monitor
        var p = _menuAt is { } k ? k.TranslatePoint(new Point(k.ActualWidth / 2, k.ActualHeight / 2), Root) : Mouse.GetPosition(Root);
        var edge = Edge;
        m.PlacementTarget = Root;
        m.Placement = PlacementMode.Custom;
        m.CustomPopupPlacementCallback = (popup, target, _) =>
        {
            double scale = Root.ActualWidth > 0 ? target.Width / Root.ActualWidth : 1;   // the callback works in device pixels
            double x = Math.Clamp(p.X * scale, 0, Math.Max(0, target.Width - popup.Width));
            double y = Math.Clamp(p.Y * scale, 0, Math.Max(0, target.Height - popup.Height));
            var at = edge switch
            {
                TaskbarEdge.Top => new Point(x, target.Height + 8 * scale),
                TaskbarEdge.Left => new Point(target.Width + 8 * scale, y),
                TaskbarEdge.Right => new Point(-popup.Width - 8 * scale, y),
                _ => new Point(x, -popup.Height - 8 * scale),
            };
            return new[] { new System.Windows.Controls.Primitives.CustomPopupPlacement(at, System.Windows.Controls.Primitives.PopupPrimaryAxis.None) };
        };
        m.IsOpen = true;
    }

    /// <summary>Right-click on the bar: the quick settings (the full ones are in Taskbar settings).</summary>
    private void ShowBarMenu()
    {
        var s = S;
        var m = new ContextMenu();
        Add(m, "Auto-hide the taskbar", () => Change(() => s.AutoHide = !s.AutoHide), s.AutoHide);
        Add(m, "Lock the taskbar", () => Change(() => s.Locked = !s.Locked), s.Locked);
        Add(m, "Match taskbar sizes across monitors", () => Change(() => { s.MatchSizes = !s.MatchSizes; if (s.MatchSizes) TaskbarManager.MatchSizesTo(Mon); }), s.MatchSizes);
        var pos = new MenuItem { Header = "Position on this monitor" };
        foreach (var edge in Enum.GetValues<TaskbarEdge>()) Add(pos, edge.ToString(), () => Change(() => Mon.Edge = edge), Mon.Edge == edge);
        m.Items.Add(pos);
        var buttons = new MenuItem { Header = "Window buttons" };
        Add(buttons, "Icon and title", () => Change(() => s.ButtonStyle = TaskButtonStyle.IconAndTitle), s.ButtonStyle == TaskButtonStyle.IconAndTitle);
        Add(buttons, "Icons only", () => Change(() => s.ButtonStyle = TaskButtonStyle.IconOnly), s.ButtonStyle == TaskButtonStyle.IconOnly);
        buttons.Items.Add(new Separator());
        Add(buttons, "Group windows of the same app", () => Change(() => s.GroupWindows = !s.GroupWindows), s.GroupWindows);
        buttons.Items.Add(new Separator());
        Add(buttons, "Only this monitor's windows", () => Change(() => s.WindowsShown = TaskbarWindowsShown.ThisMonitor), s.WindowsShown == TaskbarWindowsShown.ThisMonitor);
        Add(buttons, "All windows on every taskbar", () => Change(() => s.WindowsShown = TaskbarWindowsShown.AllMonitors), s.WindowsShown == TaskbarWindowsShown.AllMonitors);
        m.Items.Add(buttons);
        Add(m, "Show seconds", () => Change(() => s.ShowSeconds = !s.ShowSeconds), s.ShowSeconds);
        Add(m, "Show date", () => Change(() => s.ShowDate = !s.ShowDate), s.ShowDate);
        m.Items.Add(new Separator());
        Add(m, "Task Manager", () => TaskbarManager.Run("taskmgr.exe"));
        Add(m, "Show the desktop", TaskbarManager.ShowDesktop);
        m.Items.Add(new Separator());
        Add(m, "Taskbar settings...", TaskbarSettingsWindow.Open);
        Add(m, "Go back to Windows' taskbar", () => Change(() => s.Enabled = false));
        OpenMenu(m, Root);
    }

    private static void Change(Action set)
    {
        set();
        AppSettings.Current.Save();
        TaskbarManager.Apply();
    }
}
