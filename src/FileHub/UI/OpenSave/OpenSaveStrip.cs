/// <summary>The slim strip under one Open or Save window: folder search, folder buttons and "Pick in FileHub". Never takes the keys until clicked; follows the window without being owned by it (an owner across programs would share their input queues).</summary>
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using FileHub.Core.Keys;
using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.Platform;
using FileHub.UI.Common;
using FileHub.UI.Explorer;

namespace FileHub.UI.OpenSave;

internal sealed class OpenSaveStrip : Window, IKeySurface
{
    static OpenSaveStrip() => KeyDispatcher.Install();

    private const double RowHeight = 40, ListHeight = 240;

    private readonly DialogInfo _dialog;
    private readonly IntPtr _hwnd;
    private readonly TextBox _search = new() { Name = "StripSearch", Width = 190, MinHeight = 0, Height = 28, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(6, 0, 6, 0) };   // MinHeight: the app's 32 is taller than this row gives, and got cut off
    private readonly TextBlock _hint = new() { Text = "Go to folder…", IsHitTestVisible = false, Opacity = 0.55, Margin = new Thickness(13, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly WrapPanel _chips = new() { Height = 28, ClipToBounds = true };   // as many as fit on one line
    private readonly TextBlock _note = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Visibility = Visibility.Collapsed, Margin = new Thickness(6, 0, 6, 0) };
    private readonly StackPanel _rows = new();
    private readonly ScrollViewer _list;
    private readonly List<Button> _results = new();
    private int _picked;
    private DialogState _state;
    private CancellationTokenSource? _searching;
    private bool _busy, _opening;
    private ExplorerWindow? _pickWindow;

    // Windows raises a window's owner with it (a click on the greyed program window), burying the strip between the
    // two, and no event says so: looked for while the strip shows
    private readonly System.Windows.Threading.DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(200) };

    public string Program => _dialog.Program;

    /// <summary>--open-save-strip. Window handle 1 is nobody's, so a folder picked goes nowhere.</summary>
    internal static void TestShow() => (Test = new OpenSaveStrip(new DialogInfo(1, DialogKind.Open, 0, "a test"))).Follow(new DialogState(true, new ScreenBox(0, 0, 600, 400), false));
    internal static OpenSaveStrip? Test { get; private set; }

    public OpenSaveStrip(DialogInfo dialog)
    {
        _dialog = dialog;
        Title = "FileHub Open and Save";
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        FontFamily = (FontFamily)Application.Current.FindResource("UIFont"); FontSize = 12;
        SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");

        var search = new Grid();
        search.Children.Add(_search); search.Children.Add(_hint);
        var row = new DockPanel { Height = RowHeight };
        DockPanel.SetDock(search, Dock.Left);
        row.Children.Add(search);
        if (dialog.Kind != DialogKind.Folder)   // a folder window takes the folder it shows: the buttons are enough
        {
            var pick = Small("Pick in FileHub", "Choose the file in a FileHub window, with thumbnails and previews", Pick);
            pick.Name = "PickButton"; pick.Margin = new Thickness(4, 0, 6, 0);
            DockPanel.SetDock(pick, Dock.Right);
            row.Children.Add(pick);
        }
        var more = Small("▾", "All folders", () => { if (_list!.Visibility == Visibility.Visible) Collapse(); else ShowAll(); });
        more.Name = "MoreButton";
        DockPanel.SetDock(more, Dock.Right);
        row.Children.Add(more);
        var middle = new Grid { VerticalAlignment = VerticalAlignment.Center };
        middle.Children.Add(_chips); middle.Children.Add(_note);
        row.Children.Add(middle);

        _list = new ScrollViewer { Content = _rows, Visibility = Visibility.Collapsed, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var all = new DockPanel();
        DockPanel.SetDock(row, Dock.Top);
        all.Children.Add(row); all.Children.Add(_list);
        var frame = new Border { Child = all, BorderThickness = new Thickness(1) };
        frame.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        Content = frame;

        _search.PreviewMouseDown += (_, _) => TakeKeys();
        _search.TextChanged += (_, _) => { Hint(); Search(); };
        _search.IsKeyboardFocusedChanged += (_, _) => Hint();
        Deactivated += (_, _) => { _search.Text = ""; Collapse(); };
        MouseEnter += (_, _) => { if (!IsActive) Chips(); };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Settle);

        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        // no focus until asked for, and not in Alt+Tab
        SetWindowLongPtrW(_hwnd, -20, (IntPtr)((long)GetWindowLongPtrW(_hwnd, -20) | 0x08000000 /*NOACTIVATE*/ | 0x80 /*TOOLWINDOW*/));
        _watch.Tick += (_, _) => { if (Buried()) Settle(); };
        Closed += (_, _) => { _watch.Stop(); _searching?.Cancel(); _pickWindow?.EndPick(); _pickWindow = null; };
        Chips();
    }

