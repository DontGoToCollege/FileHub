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
using FileHub.Core.Keys;
using FileHub.UI.Common;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.Platform;

namespace FileHub.UI.Start;

/// <summary>
/// The Classic style: Springboard's Windows 7 style menu (pinned and recent programs, All Programs tree with Store apps,
/// places, shut down, themes), opened beside the taskbar's Start button. Its search adds FileHub's index (files and
/// folders), the calculator and the web row to the program matches.
/// </summary>
public partial class ClassicStartMenu : Window, IKeySurface
{
    private ProgramFolder _programs = new() { Name = "All Programs" };
    private DateTime _scannedAt = DateTime.MinValue;
    private bool _scanning, _ignoreDeactivate;
    private StartTheme? _theme;
    private CancellationTokenSource? _cts;
    private readonly DispatcherTimer _fileTimer = new() { Interval = TimeSpan.Zero };   // next idle moment: only keys already waiting are lumped together
    private Native.WinEventProc? _fgProc;   // kept alive while hooked
    private IntPtr _fgHook;
    // auto-hide taskbar: Explorer shows it only while it is the active window, so the menu opens without activating
    // ("passive"), leaves the foreground to the taskbar and reads typing through the keyboard hook
    private IntPtr _tray, _prevFg;
    private bool _passive;
    private CaretAdorner? _caret;   // a window that isn't active shows no caret, so a passive menu draws its own
    private readonly DispatcherTimer _caretBlink = new() { Interval = TimeSpan.FromMilliseconds(530) };

    private sealed class CaretAdorner : System.Windows.Documents.Adorner
    {
        public bool On = true;
        public CaretAdorner(TextBox box) : base(box) => IsHitTestVisible = false;
        protected override void OnRender(DrawingContext dc)
        {
            var b = (TextBox)AdornedElement;
            var r = b.GetRectFromCharacterIndex(b.CaretIndex);
            if (On && !r.IsEmpty) dc.DrawRectangle(b.CaretBrush ?? b.Foreground, null, new Rect(r.Left, r.Top, 1.5, r.Height));
        }
    }

