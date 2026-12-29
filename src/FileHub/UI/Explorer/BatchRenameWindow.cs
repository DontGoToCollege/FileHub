using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FileHub.UI.Common;

namespace FileHub.UI.Explorer;

/// <summary>Renames many files at once: find/replace (optionally regex), a name pattern with a counter, case and extension,
/// previewed row by row; runs as one shell operation (one Undo).</summary>
public sealed class BatchRenameWindow : Window
{
    private readonly List<string> _paths;
    private readonly TextBox _find = new(), _replace = new(), _pattern = new() { Text = "{name}" }, _start = new() { Text = "1", Width = 60 },
        _digits = new() { Text = "1", Width = 40 }, _ext = new() { Width = 100 };
    private readonly CheckBox _regex = new() { Content = "Regular expression", Margin = new Thickness(0, 4, 0, 0) };
    private readonly ComboBox _case = new() { Width = 140, ItemsSource = new[] { "Keep case", "lowercase", "UPPERCASE", "Title Case" }, SelectedIndex = 0 };
    private readonly ListView _preview = new();
    private readonly TextBlock _error = new() { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Button _ok = new() { Content = "Rename", IsDefault = true, MinWidth = 90 };
    private List<(string From, string To)> _plan = new();

    public BatchRenameWindow(IReadOnlyList<string> paths)
    {
        _paths = paths.ToList();
        Title = $"Rename {_paths.Count} items"; Width = 760; Height = 640; MinWidth = 520; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        FontFamily = (FontFamily)FindResource("UIFont"); FontSize = 13; UseLayoutRounding = true;

        var form = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        form.ColumnDefinitions.Add(new ColumnDefinition());
        void Row(string label, UIElement el, string? hint = null)
        {
            int r = form.RowDefinitions.Count;
            form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 12, 4) };
            Grid.SetRow(l, r); form.Children.Add(l);
            var host = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
            host.Children.Add(el);
            if (hint != null) host.Children.Add(new TextBlock { Text = hint, Opacity = 0.65, FontSize = 12, Margin = new Thickness(0, 2, 0, 0) });
            Grid.SetRow(host, r); Grid.SetColumn(host, 1); form.Children.Add(host);
        }
        var findBox = new StackPanel(); findBox.Children.Add(_find); findBox.Children.Add(_regex);
        Row("Find", findBox);
        Row("Replace with", _replace, "With a regular expression, $1 $2… insert the matched groups.");
        Row("New name", _pattern, "{name} = the name (after Find/Replace, without extension), {n} = the counter. Example: Holiday {n}");
        var counter = new StackPanel { Orientation = Orientation.Horizontal };
        counter.Children.Add(_start);
        counter.Children.Add(new TextBlock { Text = "digits", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 6, 0) });
        counter.Children.Add(_digits);
        Row("Counter starts at", counter);
        var misc = new StackPanel { Orientation = Orientation.Horizontal };
        misc.Children.Add(_case);
        misc.Children.Add(new TextBlock { Text = "New extension", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 6, 0) });
        misc.Children.Add(_ext);
        misc.Children.Add(new TextBlock { Text = "(blank keeps it)", Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
        Row("Case", misc);

        var grid = new GridView();
        grid.Columns.Add(new GridViewColumn { Header = "Current name", Width = 330, DisplayMemberBinding = new System.Windows.Data.Binding("Item1") });
        grid.Columns.Add(new GridViewColumn { Header = "New name", Width = 330, DisplayMemberBinding = new System.Windows.Data.Binding("Item2") });
        _preview.View = grid;

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
        buttons.Children.Add(_ok); buttons.Children.Add(cancel);
        _ok.Click += (_, _) => DialogResult = true;

        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(form, Dock.Top); root.Children.Add(form);
        DockPanel.SetDock(buttons, Dock.Bottom); root.Children.Add(buttons);
        DockPanel.SetDock(_error, Dock.Bottom); root.Children.Add(_error);
        root.Children.Add(_preview);
        Content = root;

        foreach (var tb in new[] { _find, _replace, _pattern, _start, _digits, _ext }) tb.TextChanged += (_, _) => Update();
        _regex.Click += (_, _) => Update();
        _case.SelectionChanged += (_, _) => Update();
        Loaded += (_, _) => { ThemeManager.ApplyToWindow(this); _find.Focus(); };
        ScreenFit.Attach(this);
        Update();
    }

    /// <summary>The (old path, new path) pairs whose name actually changes; valid only when the Rename button is enabled.</summary>
    public IReadOnlyList<(string From, string To)> Plan => _plan;

    private void Update()
    {
        var rows = new List<(string, string)>();
        var plan = new List<(string, string)>();
        string? error = null;
        Regex? rx = null;
        if (_regex.IsChecked == true && _find.Text.Length > 0)
        {
            try { rx = new Regex(_find.Text, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200)); }
            catch (ArgumentException ex) { error = "Find: " + ex.Message; }
        }
        int.TryParse(_start.Text, out int n);
        int.TryParse(_digits.Text, out int digits);
        digits = Math.Clamp(digits, 1, 9);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var olds = new HashSet<string>(_paths, StringComparer.OrdinalIgnoreCase);
        foreach (var path in _paths)
        {
            string name = Path.GetFileName(path.TrimEnd('\\'));
            string newName = error == null ? NewName(name, ExplorerTab.FolderExists(path), rx, n++, digits) : name;
            rows.Add((name, newName));
            if (error != null) continue;
            string dest = Path.Combine(Path.GetDirectoryName(path.TrimEnd('\\')) ?? "", newName);
            if (newName.Length == 0 || newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || newName.EndsWith('.') || newName.EndsWith(' '))
                error = $"\"{newName}\" is not a valid name.";
            else if (!taken.Add(dest)) error = $"Two items would both be named \"{newName}\".";
            else if (!string.Equals(dest, path, StringComparison.OrdinalIgnoreCase) && olds.Contains(dest))
                error = $"\"{newName}\" is the current name of another selected item (the shell renames one at a time): rename in two steps.";
            else if (!string.Equals(dest, path, StringComparison.OrdinalIgnoreCase) && Taken(dest))
                error = $"\"{newName}\" already exists in that folder.";
            else if (!string.Equals(dest, path, StringComparison.Ordinal)) plan.Add((path, dest));
        }
        _preview.ItemsSource = rows;
        _plan = plan;
        _error.Text = error ?? (plan.Count == 0 ? "Nothing would change yet." : $"{plan.Count} of {_paths.Count} items will be renamed.");
        _error.Foreground = error != null ? Brushes.IndianRed : (Brush)FindResource("TextBrush");
        _ok.IsEnabled = error == null && plan.Count > 0;
    }

    // a sleeping drive answers from the index: only the Rename button wakes it (the rename itself still asks before replacing)
    private static bool Taken(string path) => Platform.DriveState.IsAsleep(path) ? App.Index.Index.FindByPath(path) >= 0 : Path.Exists(path);

    private string NewName(string name, bool isDir, Regex? rx, int n, int digits)
    {
        string ext = isDir ? "" : Path.GetExtension(name);
        string stem = name[..^ext.Length];
        if (_find.Text.Length > 0)
        {
            try { stem = rx != null ? rx.Replace(stem, _replace.Text) : Regex.Replace(stem, Regex.Escape(_find.Text), _replace.Text.Replace("$", "$$"), RegexOptions.IgnoreCase); }
            catch (RegexMatchTimeoutException) { }
        }
        string pattern = _pattern.Text.Length == 0 ? "{name}" : _pattern.Text;
        stem = pattern.Replace("{name}", stem, StringComparison.OrdinalIgnoreCase).Replace("{n}", n.ToString().PadLeft(digits, '0'), StringComparison.OrdinalIgnoreCase);
        if (!isDir && _ext.Text.Trim().TrimStart('.') is { Length: > 0 } e) ext = "." + e;
        string full = stem + ext;
        return _case.SelectedIndex switch
        {
            1 => full.ToLowerInvariant(),
            2 => full.ToUpperInvariant(),
            3 => System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(stem.ToLower()) + ext.ToLowerInvariant(),
            _ => full,
        };
    }
}
