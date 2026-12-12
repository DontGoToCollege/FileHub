using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using FileHub.Core.Settings;
using FileHub.Core.Shell;

namespace FileHub.UI.Hub;

public partial class StartMenuPage : UserControl, ISavablePage
{
    private readonly ObservableCollection<PinnedItem> _pins;
    private static readonly string[] FolderNames = { "Desktop", "Documents", "Downloads", "Pictures", "Music", "Videos", "This PC" };

    public StartMenuPage()
    {
        InitializeComponent();
        var s = AppSettings.Current.StartMenu;
        ReplaceWin.IsChecked = s.ReplaceWinKey; ReplaceWinE.IsChecked = s.ReplaceWinE; ReplaceStartButton.IsChecked = s.ReplaceStartButton;
        ExplorerHelperCheck.IsChecked = s.ExplorerHelper;
        LoadThemes(s.ClassicTheme);
        try
        {
            CombineCombo.SelectedIndex = (int)Tweaks.CombineButtons; SmallButtonsCombo.SelectedIndex = (int)Tweaks.SmallTaskbarButtons;
            AlignLeftCheck.IsChecked = Tweaks.AlignLeft; ClassicMenuCheck.IsChecked = Tweaks.ClassicContextMenu;
        }
        catch (Exception ex) { TweaksStatus.Text = "Couldn't read Windows' settings: " + ex.Message; }
        foreach (ComboBoxItem ci in PositionCombo.Items) if ((string)ci.Tag == s.Position.ToString()) PositionCombo.SelectedItem = ci;
        MaxResultsBox.Text = s.MaxSearchResults.ToString(); WebSearchBox.Text = s.WebSearchUrl;
        SearchContent.IsChecked = s.SearchContent; PowerButtons.IsChecked = s.ShowPowerButtons; UserName.IsChecked = s.ShowUserName; RecentApps.IsChecked = s.ShowRecentApps;
        foreach (var f in FolderNames) FolderChecks.Children.Add(new CheckBox { Content = f, IsChecked = s.WindowsFolders.Contains(f), Margin = new Thickness(0, 0, 16, 4) });
        _pins = new ObservableCollection<PinnedItem>(s.Pinned);
        Renumber();
        _pins.CollectionChanged += (_, _) => PinsChanged();
        Grid.CellEditEnding += (_, _) => PinsChanged();
        Grid.ItemsSource = _pins;
        LoadLayout(s.Style.ToString(), s.TileSize.ToString(), s.SearchAtBottom, s.MenuWidth, s.MenuHeight, s.ShowFolders);
    }

    private void LoadLayout(string style, string tileSize, bool searchAtBottom, int width, int height, bool showFolders)
    {
        Select(StyleCombo, style); Select(TileSizeCombo, tileSize); Select(SearchPosCombo, searchAtBottom ? "Bottom" : "Top");
        MenuWidthBox.Text = width.ToString(); MenuHeightBox.Text = height.ToString();
        ShowFoldersCheck.IsChecked = showFolders;
    }

    private static void Select(ComboBox combo, string tag) { foreach (ComboBoxItem ci in combo.Items) if ((string)ci.Tag == tag) combo.SelectedItem = ci; }
    private static string? TagOf(ComboBox combo) => (combo.SelectedItem as ComboBoxItem)?.Tag as string;

    private void ResetLayout_Click(object sender, RoutedEventArgs e) => LoadLayout("Classic", "Medium", false, 640, 700, true);