    /// <summary>"Go to folder…" only while the box is neither typed in nor being typed in.</summary>
    private void Hint() => _hint.Visibility = _search.Text.Length == 0 && !_search.IsKeyboardFocused ? Visibility.Visible : Visibility.Collapsed;

    private static Button Small(string text, string tip, Action click)
    {
        var b = new Button { Content = text, ToolTip = tip, Focusable = false, Padding = new Thickness(8, 2, 8, 2), MinHeight = 0, Height = 26, Margin = new Thickness(2, 0, 2, 0) };
        b.Click += (_, _) => click();
        return b;
    }

    // ------------------------------------------------------------------ place

    public void Follow(DialogState state)
    {
        bool cameToFront = state.Front && !_state.Front;
        _state = state;
        if (!state.Visible) { _watch.Stop(); Hide(); return; }
        if (cameToFront) { Collapse(); Chips(); }   // FileHub's tabs may have changed since
        if (!IsVisible) { Settle(); Show(); }
        Settle();
        _watch.Start();
    }

    /// <summary>Is the dialog's owner above the strip?</summary>
    private bool Buried()
    {
        var owners = new HashSet<IntPtr>();
        for (var o = GetWindow(_dialog.Hwnd, 4 /*GW_OWNER*/); o != IntPtr.Zero; o = GetWindow(o, 4)) owners.Add(o);
        if (owners.Count == 0) return false;
        for (var w = GetWindow(_hwnd, 3 /*GW_HWNDPREV*/); w != IntPtr.Zero && w != _dialog.Hwnd; w = GetWindow(w, 3))
            if (owners.Contains(w)) return true;
        return false;
    }

