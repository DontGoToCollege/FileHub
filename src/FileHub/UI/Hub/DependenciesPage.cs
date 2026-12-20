using System.IO;
using System.Windows;
using System.Windows.Controls;
using FileHub.Core.Settings;
using FileHub.Core.Shell;

namespace FileHub.UI.Hub;

/// <summary>
/// FileHub's own decoders (<see cref="Library"/>): what each is for, whether it's in the library or missing, and buttons
/// to get, update or remove it. Missing ones are fetched by themselves at startup unless that's turned off here.
/// </summary>
public sealed class DependenciesPage : UserControl, IRefreshablePage
{
    private readonly StackPanel _rows = new();
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
    private readonly Button _getAll = new() { Content = "Get all missing", Margin = new Thickness(0, 0, 8, 0) };

    public DependenciesPage()
    {
        var root = new StackPanel { Margin = new Thickness(24, 20, 24, 20), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
        var title = new TextBlock { Text = "Dependencies" };
        title.SetResourceReference(StyleProperty, "Title");
        var note = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10),
            Text = "FileHub keeps its own copies of the decoders it needs, so every video, picture and PDF gets a thumbnail without " +
                   "anything installed in Windows. They live in a FileHub-Library folder beside FileHub.exe and travel with it. Each " +
                   "comes from its project's GitHub releases and is checked against the fingerprint (SHA-256) GitHub publishes for it.",
        };
        note.SetResourceReference(StyleProperty, "Secondary");
        var auto = new CheckBox { Content = "Get missing ones by themselves when FileHub starts", IsChecked = AppSettings.Current.Index.GetLibrary, Margin = new Thickness(0, 0, 0, 10) };
        auto.Click += (_, _) => { AppSettings.Current.Index.GetLibrary = auto.IsChecked == true; AppSettings.Current.Save(); };
        _getAll.Click += (_, _) => { foreach (var p in Library.All.Where(p => !p.Installed)) Get(p); };
        var open = new Button { Content = "Open library folder" };
        open.Click += (_, _) => { Directory.CreateDirectory(Library.Dir); ShellUtil.Open(Library.Dir); };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        buttons.Children.Add(_getAll); buttons.Children.Add(open);
        root.Children.Add(title); root.Children.Add(note); root.Children.Add(auto); root.Children.Add(_summary); root.Children.Add(_rows); root.Children.Add(buttons);
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        void OnChanged() => Dispatcher.BeginInvoke(Build);
        Loaded += (_, _) => Library.Changed += OnChanged;
        Unloaded += (_, _) => Library.Changed -= OnChanged;
    }

    public void RefreshPage() => Build();

    private void Build()
    {
        int missing = Library.All.Count(p => !p.Installed);
        _summary.Text = missing == 0 ? "Everything is in the library." : $"{missing} of {Library.All.Length} missing: until they're here, those files fall back on what Windows has installed.";
        _getAll.IsEnabled = Library.All.Any(p => !p.Installed && !Library.Busy.ContainsKey(p.Id));
        _rows.Children.Clear();
        foreach (var p in Library.All) _rows.Children.Add(Row(p));
    }

    private FrameworkElement Row(Library.Piece p)
    {
        bool busy = Library.Busy.TryGetValue(p.Id, out var doing);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = p.Name, FontWeight = FontWeights.SemiBold, FontSize = 14 });
        text.Children.Add(new TextBlock { Text = p.UsedFor, TextWrapping = TextWrapping.Wrap });
        var state = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = busy ? doing! : p.Installed ? $"In the library · {p.Version ?? "version unknown"}" : "Missing",
            Foreground = !busy && !p.Installed ? System.Windows.Media.Brushes.IndianRed : null,
        };
        if (busy || p.Installed) state.SetResourceReference(StyleProperty, "Secondary");
        text.Children.Add(state);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        var get = new Button { Name = "Get" + p.Id.Replace("7", "Seven"), Content = p.Installed ? "Update" : "Get", IsEnabled = !busy, ToolTip = p.Installed ? "Download the newest release again" : "Download it into the library" };
        get.Click += (_, _) => Get(p);
        buttons.Children.Add(get);
        if (p.Installed)
        {
            var remove = new Button { Content = "Remove", IsEnabled = !busy, Margin = new Thickness(8, 0, 0, 0) };
            remove.Click += (_, _) => Library.Remove(p);
            buttons.Children.Add(remove);
        }

        var line = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        line.Children.Add(buttons); line.Children.Add(text);
        var card = new Border { Child = line, Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(14, 10, 14, 10) };
        card.SetResourceReference(StyleProperty, "Card");
        return card;
    }

    private static void Get(Library.Piece p) => _ = Task.Run(async () => { if (await Library.GetAsync(p)) App.LibraryAdded(); });
}
