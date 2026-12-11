using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.Platform;

namespace FileHub.UI.Start;

/// <summary>
/// The Classic style: Springboard's Windows 7 style menu (pinned and recent programs, All Programs tree with Store apps,
/// places, shut down, themes), opened beside the taskbar's Start button. Its search adds FileHub's index (files and
/// folders), the calculator and the web row to the program matches.
/// </summary>
public partial class ClassicStartMenu : Window
{
    private ProgramFolder _programs = new() { Name = "All Programs" };
    private DateTime _scannedAt = DateTime.MinValue;
    private bool _scanning, _ignoreDeactivate;
    private StartTheme? _theme;
    private CancellationTokenSource? _cts;
    private readonly DispatcherTimer _fileTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    private Native.WinEventProc? _fgProc;   // kept alive while hooked
    private IntPtr _fgHook;

    private const string CalcPrefix = "::calc:", WebPrefix = "::web:", HubPrefix = "::hub:";

    public ClassicStartMenu()
    {
        InitializeComponent();
        UserName.Text = Environment.UserName;
        BuildPlaces();
        ApplyTheme(StartTheme.Find(AppSettings.Current.StartMenu.ClassicTheme));
        _fileTimer.Tick += (_, _) => { _fileTimer.Stop(); SearchFiles(); };
        // Esc and typing work wherever focus is (a right-click moves it to a list): Esc clears the search first, then closes
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (SearchBox.Text.Length > 0) { SearchBox.Text = ""; SearchBox.Focus(); } else HideMenu();
            e.Handled = true;
        };
        PreviewTextInput += (_, e) =>
        {
            if (SearchBox.IsKeyboardFocused || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
            SearchBox.Focus();
            SearchBox.AppendText(e.Text);
            SearchBox.CaretIndex = SearchBox.Text.Length;
            e.Handled = true;
        };
        AllTree.PreviewMouseRightButtonDown += (_, e) => { if (Ancestor<TreeViewItem>(e.OriginalSource) is { } item) item.IsSelected = true; };
        Deactivated += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!_ignoreDeactivate && IsVisible && Native.GetForegroundWindow() != new WindowInteropHelper(this).Handle) HideMenu();
        });
        SourceInitialized += (_, _) => SetBlur(new WindowInteropHelper(this).Handle, _theme?.Blur == true);
    }

    // ------------------------------------------------------------------ showing

    public void Toggle() { if (IsVisible) HideMenu(); else ShowMenu(); }

    public void ShowMenu()
    {
        ShowView(View.Pinned);
        SearchBox.Text = "";
        PowerPanel.Visibility = AppSettings.Current.StartMenu.ShowPowerButtons ? Visibility.Visible : Visibility.Collapsed;
        RefreshPinned();
        if (DateTime.Now - _scannedAt > TimeSpan.FromSeconds(30)) Rescan();
        if (App.TestMode)
        {
            // off-screen, unfocused, not topmost (like the other styles in test mode)
            ShowActivated = false; Topmost = false;
            App.MakeNoActivate(this);
            Show();
            Left = -20000; Top = 0;
            return;
        }
        Position();
        Show();
        Position();   // again now the window exists and has its DPI
        if (!Native.ForceForeground(new WindowInteropHelper(this).Handle)) Log.Warn("Classic start menu could not take the foreground");
        Activate();
        SearchBox.Focus();
        // click-away: watch which window Windows puts in front (WPF's Deactivated isn't reliable after a forced foreground)
        _fgProc ??= (_, _, hwnd, _, _, _, _) => { if (!_ignoreDeactivate && IsVisible && hwnd != new WindowInteropHelper(this).Handle) HideMenu(); };
        if (_fgHook == IntPtr.Zero) _fgHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _fgProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
    }

    public void HideMenu()
    {
        _cts?.Cancel();
        _fileTimer.Stop();
        if (_fgHook != IntPtr.Zero) { Native.UnhookWinEvent(_fgHook); _fgHook = IntPtr.Zero; }
        Hide();
        Native.SetWindowLongPtr(new WindowInteropHelper(this).Handle, Native.GWLP_HWNDPARENT, IntPtr.Zero);   // don't stay tied to Explorer while hidden
    }

    /// <summary>Opens on the monitor under the mouse, beside whichever edge its taskbar is on, lined up with Start.</summary>
    private void Position()
    {
        var (scr, scale, tray) = Native.StartMenuTarget();
        var screen = scr.Bounds;
        IntPtr hwnd = new WindowInteropHelper(this).EnsureHandle();
        double w = Width * scale, h = Height * scale, x, y;
        if (tray == IntPtr.Zero || !Native.GetWindowRect(tray, out var taskbar) || taskbar.Right <= taskbar.Left)
        {
            var wa = scr.WorkingArea;
            Native.MoveWindowTo(hwnd, wa.Left, wa.Bottom - h);
            return;
        }
        // where the taskbar is when shown: an auto-hidden one sits mostly off-screen, and the menu keeps it up
        bool vertical = taskbar.Bottom - taskbar.Top > taskbar.Right - taskbar.Left;
        int thick = Math.Min(taskbar.Right - taskbar.Left, taskbar.Bottom - taskbar.Top);
        int cx = (taskbar.Left + taskbar.Right) / 2, cy = (taskbar.Top + taskbar.Bottom) / 2;
        if (vertical) { if (cx - screen.Left < screen.Right - cx) { taskbar.Left = screen.Left; taskbar.Right = screen.Left + thick; } else { taskbar.Right = screen.Right; taskbar.Left = screen.Right - thick; } }
        else { if (cy - screen.Top < screen.Bottom - cy) { taskbar.Top = screen.Top; taskbar.Bottom = screen.Top + thick; } else { taskbar.Bottom = screen.Bottom; taskbar.Top = screen.Bottom - thick; } }
        // the Start button hook only knows the main taskbar's Start; elsewhere Start is the taskbar's first square
        var start = tray == Native.FindWindowW("Shell_TrayWnd", null) && App.StartButton?.Current.Start is { } st && st.Right > st.Left ? st : taskbar;
        if (vertical)
        {
            x = taskbar.Left - screen.Left < screen.Right - taskbar.Right ? taskbar.Right : taskbar.Left - w;
            y = start.Top;
        }
        else
        {
            x = start.Left;
            y = taskbar.Top - screen.Top < screen.Bottom - taskbar.Bottom ? taskbar.Bottom : taskbar.Top - h;
        }
        x = Math.Clamp(x, screen.Left, Math.Max(screen.Left, screen.Right - w));
        y = Math.Clamp(y, screen.Top, Math.Max(screen.Top, screen.Bottom - h));
        Native.MoveWindowTo(hwnd, x, y);
        // an auto-hide taskbar stays up while the window in front is one it owns (as Windows' own Start menu was)
        Native.SetWindowLongPtr(hwnd, Native.GWLP_HWNDPARENT, Native.TaskbarAutoHides() ? tray : IntPtr.Zero);
    }

    public void Rescan()
    {
        if (_scanning) return;
        _scanning = true;
        var t = new Thread(() =>
        {
            ProgramFolder result;
            try { result = Programs.Scan(); }
            catch (Exception e) { Log.Warn("Program scan: " + e.Message); result = _programs; }
            Dispatcher.BeginInvoke(() =>
            {
                _programs = result; _scannedAt = DateTime.Now; _scanning = false;
                AllTree.ItemsSource = _programs.Children.ToList();
                RefreshPinned();
                if (SearchBox.Text.Length > 0) SearchBox_TextChanged(SearchBox, null!);
            });
        }) { IsBackground = true, Name = "Program scan" };
        t.SetApartmentState(ApartmentState.STA);   // the shell's Apps folder is an STA COM object
        t.Start();
    }

    // ------------------------------------------------------------------ theme

    public void ApplyTheme(StartTheme t)
    {
        _theme = t;
        var bg = StartTheme.Brush(t.Background) ?? Brushes.Black;
        var panel = StartTheme.Brush(t.Panel) ?? Brushes.DimGray;
        var fg = StartTheme.Brush(t.Foreground) ?? Brushes.White;
        Resources["Bg"] = bg;
        Resources["Panel"] = panel;
        Resources["Fg"] = fg;
        // text on the program list follows the list's own brightness, so a light list on a dark menu stays readable
        Resources["PanelFg"] = Luma(panel.Color) > 0.6 ? Brushes.Black : (Luma(fg.Color) > 0.5 ? fg : Brushes.White);
        Resources["Accent"] = StartTheme.Brush(t.Accent) ?? Brushes.DodgerBlue;
        Resources["Hover"] = StartTheme.Brush(t.Hover) ?? new SolidColorBrush(Color.FromArgb(0x40, 0x80, 0x80, 0x80));
        Frame.CornerRadius = new CornerRadius(Math.Clamp(t.CornerRadius, 0, 24));
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero) SetBlur(hwnd, t.Blur);
    }

    private static double Luma(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255 * (c.A / 255.0) + (1 - c.A / 255.0) * 0.1;

    // blur behind the window (undocumented, but stable since Windows 10)
    [StructLayout(LayoutKind.Sequential)] private struct ACCENT { public int state, flags, color, anim; }
    [StructLayout(LayoutKind.Sequential)] private struct WCAD { public int attr; public IntPtr data; public int size; }
    [DllImport("user32.dll")] private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WCAD data);
    private static void SetBlur(IntPtr hwnd, bool on)
    {
        var accent = new ACCENT { state = on ? 3 : 0 };
        int size = Marshal.SizeOf(accent);
        IntPtr p = Marshal.AllocHGlobal(size);
        try { Marshal.StructureToPtr(accent, p, false); var d = new WCAD { attr = 19, data = p, size = size }; SetWindowCompositionAttribute(hwnd, ref d); }
        finally { Marshal.FreeHGlobal(p); }
    }

    // ------------------------------------------------------------------ views

    private enum View { Pinned, All, Results }

    private void ShowView(View v)
    {
        PinnedList.Visibility = v == View.Pinned ? Visibility.Visible : Visibility.Collapsed;
        PinnedHint.Visibility = v == View.Pinned && PinnedList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AllTree.Visibility = v == View.All ? Visibility.Visible : Visibility.Collapsed;
        ResultList.Visibility = v == View.Results ? Visibility.Visible : Visibility.Collapsed;
        AllButton.Visibility = v == View.Results ? Visibility.Collapsed : Visibility.Visible;
        AllButtonText.Text = v == View.All ? "‹  Back" : "All Programs  ›";
    }

    private View Current => AllTree.Visibility == Visibility.Visible ? View.All : ResultList.Visibility == Visibility.Visible ? View.Results : View.Pinned;

    /// <summary>Pinned (FileHub's pinned list, shared with the other styles), then recently opened apps.</summary>
    private void RefreshPinned()
    {
        var s = AppSettings.Current.StartMenu;
        var all = Programs.All(_programs).ToList();
        AppEntry Entry(string path, string label) =>
            all.FirstOrDefault(a => a.Target.Equals(path, StringComparison.OrdinalIgnoreCase))
            ?? new AppEntry { Name = label.Length > 0 ? label : Path.GetFileNameWithoutExtension(path), Target = path, IconSource = IconSourceFor(path) };
        // every pin shows (like the other styles); recent apps only while they still exist
        var list = s.Pinned.Select(p => Entry(p.Path, p.Label)).ToList();
        foreach (var r in s.RecentApps)
            if (list.Count < 14 && !list.Any(a => a.Target.Equals(r.Path, StringComparison.OrdinalIgnoreCase)) && (File.Exists(r.Path) || AppEntry.IsStoreId(r.Path))) list.Add(Entry(r.Path, r.Label));
        PinnedList.ItemsSource = list;
        if (Current == View.Pinned) ShowView(View.Pinned);
    }

    /// <summary>An icon for a pin that isn't a full path: FileHub's own places get FileHub's icon, "notepad.exe" is looked up
    /// in System32 and on PATH; ms-settings: and the like get none.</summary>
    private static string? IconSourceFor(string path)
    {
        if (path.StartsWith("::")) return Environment.ProcessPath;
        if (Path.IsPathRooted(path) || AppEntry.IsStoreId(path) || path.Contains(':')) return null;
        string name = Environment.ExpandEnvironmentVariables(path);
        var dirs = new[] { Environment.SystemDirectory, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps") }
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries));
        foreach (var d in dirs)
        {
            try { string full = Path.Combine(d.Trim(), name); if (File.Exists(full)) return full; } catch { }
        }
        return null;
    }

    private void AllButton_Click(object sender, RoutedEventArgs e) => ShowView(Current == View.All ? View.Pinned : View.All);

    // ------------------------------------------------------------------ search: programs at once, then files from the index

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        string text = SearchBox.Text.Trim();
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _cts?.Cancel();
        _fileTimer.Stop();
        if (text.Length == 0) { ShowView(View.Pinned); return; }
        var rows = new List<AppEntry>();
        if (Calc.TryEval(text, out double sum))
            rows.Add(new AppEntry { Name = "= " + Calc.Format(sum), Target = CalcPrefix + Calc.Format(sum), Detail = "Calculator · Enter copies the result" });
        rows.AddRange(Programs.Search(_programs, text, 8));
        ResultList.ItemsSource = rows.Concat(Tail(text)).ToList();
        ResultList.SelectedIndex = ResultList.Items.Count > 0 ? 0 : -1;
        ShowView(View.Results);
        _fileTimer.Start();
    }

    /// <summary>The rows that always end the results: everything in File Hub, and the web.</summary>
    private static IEnumerable<AppEntry> Tail(string text)
    {
        yield return new AppEntry { Name = "Search everything in File Hub", Target = HubPrefix + text, Detail = text };
        if (AppSettings.Current.StartMenu.WebSearchUrl.Contains("%s"))
            yield return new AppEntry { Name = $"Search the web for “{text}”", Target = WebPrefix + text, Detail = "Opens in your browser" };
    }

    private void SearchFiles()
    {
        string text = SearchBox.Text.Trim();
        if (text.Length == 0) return;
        var cts = new CancellationTokenSource();
        _cts = cts;
        var s = AppSettings.Current.StartMenu;
        int take = Math.Clamp(s.MaxSearchResults, 3, 30);
        Task.Run(() =>
        {
            try
            {
                var options = new SearchOptions { MaxResults = 20000, Sort = SortKey.None, IncludeContent = s.SearchContent };
                var result = App.Search.Search(text, options, cts.Token);
                var ids = result.Ranked ? result.Ids.Take(take * 2) : SearchEngine.RankForQuickSearch(result, text, take * 2);
                var files = new List<AppEntry>();
                foreach (int id in ids)
                {
                    string path = result.Index.PathOf(id);
                    // programs already listed above (their shortcuts are in the index too)
                    if (Path.GetExtension(path).ToLowerInvariant() is ".lnk" or ".url" or ".appref-ms" && path.Contains(@"\Start Menu\", StringComparison.OrdinalIgnoreCase)) continue;
                    files.Add(new AppEntry { Name = Path.GetFileName(path), Target = path, Detail = Path.GetDirectoryName(path) });
                    if (files.Count == take) break;
                }
                Dispatcher.BeginInvoke(() =>
                {
                    if (cts.IsCancellationRequested || SearchBox.Text.Trim() != text || ResultList.ItemsSource is not List<AppEntry> rows) return;
                    int keep = ResultList.SelectedIndex;
                    var head = rows.Where(r => !r.Target.StartsWith(HubPrefix) && !r.Target.StartsWith(WebPrefix));
                    ResultList.ItemsSource = head.Concat(files).Concat(Tail(text)).ToList();
                    ResultList.SelectedIndex = Math.Max(0, keep);
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Warn("Classic start search failed: " + ex.Message); }
        }, cts.Token);
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Current == View.Results) { Launch((ResultList.SelectedItem ?? (ResultList.Items.Count > 0 ? ResultList.Items[0] : null)) as AppEntry); e.Handled = true; }
        else if (e.Key == Key.Enter && Current == View.Pinned && PinnedList.SelectedItem is AppEntry p) { Launch(p); e.Handled = true; }
        else if (e.Key is Key.Down or Key.Up)
        {
            var list = Current == View.Results ? ResultList : Current == View.Pinned ? PinnedList : null;
            if (list == null || list.Items.Count == 0) return;
            list.SelectedIndex = Math.Clamp(list.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, list.Items.Count - 1);
            list.ScrollIntoView(list.SelectedItem);
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------ launching

    private void Launch(AppEntry? app, bool admin = false)
    {
        if (app == null) return;
        HideMenu();
        string t = app.Target;
        if (t.StartsWith(CalcPrefix)) { FileOperations.CopyText(t[CalcPrefix.Length..]); return; }
        if (t.StartsWith(WebPrefix)) { StartMenuWindow.Launch(AppSettings.Current.StartMenu.WebSearchUrl.Replace("%s", Uri.EscapeDataString(t[WebPrefix.Length..])), ""); return; }
        if (t.StartsWith(HubPrefix)) { App.ShowHub(t[HubPrefix.Length..]); return; }
        if (t.StartsWith("::")) { StartMenuWindow.Launch(t, ""); return; }   // ::Hub, ::Explorer pins
        if (Directory.Exists(t)) { App.ShowExplorer(t); return; }
        if (app.IsStoreApp || Path.GetExtension(t).ToLowerInvariant() is ".exe" or ".lnk" or ".url" or ".appref-ms") StartMenuWindow.RememberApp(t, app.Name);
        if (app.Detail != null && !app.IsStoreApp && !admin) { ShellUtil.Open(t); return; }   // a file from the index: FileHub's open-with rules
        app.Launch(admin);
    }

    private void List_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && Ancestor<ListBoxItem>(e.OriginalSource)?.DataContext is AppEntry a) Launch(a);
    }

    private void List_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Launch(((ListBox)sender).SelectedItem as AppEntry);
    }

    private void Tree_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        var item = Ancestor<TreeViewItem>(e.OriginalSource);
        if (item?.DataContext is AppEntry a) Launch(a);
        else if (item != null && e.OriginalSource is not System.Windows.Controls.Primitives.ToggleButton) item.IsExpanded = !item.IsExpanded;
    }

    private void Tree_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && AllTree.SelectedItem is AppEntry a) Launch(a);
    }

    private static T? Ancestor<T>(object source) where T : DependencyObject
    {
        var d = source as DependencyObject;
        while (d != null && d is not T) d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    // ------------------------------------------------------------------ right-click menu

    private AppEntry? _menuTarget;

    private void AppMenu_Opened(object sender, RoutedEventArgs e)
    {
        var menu = (ContextMenu)sender;
        _menuTarget = menu.PlacementTarget switch { ListBox l => l.SelectedItem as AppEntry, TreeView t => t.SelectedItem as AppEntry, _ => null };
        if (_menuTarget == null || _menuTarget.Target.StartsWith("::")) { menu.IsOpen = false; return; }
        _ignoreDeactivate = true;
        ((MenuItem)menu.Items[0]).Header = App.IsPinnedToStart(_menuTarget.Target) ? "Unpin from Start" : "Pin to Start";
        ((MenuItem)menu.Items[1]).IsEnabled = !_menuTarget.IsStoreApp;
        ((MenuItem)menu.Items[2]).IsEnabled = !_menuTarget.IsStoreApp;
    }

    private void AppMenu_Closed(object sender, RoutedEventArgs e) { _ignoreDeactivate = false; if (IsVisible && !App.TestMode) Activate(); }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (_menuTarget == null) return;
        if (App.IsPinnedToStart(_menuTarget.Target)) App.UnpinFromStart(_menuTarget.Target); else App.PinToStart(_menuTarget.Target, _menuTarget.Name);
        RefreshPinned();
    }

    private void RunAdmin_Click(object sender, RoutedEventArgs e) => Launch(_menuTarget, admin: true);

    private void OpenLocation_Click(object sender, RoutedEventArgs e)
    {
        if (_menuTarget == null || _menuTarget.IsStoreApp) return;
        HideMenu();
        App.ShowExplorer(Path.GetDirectoryName(_menuTarget.Target), selectPath: _menuTarget.Target);
    }

    // ------------------------------------------------------------------ places and power

    private void BuildPlaces()
    {
        (string name, string target)[] places =
        {
            ("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            ("Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
            ("Music", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)),
            ("Downloads", KnownFolders.Downloads ?? ""),
            ("", ""),
            ("This PC", "::ThisPC"),
            ("File Hub", "::Hub"),
            ("Control Panel", "shell:ControlPanelFolder"),
            ("Settings", "ms-settings:"),
            ("Run...", "shell:::{2559a1f3-21d7-11d4-bdaf-00c04f60b9f0}"),
        };
        foreach (var (name, target) in places)
        {
            if (name == "") { Places.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80)), Margin = new Thickness(10, 6, 10, 6) }); continue; }
            if (target.Length == 0) continue;
            var b = new Button { Content = name, Style = (Style)Resources["Flat"] };
            b.Click += (_, _) => { HideMenu(); Open(target); };
            Places.Children.Add(b);
        }
    }

    /// <summary>Folders and FileHub's own places open in FileHub; shell: places in Windows.</summary>
    private static void Open(string target)
    {
        try
        {
            if (target.StartsWith("::") || Directory.Exists(target)) StartMenuWindow.Launch(target, "");
            else if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) Process.Start("explorer.exe", target);
            else Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception e) { Log.Warn($"Open {target}: {e.Message}"); }
    }

    private static void Shutdown(string args) => Process.Start(new ProcessStartInfo("shutdown.exe", args) { CreateNoWindow = true, UseShellExecute = false });

    private void PowerMore_Click(object sender, RoutedEventArgs e)
    {
        var menu = PowerMore.ContextMenu!;
        _ignoreDeactivate = true;
        menu.PlacementTarget = PowerMore;
        menu.IsOpen = true;
    }

    private void ShutDown_Click(object sender, RoutedEventArgs e) { HideMenu(); Shutdown("/s /hybrid /t 0"); }
    private void Restart_Click(object sender, RoutedEventArgs e) { HideMenu(); Shutdown("/r /t 0"); }
    private void SignOut_Click(object sender, RoutedEventArgs e) { HideMenu(); Shutdown("/l"); }
    private void Sleep_Click(object sender, RoutedEventArgs e) { HideMenu(); Native.SetSuspendState(false, false, false); }
    private void Lock_Click(object sender, RoutedEventArgs e) { HideMenu(); Native.LockWorkStation(); }
    private void Settings_Click(object sender, RoutedEventArgs e) { HideMenu(); App.ShowHub(null, "startmenu"); }
}
