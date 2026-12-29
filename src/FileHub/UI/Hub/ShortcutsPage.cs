using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FileHub.Core.Keys;
using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.Platform;
using FileHub.UI.Common;

namespace FileHub.UI.Hub;

/// <summary>
/// Hub → Shortcuts: every action by the place it works in (<see cref="ShortcutList"/>), with a search, a box that says what a
/// key does, and reset per action, per place or all. Click a key, press the new ones and it's saved; the keys come through
/// FileHub's keyboard hook (as in Droner's key box), so Win combinations and a bare Win tap can be recorded too.
/// </summary>
public sealed class ShortcutsPage : UserControl, IRefreshablePage
{
    private const string Probe = "?";   // what _recording holds while the "what does it do" box listens
    private const string ProbeText = "Press a key to see what it does";

    private sealed record Line(ShortcutRow Row, string[] Ids, FrameworkElement Grid, TextBlock Note);   // Ids: where its keys are saved

    private readonly StackPanel _cards = new();
    private readonly TextBox _search = new() { Name = "ShortcutSearch", Width = 260, Padding = new Thickness(6, 5, 6, 5), Margin = new Thickness(0, 0, 8, 6) };
    private readonly Button _probe = new() { Name = "ShortcutProbe", Content = ProbeText, Margin = new Thickness(0, 0, 0, 6) };
    private readonly TextBlock _answer = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6), Visibility = Visibility.Collapsed };
    private readonly Dictionary<string, Button> _keys = new();   // by the id the keys are saved under: an action, "<id>~2", "sort.<field>"
    private readonly List<Line> _lines = new();
    private readonly List<(string Place, Button Title, FrameworkElement Header, FrameworkElement Card)> _places = new();
    private string _listed = "";
    private string? _recording;

    public ShortcutsPage()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var title = new TextBlock { Text = "Shortcuts" };
        title.SetResourceReference(StyleProperty, "Title");

        _search.ToolTip = "Find an action by its name, place or keys";
        System.Windows.Automation.AutomationProperties.SetName(_search, "Search shortcuts");
        var hint = new TextBlock { Text = "Search shortcuts", Margin = new Thickness(9, 0, 0, 6), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.55, IsHitTestVisible = false };
        var search = new Grid();
        search.Children.Add(_search); search.Children.Add(hint);
        _search.TextChanged += (_, _) => { hint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; Filter(); };
        _search.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && _search.Text.Length > 0) { _search.Clear(); e.Handled = true; } };

        _probe.ToolTip = "Click, then press keys: each one's actions are listed. Click again or press Tab to stop.";
        _probe.Click += (_, _) => { if (_recording == Probe) StopRecording(); else StartRecording(Probe); };
        Listen(_probe, Probe);

        var bar = new WrapPanel();
        bar.Children.Add(search); bar.Children.Add(_probe);
        foreach (var (name, text, fold) in new[] { ("ExpandShortcuts", "Expand all", false), ("CollapseShortcuts", "Collapse all", true) })
        {
            var all = new Button { Name = name, Content = text, Margin = new Thickness(8, 0, 0, 6) };
            all.Click += (_, _) => Fold(fold ? _places.Select(p => p.Place).ToList() : new List<string>());
            bar.Children.Add(all);
        }
        var header = new StackPanel { Margin = new Thickness(24, 20, 24, 0) };
        header.Children.Add(title); header.Children.Add(bar); header.Children.Add(_answer);

        var body = new StackPanel { Margin = new Thickness(24, 0, 24, 20) };
        var note = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = "Click a shortcut, then press the new keys: it's saved at once. Esc cancels. Two actions on the same keys in one place are " +
                   "marked in orange: give one of them other keys. The Start menu and Win+E ones work while those are switched on in Start menu. " +
                   "The Menus sections give an entry its own key inside menus; right-clicking the entry in a menu does the same. " +
                   "Some keys stay as they are: a text box keeps its editing keys (Ctrl+C, X, V, A, Z, Y), a menu keeps Esc, Enter, Space and the arrows, " +
                   "a dialog keeps Enter and Esc, and Windows keeps its own (Win+L, Ctrl+Alt+Del).",
        };
        note.SetResourceReference(StyleProperty, "Secondary");
        var resetAll = new Button { Name = "ResetAllShortcuts", Content = "Reset all to defaults", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0) };
        resetAll.Click += (_, _) => Reset(_lines, "all");
        body.Children.Add(note); body.Children.Add(_cards); body.Children.Add(resetAll);

        var page = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        page.Children.Add(header);
        page.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
        var narrow = new Grid();   // at most this wide, at the left, however wide the Hub is
        narrow.ColumnDefinitions.Add(new ColumnDefinition { MaxWidth = 808 });
        narrow.Children.Add(page);
        Content = narrow;
        Unloaded += (_, _) => { StopRecording(); _search.Clear(); _answer.Visibility = Visibility.Collapsed; };   // "Find a setting" skips hidden rows

        Build();
        Render();
        Filter();
        if (App.TestMode)
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
                Log.Info($"Shortcuts page: {_lines.Count} actions in {_places.Count} places, ready in {sw.ElapsedMilliseconds} ms: {string.Join(" ", _keys.Keys)}"));
    }

    // Sort options may have given another sort a key since the page was built
    public void RefreshPage()
    {
        if (Listed() != _listed) Build();
        Render();
        Filter();
    }

    private void Fold(List<string> places)
    {
        AppSettings.Current.General.FoldedShortcuts = places;
        AppSettings.Current.Save();
        Filter();
    }

    private static string Listed() => string.Join("|", SortFieldsNow().Concat(MenuCatalog.All(AppSettings.Current).Select(e => e.Key + " " + e.Label)));

    private static string[] SortFieldsNow() => SortFields.DefaultHotkeys().Keys.Union(AppSettings.Current.Explorer.SortHotkeys.Keys).ToArray();

    private void Build()
    {
        _cards.Children.Clear(); _keys.Clear(); _lines.Clear(); _places.Clear();
        _listed = Listed();
        foreach (var place in ShortcutList.Rows(SortFieldsNow(), MenuCatalog.All(AppSettings.Current)).GroupBy(r => r.Place))
        {
            string name = ShortcutList.PlaceName(place.Key);
            var rows = new StackPanel();
            foreach (var row in place) rows.Children.Add(BuildRow(row));
            var card = new Border { Child = rows };
            card.SetResourceReference(StyleProperty, "Card");

            var header = new DockPanel { Margin = new Thickness(0, 14, 0, 6) };
            if (place.Any(r => r.FixedKeys == null || !ActionTable.Unchangeable.ContainsKey(r.Id)))
            {
                var reset = new Button { Name = "ResetPlace_" + place.Key, Content = "Reset these", VerticalAlignment = VerticalAlignment.Bottom, ToolTip = "Back to the defaults: " + name };
                reset.Click += (_, _) => Reset(_lines.Where(l => l.Row.Place == place.Key), place.Key);
                DockPanel.SetDock(reset, Dock.Right);
                header.Children.Add(reset);
            }
            var label = new TextBlock { TextWrapping = TextWrapping.Wrap };
            label.SetResourceReference(StyleProperty, "SectionHeader");
            label.Margin = new Thickness(0);
            // the whole heading folds the section, remembered
            var title = new Button { Name = "Section_" + Safe(place.Key), Content = label, Tag = name, HorizontalAlignment = HorizontalAlignment.Left,
                                     VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 8, 0), ToolTip = "Show or hide: " + name };
            System.Windows.Automation.AutomationProperties.SetName(title, name);
            title.Click += (_, _) =>
            {
                var folded = AppSettings.Current.General.FoldedShortcuts;
                Fold(folded.Contains(place.Key) ? folded.Where(p => p != place.Key).ToList() : folded.Append(place.Key).ToList());
            };
            header.Children.Add(title);
            _cards.Children.Add(header); _cards.Children.Add(card);
            _places.Add((place.Key, title, header, card));
        }
    }

    private Grid BuildRow(ShortcutRow row)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });   // fixed, so the keys line up
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 72 });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var label = new TextBlock { Text = row.Label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 12, 3) };
        grid.Children.Add(label);

        var keys = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        string[] ids = row.FixedKeys == null ? SaveIds(row)
            : ActionTable.Unchangeable.ContainsKey(row.Id) ? [] : row.FixedKeys.Split(", ").Select((_, i) => $"fixed:{row.Id}#{i}").ToArray();
        Grid.SetColumn(keys, 1);
        grid.Children.Add(keys);
        if (ids.Length == 0)
        {
            var text = new TextBlock { Text = $"{row.Shown ?? string.Join(", ", row.FixedKeys!.Split(", ").Select(AreaKeys.KeyName))} (can't be changed: {ActionTable.Unchangeable[row.Id]})", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(13, 3, 0, 3), VerticalAlignment = VerticalAlignment.Center };
            text.SetResourceReference(StyleProperty, "Secondary");
            keys.Children.Add(text);
        }
        else
        {
            foreach (var id in ids)
            {
                var key = new Button { Name = "Keys_" + Safe(id), HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 3, 0, 3), ToolTip = "Click, then press the new keys (Esc cancels)" };
                key.Click += (_, _) => { if (_recording == id) StopRecording(); else StartRecording(id); };
                Listen(key, id);
                keys.Children.Add(_keys[id] = key);
            }
            var reset = new Button { Name = "Reset_" + Safe(row.Id), Content = "Reset", VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 3),
                                     ToolTip = row.Menu ? "Back to automatic" : "Back to " + (string.Join(" and ", ids.Select(DefaultOf).Where(d => d.Length > 0).Select(AreaKeys.KeyName)) is { Length: > 0 } d ? d : "no keys") };
            reset.Click += (_, _) => Reset(_lines.Where(l => l.Row == row), row.Id);
            Grid.SetColumn(reset, 2);
            grid.Children.Add(reset);
        }

        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4), Visibility = Visibility.Collapsed };
        Grid.SetRow(note, 1); Grid.SetColumnSpan(note, 3);
        grid.Children.Add(note);
        _lines.Add(new Line(row, ids, grid, note));
        return grid;
    }

    private static string Safe(string id) => new(id.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());   // as an x:Name

    // ------------------------------------------------------------------ keys and their defaults

    // a second key is saved as "<id>~2" (Shortcuts); a sort's first key is in Explorer.SortHotkeys
    private static bool IsSort(string id) => id.StartsWith("sort.", StringComparison.Ordinal) && !id.EndsWith("~2", StringComparison.Ordinal);
    private static bool IsMenu(string id) => id.StartsWith("menu:", StringComparison.Ordinal);
    private static bool IsFixed(string id) => id.StartsWith("fixed:", StringComparison.Ordinal);
    private static string FixedDefault(string id)
    {
        var at = id[6..].Split('#');
        return ActionTable.Defaults.First(a => a.Id == at[0] && a.Keys.Contains('=')).Keys.Split(',').Where(k => k.StartsWith('=')).ElementAt(int.Parse(at[1]))[1..];
    }

    private static string DefaultOf(string id) => IsFixed(id) ? FixedDefault(id) : IsMenu(id) ? "" : IsSort(id) ? SortFields.DefaultHotkeys().GetValueOrDefault(id[5..], "")
        : id.EndsWith("~2", StringComparison.Ordinal) ? Shortcuts.DefaultSecond(id[..^2]) : Shortcuts.Find(id).Default;
    private static string Get(string id) => IsFixed(id) ? AppSettings.Current.General.FixedKeys.GetValueOrDefault(id[6..]) ?? FixedDefault(id) : IsMenu(id) ? AppSettings.Current.General.MenuKeys.GetValueOrDefault(id[5..], "") : IsSort(id) ? AppSettings.Current.Explorer.SortHotkeys.GetValueOrDefault(id[5..], "") : Shortcuts.Get(id);
    private static string[] SaveIds(ShortcutRow row) => row.Menu ? [row.Id] :
        Shortcuts.DefaultSecond(row.Id).Length > 0 || AppSettings.Current.General.Shortcuts.ContainsKey(row.Id + "~2") ? [row.Id, row.Id + "~2"] : [row.Id];

    private static void Set(string id, string gesture)
    {
        if (IsMenu(id)) { MenuKeys.SetKey(id[5..], gesture); return; }
        if (IsFixed(id))
        {
            var moved = new Dictionary<string, string>(AppSettings.Current.General.FixedKeys);
            if (gesture == FixedDefault(id)) moved.Remove(id[6..]); else moved[id[6..]] = gesture;
            AppSettings.Current.General.FixedKeys = moved;
            return;
        }
        if (!IsSort(id)) { Shortcuts.Set(id, gesture); return; }
        var sorts = new Dictionary<string, string>(AppSettings.Current.Explorer.SortHotkeys);
        if (gesture.Length == 0) sorts.Remove(id[5..]); else sorts[id[5..]] = gesture;
        AppSettings.Current.Explorer.SortHotkeys = sorts;
    }

    private (ShortcutRow Row, string[] Keys)[] Current() =>
        _lines.Select(l => (l.Row, l.Ids.Length == 0 ? l.Row.FixedKeys!.Split(", ") : l.Ids.Select(Get).Where(k => k.Length > 0).ToArray())).ToArray();

    // ------------------------------------------------------------------ recording

    private void Listen(Button button, string target)
    {
        // the keys reach the window this way only when the keyboard hook isn't running (it swallows them first otherwise)
        button.PreviewKeyDown += (_, e) =>
        {
            if (_recording != target) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            e.Handled = true;
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
            Recorded(KeyInput.Modifiers, key);
        };
        button.LostKeyboardFocus += (_, _) => { if (_recording == target) StopRecording(); };
    }

    private void StartRecording(string target)
    {
        StopRecording();
        _recording = target;
        var button = target == Probe ? _probe : _keys[target];
        button.Focus();
        KeyDispatcher.Recorder = button;
        App.RecordShortcut(Recorded, target == Probe);
        Render();
    }

    private void StopRecording()
    {
        if (_recording == null) return;
        _recording = null;
        KeyDispatcher.Recorder = null;
        App.RecordShortcut(null);
        Render();
    }

    private void Recorded(ModifierKeys mods, Key key)
    {
        if (_recording is not { } id) return;
        string gesture = key == Key.None ? "Win" : ListEditorWindow.FormatGesture(mods, key);
        if (id == Probe)
        {
            if (gesture == "Tab") { StopRecording(); _probe.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)); return; }
            Tell(gesture, key is >= Key.NumPad0 and <= Key.NumPad9 ? ListEditorWindow.FormatGesture(mods, Key.D0 + (key - Key.NumPad0)) : null);
            App.RecordShortcut(Recorded, probing: true);   // and on to the next
            return;
        }
        StopRecording();
        if (key == Key.Escape && mods == ModifierKeys.None) return;
        var line = _lines.First(l => l.Ids.Contains(id));
        // a global shortcut swallows its keys everywhere, so a plain key would stop them typing in every program
        if (line.Row.Place == "global" && gesture != "Win" && (mods & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) == 0 && key is not (>= Key.F1 and <= Key.F24))
            Say(line, AreaKeys.KeyName(gesture) + " not used: shortcuts that work anywhere need Ctrl, Alt or Win (or an F key).", true);
        else if (gesture == "Win" && id != "start")
            Say(line, "Win alone only opens the Start menu.", true);
        else if (line.Row.Menu && gesture is "Enter" or "Space" or "Tab" or "Left" or "Right" or "Up" or "Down")
            Say(line, AreaKeys.KeyName(gesture) + " not used: it stays the menu's own.", true);
        else
        {
            Set(id, gesture);
            Saved(line.Row.Place == "global");
            if (!line.Row.Menu && Get(id).Length == 0) Say(line, AreaKeys.KeyName(gesture) + " not used: another action has these keys.", true);   // a second key's own default, taken meanwhile
            Log.Info($"Shortcuts: {id} = {gesture}{(line.Note.Text.Length > 0 ? " | " + line.Note.Text : "")}");
        }
    }

    private void Tell(string gesture, string? alt)
    {
        var hits = ShortcutList.Does(Current(), gesture, alt).ToList();
        var lines = hits.Select(r => $"{ShortcutList.PlaceName(r.Place)}: {r.Label}").ToList();
        // the settled rule: letters in a file list always jump to a name
        if (gesture.Replace("Shift+", "") is [var c] && char.IsLetterOrDigit(c)) lines.Add($"{ShortcutList.PlaceName("list")}: typing it jumps to a name");
        _answer.Text = lines.Count == 0 ? $"{AreaKeys.KeyName(gesture)} does nothing in FileHub." : $"{AreaKeys.KeyName(gesture)}\n{string.Join("\n", lines)}";
        _answer.Visibility = Visibility.Visible;
        if (App.TestMode) Log.Info($"Shortcuts probe {gesture}: {string.Join(" ", hits.Select(r => r.Id))}.");
    }

    private void Reset(IEnumerable<Line> lines, string what)
    {
        var reset = lines.Where(l => l.Ids.Length > 0).ToList();
        foreach (var id in reset.SelectMany(l => l.Ids)) if (IsMenu(id)) MenuKeys.SetKey(id[5..], null); else Set(id, DefaultOf(id));
        Saved(reset.Any(l => l.Row.Place == "global"));
        Log.Info($"Shortcuts: reset {what} ({reset.Count})");
    }

    private void Saved(bool global)
    {
        AppSettings.Current.Save();
        if (global) App.ApplySettings(); else App.RefreshAppKeys();
        Render();
    }

    // ------------------------------------------------------------------ what's shown

    private static void Say(Line line, string text, bool warning)
    {
        line.Note.Text = text;
        line.Note.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        line.Note.SetResourceReference(TextBlock.ForegroundProperty, warning ? "WarningBrush" : "TextSecondaryBrush");
    }

    private void Render()
    {
        foreach (var (id, button) in _keys)
        {
            string g = Get(id);
            bool auto = IsMenu(id) && !AppSettings.Current.General.MenuKeys.ContainsKey(id[5..]);
            button.Content = _recording == id ? "Press the keys now…" : auto ? "Automatic" : g.Length == 0 ? "Not set" : AreaKeys.KeyName(g);
            button.FontWeight = _recording == id ? FontWeights.SemiBold : FontWeights.Normal;
        }
        _probe.Content = _recording == Probe ? "Press any keys… (click again to stop)" : ProbeText;

        var rows = Current();
        for (int i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i];
            // a "=" key is only warned about once it has been moved
            bool fix = line.Row.FixedKeys != null;
            var others = rows[i].Keys.Where(k => line.Ids.Length > 0 && (!fix || !line.Row.FixedKeys!.Split(", ").Contains(k)))
                .Select(k => ShortcutList.Others(line.Row, k, rows, fix)).ToList();
            var clash = others.SelectMany(o => o.Clash).Distinct().ToList();
            var shared = others.SelectMany(o => o.Shared).Distinct().ToList();
            bool off = line.Row.Id == "hub" && !App.HubHotkeyRegistered;
            Say(line, clash.Count > 0 ? "Also used by: " + string.Join(", ", clash)
                : off ? "Not active (another program has these keys)"
                : shared.Count > 0 ? "Shared with: " + string.Join(", ", shared) + " (the more specific place wins)" : "", clash.Count > 0 || off);
        }
    }

    private void Filter()
    {
        var rows = Current();
        var found = new List<string>();
        var places = new HashSet<string>();
        for (int i = 0; i < _lines.Count; i++)
        {
            bool show = ShortcutList.Matches(rows[i].Row, rows[i].Keys.Concat(rows[i].Keys.Select(AreaKeys.KeyName)), _search.Text);
            _lines[i].Grid.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) { places.Add(rows[i].Row.Place); found.Add(rows[i].Row.Id); }
        }
        // a search opens what it finds, without changing what is folded
        var folded = AppSettings.Current.General.FoldedShortcuts;
        foreach (var (place, title, header, card) in _places)
        {
            bool open = _search.Text.Length > 0 || !folded.Contains(place);
            header.Visibility = places.Contains(place) ? Visibility.Visible : Visibility.Collapsed;
            card.Visibility = places.Contains(place) && open ? Visibility.Visible : Visibility.Collapsed;
            ((TextBlock)title.Content).Text = (open ? "▾ " : "▸ ") + (string)title.Tag;
        }
        if (App.TestMode && _search.Text.Length > 0) Log.Info($"Shortcuts search '{_search.Text}': {found.Count} of {_lines.Count}: {string.Join(" ", found)}.");
    }
}
