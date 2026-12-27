using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FileHub.Core.Settings;
using Screen = System.Windows.Forms.Screen;
using FileHub.UI.Common;

namespace FileHub.UI.Taskbar;

/// <summary>The taskbar settings in a window of their own: opened from the bar, the tray icon and --taskbar-settings
/// (inside FileHub's Hub they are a page: TaskbarSettingsPanel).</summary>
public sealed class TaskbarSettingsWindow : Window
{
    public static TaskbarSettingsWindow? Current { get; private set; }

    public static void Open()
    {
        if (Current != null) { Current.Activate(); return; }
        Current = new TaskbarSettingsWindow();
        App.Present(Current);
    }

    private TaskbarSettingsWindow()
    {
        Title = "Taskbar settings"; Width = 820; Height = 620; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ScreenFit.Attach(this);
        SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        SetResourceReference(FontFamilyProperty, "UIFont");
        FontSize = 13;
        Content = new TaskbarSettingsPanel();
        Closed += (_, _) => Current = null;
    }
}

/// <summary>The full taskbar settings, in sections down the left. Every change applies at once (and is saved).
/// The bar's right-click menu has the everyday ones.</summary>
public sealed class TaskbarSettingsPanel : DockPanel
{
    /// <summary>The panels on screen (the window's, the Hub page's), for redraws after changes made elsewhere.</summary>
    public static readonly HashSet<TaskbarSettingsPanel> Live = new();
    private static TaskbarSettings S => AppSettings.Current.Taskbar;
    private readonly ListBox _nav = new() { Width = 180, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Margin = new Thickness(8) };
    private readonly ContentControl _page = new();
    private readonly Dictionary<string, Func<UIElement>> _sections = new();
    private StackPanel? _trayList;
    private bool _filling;

    public TaskbarSettingsPanel()
    {
        Loaded += (_, _) => Live.Add(this);
        Unloaded += (_, _) => Live.Remove(this);
        _sections["General"] = General;
        _sections["Window buttons"] = Buttons;
        _sections["Tray"] = Tray;
        _sections["Clock and date"] = Clock;
        _sections["Calendar"] = Calendar;
        _sections["Monitors"] = Monitors;
        foreach (var k in _sections.Keys) _nav.Items.Add(new ListBoxItem { Content = k, Padding = new Thickness(10, 7, 10, 7) });
        _nav.SelectionChanged += (_, _) => Refresh();
        DockPanel.SetDock(_nav, Dock.Left);
        Children.Add(_nav);
        Children.Add(new ScrollViewer { Content = _page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _nav.SelectedIndex = 0;
    }

    /// <summary>Redraws the section shown (after a change made elsewhere, such as the bar's menu).</summary>
    public void Refresh()
    {
        if (_nav.SelectedItem is not ListBoxItem { Content: string name }) return;
        _filling = true;
        _trayList = null;
        var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 20), MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
        panel.Children.Add(new TextBlock { Text = name, FontSize = 24, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 16) });
        panel.Children.Add(_sections[name]());
        _page.Content = panel;
        _filling = false;
    }

    /// <summary>Every section, built fresh (the Hub's settings search reads their words).</summary>
    public IEnumerable<(string Section, UIElement Content)> AllSections() => _sections.Select(k => (k.Key, k.Value())).ToList();

    public void ShowSection(string name)
    {
        foreach (ListBoxItem it in _nav.Items) if (it.Content as string == name) { _nav.SelectedItem = it; break; }
    }

    public void RefreshTrayList() { if (_trayList != null) FillTrayList(_trayList); }

    // ------------------------------------------------------------------ sections

    private UIElement General()
    {
        var p = Card();
        p.Children.Add(Check("Use FileHub's taskbar instead of Windows' (Windows' is hidden while this is on)", S.Enabled, v => S.Enabled = v));
        p.Children.Add(Check("Auto-hide the taskbar (shows when the pointer reaches the screen edge)", S.AutoHide, v => S.AutoHide = v));
        p.Children.Add(Check("Lock the taskbar (unlocked: drag it to another edge, or drag its inner edge to resize)", S.Locked, v => S.Locked = v));
        p.Children.Add(Check("Show the desktop button at the far end", S.ShowDesktopButton, v => S.ShowDesktopButton = v));
        p.Children.Add(Check("Match taskbar sizes across monitors (resizing one resizes them all)", S.MatchSizes, v => S.MatchSizes = v));
        p.Children.Add(Note("Right-click the taskbar for the everyday settings. Edge and size are set for each monitor under Monitors; everything else applies to all of them."));
        return p;
    }

