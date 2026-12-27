using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FileHub.UI.Common;

namespace FileHub.UI.Tools;

/// <summary>Properties of a file or folder on a sleeping drive, from FileHub's index and metadata alone: nothing is read
/// from the disk, so the drive stays asleep (owner's rule). "Wake drive for full properties" opens Windows' own window.</summary>
public sealed class PropertiesWindow : Window
{
    private readonly Grid _rows = new();

    public PropertiesWindow(IReadOnlyList<string> paths, Action wakeForFull)
    {
        var index = App.Index.Index;
        int IdOf(string p) => index.FindByPath(p) is >= 0 and var i ? i : index.FindDirectory(p);
        var items = paths.Select(p => (path: p, id: IdOf(p))).ToList();
        var known = items.Where(x => x.id >= 0).ToList();
        string path = paths[0];
        bool many = paths.Count > 1;
        static string NameOf(string p) => Path.GetFileName(p.TrimEnd('\\')) is { Length: > 0 } n ? n : p;
        string name = NameOf(path);
        Title = (many ? string.Join(", ", paths.Take(3).Select(NameOf)) + (paths.Count > 3 ? ", …" : "") : name) + " Properties";
        Width = 460; SizeToContent = SizeToContent.Height; MaxHeight = 820;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false; ResizeMode = ResizeMode.NoResize;
        SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        FontFamily = (FontFamily)FindResource("UIFont"); FontSize = 13; UseLayoutRounding = true;
        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        _rows.ColumnDefinitions.Add(new ColumnDefinition());

        var dirs = known.Where(x => index[x.id].IsDirectory).Select(x => x.id).ToList();
        var files = known.Where(x => !index[x.id].IsDirectory).Select(x => x.id).ToList();
        bool dir = known.Count > 0 ? dirs.Count > 0 && files.Count == 0 : path.EndsWith('\\');
        string Count(int f, int d) => $"{f:N0} file{(f == 1 ? "" : "s")}, {d:N0} folder{(d == 1 ? "" : "s")}";

        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        head.Children.Add(new Image { Width = 32, Height = 32, Margin = new Thickness(0, 0, 10, 0), Source = Core.Shell.ShellImaging.TypeIcon(path, dir, 48) });   // the type's icon: no file read
        head.Children.Add(new TextBlock { Text = many ? Count(files.Count, dirs.Count) : name, FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 380 });

        string letter = path.Length > 1 && path[1] == ':' ? path[..2] : "The drive";
        var note = new TextBlock
        {
            Text = $"{letter} is asleep, so this comes from FileHub's index (as of its last look at the drive) without waking it.",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Margin = new Thickness(0, 0, 0, 12)
        };

        if (known.Count == 0) Row("", "FileHub's index doesn't have " + (many ? "these items." : "this item."));
        else
        {
            // one pass over the index for everything under the selected folders, the same totals the Size column shows
            var (inBytes, inFiles, inFolders) = dirs.Count > 0 ? index.SubtreeTotals(dirs) : (0L, 0, 0);
            long bytes = inBytes + files.Sum(id => index[id].Size);
            var types = known.Select(x => Core.Shell.ShellImaging.GetTypeName(NameOf(x.path), index[x.id].IsDirectory)).Distinct().ToList();
            var parents = paths.Select(p => Path.GetDirectoryName(p.TrimEnd('\\')) ?? p).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            Row("Type", !many ? types[0] : types.Count == 1 ? "All of type " + types[0] : "Multiple types");
            Row("Location", !many ? parents[0] : parents.Count == 1 ? "All in " + parents[0] : "Various folders");
            Row("Size", SizeText(bytes));
            if (dirs.Count > 0) Row("Contains", many ? Count(files.Count + inFiles, dirs.Count + inFolders) : Count(inFiles, inFolders));
            if (many && known.Count < paths.Count) Row("", $"{paths.Count - known.Count:N0} of them aren't in FileHub's index.");
            if (!many)
            {
                var e = index[known[0].id];
                Gap();
                if (e.Created > 0) Row("Created", When(e.Created));
                if (e.Modified > 0) Row("Modified", When(e.Modified));
                Row("Attributes", Attributes(e.Attributes));
                if (!dir && Details(path) is { Count: > 0 } details)
                {
                    Gap();
                    foreach (var (k, v) in details) Row(k, v);
                }
            }
        }

        var wake = new Button { Content = "Wake drive for full properties", Padding = new Thickness(10, 3, 10, 3) };
        wake.Click += (_, _) => { Close(); wakeForFull(); };
        var close = new Button { Content = "Close", IsCancel = true, IsDefault = true, MinWidth = 80, Margin = new Thickness(8, 0, 0, 0) };
        close.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(wake); buttons.Children.Add(close);

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(head);
        root.Children.Add(note);
        root.Children.Add(new ScrollViewer { Content = _rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 560 });
        root.Children.Add(buttons);
        Content = root;

        Loaded += (_, _) => ThemeManager.ApplyToWindow(this);
        ScreenFit.Attach(this);
    }

    /// <summary>A label and its value (selectable, for copying); returns the value's box so a total worked out later can fill it in.</summary>
    private TextBox Row(string label, string value)
    {
        int r = _rows.RowDefinitions.Count;
        _rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        // the label is the same kind of box as the value, so the two lines line up
        TextBox Box(string text) { var t = new TextBox { Text = text, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3), Padding = new Thickness(0) }; t.SetResourceReference(ForegroundProperty, "TextBrush"); return t; }
        var l = Box(label); l.Opacity = 0.7; l.Focusable = false; l.IsHitTestVisible = false;
        var v = Box(value);
        Grid.SetRow(l, r); Grid.SetRow(v, r); Grid.SetColumn(v, 1);
        _rows.Children.Add(l); _rows.Children.Add(v);
        return v;
    }

    private void Gap()
    {
        _rows.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
    }

    /// <summary>The details the metadata index read (date taken, dimensions, length…), or none.</summary>
    private static List<(string, string)> Details(string path)
    {
        try
        {
            if (App.Db.GetPropsJson(path) is not { } json) return new();
            var d = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            return d == null ? new() : d.Where(kv => kv.Value.Length > 0).Select(kv => (kv.Key, kv.Value)).ToList();
        }
        catch { return new(); }
    }

    private static string SizeText(long bytes) => $"{Core.Search.SizeRange.Format(bytes)} ({bytes:N0} bytes)";

    private static string When(long utcTicks) => new DateTime(utcTicks, DateTimeKind.Utc).ToLocalTime().ToString("dddd, MMMM d, yyyy, h:mm:ss tt");

    private static string Attributes(FileAttributes a)
    {
        var list = new List<string>();
        if ((a & FileAttributes.ReadOnly) != 0) list.Add("Read-only");
        if ((a & FileAttributes.Hidden) != 0) list.Add("Hidden");
        if ((a & FileAttributes.System) != 0) list.Add("System");
        if ((a & FileAttributes.Archive) != 0) list.Add("Ready for archiving");
        if ((a & FileAttributes.Compressed) != 0) list.Add("Compressed");
        if ((a & FileAttributes.Encrypted) != 0) list.Add("Encrypted");
        if ((a & FileAttributes.ReparsePoint) != 0) list.Add("Link");
        return list.Count > 0 ? string.Join(", ", list) : "None";
    }
}
