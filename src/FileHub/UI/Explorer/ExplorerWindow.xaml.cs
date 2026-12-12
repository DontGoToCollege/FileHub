using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FileHub.Core.Settings;
using FileHub.UI.Common;

namespace FileHub.UI.Explorer;

public sealed class TabEntry : ObservableObject
{
    private bool _isActive;
    public ExplorerTab Tab { get; }
    public ExplorerPane Pane { get; }
    public string Title => Tab.Title;
    public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }

    public TabEntry(ExplorerTab tab)
    {
        Tab = tab;
        Pane = new ExplorerPane(tab);
        tab.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ExplorerTab.Title)) OnPropertyChanged(nameof(Title)); };
    }
}

public partial class ExplorerWindow : Window
{
    public ObservableCollection<TabEntry> Tabs { get; } = new();
    private TabEntry? _active;
    private static ExplorerWindow? _lastUsed;

    /// <summary>The Explorer window in front, else the one used last, else the newest (for scripts asking what's selected).</summary>
    public static ExplorerWindow? Front => Application.Current.Windows.OfType<ExplorerWindow>().FirstOrDefault(w => w.IsActive) ?? (_lastUsed?.IsLoaded == true ? _lastUsed : null)
                                         ?? Application.Current.Windows.OfType<ExplorerWindow>().LastOrDefault(w => w.IsLoaded);
    public ExplorerPane? ActivePane => _active?.Pane;
    private readonly Stack<string> _closed = new();   // Ctrl+Shift+T

    public ExplorerWindow(string? path = null, bool restoreTabs = false)
    {
        InitializeComponent();
        DataContext = this;
        ThemeManager.ApplyToWindow(this);
        CaptionPrefix.Text = App.TitlePrefix;
        Activated += (_, _) => _lastUsed = this;
        // a maximized window hangs its frame off the screen's edges: keep the content inside. Hooked up before
        // RestorePlace, so a window that opens maximized gets it too (it used to lose its bottom edge and status bar)
        void FitMaximized()
        {
            var t = SystemParameters.WindowResizeBorderThickness;
            Root.Margin = WindowState == WindowState.Maximized ? new Thickness(t.Left + 4, t.Top + 4, t.Right + 4, t.Bottom + 4) : default;
        }
        StateChanged += (_, _) => FitMaximized();
        RestorePlace(AppSettings.Current.Explorer.LastWindow);
        FitMaximized();
        var ex = AppSettings.Current.Explorer;
        var last = restoreTabs && path == null && ex.RestoreTabs
            ? ex.LastTabs.Where(p => p.StartsWith("::") || System.IO.Directory.Exists(p)).ToList() : new List<string>();
        if (last.Count == 0) OpenTab(path);
        else
        {
            foreach (var p in last) OpenTab(p, activate: false);
            Activate(Tabs[Math.Clamp(ex.LastActiveTab, 0, Tabs.Count - 1)]);
        }
        Closing += (_, _) =>
        {
            foreach (var t in Tabs) { t.Pane.PersistColumns(); t.Tab.CancelLoads(); }
            ex.LastTabs = Tabs.Select(t => t.Tab.Path).ToList();
            ex.LastActiveTab = _active == null ? 0 : Tabs.IndexOf(_active);
            if (!App.TestMode)   // test windows sit off-screen
            {
                var b = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
                if (!b.IsEmpty && b.Width > 0) ex.LastWindow = new SavedWindow { Left = b.Left, Top = b.Top, Width = b.Width, Height = b.Height,
                                                                                Maximized = WindowState == WindowState.Maximized || (WindowState == WindowState.Minimized && ex.LastWindow?.Maximized == true) };
            }
            AppSettings.Current.Save();
        };
    }