    private void Settle()
    {
        if (!_state.Visible) return;
        var monitor = MonitorFromWindow(_dialog.Hwnd, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(monitor, ref info)) return;
        double scale = GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 ? dpi / 96.0 : 1;
        var work = new ScreenBox(info.Work.Left, info.Work.Top, info.Work.Right - info.Work.Left, info.Work.Bottom - info.Work.Top);
        int list = _list.Visibility == Visibility.Visible ? (int)(ListHeight * scale) : 0;
        var (box, over) = OpenSaveText.Place(_state.Frame, work, (int)(RowHeight * scale) + 2, list, (int)(150 * scale));
        // just under the window in the z-order: what covers the window covers the strip, and the window's program doesn't.
        // Where the strip lies over the window it has to be above it instead
        bool top = over && (_state.Front || IsActive);
        if (!top) SetWindowPos(_hwnd, (IntPtr)(-2) /*NOTOPMOST*/, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        SetWindowPos(_hwnd, top ? (IntPtr)(-1) : _dialog.Hwnd, box.Left, box.Top, box.Width, box.Height, 0x0010 /*NOACTIVATE*/);
    }

    // ------------------------------------------------------------------ folders

    private static List<(string Path, string Group)> Folders()
    {
        var s = AppSettings.Current;
        var windows = Application.Current.Windows.OfType<ExplorerWindow>().Where(w => w.IsLoaded && !w.IsSpare && !w.Picking).ToList();
        var front = ExplorerWindow.Front;
        var open = windows.OrderByDescending(w => w == front).SelectMany(w => w.Tabs.OrderByDescending(t => t.IsActive)).Select(t => t.Tab.Path);
        return OpenSaveText.Folders(open, s.ContextMenu.FavoriteFolders.Concat(s.Explorer.QuickAccess), s.Explorer.RecentFolders);
    }

    private void Chips()
    {
        _chips.Children.Clear();
        foreach (var (path, group) in Folders().Take(12))
        {
            var b = Small(OpenSaveText.Label(path).Replace("_", "__"), $"{path}\n({group})", () => Go(path));
            b.Name = "Chip" + _chips.Children.Count;
            b.MaxWidth = 170;
            _chips.Children.Add(b);
        }
    }

    private void Rows(IEnumerable<(string Path, string? Header)> folders, string empty)
    {
        _rows.Children.Clear(); _results.Clear();
        foreach (var (path, header) in folders)
        {
            if (header != null) _rows.Children.Add(new TextBlock { Text = header, FontWeight = FontWeights.SemiBold, Opacity = 0.7, Margin = new Thickness(10, 6, 0, 2) });
            var text = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
            text.Inlines.Add(OpenSaveText.Label(path));
            text.Inlines.Add(new System.Windows.Documents.Run("   " + path) { Foreground = Brushes.Gray });
            var b = new Button { Name = "Row" + _results.Count, Content = text, Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Left, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(10, 3, 10, 3), ToolTip = path };
            b.Click += (_, _) => Go(path);
            _rows.Children.Add(b); _results.Add(b);
        }
        if (_results.Count == 0) _rows.Children.Add(new TextBlock { Text = empty, Margin = new Thickness(10, 6, 0, 0), Opacity = 0.7 });
        _list.Visibility = Visibility.Visible;
        _list.ScrollToTop();
        Mark(0);
        Settle();
    }

    private void Mark(int row)
    {
        if (_results.Count == 0) return;
        _results[Math.Min(_picked, _results.Count - 1)].Background = Brushes.Transparent;
        _picked = Math.Clamp(row, 0, _results.Count - 1);
        _results[_picked].SetResourceReference(Control.BackgroundProperty, "HoverBrush");
        _results[_picked].BringIntoView();
    }

    private void ShowAll()
    {
        string last = "";
        Rows(Folders().Select(f => { string? header = f.Group == last ? null : f.Group; last = f.Group; return (f.Path, header); }).ToList(),
            "No folders yet: the ones you open in FileHub show here.");
    }

    private void Collapse()
    {
        if (_list.Visibility != Visibility.Visible) return;
        _list.Visibility = Visibility.Collapsed;
        Settle();
    }

    /// <summary>Folders by name from FileHub's index (no disk is read), your own places first.</summary>
    private async void Search()
    {
        _searching?.Cancel();
        string text = _search.Text.Trim();
        if (text.Length == 0) { Collapse(); return; }
        var cts = _searching = new CancellationTokenSource();
        var options = new SearchOptions { TypeFilter = "folder", MaxResults = 5000 };
        try
        {
            var found = await Task.Run(() =>
            {
                var result = App.Search.Search(text, options, cts.Token);
                return SearchEngine.RankForQuickSearch(result, text, 60).Select(result.Index.PathOf)
                    .Where(OpenSaveText.Offerable).OrderBy(SearchEngine.PlaceTier).Take(30).ToList();
            }, cts.Token);
            if (!cts.IsCancellationRequested) Rows(found.Select(p => (p, (string?)null)).ToList(), "No folder of that name.");
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log.Warn("Open/Save folder search: " + e.Message); }
    }

    // only the box ever has the keys (the buttons aren't focusable)
    public IReadOnlyList<string> KeyStack() => _search.IsKeyboardFocused ? new[] { "strip", "text" } : Array.Empty<string>();

    public KeyResult RunKey(KeyAction action, string gesture, bool repeat)
    {
        switch (action.Id)
        {
            // Down with the list closed opens it: every folder, the buttons' ones among them
            case "stripdown" when _list.Visibility != Visibility.Visible: ShowAll(); break;
            case "stripup" or "stripdown": Mark(_picked + (action.Id == "stripdown" ? 1 : -1)); break;
            case "strippick":
                if (_dialog.Kind == DialogKind.Folder) return KeyResult.NotHere;
                Pick();
                break;
            case "stripopen":
                if (_results.Count == 0 || _list.Visibility != Visibility.Visible) return KeyResult.NotHere;
                if (App.TestMode) Log.Info("Test strip opens " + _results[_picked].ToolTip);
                _results[_picked].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                break;
            case "stripclose": _search.Text = ""; Collapse(); GiveKeysBack(); break;
            default: return KeyResult.NotHere;
        }
        return KeyResult.Used;
    }

    private KeyLoan.Was _was;   // where the "focus" key took the keys from
    /// <summary>The window it stands under, for a bar taking the keys on from here.</summary>
    internal KeyLoan.Was Back => new(_dialog.Hwnd, _was.Element);
    internal bool HasKeys => _search.IsKeyboardFocused;

    /// <summary>The "focus" key: the box takes the keys (from its window, which Esc hands them back to).</summary>
    internal void TakeKeys(KeyLoan.Was was)
    {
        _was = was;
        if (!KeyLoan.Take(this)) return;
        Keyboard.Focus(_search);
        Log.Info("Open/Save strip: has the keys");
    }

    private void TakeKeys()   // a click in the box
    {
        if (App.TestMode) return;
        SetForegroundWindow(_hwnd);
        Keyboard.Focus(_search);
    }

    private void GiveKeysBack()
    {
        if (!App.TestMode) SetForegroundWindow(_dialog.Hwnd);
        else if (HasKeys) KeyLoan.GiveBack(_was);
    }

    // ------------------------------------------------------------------ actions

    private void Note(string? text)
    {
        _note.Text = text ?? "";
        _note.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        _chips.Visibility = text == null ? Visibility.Visible : Visibility.Hidden;
    }

    /// <summary>Takes the window to a folder, then (a picked file) fills in its name. One at a time.</summary>
    private void Go(string folder, string? file = null)
    {
        if (_busy) return;
        _busy = true;
        _search.Text = ""; Collapse();
        GiveKeysBack();   // the address bar only stays open in the window being used
        Note($"Going to {OpenSaveText.Label(folder)}…");
        // a real action: a sleeping drive is woken first
        DriveState.WhenAwake(new[] { folder }, Dispatcher, async () =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string? problem = null;
            try
            {
                problem = await Task.Run(() => !OpenSaveDialog.GoTo(_dialog.Hwnd, folder) ? "Couldn't go to that folder" + (file != null ? ", so no name was filled in." : ".")
                    : file != null && !OpenSaveDialog.SetName(_dialog.Hwnd, file) ? "The folder is open, but the name couldn't be filled in." : null);
            }
            catch (Exception e) { problem = "Couldn't go there."; Log.Warn("Open/Save jump: " + e.Message); }
            _busy = false;
            Log.Info($"Open/Save window of {_dialog.Program} to {folder}{(file != null ? ", name " + file : "")}: {problem ?? "done"} ({sw.ElapsedMilliseconds} ms)");
            Note(problem);
            if (problem == null) { OpenSaveText.Remember(AppSettings.Current.Explorer.RecentFolders, folder); return; }
            await Task.Delay(5000);
            if (_note.Text == problem) Note(null);
        });
    }