    private UIElement Buttons()
    {
        var p = Card();
        p.Children.Add(Combo("Button style", new[] { "Icon and title", "Icons only" }, (int)S.ButtonStyle, i => S.ButtonStyle = (TaskButtonStyle)i));
        p.Children.Add(Number("Widest button (pixels)", S.ButtonMaxWidth, 60, 600, v => S.ButtonMaxWidth = v));
        p.Children.Add(Combo("Windows shown on each taskbar", new[] { "Only the windows on that monitor", "All windows, on every taskbar" }, (int)S.WindowsShown, i => S.WindowsShown = (TaskbarWindowsShown)i));
        p.Children.Add(Check("Group windows of the same app on one button (hover shows each window, clicking again goes to the next)", S.GroupWindows, v => S.GroupWindows = v));
        p.Children.Add(Note("Click a button to bring its window to the front, click the active one to minimize it. Right-click for the app's jump list, pin or unpin and close; Shift+right-click for Restore, Minimize, Maximize and Close."));
        return p;
    }

    private UIElement Tray()
    {
        var p = Card();
        p.Children.Add(Check("Show the volume icon (scroll over it to change the volume, middle-click to mute)", S.ShowVolume, v => S.ShowVolume = v));
        p.Children.Add(Check("Show the network icon", S.ShowNetwork, v => S.ShowNetwork = v));
        p.Children.Add(Check("Show the battery icon (when the PC has one)", S.ShowBattery, v => S.ShowBattery = v));
        p.Children.Add(Check("Tray and system icons on every monitor's taskbar (off: the main monitor only, like Windows)", S.TrayOnAllMonitors, v => S.TrayOnAllMonitors = v));
        p.Children.Add(Note("Clicking the volume, network or battery icon opens Windows' Quick Settings."));
        p.Children.Add(new TextBlock { Text = "Icons", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 6) });
        p.Children.Add(Note("Which icons sit on the taskbar and which go under ^. \"Windows' choice\" follows Windows' own switches (Settings > Personalization > Taskbar > Other system tray icons)."));
        _trayList = new StackPanel();
        FillTrayList(_trayList);
        p.Children.Add(_trayList);
        return p;
    }

    private void FillTrayList(StackPanel list)
    {
        list.Children.Clear();
        var items = TaskbarManager.TrayItems().GroupBy(i => Path.GetFileName(i.Exe), StringComparer.OrdinalIgnoreCase).Where(g => g.Key.Length > 0).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
        if (!TaskbarManager.Running) { list.Children.Add(Note("Turn on FileHub's taskbar to see its icons here.")); return; }
        foreach (var g in items)
        {
            var first = g.First();
            string exe = g.Key;
            int sel = S.TrayIcons.TryGetValue(exe, out bool show) ? (show ? 1 : 2) : 0;
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var combo = new ComboBox { Width = 230, ItemsSource = new[] { $"Windows' choice ({(first.Promoted ? "on the taskbar" : "under ^")})", "Always on the taskbar", "Always under ^" }, SelectedIndex = sel };
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedIndex == 0) S.TrayIcons.Remove(exe); else S.TrayIcons[exe] = combo.SelectedIndex == 1;
                Save();
            };
            DockPanel.SetDock(combo, Dock.Right);
            row.Children.Add(combo);
            row.Children.Add(new Image { Source = first.Image, Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0) });
            string tip = first.Tip.Split('\n')[0];
            row.Children.Add(new TextBlock { Text = tip.Length > 0 ? $"{tip}  ({exe})" : exe, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            list.Children.Add(row);
        }
    }

    private UIElement Clock()
    {
        var p = Card();
        p.Children.Add(Check("Show seconds", S.ShowSeconds, v => S.ShowSeconds = v));
        p.Children.Add(Check("Show the date under the time", S.ShowDate, v => S.ShowDate = v));
        p.Children.Add(Check("Show the day of the week before the date", S.ShowDayOfWeek, v => S.ShowDayOfWeek = v));
        p.Children.Add(Text("Time format (empty = Windows' short time)", S.TimeFormat, v => S.TimeFormat = v));
        p.Children.Add(Text("Date format (empty = Windows' short date)", S.DateFormat, v => S.DateFormat = v));
        var now = DateTime.Now;
        p.Children.Add(Note($"Formats use .NET's letters: HH:mm (24-hour), h:mm tt (12-hour), ss seconds, ddd/dddd day name, d MMM yyyy. Example: \"ddd d MMM\" shows {now:ddd d MMM}. Windows' own formats: {CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern} and {CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern} (change them in Windows' Region settings)."));
        return p;
    }

    private UIElement Calendar()
    {
        var p = Card();
        var days = new List<string> { "Windows' choice" };
        days.AddRange(CultureInfo.CurrentCulture.DateTimeFormat.DayNames);
        p.Children.Add(Combo("First day of the week", days.ToArray(), S.FirstDayOfWeek + 1, i => S.FirstDayOfWeek = i - 1));
        p.Children.Add(Check("Show week numbers", S.WeekNumbers, v => S.WeekNumbers = v));
        p.Children.Add(Note("Click the clock to open the calendar. Scroll or use the arrows to change month; click the date or the month name to come back to today."));
        return p;
    }

    private UIElement Monitors()
    {
        var all = new StackPanel();
        int n = 1;
        foreach (var sc in Screen.AllScreens.OrderBy(s => s.Bounds.Left))
        {
            var m = S.For(sc.DeviceName);
            var p = Card();
            p.Children.Add(new TextBlock { Text = $"Display {n++}{(sc.Primary ? " (main)" : "")}: {sc.Bounds.Width} x {sc.Bounds.Height} at {sc.Bounds.Left},{sc.Bounds.Top}", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
            p.Children.Add(Check("Show a taskbar on this monitor", m.Show, v => m.Show = v));
            p.Children.Add(Combo("Edge", Enum.GetNames<TaskbarEdge>(), (int)m.Edge, i => m.Edge = (TaskbarEdge)i));
            p.Children.Add(Number($"Size (height at the bottom or top; an icons-only side bar is {TaskbarWindow.SideExtra} wider, for two columns of tray icons)", m.Height, TaskbarWindow.MinBarHeight, 200, v => { m.Height = v; if (S.MatchSizes) TaskbarManager.MatchSizesTo(m); }));
            p.Children.Add(Number("Width at the left or right, for buttons with titles (pixels)", m.Width, TaskbarWindow.MinBarWidth, 600, v => { m.Width = v; if (S.MatchSizes) TaskbarManager.MatchSizesTo(m); }));
            all.Children.Add(p);
        }
        return all;
    }

    // ------------------------------------------------------------------ controls

    private static StackPanel Card()
    {
        var p = new StackPanel();
        return p;
    }

    private void Save()
    {
        if (_filling) return;
        AppSettings.Current.Save();
        TaskbarManager.Apply();
    }

    private CheckBox Check(string label, bool value, Action<bool> set)
    {
        var c = new CheckBox { Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, IsChecked = value, Margin = new Thickness(0, 4, 0, 4) };
        c.Click += (_, _) => { set(c.IsChecked == true); Save(); };
        return c;
    }

    private UIElement Combo(string label, string[] options, int selected, Action<int> set)
    {
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        var c = new ComboBox { ItemsSource = options, SelectedIndex = selected, MinWidth = 230 };
        c.SelectionChanged += (_, _) => { if (c.SelectedIndex >= 0) { set(c.SelectedIndex); Save(); } };
        DockPanel.SetDock(c, Dock.Right);
        row.Children.Add(c);
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    private UIElement Number(string label, int value, int min, int max, Action<int> set)
    {
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        var t = new TextBox { Text = value.ToString(), Width = 80, ToolTip = $"{min} to {max}" };
        void Commit() { if (int.TryParse(t.Text, out int v)) { v = Math.Clamp(v, min, max); t.Text = v.ToString(); set(v); Save(); } }
        t.LostFocus += (_, _) => Commit();
        t.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Commit(); };
        DockPanel.SetDock(t, Dock.Right);
        row.Children.Add(t);
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    private UIElement Text(string label, string value, Action<string> set)
    {
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        var t = new TextBox { Text = value, Width = 200 };
        void Commit() { set(t.Text.Trim()); Save(); }
        t.LostFocus += (_, _) => Commit();
        t.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Commit(); };
        DockPanel.SetDock(t, Dock.Right);
        row.Children.Add(t);
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    private static TextBlock Note(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 6, 0, 6) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        return t;
    }
}