    private void ShowCaret(bool show)
    {
        if (show && _caret == null && System.Windows.Documents.AdornerLayer.GetAdornerLayer(SearchBox) is { } layer)
        {
            _caret = new CaretAdorner(SearchBox);
            layer.Add(_caret);
            _caretBlink.Tick += (_, _) => { _caret.On = !_caret.On; _caret.InvalidateVisual(); };
            // after layout, so the caret lands on the new text
            SearchBox.SelectionChanged += (_, _) => { if (_passive) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, BumpCaret); };
        }
        if (_caret == null) return;
        _caret.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) BumpCaret(); else _caretBlink.Stop();
    }

    /// <summary>Solid right after a key, then blinking, like a real caret.</summary>
    private void BumpCaret()
    {
        if (_caret == null || !_passive) return;
        _caret.On = true;
        _caret.InvalidateVisual();
        _caretBlink.Stop(); _caretBlink.Start();
    }

    private const string CalcPrefix = "::calc:", WebPrefix = "::web:", HubPrefix = "::hub:";

    public ClassicStartMenu()
    {
        InitializeComponent();
        UserName.Text = Environment.UserName;
        BuildPlaces();
        ApplyTheme(StartTheme.Find(AppSettings.Current.StartMenu.ClassicTheme));
        _fileTimer.Tick += (_, _) => { _fileTimer.Stop(); SearchFiles(); };
        // typing works wherever focus is (a right-click moves it to a list)
        PreviewTextInput += (_, e) =>
        {
            if (SearchBox.IsKeyboardFocused || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
            SearchBox.Focus();
            SearchBox.AppendText(e.Text);
            SearchBox.CaretIndex = SearchBox.Text.Length;
            e.Handled = true;
        };
        // what a passive menu can't do without the foreground: right-click menus and editing in the search box itself
        PreviewMouseRightButtonDown += (_, _) => GoActive();
        SearchBox.PreviewMouseDown += (_, _) => GoActive();
        AllTree.PreviewMouseRightButtonDown += (_, e) => { if (Ancestor<TreeViewItem>(e.OriginalSource) is { } item) item.IsSelected = true; };
        Deactivated += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!_ignoreDeactivate && IsVisible && Native.GetForegroundWindow() != new WindowInteropHelper(this).Handle) HideMenu();
        });
        SourceInitialized += (_, _) => SetBlur(new WindowInteropHelper(this).Handle, _theme?.Blur == true);
    }

    // ------------------------------------------------------------------ keys

    static ClassicStartMenu() => KeyDispatcher.Install();

    /// <summary>The focused element; a passive menu has no keyboard focus, only its own idea of it.</summary>
    private IInputElement? Focused => _passive ? FocusManager.GetFocusedElement(this) : Keyboard.FocusedElement;

    // Esc works wherever focus is, so "start" comes first
    public IReadOnlyList<string> KeyStack() => Focused switch
    {
        TextBox => new[] { "start", "text" },
        DependencyObject d when Ancestor<ListBox>(d) != null || Ancestor<TreeView>(d) != null => new[] { "start", "startlist" },
        _ => new[] { "start" },
    };

    public Area? KeyArea() => Area.Start;

    public KeyResult RunKey(KeyAction action, string gesture, bool repeat)
    {
        var picked = Focused is DependencyObject at ? (Ancestor<ListBox>(at) is { } box ? box.SelectedItem : AllTree.SelectedItem) as AppEntry : null;
        switch (action.Id)
        {
            case "startlocation" or "startpin" when picked != null && !picked.Target.StartsWith("::"):
                _menuTarget = picked;
                if (action.Id == "startpin") Pin_Click(this, new RoutedEventArgs()); else OpenLocation_Click(this, new RoutedEventArgs());
                return KeyResult.Used;
            case "startclose":   // Esc clears the search first, then closes
                if (SearchBox.Text.Length > 0) { SearchBox.Text = ""; SearchBox.Focus(); } else HideMenu(restoreFocus: true);
                return KeyResult.Used;
            case "startopen":
                if (Focused is not DependencyObject d || ((Ancestor<ListBox>(d) is { } list ? list.SelectedItem : AllTree.SelectedItem) is not AppEntry app)) return KeyResult.NotHere;
                Launch(app);
                return KeyResult.Used;
        }
        return KeyResult.NotHere;
    }

    // ------------------------------------------------------------------ showing

    public void Toggle() { if (IsVisible) HideMenu(restoreFocus: true); else ShowMenu(); }

    /// <summary>Does what a first ShowMenu would (window, pins, program list, templates and layout) without showing anything.</summary>
    public void Prewarm()
    {
        new WindowInteropHelper(this).EnsureHandle();
        ShowView(View.Pinned);
        RefreshPinned();
        Rescan();
        if (Content is FrameworkElement root) { root.Measure(new Size(Width, Height)); root.Arrange(new Rect(0, 0, Width, Height)); }
    }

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
            var (scr, scale, _) = Native.StartMenuTarget();
            FitHeight(scr.WorkingArea.Height, scale);
            return;
        }
        _prevFg = Native.GetForegroundWindow();
        Position();
        IntPtr me = new WindowInteropHelper(this).EnsureHandle();
        _passive = _tray != IntPtr.Zero && !FileHub.UI.Taskbar.TaskbarManager.IsBar(_tray) && Native.TaskbarAutoHides();   // FileHub's own bar stays up by itself
        SetNoActivate(me, _passive);
        ShowActivated = !_passive;
        if (_passive)
        {
            if (!Native.ForceForeground(_tray)) Log.Warn("Classic start menu could not give the taskbar the foreground");
            Show();
            Position();
            FocusManager.SetFocusedElement(this, SearchBox);
            App.SetStartKeyCapture(OnCapturedKey);
            ShowCaret(true);
        }
        else
        {
            Show();
            Position();   // again now the window exists and has its DPI
            SearchBox.Focus();   // keyboard focus lands here once the window comes to the front
            // off the UI thread: taking the foreground waits on the program that had it (stall records: up to seconds in ForceForeground)
            Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                if (!IsWindowVisible(me)) return;   // closed again meanwhile
                if (!Native.ForceForeground(me)) Log.Warn("Classic start menu could not take the foreground");
                if (sw.ElapsedMilliseconds > 100) Log.Info($"Classic start menu: taking the foreground took {sw.ElapsedMilliseconds} ms");
            });
        }
        // click-away: watch which window Windows puts in front (WPF's Deactivated isn't reliable after a forced foreground)
        _fgProc ??= (_, _, hwnd, _, _, _, _) =>
        {
            if (_ignoreDeactivate || !IsVisible || hwnd == new WindowInteropHelper(this).Handle || (_passive && hwnd == _tray)) return;
            Log.Info($"Classic start menu closed: {WindowClass(hwnd)} came to the front{(_passive ? " (taskbar had it)" : "")}");
            HideMenu();
        };
        if (_fgHook == IntPtr.Zero) _fgHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _fgProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
    }

    /// <param name="restoreFocus">Esc or Win again: give the foreground back to the window that had it, if the
    /// taskbar still holds it for a passive menu (an active menu's window going away does that by itself).</param>
    public void HideMenu(bool restoreFocus = false)
    {
        _cts?.Cancel();
        _fileTimer.Stop();
        if (_fgHook != IntPtr.Zero) { Native.UnhookWinEvent(_fgHook); _fgHook = IntPtr.Zero; }
        bool wasPassive = _passive;
        _passive = false;
        App.SetStartKeyCapture(null);
        ShowCaret(false);
        Hide();
        if (restoreFocus && wasPassive && _prevFg != IntPtr.Zero && _prevFg != _tray && Native.GetForegroundWindow() == _tray) Native.ForceForeground(_prevFg);
    }

    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr h, System.Text.StringBuilder s, int n);
    private static string WindowClass(IntPtr h) { var s = new System.Text.StringBuilder(128); GetClassNameW(h, s, 128); return s.ToString(); }

    private static void SetNoActivate(IntPtr h, bool on)
    {
        long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
        long want = on ? ex | Native.WS_EX_NOACTIVATE : ex & ~Native.WS_EX_NOACTIVATE;
        if (want != ex) Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, new IntPtr(want));
    }

    /// <summary>A passive menu takes the foreground (the auto-hide taskbar then hides as usual).</summary>
    private void GoActive()
    {
        if (!_passive) return;
        _passive = false;
        App.SetStartKeyCapture(null);
        ShowCaret(false);
        IntPtr me = new WindowInteropHelper(this).Handle;
        SetNoActivate(me, false);
        if (!Native.ForceForeground(me)) Log.Warn("Classic start menu could not take the foreground");
        Activate();
    }

    /// <summary>A key the hook read for a passive menu: run it through the menu's own key handling, then edit the
    /// search box as it would if it had the keyboard (a window that isn't active gets no key or text input).</summary>
    private void OnCapturedKey(uint vk, string text)
    {
        if (!_passive || !IsVisible || PresentationSource.FromVisual(this) is not { } src) return;
        var key = KeyInterop.KeyFromVirtualKey((int)vk);
        var target = FocusManager.GetFocusedElement(this) as UIElement ?? SearchBox;
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, src, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        target.RaiseEvent(args);
        if (!args.Handled) { args = new KeyEventArgs(Keyboard.PrimaryDevice, src, Environment.TickCount, key) { RoutedEvent = Keyboard.KeyDownEvent }; target.RaiseEvent(args); }
        if (args.Handled || !IsVisible) return;
        var b = SearchBox;
        int at = b.SelectionStart, len = b.SelectionLength;
        string t = b.Text;
        if (text.Length > 0 && !char.IsControl(text[0])) { b.Text = t.Remove(at, len).Insert(at, text); b.CaretIndex = at + text.Length; }
        else if (key == Key.Back && (len > 0 || at > 0)) { int from = len > 0 ? at : at - 1; b.Text = t.Remove(from, Math.Max(len, 1)); b.CaretIndex = from; }
        else if (key == Key.Delete && (len > 0 || at < t.Length)) { b.Text = t.Remove(at, Math.Max(len, 1)); b.CaretIndex = at; }
        else if (key == Key.Left) b.CaretIndex = Math.Max(0, at - 1);
        else if (key == Key.Right) b.CaretIndex = Math.Min(t.Length, at + len + 1);
        else if (key == Key.Home) b.CaretIndex = 0;
        else if (key == Key.End) b.CaretIndex = t.Length;
        else return;
        FocusManager.SetFocusedElement(this, b);
        BumpCaret();
    }

    /// <summary>--start-captured: the passive menu's key path.</summary>
    internal void TestCaptured(Key key)
    {
        _passive = true;
        try { OnCapturedKey((uint)KeyInterop.VirtualKeyFromKey(key), key is >= Key.A and <= Key.Z ? key.ToString().ToLowerInvariant() : ""); }
        finally { _passive = false; }
        Platform.Log.Info($"Test captured {key}: box={SearchBox.Text}; open={IsVisible};");
    }

    private const double BaseHeight = 600;   // the XAML height: a short pinned list never shrinks the menu below it

    /// <summary>Grows the menu until every pin shows, up to <paramref name="roomPx"/> (physical pixels); past that the
    /// pinned list scrolls. Needs the window shown, so the first Position before Show keeps the last height.</summary>
    private void FitHeight(double roomPx, double scale)
    {
        if (!IsVisible) return;
        UpdateLayout();
        if (FileHub.UI.Controls.FileListControl.FindScrollViewer(PinnedList) is not { } sv) return;
        Height = Math.Min(Math.Max(BaseHeight, Height + sv.ExtentHeight - sv.ViewportHeight), roomPx / scale);
    }

    /// <summary>Opens on the monitor under the mouse, beside whichever edge its taskbar is on, lined up with Start.</summary>
    private void Position()
    {
        var (scr, scale, tray) = Native.StartMenuTarget();
        _tray = tray;
        var screen = scr.Bounds;
        IntPtr hwnd = new WindowInteropHelper(this).EnsureHandle();
        double w = Width * scale, h, x, y;
        if (tray == IntPtr.Zero || !Native.GetWindowRect(tray, out var taskbar) || taskbar.Right <= taskbar.Left)
        {
            var wa = scr.WorkingArea;
            FitHeight(wa.Height, scale);
            Native.MoveWindowTo(hwnd, wa.Left, wa.Bottom - Height * scale);
            return;
        }
        // where the taskbar is when shown (an auto-hidden one may sit mostly off-screen)
        bool vertical = taskbar.Bottom - taskbar.Top > taskbar.Right - taskbar.Left;
        int thick = Math.Min(taskbar.Right - taskbar.Left, taskbar.Bottom - taskbar.Top);
        int cx = (taskbar.Left + taskbar.Right) / 2, cy = (taskbar.Top + taskbar.Bottom) / 2;
        if (vertical) { if (cx - screen.Left < screen.Right - cx) { taskbar.Left = screen.Left; taskbar.Right = screen.Left + thick; } else { taskbar.Right = screen.Right; taskbar.Left = screen.Right - thick; } }
        else { if (cy - screen.Top < screen.Bottom - cy) { taskbar.Top = screen.Top; taskbar.Bottom = screen.Top + thick; } else { taskbar.Bottom = screen.Bottom; taskbar.Top = screen.Bottom - thick; } }
        // room up to the far edge: above a bottom taskbar, below a top one, the screen's height beside a side one
        FitHeight(vertical ? screen.Height : Math.Max(taskbar.Top - screen.Top, screen.Bottom - taskbar.Bottom), scale);
        h = Height * scale;
        // without the Start button hook, Start is taken to be the taskbar's first square
        var start = FileHub.UI.Taskbar.TaskbarManager.StartRect(tray) is { } fs ? fs : App.StartButton?.StartOf(tray) is { } st && st.Right > st.Left ? st : taskbar;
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
        // every pin shows (like the other styles); recent apps only if turned on and while they still exist
        var list = new System.Collections.ObjectModel.ObservableCollection<AppEntry>(s.Pinned.Select(p => Entry(ShellUtil.TerminalTarget(p.Path), p.Label)));
        if (s.ShowRecentApps)
            foreach (var r in s.RecentApps)
                if (list.Count < 14 && !list.Any(a => a.Target.Equals(r.Path, StringComparison.OrdinalIgnoreCase)) && MayExist(r.Path)) list.Add(Entry(r.Path, r.Label));
        PinnedList.ItemsSource = list;
        if (Current == View.Pinned) ShowView(View.Pinned);
    }

    /// <summary>A recent app stays unless it's known to be gone: the index, a sleeping drive or one not mounted yet (just after
    /// sign-in) keep it, so apps on other drives don't drop out, and only an awake drive the index doesn't know is asked.</summary>
    private static bool MayExist(string path) =>
        AppEntry.IsStoreId(path) || DriveState.IsAsleep(path) || App.Index.Index.FindByPath(path) >= 0
        || (Path.GetPathRoot(path) is not { Length: > 0 } root || !Directory.Exists(root)) || File.Exists(path);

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
        rows.AddRange(Programs.Search(_programs, text, 10));   // programs, Settings pages and Control Panel items, above files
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
        if (ResultList.ItemsSource is not List<AppEntry> rows) return;
        var head = rows.Where(r => !r.Target.StartsWith(HubPrefix) && !r.Target.StartsWith(WebPrefix)).ToList();   // calculator, programs
        bool seen = false;   // (UI thread) the user has had this list while the contents were still coming
        // namesOnly: the name rows that stay put once the contents arrive (SearchEngine.QuickList)
        void Show(SearchResult result, bool namesOnly)
        {
            // programs already listed above (their shortcuts are in the index too)
            bool Listed(int id) => result.Index.PathOf(id) is var p && Path.GetExtension(p).ToLowerInvariant() is ".lnk" or ".url" or ".appref-ms"
                && p.Contains(@"\Start Menu\", StringComparison.OrdinalIgnoreCase);
            var files = new List<AppEntry>();
            foreach (int id in SearchEngine.QuickList(result, text, take, namesOnly, id => !Listed(id)))
            {
                string path = result.Index.PathOf(id);
                files.Add(new AppEntry { Name = Path.GetFileName(path), Target = path, Detail = Path.GetDirectoryName(path), IsFolder = result.Index[id].IsDirectory });
            }
            // phone files (connected or not), a few, after the disk's
            foreach (var d in result.Device.Take(namesOnly ? 3 : Math.Max(3, take - files.Count)))
                files.Add(new AppEntry { Name = d.Entry.Name, Target = d.Entry.Path, Detail = d.Folder, IsFolder = d.Entry.IsFolder });
            Dispatcher.BeginInvoke(() =>
            {
                if (cts.IsCancellationRequested || SearchBox.Text.Trim() != text) return;
                // once seen, the highlighted row stays highlighted (Enter opens the same thing), wherever it now sits
                string? keep = seen ? (ResultList.SelectedItem as AppEntry)?.Target : null;
                bool keys = seen && ResultList.IsKeyboardFocusWithin;
                int at = ResultList.SelectedIndex;
                seen = namesOnly;
                if (namesOnly && files.Count == 0) return;   // nothing by name: the list stays as it is
                var next = head.Concat(files).Concat(Tail(text)).ToList();
                ResultList.ItemsSource = next;
                int kept = next.FindIndex(r => r.Target == keep);
                ResultList.SelectedIndex = kept >= 0 ? kept : Math.Max(0, at);
                if (keys)
                {
                    ResultList.UpdateLayout();
                    (ResultList.ItemContainerGenerator.ContainerFromIndex(ResultList.SelectedIndex) as ListBoxItem)?.Focus();
                }
            });
        }
        Task.Run(() =>
        {
            try
            {
                var options = new SearchOptions { MaxResults = 20000, Sort = SortKey.None, IncludeContent = s.SearchContent };
                Show(App.Search.Search(text, options, cts.Token, names => Show(names, true)), false);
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
        if (WpdService.IsWpd(t))   // a phone search result: a folder opens in Explorer, a file through a local copy
        {
            if (app.IsFolder) App.ShowExplorer(t);
            else UI.Common.DeviceActions.Open(new[] { UI.Common.FileItem.Wpd(new WpdService.Entry(t, app.Name, false, 0, default)) }, this, s => Log.Info("Start menu: " + s));
            return;
        }
        if (t.StartsWith("::") || app.IsShellItem) { StartMenuWindow.Launch(t, ""); return; }   // ::Hub, ::Explorer pins; Settings pages, Control Panel items
        if (Directory.Exists(t)) { App.OpenFolderWindow(t); return; }
        if (app.IsStoreApp || Path.GetExtension(t).ToLowerInvariant() is ".exe" or ".lnk" or ".url" or ".appref-ms") StartMenuWindow.RememberApp(t, app.Name);
        if (app.Detail != null && !app.IsStoreApp && !admin) { ShellUtil.Open(t); return; }   // a file from the index: FileHub's open-with rules
        app.Launch(admin);
    }

    // ------------------------------------------------------------------ dragging a pin to reorder it

    private int _dragFrom = -1;
    private Point _dragStart;
    private bool _dragging;

    private void Pinned_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        int i = Ancestor<ListBoxItem>(e.OriginalSource) is { } item ? PinnedList.ItemContainerGenerator.IndexFromContainer(item) : -1;
        _dragFrom = i < AppSettings.Current.StartMenu.Pinned.Count ? i : -1;   // only pins move, not recent programs
        _dragStart = e.GetPosition(PinnedList);
    }

    /// <summary>The dragged pin moves live as the mouse passes over other pins (shortcut: no auto-scroll past the list's edge,
    /// add it if pins ever outgrow the menu).</summary>
    private void Pinned_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragFrom < 0 || e.LeftButton != MouseButtonState.Pressed) return;
        var pos = e.GetPosition(PinnedList);
        if (!_dragging)
        {
            if (Math.Abs(pos.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(pos.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _dragging = true;
            PinnedList.CaptureMouse();
        }
        var pins = AppSettings.Current.StartMenu.Pinned;
        int to = Ancestor<ListBoxItem>(PinnedList.InputHitTest(pos)) is { } over ? PinnedList.ItemContainerGenerator.IndexFromContainer(over) : -1;
        if (to < 0 || to >= pins.Count || to == _dragFrom || PinnedList.ItemsSource is not System.Collections.ObjectModel.ObservableCollection<AppEntry> items) return;
        var p = pins[_dragFrom]; pins.RemoveAt(_dragFrom); pins.Insert(to, p);
        items.Move(_dragFrom, to);
        PinnedList.SelectedIndex = _dragFrom = to;
    }

    private void Pinned_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragFrom = -1;
        if (!_dragging) return;
        _dragging = false;
        PinnedList.ReleaseMouseCapture();
        AppSettings.Current.Save();
        e.Handled = true;   // a drop isn't a click: don't launch
    }

    private void List_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && Ancestor<ListBoxItem>(e.OriginalSource)?.DataContext is AppEntry a) Launch(a);
    }

    private void Tree_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        var item = Ancestor<TreeViewItem>(e.OriginalSource);
        if (item?.DataContext is AppEntry a) Launch(a);
        else if (item != null && e.OriginalSource is not System.Windows.Controls.Primitives.ToggleButton) item.IsExpanded = !item.IsExpanded;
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
        bool pinned = App.IsPinnedToStart(_menuTarget.Target);
        ((MenuItem)menu.Items[0]).Header = pinned ? "Unpin from Start" : "Pin to Start";
        // programs that joined the list by being opened (not pins) can be taken off it
        ((MenuItem)menu.Items[1]).Visibility = !pinned && menu.PlacementTarget == PinnedList && IsRecent(_menuTarget.Target) ? Visibility.Visible : Visibility.Collapsed;
        ((MenuItem)menu.Items[2]).IsEnabled = !_menuTarget.IsStoreApp && !_menuTarget.IsShellItem;
        ((MenuItem)menu.Items[3]).IsEnabled = !_menuTarget.IsStoreApp && !_menuTarget.IsShellItem;
    }

    private void AppMenu_Closed(object sender, RoutedEventArgs e) { _ignoreDeactivate = false; if (IsVisible && !App.TestMode) Activate(); }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (_menuTarget == null) return;
        if (App.IsPinnedToStart(_menuTarget.Target)) App.UnpinFromStart(_menuTarget.Target); else App.PinToStart(_menuTarget.Target, _menuTarget.Name);
        RefreshPinned();
    }

    private static bool IsRecent(string path) => AppSettings.Current.StartMenu.RecentApps.Exists(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));

    private void RemoveRecent_Click(object sender, RoutedEventArgs e)
    {
        if (_menuTarget == null) return;
        AppSettings.Current.StartMenu.RecentApps.RemoveAll(r => string.Equals(r.Path, _menuTarget.Target, StringComparison.OrdinalIgnoreCase));
        AppSettings.Current.Save();
        RefreshPinned();
    }

    private void RunAdmin_Click(object sender, RoutedEventArgs e) => Launch(_menuTarget, admin: true);

    private void OpenLocation_Click(object sender, RoutedEventArgs e)
    {
        if (_menuTarget == null || _menuTarget.IsStoreApp) return;
        HideMenu();
        App.OpenFolderWindow(Path.GetDirectoryName(_menuTarget.Target), selectPath: _menuTarget.Target);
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
            ("Control Panel", "shell:ControlPanelFolder"),
            ("Settings", "ms-settings:"),
            ("Run...", "shell:::{2559a1f3-21d7-11d4-bdaf-00c04f60b9f0}"),
            ("", ""),
            ("File Hub", "::Hub"),
            ("Explorer", "::Explorer"),
        };
        foreach (var (name, target) in places)
        {
            if (name == "") { Places.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80)), Margin = new Thickness(10, 6, 10, 6) }); continue; }
            if (target.Length == 0) continue;
            var b = new Button { Content = name, Style = (Style)Resources["Flat"] };
            Common.KeyDispatcher.SetTipKey(b, Common.KeyDispatcher.None);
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
        GoActive();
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
