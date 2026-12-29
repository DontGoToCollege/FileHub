using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using FileHub.Core.Keys;
using FileHub.Core.Settings;
using FileHub.UI.Common;

namespace FileHub.UI.Hub;

public partial class HubWindow : Window, IKeySurface
{
    private readonly Dictionary<string, FrameworkElement> _pages = new();
    private string _current = "";

    public HubWindow()
    {
        InitializeComponent();
        Title = HubName.Text = "File Hub " + App.Version;
        ThemeManager.ApplyToWindow(this);
        ScreenFit.Attach(this);
        IndexingStatus.Subscribe(OnStatus);
        OnStatus();
        App.IndexControlChanged += SyncIndexToggles;
        SyncIndexToggles();
        Closing += (_, _) => { SaveCurrent(); AppSettings.Current.Save(); App.ApplySettings(); };
        Closed += (_, _) => { IndexingStatus.Unsubscribe(OnStatus); App.IndexControlChanged -= SyncIndexToggles; };
        Navigate("search");
    }

    private void OnStatus() => FileHub.Platform.UiWatchdog.Post(Dispatcher, () =>
    {
        IndexStatus.Text = IndexingStatus.IndexLine;
        ContentStatus.Text = IndexingStatus.PassLines;
    });

    public void Navigate(string page, string? query = null)
    {
        SaveCurrent();
        var ctl = Page(page);
        _current = page;
        Host.Content = ctl;
        foreach (var tb in FindToggles(this)) tb.IsChecked = (string?)tb.Tag == page;
        if (ctl is SearchPage sp) { if (query != null) sp.SetQuery(query); sp.FocusSearch(); }
        if (ctl is IRefreshablePage rp) rp.RefreshPage();
    }

    private FrameworkElement Page(string page)
    {
        if (!_pages.TryGetValue(page, out var ctl))
        {
            ctl = page switch
            {
                "index" => new IndexPage(),
                "contextmenu" => new ContextMenuPage(),
                "filetypes" => new FileTypesPage(),
                "defaultapps" => new DefaultAppsPage(),
                "dependencies" => new DependenciesPage(),
                "mediaviewer" => new MediaViewerPage(),
                "folders" => new FolderDefaultsPage(),
                "startmenu" => new StartMenuPage(),
                "migration" => new MigrationPage(),
                "general" => new GeneralPage(),
                "help" => new HelpPage(),
                "shortcuts" => new ShortcutsPage(),
                "taskbar" => new FileHub.UI.Taskbar.TaskbarSettingsPanel(),
                _ => new SearchPage(),
            };
            _pages[page] = ctl;
        }
        return ctl;
    }

    // ------------------------------------------------------------------ find a setting

    public sealed record SettingHit(string Text, string Where, string Page, string? Section, string Haystack);
    private List<SettingHit>? _settingIndex;

    /// <summary>The words of every settings page (built once, from the pages themselves: labels, headings, tooltips).</summary>
    private List<SettingHit> SettingIndex()
    {
        if (_settingIndex != null) return _settingIndex;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var list = new List<SettingHit>();
        foreach (var tb in FindToggles(NavButtons))
        {
            if (tb.Tag is not string page || page is "search" or "help") continue;
            string pageName = (tb.Content as Panel)?.Children.OfType<TextBlock>().LastOrDefault()?.Text ?? page;
            var ctl = Page(page);
            if (ctl is FileHub.UI.Taskbar.TaskbarSettingsPanel tp)
                foreach (var (sec, el) in tp.AllSections()) Collect(el, pageName + " › " + sec, page, sec);
            else Collect(ctl, pageName, page, null);
        }
        void Collect(DependencyObject root, string where, string page, string? section)
        {
            var seen = new HashSet<string>();
            foreach (var (text, tip) in Words(root))
                if (seen.Add(text)) list.Add(new SettingHit(text.Length > 110 ? text[..107] + "…" : text, where, page, section, (text + " " + tip + " " + where).ToLowerInvariant()));
        }
        Platform.Log.Info($"Settings search: {list.Count} entries from the Hub's pages in {sw.ElapsedMilliseconds} ms");
        return _settingIndex = list;
    }

    private static string? TextOf(object o) => o switch
    {
        TextBlock t => t.Text,
        ContentControl { Content: string s } => s,
        HeaderedItemsControl { Header: string h } => h,
        _ => null,
    };