    public void SavePage()
    {
        Grid.CommitEdit(DataGridEditingUnit.Row, true);
        var s = AppSettings.Current.StartMenu;
        s.ReplaceWinKey = ReplaceWin.IsChecked == true; s.ReplaceWinE = ReplaceWinE.IsChecked == true; s.ReplaceStartButton = ReplaceStartButton.IsChecked == true;
        s.ExplorerHelper = ExplorerHelperCheck.IsChecked == true;
        if (ThemeCombo.SelectedItem is StartTheme th) s.ClassicTheme = th.Name;
        if (PositionCombo.SelectedItem is ComboBoxItem ci && Enum.TryParse<StartMenuPosition>((string)ci.Tag, out var p)) s.Position = p;
        if (int.TryParse(MaxResultsBox.Text, out int n)) s.MaxSearchResults = Math.Clamp(n, 3, 30);
        s.WebSearchUrl = WebSearchBox.Text.Trim();
        s.SearchContent = SearchContent.IsChecked == true; s.ShowPowerButtons = PowerButtons.IsChecked == true; s.ShowUserName = UserName.IsChecked == true; s.ShowRecentApps = RecentApps.IsChecked == true;
        s.WindowsFolders = FolderChecks.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Content).ToList();
        s.Pinned = _pins.ToList();
        if (Enum.TryParse<StartMenuStyle>(TagOf(StyleCombo), out var style)) s.Style = style;
        if (Enum.TryParse<StartTileSize>(TagOf(TileSizeCombo), out var size)) s.TileSize = size;
        s.SearchAtBottom = TagOf(SearchPosCombo) == "Bottom";
        if (int.TryParse(MenuWidthBox.Text, out int w)) s.MenuWidth = w;
        if (int.TryParse(MenuHeightBox.Text, out int h)) s.MenuHeight = h;
        s.ShowFolders = ShowFoldersCheck.IsChecked == true;
        AppSettings.Current.Save();
        App.ApplySettings();
    }

    private void LoadThemes(string select)
    {
        var all = StartTheme.All();
        ThemeCombo.ItemsSource = all;
        ThemeCombo.SelectedItem = all.FirstOrDefault(t => t.Name == select) ?? all[0];
    }

    private void EditThemes_Click(object sender, RoutedEventArgs e)
    {
        SavePage();
        new FileHub.UI.Start.StartThemeWindow { Owner = Window.GetWindow(this) }.ShowDialog();
        LoadThemes(AppSettings.Current.StartMenu.ClassicTheme);   // the editor saves the theme it ends on
    }

    /// <summary>Writes Windows' taskbar/Explorer values that changed and restarts Explorer so they take effect.</summary>
    private async void ApplyTweaks_Click(object sender, RoutedEventArgs e)
    {
        bool restart = false;
        try
        {
            if (CombineCombo.SelectedIndex >= 0 && (Tweaks.Combine)CombineCombo.SelectedIndex != Tweaks.CombineButtons) { Tweaks.CombineButtons = (Tweaks.Combine)CombineCombo.SelectedIndex; restart = true; }
            if (SmallButtonsCombo.SelectedIndex >= 0 && (Tweaks.SmallButtons)SmallButtonsCombo.SelectedIndex != Tweaks.SmallTaskbarButtons) { Tweaks.SmallTaskbarButtons = (Tweaks.SmallButtons)SmallButtonsCombo.SelectedIndex; restart = true; }
            if (AlignLeftCheck.IsChecked != Tweaks.AlignLeft) { Tweaks.AlignLeft = AlignLeftCheck.IsChecked == true; restart = true; }
            if (ClassicMenuCheck.IsChecked != Tweaks.ClassicContextMenu) { Tweaks.ClassicContextMenu = ClassicMenuCheck.IsChecked == true; restart = true; }
        }
        catch (Exception ex) { TweaksStatus.Text = "Couldn't save a setting: " + ex.Message; return; }
        if (!restart) { TweaksStatus.Text = "Nothing changed."; return; }
        ApplyTweaksBtn.IsEnabled = false;
        TweaksStatus.Text = "Restarting Explorer…";
        await Task.Run(Tweaks.RestartExplorer);
        ApplyTweaksBtn.IsEnabled = true;
        TweaksStatus.Text = "Saved, and Explorer restarted.";
    }

    private void Preview_Click(object sender, RoutedEventArgs e) { SavePage(); App.ToggleStartMenu(); }
    private void Add_Click(object sender, RoutedEventArgs e) { var p = new PinnedItem { Label = "New shortcut" }; _pins.Add(p); Grid.SelectedItem = p; }
    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Programs and shortcuts|*.exe;*.lnk;*.bat;*.cmd|All files|*.*" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        if (Grid.SelectedItem is PinnedItem sel) { sel.Path = dlg.FileName; if (string.IsNullOrWhiteSpace(sel.Label) || sel.Label == "New shortcut") sel.Label = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName); }
        else _pins.Add(new PinnedItem { Label = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName), Path = dlg.FileName });
    }
    /// <summary>StartIsBack, like Windows 7's Start menu, keeps its pins as shortcuts in one folder, in the order kept
    /// in Explorer's StartPage2\Favorites (a binary list that holds the shortcuts' names).</summary>
    private static List<string> StartIsBackPins()
    {
        string dir = Environment.ExpandEnvironmentVariables(@"%APPDATA%\Microsoft\Internet Explorer\Quick Launch\User Pinned\StartMenu");
        if (!System.IO.Directory.Exists(dir)) return new();
        string even = "", odd = "";
        try
        {
            if (Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartPage2")?.GetValue("Favorites") is byte[] b && b.Length > 1)
            { even = System.Text.Encoding.Unicode.GetString(b); odd = System.Text.Encoding.Unicode.GetString(b, 1, b.Length - 1); }
        }
        catch { }
        int Rank(string f)
        {
            string n = System.IO.Path.GetFileName(f);
            int a = even.IndexOf(n, StringComparison.OrdinalIgnoreCase), c = odd.IndexOf(n, StringComparison.OrdinalIgnoreCase);
            return a < 0 && c < 0 ? int.MaxValue : a < 0 ? c : c < 0 ? a : Math.Min(a, c);
        }
        return System.IO.Directory.GetFiles(dir, "*.lnk").OrderBy(Rank).ThenBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void ImportStartIsBack_Click(object sender, RoutedEventArgs e)
    {
        var found = StartIsBackPins();
        if (found.Count == 0) { MessageBox.Show(Window.GetWindow(this), "No StartIsBack pins were found.", "Import from StartIsBack"); return; }
        // copies, so unpinning in StartIsBack (which deletes its shortcut) doesn't break FileHub's pin
        string to = System.IO.Path.Combine(Platform.Paths.DataDir, "Pins");
        System.IO.Directory.CreateDirectory(to);
        int added = 0;
        foreach (var lnk in found)
        {
            string copy = System.IO.Path.Combine(to, System.IO.Path.GetFileName(lnk));
            if (_pins.Any(p => string.Equals(p.Path, copy, StringComparison.OrdinalIgnoreCase))) continue;
            try { System.IO.File.Copy(lnk, copy, overwrite: true); } catch (Exception ex) { Platform.Log.Warn($"Import pin {lnk}: {ex.Message}"); continue; }
            _pins.Add(new PinnedItem { Label = System.IO.Path.GetFileNameWithoutExtension(lnk), Path = copy });
            added++;
        }
        SavePage();
        MessageBox.Show(Window.GetWindow(this), added == 0 ? "All of StartIsBack's pins are already here." : $"Added {added} of StartIsBack's {found.Count} pins at the end of the list.", "Import from StartIsBack");
    }

    private void Renumber() { for (int i = 0; i < _pins.Count; i++) _pins[i].Order = i + 1; }

    private bool _savePending;
    /// <summary>Every change to the list saves at once (one save per burst), so the Start menu shows it
    /// without leaving this page first.</summary>
    private void PinsChanged()
    {
        Renumber();
        if (_savePending) return;
        _savePending = true;
        Dispatcher.InvokeAsync(() =>
        {
            _savePending = false;
            AppSettings.Current.StartMenu.Pinned = _pins.ToList();
            AppSettings.Current.Save();
            App.RefreshPins();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private List<PinnedItem> SelectedPins() => Grid.SelectedItems.OfType<PinnedItem>().ToList();

    private void Remove_Click(object sender, RoutedEventArgs e) { foreach (var p in SelectedPins()) _pins.Remove(p); }
    private void Up_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);
    private void Down_Click(object sender, RoutedEventArgs e) => MoveSelected(1);

    /// <summary>Moves every selected pin one place together; a selected block already at the end stays put.</summary>
    private void MoveSelected(int dir)
    {
        var sel = SelectedPins();
        if (sel.Count == 0) return;
        // nearest the edge first, so each one steps past an unselected neighbour only
        foreach (int i in sel.Select(p => _pins.IndexOf(p)).OrderBy(i => i * -dir))
        {
            int j = i + dir;
            if (j >= 0 && j < _pins.Count && !sel.Contains(_pins[j])) _pins.Move(i, j);
        }
        Grid.SelectedItems.Clear();
        foreach (var p in sel) Grid.SelectedItems.Add(p);
        Grid.ScrollIntoView(dir < 0 ? sel.MinBy(_pins.IndexOf)! : sel.MaxBy(_pins.IndexOf)!);
    }
    private void TaskbarSettings_Click(object sender, RoutedEventArgs e) => FileHub.UI.Taskbar.TaskbarSettingsWindow.Open();
}
