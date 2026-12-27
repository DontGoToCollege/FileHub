using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FileHub.Core.Search;
using FileHub.UI.Common;

namespace FileHub.UI.Hub;

/// <summary>
/// Hub → Search → Advanced sort, like Excel's Sort dialog: "Sort by" one column, "Then by" others where the first ties
/// (by type, then by size, then by name…). OK hands the levels back; the search engine sorts by all of them.
/// </summary>
public sealed class AdvancedSortWindow : Window
{
    private static readonly (string Label, SortKey Key)[] Columns =
    {
        ("Name", SortKey.Name), ("Folder (full path)", SortKey.Path), ("Size", SortKey.Size), ("Date modified", SortKey.Modified),
        ("Date created", SortKey.Created), ("Extension", SortKey.Extension), ("Type (folders first)", SortKey.Type),
    };

    private static (string Up, string Down) Orders(SortKey k) => k switch
    {
        SortKey.Size => ("Smallest to largest", "Largest to smallest"),
        SortKey.Modified or SortKey.Created => ("Oldest to newest", "Newest to oldest"),
        _ => ("A to Z", "Z to A"),
    };

    private readonly List<(SortKey Key, bool Desc)> _levels;
    private readonly StackPanel _rows = new();
    private readonly Action<List<(SortKey Key, bool Desc)>> _apply;

    public AdvancedSortWindow(IEnumerable<(SortKey Key, bool Desc)> levels, Action<List<(SortKey Key, bool Desc)>> apply)
    {
        _levels = levels.Where(l => l.Key != SortKey.None).ToList();
        if (_levels.Count == 0) _levels.Add((SortKey.Name, false));
        _apply = apply;
        Title = "Advanced sort";
        Width = 700; SizeToContent = SizeToContent.Height; MinWidth = 700; ResizeMode = ResizeMode.CanResizeWithGrip;
        ShowInTaskbar = false;
        FontFamily = (FontFamily)Application.Current.FindResource("UIFont"); FontSize = 13;
        SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");

        var intro = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12),
            Text = "Sort by one column, then by others for items that are the same in the first (for example: by type, then " +
                   "largest first, then by name). Levels are used from the top down.",
        };
        intro.SetResourceReference(StyleProperty, "Secondary");
        var add = new Button { Name = "AddLevel", Content = "+ Add level", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        add.Click += (_, _) => { _levels.Add((Columns.Select(c => c.Key).FirstOrDefault(k => _levels.All(l => l.Key != k), SortKey.Name), false)); Render(); };

        var clear = new Button { Content = "Clear sort", MinWidth = 90, ToolTip = "Back to the usual order (best matches first)" };
        clear.Click += (_, _) => { _apply(new()); Close(); };
        var ok = new Button { Name = "SortOk", Content = "OK", MinWidth = 90, IsDefault = true, Margin = new Thickness(8, 0, 0, 0) };
        ok.SetResourceReference(StyleProperty, "AccentButton");
        ok.Click += (_, _) => { _apply(_levels.ToList()); Close(); };
        var cancel = new Button { Name = "SortCancel", Content = "Cancel", MinWidth = 90, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) => Close();   // IsCancel closes only a window shown with ShowDialog; this one isn't
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { Close(); e.Handled = true; } };
        var buttons = new DockPanel { Margin = new Thickness(0, 16, 0, 0), LastChildFill = false };
        DockPanel.SetDock(clear, Dock.Left);
        DockPanel.SetDock(cancel, Dock.Right); DockPanel.SetDock(ok, Dock.Right);
        buttons.Children.Add(clear); buttons.Children.Add(cancel); buttons.Children.Add(ok);

        var card = new Border { Child = _rows };
        card.SetResourceReference(StyleProperty, "Card");
        var root = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
        root.Children.Add(intro); root.Children.Add(card); root.Children.Add(add); root.Children.Add(buttons);
        Content = root;
        Loaded += (_, _) => ThemeManager.ApplyToWindow(this);
        ScreenFit.Attach(this);
        Render();
    }

    private void Render()
    {
        _rows.Children.Clear();
        for (int i = 0; i < _levels.Count; i++) _rows.Children.Add(Row(i));
    }

    private FrameworkElement Row(int i)
    {
        var (key, desc) = _levels[i];
        var label = new TextBlock { Text = i == 0 ? "Sort by" : "Then by", Width = 70, VerticalAlignment = VerticalAlignment.Center };
        var column = new ComboBox { Width = 190, Margin = new Thickness(0, 0, 8, 0) };
        foreach (var c in Columns) column.Items.Add(c.Label);
        column.SelectedIndex = Math.Max(0, Array.FindIndex(Columns, c => c.Key == key));
        var order = new ComboBox { Width = 170 };
        var (up, down) = Orders(key);
        order.Items.Add(up); order.Items.Add(down);
        order.SelectedIndex = desc ? 1 : 0;
        column.SelectionChanged += (_, _) =>
        {
            var k = Columns[column.SelectedIndex].Key;
            // sizes and dates start biggest/newest first, as a column click does
            _levels[i] = (k, k is SortKey.Size or SortKey.Modified or SortKey.Created);
            Render();
        };
        order.SelectionChanged += (_, _) => _levels[i] = (_levels[i].Key, order.SelectedIndex == 1);

        var tools = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0) };
        Button Tool(string glyph, string tip, bool enabled, Action act)
        {
            var b = new Button { Content = glyph, FontSize = 12, Width = 30, Height = 30, ToolTip = tip, IsEnabled = enabled, Margin = new Thickness(2, 0, 0, 0) };
            b.SetResourceReference(StyleProperty, "IconButton");
            b.Click += (_, _) => { act(); Render(); };
            return b;
        }
        tools.Children.Add(Tool("", "Move up", i > 0, () => (_levels[i - 1], _levels[i]) = (_levels[i], _levels[i - 1])));
        tools.Children.Add(Tool("", "Move down", i < _levels.Count - 1, () => (_levels[i + 1], _levels[i]) = (_levels[i], _levels[i + 1])));
        tools.Children.Add(Tool("", "Copy level", true, () => _levels.Insert(i + 1, _levels[i])));
        tools.Children.Add(Tool("", "Delete level", _levels.Count > 1, () => _levels.RemoveAt(i)));

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
        row.Children.Add(label); row.Children.Add(column); row.Children.Add(order); row.Children.Add(tools);
        return row;
    }
}