    private async void Pick()
    {
        if (_pickWindow is { Picking: true }) { App.Present(_pickWindow); return; }
        if (_opening) return;
        _opening = true;
        string? folder = await Task.Run(() => OpenSaveDialog.Folder(_dialog.Hwnd));
        _opening = false;
        if (!OpenSaveDialog.Exists(_dialog.Hwnd)) return;
        _pickWindow = App.NewPickWindow(folder);
        KeepOnScreen(_pickWindow);
        _pickWindow.StartPick(_dialog.Program, path =>
        {
            // while FileHub still has the keys: hand them to the program's window before the FileHub one closes
            GiveKeysBack();
            if (System.IO.Path.GetDirectoryName(path) is { } dir) Go(dir, System.IO.Path.GetFileName(path));
        });
    }

    /// <summary>The pick window comes up whole, on the program's screen: its bar and Cancel are at the bottom.</summary>
    private void KeepOnScreen(Window w)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        var hwnd = new WindowInteropHelper(w).Handle;
        if (App.TestMode || w.WindowState != WindowState.Normal || !GetMonitorInfoW(MonitorFromWindow(_dialog.Hwnd, 2), ref info) || !GetWindowRect(hwnd, out var r)) return;
        var work = info.Work;
        int width = Math.Min(r.Right - r.Left, work.Right - work.Left), height = Math.Min(r.Bottom - r.Top, work.Bottom - work.Top);
        int left = Math.Clamp(r.Left, work.Left, work.Right - width), top = Math.Clamp(r.Top, work.Top, work.Bottom - height);
        if (left != r.Left || top != r.Top || width != r.Right - r.Left || height != r.Bottom - r.Top)
            SetWindowPos(hwnd, IntPtr.Zero, left, top, width, height, 0x0004 /*NOZORDER*/ | 0x0010 /*NOACTIVATE*/);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr value);
}
