using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.Core.Keys;
using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.Platform;
using FileHub.UI.Common;

namespace FileHub.UI.Start;

public sealed class PinTile : ObservableObject
{
    /// <summary>
    /// What each pinned path is on disk: true = folder, false = file, null = missing. Filled off the UI thread: a check
    /// can wait seconds on a sleeping hard drive or behind the thumbnail threads (13 s stall on 2026-11-23).
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool?> Kinds = new(StringComparer.OrdinalIgnoreCase);
    public const string MissingGlyph = "";   // shown for a pinned path that no longer exists

    private ImageSource? _icon;
    private string? _glyph;
    public string Label { get; init; } = "";
    public string Path { get; init; } = "";
    public string Arguments { get; init; } = "";
    public string? Glyph { get => _glyph; set => Set(ref _glyph, value); }
    /// <summary>The path exists, as far as the last background check knows.</summary>
    public bool Exists => Kinds.TryGetValue(Path, out var k) && k != null;
    public static bool? KnownKind(string path) => Kinds.TryGetValue(path, out var k) ? k : null;
    public static bool IsKnown(string path) => Kinds.ContainsKey(path);

    /// <summary>Checks the paths on a background thread, then shows the icon (or the missing glyph) of each tile that changed.</summary>
    public static void CheckInBackground(IReadOnlyList<PinTile> tiles, Dispatcher ui)
    {
        var real = tiles.Where(t => t.Glyph == null || IsKnown(t.Path)).ToList();
        if (real.Count == 0) return;
        Task.Run(() =>
        {
            foreach (var t in real)
            {
                bool? kind = Directory.Exists(t.Path) ? true : File.Exists(t.Path) ? false : null;
                bool changed = !Kinds.TryGetValue(t.Path, out var old) || old != kind;
                Kinds[t.Path] = kind;
                if (changed) ui.BeginInvoke(() => { t.Glyph = kind == null ? MissingGlyph : null; t.OnPropertyChanged(nameof(Icon)); });
            }
        });
    }
    /// <summary>Records the kind found by a caller's own background check (Recent, All apps), so the icon can load.</summary>
    public static void SetKnown(string path, bool? isDirectory) => Kinds[path] = isDirectory;
    /// <summary>An app opened from All apps: goes into the Recent list.</summary>
    public bool IsApp { get; init; }
    /// <summary>All apps group: the first letter, or # for anything else.</summary>
    public string Letter => Label.Length > 0 && char.IsLetter(Label[0]) ? char.ToUpperInvariant(Label[0]).ToString() : "#";
    public bool IsFolderShortcut { get; init; }   // from the Windows folders list, not the pinned list
    public string FolderName { get; init; } = "";
    // tile geometry (Tiles style); defaults = the original medium size
    public double TileWidth { get; init; } = 96;
    public double TileHeight { get; init; } = 84;
    public int IconSize { get; init; } = 32;
    public double GlyphSize => IconSize * 0.8;
    public static double Scale = 1;   // the Start menu window's (there is one)
    public ImageSource? Icon
    {
        get
        {
            if (_icon == null && Glyph == null && KnownKind(Path) is bool dir)
                _icon = App.Images.Request(Path, dir, Sizing.Pixels(Math.Max(32, IconSize), Scale), false, 0, img => { _icon = img; OnPropertyChanged(nameof(Icon)); });
            return _icon;
        }
    }
}

