using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FileHub.Core.Settings;
using FileHub.UI.Common;

namespace FileHub.UI.Hub;

/// <summary>
/// Hub → Shortcuts: every rebindable key (<see cref="Shortcuts"/>). Click one, press the new keys and it's saved; the keys
/// come through FileHub's keyboard hook (as in Droner's key box), so Win combinations and a bare Win tap can be recorded too.
/// </summary>
public sealed class ShortcutsPage : UserControl
{
    private readonly Dictionary<string, (Button Keys, TextBlock Note)> _rows = new();
    private string? _recording;

    public ShortcutsPage()
    {
        var root = new StackPanel { Margin = new Thickness(24, 20, 24, 20), MaxWidth = 960, HorizontalAlignment = HorizontalAlignment.Left };
        var title = new TextBlock { Text = "Shortcuts" };
        title.SetResourceReference(StyleProperty, "Title");
        root.Children.Add(title);
        var note = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6),
            Text = "Click a shortcut, then press the new keys: it's saved at once. Esc cancels. Two actions on the same keys are " +
                   "marked in orange: give one of them other keys. The Start menu and Win+E ones work while those are switched on in Start menu.",
        };
        note.SetResourceReference(StyleProperty, "Secondary");
        root.Children.Add(note);

        foreach (var group in Shortcuts.All.GroupBy(d => d.Group))
        {
            var header = new TextBlock { Text = group.Key, Margin = new Thickness(0, 14, 0, 6) };
            header.SetResourceReference(StyleProperty, "SectionHeader");
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });   // fixed, so the keys line up across the cards
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foreach (var d in group)
            {
                int r = grid.RowDefinitions.Count;
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var label = new TextBlock { Text = d.Label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 12, 3) };
                var keys = new Button { HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 3, 8, 3), ToolTip = "Click, then press the new keys (Esc cancels)" };
                keys.Click += (_, _) => { if (_recording == d.Id) StopRecording(); else StartRecording(d.Id); };
                keys.PreviewKeyDown += (_, e) => Keys_PreviewKeyDown(d.Id, e);
                keys.LostKeyboardFocus += (_, _) => { if (_recording == d.Id) StopRecording(); };
                var reset = new Button { Content = "Reset", Margin = new Thickness(0, 3, 12, 3), ToolTip = "Back to " + d.Default };
                reset.Click += (_, _) => Save(d.Id, d.Default);
                var conflict = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
                conflict.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
                Grid.SetRow(label, r); Grid.SetRow(keys, r); Grid.SetRow(reset, r); Grid.SetRow(conflict, r);
                Grid.SetColumn(keys, 1); Grid.SetColumn(reset, 2); Grid.SetColumn(conflict, 3);
                grid.Children.Add(label); grid.Children.Add(keys); grid.Children.Add(reset); grid.Children.Add(conflict);
                _rows[d.Id] = (keys, conflict);
            }
            var card = new Border { Child = grid };
            card.SetResourceReference(StyleProperty, "Card");
            root.Children.Add(header); root.Children.Add(card);
        }

        var fixedHeader = new TextBlock { Text = "Fixed keys", Margin = new Thickness(0, 14, 0, 6) };
        fixedHeader.SetResourceReference(StyleProperty, "SectionHeader");
        var fixedText = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, LineHeight = 20,
            Text = "Ctrl+1…9  go to tab 1…9      Ctrl+Shift+1…6  icon size / view      Ctrl+Wheel  change icon size\n" +
                   "Alt+D  address bar      Ctrl+E  search box      Alt+Z  undo      F1  search syntax\n" +
                   "Shift+Right-click  extended Windows menu      Mouse back / forward buttons  back / forward\n" +
                   "Sort keys (Ctrl+Alt+1…6, Ctrl+Alt+PageUp/PageDown) are set in Folder views.",
        };
        fixedText.SetResourceReference(StyleProperty, "Secondary");
        var fixedCard = new Border { Child = fixedText };
        fixedCard.SetResourceReference(StyleProperty, "Card");
        var resetAll = new Button { Content = "Reset all to defaults", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0) };
        resetAll.Click += (_, _) => { foreach (var d in Shortcuts.All) Shortcuts.Set(d.Id, d.Default); Saved(global: true); };
        root.Children.Add(fixedHeader); root.Children.Add(fixedCard); root.Children.Add(resetAll);

        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Unloaded += (_, _) => StopRecording();
        Render();
    }

    private void StartRecording(string id)
    {
        StopRecording();
        _recording = id;
        _rows[id].Keys.Focus();
        App.RecordShortcut((mods, key) => Recorded(id, mods, key));
        Render();
    }

    private void StopRecording()
    {
        if (_recording == null) return;
        _recording = null;
        App.RecordShortcut(null);
        Render();
    }

    // the keys reach the window this way only when the keyboard hook isn't running (it swallows them first otherwise)
    private void Keys_PreviewKeyDown(string id, KeyEventArgs e)
    {
        if (_recording != id) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        e.Handled = true;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        Recorded(id, Keyboard.Modifiers, key);
    }

    private void Recorded(string id, ModifierKeys mods, Key key)
    {
        if (_recording != id) return;
        StopRecording();
        if (key == Key.Escape && mods == ModifierKeys.None) return;
        string gesture = key == Key.None ? "Win" : ListEditorWindow.FormatGesture(mods, key);
        var def = Shortcuts.Find(id);
        // a global shortcut swallows its keys everywhere, so a plain key would stop them typing in every program
        if (def.Group == Shortcuts.Global && gesture != "Win" && (mods & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) == 0 && key is not (>= Key.F1 and <= Key.F24))
        {
            _rows[id].Note.Text = gesture + " not used: shortcuts that work anywhere need Ctrl, Alt or Win (or an F key).";
            return;
        }
        if (gesture == "Win" && id != "start")
        {
            _rows[id].Note.Text = "Win alone only opens the Start menu.";
            return;
        }
        Save(id, gesture);
    }

    private void Save(string id, string gesture)
    {
        Shortcuts.Set(id, gesture);
        Saved(Shortcuts.Find(id).Group == Shortcuts.Global);
    }

    private void Saved(bool global)
    {
        AppSettings.Current.Save();
        if (global) App.ApplySettings();
        Render();
    }

    private void Render()
    {
        // every gesture in use, with what uses it (the sort keys from Folder views too)
        var uses = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        void Use(string g, string what) { if (g.Length == 0) return; if (!uses.TryGetValue(g, out var l)) uses[g] = l = new(); l.Add(what); }
        foreach (var d in Shortcuts.All) Use(Shortcuts.Get(d.Id), d.Label);
        foreach (var (k, g) in AppSettings.Current.Explorer.SortHotkeys) Use(g, k is "Ascending" or "Descending" ? "Sort " + k.ToLowerInvariant() : "Sort by " + k.ToLowerInvariant());

        foreach (var d in Shortcuts.All)
        {
            var (keys, note) = _rows[d.Id];
            string g = Shortcuts.Get(d.Id);
            keys.Content = _recording == d.Id ? "Press the keys now…" : g.Length == 0 ? "Not set" : g;
            keys.FontWeight = _recording == d.Id ? FontWeights.SemiBold : FontWeights.Normal;
            var others = uses.TryGetValue(g, out var l) ? l.Where(x => x != d.Label).ToList() : new();
            note.Text = others.Count > 0 ? "Also used by: " + string.Join(", ", others)
                : d.Id == "hub" && !App.HubHotkeyRegistered ? "Not active (another program has these keys)" : "";
        }
    }
}