    private static IEnumerable<(string Text, string Tip)> Words(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is UIElement { Visibility: Visibility.Collapsed }) continue;
            if (child is FrameworkElement { Name: var name } && name.EndsWith("Status", StringComparison.Ordinal)) continue;   // live status lines, not settings
            var text = TextOf(child)?.Trim();
            if (text is { Length: >= 3 } && text.Any(char.IsLetter)) yield return (text, (child as FrameworkElement)?.ToolTip as string ?? "");
            foreach (var x in Words(child)) yield return x;
        }
    }

    private void SettingsSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        string q = SettingsSearch.Text.Trim().ToLowerInvariant();
        SettingsSearchHint.Visibility = SettingsSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool searching = q.Length > 0;
        NavButtons.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
        if (!searching) { SettingsResults.Visibility = SettingsNone.Visibility = Visibility.Collapsed; return; }
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hits = SettingIndex().Where(h => words.All(h.Haystack.Contains)).Take(60).ToList();
        SettingsResults.ItemsSource = hits;
        SettingsResults.Visibility = hits.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SettingsNone.Visibility = hits.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SettingsSearch_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { SettingsSearch.Clear(); e.Handled = true; }
        else if (e.Key == Key.Enter && SettingsResults.Items.Count > 0) { OpenSetting((SettingHit)SettingsResults.Items[0]); e.Handled = true; }
        else if (e.Key == Key.Down && SettingsResults.Items.Count > 0)
        {
            SettingsResults.SelectedIndex = 0;
            (SettingsResults.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus();
            e.Handled = true;
        }
    }

    private void SettingsResults_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && SettingsResults.SelectedItem is SettingHit h) OpenSetting(h);
    }

    /// <summary>Opens the setting's page (and Taskbar section) and outlines the setting for a moment.</summary>
    private void OpenSetting(SettingHit h)
    {
        Navigate(h.Page);
        if (h.Section != null && Host.Content is FileHub.UI.Taskbar.TaskbarSettingsPanel tp) tp.ShowSection(h.Section);
        Dispatcher.BeginInvoke(() =>
        {
            if (Host.Content is not DependencyObject root) return;
            var target = Find(root);
            if (target == null) return;
            target.BringIntoView();
            if (System.Windows.Documents.AdornerLayer.GetAdornerLayer(target) is { } layer)
            {
                var a = new FlashAdorner(target);
                layer.Add(a);
                var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
                t.Tick += (_, _) => { t.Stop(); layer.Remove(a); };
                t.Start();
            }
        }, System.Windows.Threading.DispatcherPriority.Loaded);

        FrameworkElement? Find(DependencyObject d)
        {
            foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>())
            {
                var text = TextOf(c)?.Trim();
                if (text != null && (text == h.Text || h.Text.EndsWith('…') && text.StartsWith(h.Text[..^1])) && c is FrameworkElement fe) return fe;
                if (Find(c) is { } f) return f;
            }
            return null;
        }
    }

    private sealed class FlashAdorner : System.Windows.Documents.Adorner
    {
        public FlashAdorner(UIElement e) : base(e) => IsHitTestVisible = false;
        protected override void OnRender(System.Windows.Media.DrawingContext dc)
        {
            var accent = TryFindResource("AccentBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.DodgerBlue;
            var fill = accent.Clone(); fill.Opacity = 0.18;
            var r = new Rect(-6, -3, AdornedElement.RenderSize.Width + 12, AdornedElement.RenderSize.Height + 6);
            dc.DrawRoundedRectangle(fill, new System.Windows.Media.Pen(accent, 1.5), r, 5, 5);
        }
    }

    private void SaveCurrent()
    {
        if (_pages.TryGetValue(_current, out var ctl) && ctl is ISavablePage sp) sp.SavePage();
    }

    private static IEnumerable<ToggleButton> FindToggles(DependencyObject root)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (c is ToggleButton t && t.Tag is string) yield return t;
            foreach (var x in FindToggles(c)) yield return x;
        }
    }

    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton t && t.Tag is string page) Navigate(page);
    }

    private void OpenExplorer_Click(object sender, RoutedEventArgs e) => App.ShowExplorer();



    private void SyncIndexToggles()
    {
        PauseToggle.IsChecked = App.IndexingPaused;
        RealTimeToggle.IsChecked = App.RealTimeIndexing;
    }

    private void PauseToggle_Click(object sender, RoutedEventArgs e) => App.SetIndexingPaused(PauseToggle.IsChecked == true);
    private void RealTimeToggle_Click(object sender, RoutedEventArgs e) => App.SetRealTimeIndexing(RealTimeToggle.IsChecked == true);

    static HubWindow() => KeyDispatcher.Install();

    private SearchPage? ShownSearch => _current == "search" ? Host.Content as SearchPage : null;

    /// <summary>--menu open hub (test mode): the menu of the picked results.</summary>
    internal void TestResultsMenu() => ShownSearch?.TestContextMenu();

    /// <summary>The window's own keys go first, then the settings results' or the search results' list.</summary>
    public IReadOnlyList<string> KeyStack()
    {
        var stack = new List<string>(5);
        var search = ShownSearch;
        if (search != null) stack.Add("searchpage");
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox) stack.Add("text");
        stack.Add("hub");
        if (SettingsResults.IsKeyboardFocusWithin) stack.Add("settingsresults");
        if (search?.Results.Inner.IsKeyboardFocusWithin == true) stack.Add("list");
        return stack;
    }

    public Area? KeyArea() => Area.Hub;

    // the Explorer's own list actions: a Hub result has no tab to open in and nothing to compress beside
    private static readonly HashSet<string> ExplorerOnly = new() { "opentab", "openwith", "openterminal", "openhub", "compress", "showinexplorer", "pin" };

    public KeyResult RunKey(KeyAction action, string gesture, bool repeat)
    {
        if (ExplorerOnly.Contains(action.Id)) return KeyResult.NotHere;
        static KeyResult If(bool used) => used ? KeyResult.Used : KeyResult.NotHere;
        var search = ShownSearch;
        switch (action.Id)
        {
            case "hubsearch": Navigate("search"); return KeyResult.Used;
            case "hubhelp": Navigate("help"); return KeyResult.Used;
            case "hubclear": return If(search?.HandleEscape() == true);
            case "openfolder": return If(search?.OpenResultFolder() == true);
            case "settingsopen": if (SettingsResults.SelectedItem is not SettingHit h) return KeyResult.NotHere; OpenSetting(h); return KeyResult.Used;
            case "settingsback": SettingsSearch.Clear(); SettingsSearch.Focus(); return KeyResult.Used;
        }
        return action.Place == "list" && search != null ? search.Results.RunKey(action, gesture, repeat) : KeyResult.NotHere;
    }
}

public interface ISavablePage { void SavePage(); }
public interface IRefreshablePage { void RefreshPage(); }