public partial class StartMenuWindow : Window, IKeySurface
{
    static StartMenuWindow() => KeyDispatcher.Install();

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.Zero };   // next idle moment: only keys already waiting are lumped together
    private CancellationTokenSource? _cts;
    private bool _ignoreDeactivate;

    public StartMenuWindow()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => { _timer.Stop(); RunSearch(); };
        // close only when another window really took the foreground: taking it (ForceForeground's borrowed input queue
        // being handed back) also sends a Deactivated while the menu is still in front, which used to hide it at once
        Deactivated += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (_ignoreDeactivate || !IsVisible) return;
            if (Native.GetForegroundWindow() != new WindowInteropHelper(this).Handle) { HideMenu(); return; }
            Activate();
            SearchBox.Focus();
        });
        SourceInitialized += (_, _) => { var h = new WindowInteropHelper(this).Handle; Native.SetRoundedCorners(h); Native.SetDarkTitleBar(h, ThemeManager.IsDark); };
        UserNameText.Text = Environment.UserName;
        UserInitial.Text = Environment.UserName.Length > 0 ? Environment.UserName[..1].ToUpperInvariant() : "?";
        BuildPinned();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        BuildPinned();
    }

    public void BuildPinned()
    {
        PinTile.Scale = Sizing.ScaleOf(this);
        var s = AppSettings.Current.StartMenu;
        var (tw, th, icon) = s.TileSize switch { StartTileSize.Small => (80.0, 70.0, 24), StartTileSize.Large => (120.0, 104.0, 48), _ => (96.0, 84.0, 32) };
        var pins = s.Pinned.Select(p => new PinTile { Label = p.Label, Path = p.Path, Arguments = p.Arguments, Glyph = GlyphFor(p.Path), TileWidth = tw, TileHeight = th, IconSize = icon }).ToList();
        var folders = new List<PinTile>();
        foreach (var name in s.WindowsFolders)
        {
            if (name == "This PC") { folders.Add(new PinTile { Label = "This PC", Path = "::ThisPC", Glyph = "", IsFolderShortcut = true, FolderName = name }); continue; }
            var p = KnownFolders.Resolve(name);
            // a folder the background check found missing is left out (unknown ones show until it runs)
            if (p != null && !(PinTile.IsKnown(p) && PinTile.KnownKind(p) != true)) folders.Add(new PinTile { Label = name, Path = p, IsFolderShortcut = true, FolderName = name });
        }
        PinTile.CheckInBackground(pins.Concat(folders).ToList(), Dispatcher);
        bool list = s.Style == StartMenuStyle.List;
        PinnedItems.ItemsSource = list ? null : pins;
        FolderItems.ItemsSource = list ? null : folders;
        ListPinnedItems.ItemsSource = list ? pins : null;
        ListFolderItems.ItemsSource = list ? folders : null;
        bool showFolders = s.ShowFolders && folders.Count > 0;
        FoldersHeader.Visibility = FolderItems.Visibility = showFolders ? Visibility.Visible : Visibility.Collapsed;
        ListFoldersPane.Visibility = showFolders ? Visibility.Visible : Visibility.Collapsed;
        ListFoldersColumn.Width = showFolders ? new GridLength(210) : new GridLength(0);

        // search box at the top (default) or at the bottom, above the footer
        System.Windows.Controls.Grid.SetRow(SearchArea, s.SearchAtBottom ? 2 : 0);
        SearchArea.Margin = s.SearchAtBottom ? new Thickness(28, 4, 28, 14) : new Thickness(28, 24, 28, 8);
        Width = s.MenuWidth; Height = s.MenuHeight;
        ShowHome(SearchBox.Text.Length == 0);

        PowerPanel.Visibility = s.ShowPowerButtons ? Visibility.Visible : Visibility.Collapsed;
        UserNameText.Visibility = s.ShowUserName ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Home = the pinned view of the chosen style; otherwise the search results.</summary>
    private void ShowHome(bool home)
    {
        bool list = AppSettings.Current.StartMenu.Style == StartMenuStyle.List;
        bool apps = home && _allApps;
        PinnedView.Visibility = home && !apps && !list ? Visibility.Visible : Visibility.Collapsed;
        ListStyleView.Visibility = home && !apps && list ? Visibility.Visible : Visibility.Collapsed;
        AllAppsView.Visibility = apps ? Visibility.Visible : Visibility.Collapsed;
        ResultsView.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
    }

    // ------------------------------------------------------------------ recent, all apps

    private bool _allApps;

    /// <summary>Recent = apps opened from this menu, then the files Windows lists in its Recent folder; read off the UI thread.</summary>
    private void LoadRecent()
    {
        var apps = AppSettings.Current.StartMenu.RecentApps.ToList();
        Task.Run(() =>
        {
            var tiles = new List<PinTile>();
            foreach (var a in apps.Where(a => File.Exists(a.Path)).Take(4)) { PinTile.SetKnown(a.Path, false); tiles.Add(new PinTile { Label = a.Label, Path = a.Path, IsApp = true }); }
            try
            {
                string recent = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
                foreach (var f in new DirectoryInfo(recent).EnumerateFiles("*.lnk").OrderByDescending(f => f.LastWriteTimeUtc).Take(8 - tiles.Count))
                {
                    PinTile.SetKnown(f.FullName, false);
                    tiles.Add(new PinTile { Label = Path.GetFileNameWithoutExtension(f.Name), Path = f.FullName });
                }
            }
            catch (Exception ex) { Log.Warn("Recent items: " + ex.Message); }
            Dispatcher.BeginInvoke(() =>
            {
                bool list = AppSettings.Current.StartMenu.Style == StartMenuStyle.List;
                RecentItems.ItemsSource = list ? null : tiles;
                ListRecentItems.ItemsSource = list ? tiles : null;
                RecentHeader.Visibility = !list && tiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                ListRecentHeader.Visibility = list && tiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            });
        });
    }

    public static void RememberApp(string path, string label)
    {
        var r = AppSettings.Current.StartMenu.RecentApps;
        r.RemoveAll(a => string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase));
        r.Insert(0, new PinnedItem { Label = label, Path = path });
        if (r.Count > 8) r.RemoveRange(8, r.Count - 8);
        AppSettings.Current.Save();
    }

    private static bool IsAppPath(string path) => Path.GetExtension(path).ToLowerInvariant() is ".exe" or ".lnk" or ".url" or ".appref-ms";

    private void AllApps_Click(object sender, RoutedEventArgs e)
    {
        _allApps = true;
        ShowHome(true);
        AllAppsScroll.ScrollToTop();
        Task.Run(() =>
        {
            // the Start menu's Programs folders (yours and everyone's); Store apps aren't shortcuts there and don't show
            var apps = new Dictionary<string, PinTile>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Programs), Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms) })
            {
                if (root.Length == 0 || !Directory.Exists(root)) continue;
                var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
                foreach (var f in Directory.EnumerateFiles(root, "*", opts))
                {
                    if (!IsAppPath(f) || Path.GetExtension(f).Equals(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                    string label = Path.GetFileNameWithoutExtension(f);
                    if (label.Contains("uninstall", StringComparison.OrdinalIgnoreCase) || apps.ContainsKey(label)) continue;
                    PinTile.SetKnown(f, false);
                    apps[label] = new PinTile { Label = label, Path = f, IsApp = true };
                }
            }
            var list = apps.Values.OrderBy(a => a.Letter == "#" ? 1 : 0).ThenBy(a => a.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
            Dispatcher.BeginInvoke(() =>
            {
                var view = new System.Windows.Data.ListCollectionView(list);
                view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(PinTile.Letter)));
                AllAppsItems.ItemsSource = view;
                AllAppsHeader.Text = $"All apps ({list.Count})";
            });
        });
    }

    private void AllAppsBack_Click(object sender, RoutedEventArgs e) { _allApps = false; ShowHome(true); }

    private static string? GlyphFor(string path) => path switch
    {
        "::Hub" => "", "::Explorer" => "", "::ThisPC" => "", "::Start" => "",
        _ => path.StartsWith("ms-settings:") ? "" : path.StartsWith("http") ? "" : PinTile.IsKnown(path) && PinTile.KnownKind(path) == null ? PinTile.MissingGlyph : null,   // never touch the disk here; a background check fills it in
    };

    // ------------------------------------------------------------------ show / hide

    public void ShowMenu()
    {
        _allApps = false;
        BuildPinned();
        LoadRecent();
        Position();
        SearchBox.Text = "";
        if (App.TestMode)
        {
            // off-screen, unfocused, not topmost; stays open because it never gets (or loses) activation
            ShowActivated = false; Topmost = false;
            App.MakeNoActivate(this);
            Show();
            Left = -20000; Top = 0;
            return;
        }
        Show();
        Position();   // again now the window exists: the first pass had to guess the monitor's DPI
        // the Win key reached FileHub through its hook, so Windows' foreground lock refuses a plain Activate()
        // and typing (and the click-away close, which needs Deactivated) would stay with the previous window
        if (!Native.ForceForeground(new WindowInteropHelper(this).Handle)) Log.Warn("Start menu could not take the foreground");
        Activate();
        SearchBox.Focus();
        // click-away: WPF's Deactivated can't be trusted after the forced foreground (it may think the menu was never
        // active), so watch which window Windows puts in front while the menu is open
        _fgProc ??= (_, _, hwnd, _, _, _, _) => { if (!_ignoreDeactivate && IsVisible && hwnd != new WindowInteropHelper(this).Handle) HideMenu(); };
        if (_fgHook == IntPtr.Zero) _fgHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _fgProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
    }

    private Native.WinEventProc? _fgProc;   // kept alive while hooked
    private IntPtr _fgHook;

    public void HideMenu()
    {
        _cts?.Cancel();
        if (_fgHook != IntPtr.Zero) { Native.UnhookWinEvent(_fgHook); _fgHook = IntPtr.Zero; }
        Hide();
    }

    public void Toggle() { if (IsVisible) HideMenu(); else ShowMenu(); }

    private void Position()
    {
        var (screen, scale, _) = Native.StartMenuTarget();   // the monitor under the mouse, at its own DPI
        var bounds = screen.Bounds; var work = screen.WorkingArea;
        double w = Math.Min(Width * scale, work.Width), h = Math.Min(Height * scale, work.Height);
        if (h < Height * scale) Height = h / scale;   // custom size taller than the screen
        if (w < Width * scale) Width = w / scale;
        double x, y;
        bool taskbarBottom = work.Bottom < bounds.Bottom, taskbarTop = work.Top > bounds.Top, taskbarLeft = work.Left > bounds.Left;
        var pos = AppSettings.Current.StartMenu.Position;
        if (taskbarTop) { y = work.Top; x = pos == StartMenuPosition.Center ? work.Left + (work.Width - w) / 2 : work.Left; }
        else if (taskbarLeft) { x = work.Left; y = work.Bottom - h; }
        else { y = work.Bottom - h; x = pos == StartMenuPosition.Center ? work.Left + (work.Width - w) / 2 : work.Left; }
        if (!taskbarBottom && !taskbarTop && !taskbarLeft) { x = pos == StartMenuPosition.Center ? work.Left + (work.Width - w) / 2 : work.Left; y = work.Bottom - h; }
        Native.MoveWindowTo(new WindowInteropHelper(this).EnsureHandle(), x, y);
    }

    public IReadOnlyList<string> KeyStack() =>
        Keyboard.FocusedElement is TextBox ? new[] { "start", "text" } : ResultsList.IsKeyboardFocusWithin ? new[] { "start", "startlist" } : new[] { "start" };

    public Area? KeyArea() => Area.Start;

    public KeyResult RunKey(KeyAction action, string gesture, bool repeat)
    {
        // a result's action keys run its menu entry, the one that shows the same key
        var entry = action.Id switch { "startlocation" => "openfilelocation", "startpin" => "pin", "startcopy" => "copy", "startcopypath" => "copypath", "startterminal" => "openterminal", "startopenwith" => "openwith", "startproperties" => "properties", _ => null };
        if (entry != null)
            return ResultsList.SelectedItem is FileItem { IsVirtual: false } item && MenuKeys.Invoke(ResultMenu(item, windowsEntries: false), entry) ? KeyResult.Used : KeyResult.NotHere;
        switch (action.Id)
        {
            case "startclose": HideMenu(); return KeyResult.Used;
            case "startopen": OpenSelected(); return KeyResult.Used;
            case "starttop": if (ResultsList.SelectedIndex != 0) return KeyResult.NotHere; SearchBox.Focus(); return KeyResult.Used;
            // the key isn't used up: its letter is then typed into the box
            case "starttype": SearchBox.Focus(); SearchBox.CaretIndex = SearchBox.Text.Length; return KeyResult.NotHere;
        }
        return KeyResult.NotHere;
    }

    // ------------------------------------------------------------------ search

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool has = SearchBox.Text.Length > 0;
        Hint.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        ShowHome(!has);
        _timer.Stop();
        _cts?.Cancel();
        if (has) _timer.Start(); else ResultsList.ItemsSource = null;
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (ResultsList.Items.Count > 0) { ResultsList.SelectedIndex = Math.Max(0, ResultsList.SelectedIndex); OpenSelected(); }
            else if (SearchBox.Text.Length > 0) More_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Down && ResultsList.Items.Count > 0)
        {
            ResultsList.SelectedIndex = Math.Min(ResultsList.Items.Count - 1, ResultsList.SelectedIndex + 1);
            (ResultsList.ItemContainerGenerator.ContainerFromIndex(ResultsList.SelectedIndex) as ListBoxItem)?.Focus();
            e.Handled = true;
        }
    }

    private void RunSearch()
    {
        _cts?.Cancel();
        var cts = new CancellationTokenSource();
        _cts = cts;
        string text = SearchBox.Text.Trim();
        if (text.Length == 0) return;
        var s = AppSettings.Current.StartMenu;
        int take = Math.Clamp(s.MaxSearchResults, 3, 30);
        bool partial = false;   // (UI thread) the list shows this search's names, its contents still coming
        // namesOnly shows just the rows that stay put (SearchEngine.QuickList), so nothing moves or leaves under the
        // highlight and Enter opens the same file in both stages
        void Show(SearchResult result, bool namesOnly)
        {
            var ranked = SearchEngine.QuickList(result, text, take, namesOnly);
            var items = ranked.Select(id => FileItem.FromEntry(result.Index, id)).ToList();
            items.AddRange(result.Device.Take(namesOnly ? 3 : Math.Max(3, take - items.Count)).Select(FileItem.WpdResult));   // phone files, after the disk's
            // nothing by name: wait, rather than put the web row under Enter and then move it
            if (namesOnly && items.Count == 0)
            {
                Dispatcher.BeginInvoke(() => { if (!cts.IsCancellationRequested) ResultsHeader.Text = "No name matches, searching file contents…"; });
                return;
            }
            foreach (var it in items) it.SetIconSize(32, false, PinTile.Scale);
            if (Calc.TryEval(text, out double sum))
                items.Insert(0, FileItem.Virtual("= " + Calc.Format(sum), CalcPrefix + Calc.Format(sum), "Calculator · Enter copies the result", glyph: "\uE8EF"));
            if (s.WebSearchUrl.Contains("%s"))
                items.Add(FileItem.Virtual($"Search the web for “{text}”", WebPrefix + text, "Opens in your browser", glyph: "\uE774"));
            Dispatcher.BeginInvoke(() =>
            {
                if (cts.IsCancellationRequested) return;
                string? keep = partial ? (ResultsList.SelectedItem as FileItem)?.FullPath : null;
                bool keys = partial && ResultsList.IsKeyboardFocusWithin;
                if (partial && ResultsList.ItemsSource is List<FileItem> shown) items = FileItem.Reuse(shown, items);
                partial = namesOnly;
                ResultsList.ItemsSource = items;
                ResultsHeader.Text = namesOnly ? $"Best matches ({result.TotalMatches:N0} by name, searching contents…)"
                    : result.TotalMatches == 0 ? "No matches" : $"Best matches ({result.TotalMatches:N0} total)";
                MoreBtn.Content = namesOnly ? "See all results in File Hub  ›" : $"See all {result.TotalMatches:N0} results in File Hub  ›";
                if (items.Count > 0) ResultsList.SelectedIndex = Math.Max(0, items.FindIndex(i => i.FullPath == keep));
                if (keys)
                {
                    ResultsList.UpdateLayout();
                    (ResultsList.ItemContainerGenerator.ContainerFromIndex(ResultsList.SelectedIndex) as ListBoxItem)?.Focus();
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
            catch (Exception ex) { Log.Warn("Start search failed: " + ex.Message); }
        }, cts.Token);
    }

    private void Results_DoubleClick(object sender, MouseButtonEventArgs e) => OpenSelected();

    private void Results_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (ResultsList.SelectedItem is not FileItem item || item.IsVirtual) return;
        _ignoreDeactivate = true;
        var menu = ResultMenu(item);
        menu.Closed += (_, _) => { _ignoreDeactivate = false; Activate(); };
        menu.PlacementTarget = ResultsList; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint; menu.IsOpen = true;
    }

    /// <summary>--menu open start (test mode): the picked result's menu.</summary>
    internal void TestResultsMenu()
    {
        if (ResultsList.SelectedIndex < 0 && ResultsList.Items.Count > 0) ResultsList.SelectedIndex = 0;
        Results_RightClick(ResultsList, null!);
    }

    private ContextMenu ResultMenu(FileItem item, bool windowsEntries = true)
    {
        var menu = ContextMenuBuilder.Build(this, new[] { item }, null, cmd =>
        {
            if (item.IsDevice) { if (DeviceActions.Run(cmd, new[] { item }, ResultsList, s => Log.Info("Start menu: " + s))) { if (cmd is "open" or "openfolder") HideMenu(); return; } }
            switch (cmd)
            {
                case "open": OpenItem(item); break;
                case "openfolder": case "showinexplorer": App.OpenFolderWindow(item.IsDirectory ? item.FullPath : Path.GetDirectoryName(item.FullPath), selectPath: item.FullPath); HideMenu(); break;
                case "openwith": ShellUtil.OpenWith(item.FullPath); HideMenu(); break;
                case "properties": ShellUtil.ShowProperties(item.FullPath); break;
                case "copypath": FileOperations.CopyText(item.FullPath); break;
                case "copy": FileOperations.CopyToClipboard(new[] { item.FullPath }, false); break;
                case "openterminal": ShellUtil.OpenTerminal(item.IsDirectory ? item.FullPath : Path.GetDirectoryName(item.FullPath) ?? item.FullPath); HideMenu(); break;
            }
        }, windowsEntries: windowsEntries);
        var of = new MenuItem { Header = "Open file location" }; of.Click += (_, _) => { if (item.IsDevice) { DeviceActions.Run("openfolder", new[] { item }, ResultsList, _ => { }); HideMenu(); return; } App.OpenFolderWindow(item.IsDirectory ? item.FullPath : Path.GetDirectoryName(item.FullPath), selectPath: item.FullPath); HideMenu(); };
        menu.Items.Insert(1, of);
        return menu;
    }

    private void OpenSelected() { if (ResultsList.SelectedItem is FileItem item) OpenItem(item); }

    private const string CalcPrefix = "::calc:", WebPrefix = "::web:";

    private void OpenItem(FileItem item)
    {
        HideMenu();
        if (item.FullPath.StartsWith(CalcPrefix)) { FileOperations.CopyText(item.FullPath[CalcPrefix.Length..]); return; }
        if (item.FullPath.StartsWith(WebPrefix))
        {
            Launch(AppSettings.Current.StartMenu.WebSearchUrl.Replace("%s", Uri.EscapeDataString(item.FullPath[WebPrefix.Length..])), "");
            return;
        }
        if (item.IsDevice) { DeviceActions.Run("open", new[] { item }, ResultsList, s => Log.Info("Start menu: " + s)); return; }   // a phone file: through a local copy
        if (!item.IsDirectory && IsAppPath(item.FullPath)) RememberApp(item.FullPath, Path.GetFileNameWithoutExtension(item.Name));
        if (item.IsDirectory) App.OpenFolderWindow(item.FullPath); else ShellUtil.Open(item.FullPath);
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        string q = SearchBox.Text;
        HideMenu();
        App.ShowHub(q);
    }

    // ------------------------------------------------------------------ tiles / footer

    private void Pinned_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement f || f.Tag is not PinTile tile) return;
        HideMenu();
        if (tile.IsApp) RememberApp(tile.Path, tile.Label);
        Launch(tile.Path, tile.Arguments);
    }

    // ------------------------------------------------------------------ pin editing in the menu (right-click, drag to reorder)

    private void Tile_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement f || f.Tag is not PinTile tile) return;
        e.Handled = true;
        var pins = AppSettings.Current.StartMenu.Pinned;
        int index = pins.FindIndex(p => p.Path == tile.Path && p.Label == tile.Label);
        if (index < 0) return;
        var menu = new ContextMenu();
        void Add(string header, Action act, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => act();
            menu.Items.Add(mi);
        }
        Add("Open", () => { HideMenu(); Launch(tile.Path, tile.Arguments); });
        if (tile.Exists) Add("Open file location", () => { HideMenu(); App.OpenFolderWindow(Path.GetDirectoryName(tile.Path.TrimEnd('\\')) ?? tile.Path, selectPath: tile.Path); });
        menu.Items.Add(new Separator());
        Add("Move to front", () => MovePin(index, 0), index > 0);
        Add("Move earlier", () => MovePin(index, index - 1), index > 0);
        Add("Move later", () => MovePin(index, index + 1), index < pins.Count - 1);
        menu.Items.Add(new Separator());
        Add("Unpin from Start", () => { pins.RemoveAt(index); SavePins(); });
        Add("Start menu settings…", () => { HideMenu(); App.ShowHub(null, "startmenu"); });
        OpenMenu(menu, f);
    }

    private void Folder_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement f || f.Tag is not PinTile tile || !tile.IsFolderShortcut) return;
        e.Handled = true;
        var menu = new ContextMenu();
        var open = new MenuItem { Header = "Open" }; open.Click += (_, _) => { HideMenu(); Launch(tile.Path, ""); }; menu.Items.Add(open);
        var remove = new MenuItem { Header = "Remove from Start" };
        remove.Click += (_, _) => { AppSettings.Current.StartMenu.WindowsFolders.Remove(tile.FolderName); SavePins(); };
        menu.Items.Add(remove);
        var settings = new MenuItem { Header = "Start menu settings…" }; settings.Click += (_, _) => { HideMenu(); App.ShowHub(null, "startmenu"); }; menu.Items.Add(settings);
        OpenMenu(menu, f);
    }

    private void OpenMenu(ContextMenu menu, FrameworkElement target)
    {
        _ignoreDeactivate = true;
        menu.Closed += (_, _) => { _ignoreDeactivate = false; if (IsVisible) Activate(); };
        menu.PlacementTarget = target; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint; menu.IsOpen = true;
    }

    private void MovePin(int from, int to)
    {
        var pins = AppSettings.Current.StartMenu.Pinned;
        if (from < 0 || from >= pins.Count) return;
        to = Math.Clamp(to, 0, pins.Count - 1);
        if (from == to) return;
        var p = pins[from]; pins.RemoveAt(from); pins.Insert(to, p);
        SavePins();
    }

    private void SavePins() { AppSettings.Current.Save(); BuildPinned(); }

    private Point _tileDragStart;
    private PinTile? _tileDragged;

    private void Tile_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _tileDragStart = e.GetPosition(this);
        _tileDragged = (sender as FrameworkElement)?.Tag as PinTile;
    }

    private void Tile_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _tileDragged == null || sender is not FrameworkElement f) return;
        var pos = e.GetPosition(this);
        if (Math.Abs(pos.X - _tileDragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(pos.Y - _tileDragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var tile = _tileDragged; _tileDragged = null;
        _ignoreDeactivate = true;
        try { Platform.UiWatchdog.Drag(() => DragDrop.DoDragDrop(f, new DataObject(typeof(PinTile), tile), DragDropEffects.Move)); }
        finally { _ignoreDeactivate = false; }
    }

    private void Tile_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(PinTile)) is not PinTile dragged || (sender as FrameworkElement)?.Tag is not PinTile target || ReferenceEquals(dragged, target)) return;
        var pins = AppSettings.Current.StartMenu.Pinned;
        int from = pins.FindIndex(p => p.Path == dragged.Path && p.Label == dragged.Label);
        int to = pins.FindIndex(p => p.Path == target.Path && p.Label == target.Label);
        if (from >= 0 && to >= 0) MovePin(from, to);
        e.Handled = true;
    }

    public static void Launch(string path, string args)
    {
        path = ShellUtil.TerminalTarget(path);
        switch (path)
        {
            case "::Hub": App.ShowHub(); return;
            case "::Explorer": App.OpenFolderWindow(); return;
            case "::ThisPC": App.OpenFolderWindow("::ThisPC"); return;
            case "::Home": App.OpenFolderWindow("::Home"); return;
        }
        if (AppEntry.IsStoreId(path)) { try { System.Diagnostics.Process.Start("explorer.exe", @"shell:AppsFolder\" + path); } catch (Exception ex) { Log.Warn("Launch failed for " + path + ": " + ex.Message); } return; }   // a Store app pinned from the Classic style
        // off the UI thread: on a sleeping hard drive the check and the launch wait for it to spin up
        var ui = Application.Current.Dispatcher;
        Task.Run(() =>
        {
            if (Directory.Exists(path)) { ui.BeginInvoke(() => App.OpenFolderWindow(path)); return; }
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ExpandEnvironmentVariables(path), args) { UseShellExecute = true, WorkingDirectory = ShellUtil.StartFolder(path) }); }   // .NET runs ShellExecute on its own STA thread
            catch (Exception ex) { Log.Warn("Launch failed for " + path + ": " + ex.Message); }
        });
    }

    private void User_Click(object sender, RoutedEventArgs e) { HideMenu(); if (KnownFolders.Profile is { } p) App.OpenFolderWindow(p); }
    private void Settings_Click(object sender, RoutedEventArgs e) { HideMenu(); App.ShowHub(null, "general"); }

    private void Power_Click(object sender, RoutedEventArgs e)
    {
        _ignoreDeactivate = true;
        var menu = new ContextMenu();
        foreach (var (label, act) in new[] { ("Lock", "lock"), ("Sleep", "sleep"), ("Hibernate", "hibernate"), ("Sign out", "signout"), ("Restart", "restart"), ("Shut down", "shutdown") })
        {
            var mi = new MenuItem { Header = label }; var a = act;
            mi.Click += (_, _) =>
            {
                HideMenu();
                if (a is "restart" or "shutdown" or "signout")
                {
                    if (MessageBox.Show($"{label} now?", "FileHub", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                }
                ShellUtil.Shutdown(a);
            };
            menu.Items.Add(mi);
        }
        menu.Closed += (_, _) => { _ignoreDeactivate = false; if (IsVisible) Activate(); };
        menu.PlacementTarget = (FrameworkElement)sender; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top; menu.IsOpen = true;
    }
}