    /// <summary>Opens where the last window closed, at its size; each window already open moves this one 30 px down and right.</summary>
    private void RestorePlace(SavedWindow? w)
    {
        if (w == null || w.Width < MinWidth || w.Height < MinHeight) return;
        Width = w.Width; Height = w.Height;
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        int open = Application.Current.Windows.OfType<ExplorerWindow>().Count(x => x != this && x.IsLoaded);
        var r = new Rect(w.Left + 30 * open, w.Top + 30 * open, w.Width, w.Height);
        if (!screen.Contains(r.TopLeft) || r.Right > screen.Right || r.Bottom > screen.Bottom) r.Location = new Point(w.Left, w.Top);
        if (screen.IntersectsWith(r))   // the monitor it was on may be gone: then centred on this one, at the saved size
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = r.Left; Top = r.Top;
        }
        if (w.Maximized && !App.TestMode) WindowState = WindowState.Maximized;   // a maximized test window would land on a real screen
    }

    public TabEntry OpenTab(string? path = null, bool activate = true)
    {
        var entry = new TabEntry(new ExplorerTab(path));
        Tabs.Add(entry);
        if (activate) Activate(entry);
        return entry;
    }

    public void NavigateActive(string path)
    {
        if (_active == null) OpenTab(path); else { _active.Tab.Navigate(path); }
        if (!App.TestMode) { Activate(); Focus(); }
    }

    // dual pane: _left/_right are the tabs shown in each pane; _active is the one that has focus
    private bool _dual, _rightFocused;
    private TabEntry? _left, _right;

    private void Activate(TabEntry entry)
    {
        if (_active != null) { _active.IsActive = false; _active.Pane.PersistColumns(); }
        if (!_dual) _left = entry;
        else if (_rightFocused) { if (entry == _left) _left = _right; _right = entry; }   // a tab shown in the other pane swaps over
        else { if (entry == _right) _right = _left; _left = entry; }
        ShowPanes();
        SetActive(entry);
        Dispatcher.BeginInvoke(() => entry.Pane.FocusList(), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void SetActive(TabEntry entry)
    {
        if (_active != null && _active != entry) _active.IsActive = false;
        _active = entry;
        entry.IsActive = true;
        Title = entry.Tab.WindowTitle;
    }

    private void ShowPanes()
    {
        var right = _dual ? _right?.Pane : null;
        // a pane can only have one parent: detach whatever moves before attaching it on the other side
        if (Host.Content != _left?.Pane) Host.Content = null;
        if (Host2.Content != right) Host2.Content = null;
        Host.Content = _left?.Pane;
        Host2.Content = right;
    }

    private void ToggleDual() => SetDual(!_dual);

    private void SetDual(bool on)
    {
        if (_active == null || on == _dual) return;
        _dual = on;
        if (_dual)
        {
            if (Tabs.Count < 2) OpenTab(_active.Tab.Path, activate: false);
            int i = Tabs.IndexOf(_active);
            _left = _active; _right = Tabs[(i + 1) % Tabs.Count]; _rightFocused = false;
        }
        else { _left = _active; _right = null; _rightFocused = false; }
        SplitCol.Width = _dual ? GridLength.Auto : new GridLength(0);
        RightCol.Width = _dual ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Split.Visibility = _dual ? Visibility.Visible : Visibility.Collapsed;
        DualToggle.IsChecked = _dual;
        ShowPanes();
    }

    // Checked/Unchecked, not Click: the button can also be switched by keyboard or accessibility tools
    private void DualToggle_Changed(object sender, RoutedEventArgs e) => SetDual(DualToggle.IsChecked == true);

    private void Host_PreviewMouseDown(object sender, MouseButtonEventArgs e) => PaneFocused(sender == Host2);
    private void Host_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => PaneFocused(sender == Host2);

    /// <summary>Clicking or tabbing into a pane makes its tab the active one (tab strip highlight, title, shortcuts).</summary>
    private void PaneFocused(bool right)
    {
        if (!_dual) return;
        _rightFocused = right;
        if ((right ? _right : _left) is { } t && t != _active) SetActive(t);
    }

    private void CloseTab(TabEntry entry)
    {
        int idx = Tabs.IndexOf(entry);
        if (idx < 0) return;
        entry.Pane.PersistColumns();
        entry.Tab.CancelLoads();
        _closed.Push(entry.Tab.Path);
        Tabs.Remove(entry);
        if (Tabs.Count == 0) { Close(); return; }
        if (_dual && Tabs.Count < 2) SetDual(false);
        if (_dual && (entry == _left || entry == _right))
        {
            var other = entry == _left ? _right : _left;
            var next = Tabs.Where(t => t != other).ElementAtOrDefault(Math.Min(idx, Tabs.Count - 2)) ?? Tabs.First(t => t != other);
            if (entry == _active) { Activate(next); return; }   // goes into the focused pane, the one that lost its tab
            if (entry == _left) _left = next; else _right = next;
            ShowPanes();
            return;
        }
        if (entry == _active) Activate(Tabs[Math.Min(idx, Tabs.Count - 1)]);
    }

    private void Tab_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement f && f.Tag is TabEntry t) Activate(t);
    }

    private void Tab_MiddleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && sender is FrameworkElement f && f.Tag is TabEntry t) { CloseTab(t); e.Handled = true; }
    }

    private void CloseTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement f && f.Tag is TabEntry t) CloseTab(t);
        e.Handled = true;
    }

    private void NewTab_Click(object sender, RoutedEventArgs e) => OpenTab(_active?.Tab.Path);

    /// <summary>The owner's sort hotkeys (Sort options): "sort:&lt;key&gt;" or "sortdir:asc/desc", or null.</summary>
    private static string? SortHotkeyCommand(Key key)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return null;
        // in a text box, Ctrl+Alt is AltGr (typing characters) and plain keys are typing
        var mods = Keyboard.Modifiers;
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase && (mods == ModifierKeys.None || mods.HasFlag(ModifierKeys.Control | ModifierKeys.Alt) || mods == ModifierKeys.Shift)) return null;
        string g = ListEditorWindow.FormatGesture(mods, key);
        foreach (var (k, v) in AppSettings.Current.Explorer.SortHotkeys)
            if (string.Equals(v, g, StringComparison.OrdinalIgnoreCase))
                return k == "Ascending" ? "sortdir:asc" : k == "Descending" ? "sortdir:desc" : "sort:" + k;
        return null;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control), shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;   // with Alt held WPF reports Key.System
        var pane = _active?.Pane;
        // Hub → Shortcuts bindings; in a text box plain, Shift and AltGr keys are typing, and Ctrl+Z there undoes the typing
        bool inText = Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase;
        var mods = Keyboard.Modifiers;
        bool typing = inText && ((mods is ModifierKeys.None or ModifierKeys.Shift) && key is not (>= Key.F1 and <= Key.F24) || mods.HasFlag(ModifierKeys.Control | ModifierKeys.Alt));   // Ctrl+Alt is AltGr
        string? bound = typing ? null
            : Shortcuts.Match(ListEditorWindow.FormatGesture(mods, key), "reopentab", "newtab", "closetab", "nexttab", "prevtab", "undo", "dual", "newfolder",
                "newwindow", "address", "search", "preview", "copypath", "refresh", "back", "forward", "up");
        if (bound == "undo" && inText && mods == ModifierKeys.Control) bound = null;
        if (pane != null && SortHotkeyCommand(key) is { } sortCmd) { pane.Execute(sortCmd); e.Handled = true; }
        else if (bound != null) { RunShortcut(bound, pane); e.Handled = true; }
        // Explorer's view keys: Ctrl+Shift+1 extra large icons … Ctrl+Shift+6 details (before Ctrl+1…9, which switches tabs)
        else if (ctrl && shift && key >= Key.D1 && key <= Key.D6) { pane?.Execute("view:" + ContextMenuBuilder.ViewModes[key - Key.D1].Mode); e.Handled = true; }
        else if (alt && !ctrl && !shift && key == Key.Z) { pane?.Execute("undo"); e.Handled = true; }   // Explorer's second undo key
        else if (ctrl && key >= Key.D1 && key <= Key.D9)
        {
            int n = key - Key.D1;
            if (n < Tabs.Count) Activate(Tabs[n]);
            e.Handled = true;
        }
        else if (alt && key == Key.D) { pane?.BeginAddressEdit(); e.Handled = true; }   // Explorer's second address-bar key
        else if (ctrl && key == Key.E) { pane?.FocusSearch(); e.Handled = true; }      // Explorer's second search key
        else if (key == Key.F1) { App.ShowHub(null, "help"); e.Handled = true; }
        else if (key == Key.BrowserBack) { pane?.Execute("back"); e.Handled = true; }
        else if (key == Key.BrowserForward) { pane?.Execute("forward"); e.Handled = true; }
        base.OnPreviewKeyDown(e);
    }

    private void RunShortcut(string id, ExplorerPane? pane)
    {
        switch (id)
        {
            case "reopentab": if (_closed.Count > 0) OpenTab(_closed.Pop()); break;
            case "newtab": OpenTab(_active?.Tab.Path); break;
            case "closetab": if (_active != null) CloseTab(_active); break;
            case "nexttab": case "prevtab":
                if (Tabs.Count > 1 && _active != null)
                {
                    int i = Tabs.IndexOf(_active);
                    Activate(Tabs[(i + (id == "prevtab" ? Tabs.Count - 1 : 1)) % Tabs.Count]);
                }
                break;
            case "dual": ToggleDual(); break;
            case "newwindow": App.ShowExplorer(_active?.Tab.Path, newWindow: true); break;
            case "address": pane?.BeginAddressEdit(); break;
            case "search": pane?.FocusSearch(); break;
            case "preview": pane?.TogglePreview(); break;
            default: pane?.Execute(id); break;   // undo, newfolder, copypath, refresh, back, forward, up
        }
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.XButton1) { _active?.Pane.Execute("back"); e.Handled = true; }
        else if (e.ChangedButton == MouseButton.XButton2) { _active?.Pane.Execute("forward"); e.Handled = true; }
        base.OnPreviewMouseDown(e);
    }
}
