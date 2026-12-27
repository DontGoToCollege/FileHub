using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using FileHub.Core.Settings;
using FileHub.UI.Common;

namespace FileHub.UI.Start;

/// <summary>From Springboard's settings: pick, edit and save Classic Start menu themes; edits show on the menu live.</summary>
public sealed class StartThemeWindow : Window
{
    private StartTheme _working = StartTheme.BuiltIns[0];
    private readonly Dictionary<string, TextBox> _colourBoxes = new();
    private readonly ListBox _list = new() { DisplayMemberPath = "Name" };
    private readonly StackPanel _editor = new() { Margin = new Thickness(12, 0, 0, 0) };
    private readonly CheckBox _blur = new() { Content = "Blur what's behind the menu", Margin = new Thickness(0, 8, 0, 4) };
    private readonly Slider _corners = new() { Minimum = 0, Maximum = 20, Width = 200, HorizontalAlignment = HorizontalAlignment.Left, IsSnapToTickEnabled = true, TickFrequency = 1 };
    private readonly TextBox _newName = new() { Width = 160, Margin = new Thickness(0, 0, 6, 0) };
    private readonly Button _save = new() { Content = "Save", Padding = new Thickness(12, 3, 12, 3) };
    private readonly Button _delete = new() { Content = "Delete", Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _status = new() { Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private bool _loading;

    public StartThemeWindow()
    {
        Title = "Classic Start menu themes"; Width = 600; Height = 520; MinWidth = 480; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        FontFamily = (FontFamily)FindResource("UIFont"); FontSize = 13; UseLayoutRounding = true;

        var left = new DockPanel { Width = 160 };
        DockPanel.SetDock(_delete, Dock.Bottom);
        left.Children.Add(_delete);
        left.Children.Add(_list);
        var grid = new Grid { Margin = new Thickness(16) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(left);
        var scroll = new ScrollViewer { Content = _editor, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(scroll, 1);
        grid.Children.Add(scroll);
        Content = grid;

        BuildEditor();
        _list.SelectionChanged += (_, _) => Select();
        _delete.Click += (_, _) => DeleteTheme();
        Loaded += (_, _) => ThemeManager.ApplyToWindow(this);
        ScreenFit.Attach(this);
        Reload(AppSettings.Current.StartMenu.ClassicTheme);
    }

    private void Reload(string select)
    {
        _loading = true;
        var all = StartTheme.All();
        _list.ItemsSource = all;
        _list.SelectedItem = all.FirstOrDefault(t => t.Name == select) ?? all[0];
        _loading = false;
        Select();
    }

    private void Select()
    {
        if (_loading || _list.SelectedItem is not StartTheme t) return;
        _working = t.Copy(t.Name);
        var s = AppSettings.Current.StartMenu;
        if (s.ClassicTheme != t.Name) { s.ClassicTheme = t.Name; AppSettings.Current.Save(); }
        _loading = true;
        foreach (var (key, box) in _colourBoxes) box.Text = (string)typeof(StartTheme).GetProperty(key)!.GetValue(_working)!;
        _blur.IsChecked = _working.Blur;
        _corners.Value = _working.CornerRadius;
        _newName.Text = t.BuiltIn ? t.Name + " copy" : t.Name;
        _loading = false;
        _save.Content = t.BuiltIn ? "Save as new theme" : "Save";
        _delete.IsEnabled = !t.BuiltIn;
        App.ApplyClassicTheme(_working);
    }

    private void BuildEditor()
    {
        _editor.Children.Add(new TextBlock { Text = "Colours are #RRGGBB, or #AARRGGBB where AA is opacity (00 clear, FF solid).", TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Margin = new Thickness(0, 0, 0, 6) });
        (string key, string label)[] fields = { ("Background", "Menu background"), ("Panel", "Program list"), ("Foreground", "Text"), ("Accent", "Accent"), ("Hover", "Highlight") };
        foreach (var (key, label) in fields)
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var swatch = new Rectangle { Width = 22, Height = 22, Stroke = Brushes.Gray, Margin = new Thickness(6, 0, 0, 0) };
            var box = new TextBox { Width = 110, VerticalContentAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(box, label);
            box.TextChanged += (_, _) =>
            {
                var brush = StartTheme.Brush(box.Text.Trim());
                swatch.Fill = brush ?? Brushes.Transparent;
                box.BorderBrush = brush == null ? Brushes.Red : SystemColors.ControlDarkBrush;
                if (_loading || brush == null) return;
                typeof(StartTheme).GetProperty(key)!.SetValue(_working, box.Text.Trim());
                App.ApplyClassicTheme(_working);
            };
            DockPanel.SetDock(swatch, Dock.Right);
            DockPanel.SetDock(box, Dock.Right);
            row.Children.Add(swatch);
            row.Children.Add(box);
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            _colourBoxes[key] = box;
            _editor.Children.Add(row);
        }
        _blur.Click += (_, _) => { _working.Blur = _blur.IsChecked == true; App.ApplyClassicTheme(_working); };
        _editor.Children.Add(_blur);
        _editor.Children.Add(new TextBlock { Text = "Corner roundness", Margin = new Thickness(0, 6, 0, 2) });
        _corners.ValueChanged += (_, _) => { if (_loading) return; _working.CornerRadius = _corners.Value; App.ApplyClassicTheme(_working); };
        _editor.Children.Add(_corners);
        var preview = new Button { Content = "Show the menu", Padding = new Thickness(12, 3, 12, 3), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
        preview.Click += (_, _) => App.ToggleStartMenu();
        _editor.Children.Add(preview);
        _editor.Children.Add(new TextBlock { Text = "Theme name", Margin = new Thickness(0, 14, 0, 2) });
        var saveRow = new StackPanel { Orientation = Orientation.Horizontal };
        System.Windows.Automation.AutomationProperties.SetName(_newName, "Theme name");
        saveRow.Children.Add(_newName);
        saveRow.Children.Add(_save);
        _save.Click += (_, _) => SaveTheme();
        _editor.Children.Add(saveRow);
        _editor.Children.Add(_status);
    }

    private void SaveTheme()
    {
        string name = _newName.Text.Trim();
        if (name.Length == 0) { _status.Text = "Give the theme a name first."; return; }
        if (StartTheme.BuiltIns.Any(b => b.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) { _status.Text = "That name belongs to a built-in theme; pick another."; return; }
        var current = _list.SelectedItem as StartTheme;
        try
        {
            _working.Copy(name).Save();
            if (current is { BuiltIn: false } && current.Name != name) current.Delete();   // renaming one of your own replaces its file
            Reload(name);
            _status.Text = $"Saved theme \"{name}\".";
        }
        catch (Exception ex) { _status.Text = "Couldn't save the theme: " + ex.Message; }
    }

    private void DeleteTheme()
    {
        if (_list.SelectedItem is not StartTheme { BuiltIn: false } t) return;
        if (MessageBox.Show(this, $"Delete the theme \"{t.Name}\"?", "FileHub", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        t.Delete();
        Reload(StartTheme.BuiltIns[0].Name);
    }
}
