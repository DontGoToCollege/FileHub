using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using FileHub.Core.Shell;
using FileHub.Platform;

namespace FileHub.UI.Hub;

/// <summary>
/// Windows' default apps by kind (videos, music, photos, web, email, PDF, text): what each opens with now, and a list of
/// the apps that can open that kind; "Use for all" makes the chosen one the default for every type of the kind it can
/// open (<see cref="DefaultApps"/> writes them as Windows Settings does).
/// </summary>
public sealed class DefaultAppsPage : UserControl, IRefreshablePage
{
    private sealed record Kind(string Name, string[] Types);
    private sealed record Choice(string Label, DefaultApps.App App) { public override string ToString() => Label; }

    // types are extensions (".mp4") or link protocols ("http"); the first is the one shown and chosen first
    private static readonly Kind[] Kinds =
    {
        new("Videos", new[] { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v", ".mpg", ".mpeg", ".flv", ".ts", ".3gp" }),
        new("Music", new[] { ".mp3", ".flac", ".wav", ".m4a", ".aac", ".ogg", ".wma", ".opus" }),
        new("Photos", new[] { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".heic" }),
        new("Web browser", new[] { "https", "http", ".html", ".htm" }),
        new("Email", new[] { "mailto" }),
        new("PDF", new[] { ".pdf" }),
        new("Text", new[] { ".txt", ".log", ".md" }),
    };

    private readonly StackPanel _rows = new();

    public DefaultAppsPage()
    {
        var root = new StackPanel { Margin = new Thickness(24, 20, 24, 20), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
        var title = new TextBlock { Text = "Default apps" };
        title.SetResourceReference(StyleProperty, "Title");
        var note = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14),
            Text = "What Windows opens each kind of file and link with, everywhere (FileHub, Explorer, other programs). Pick an app and click " +
                   "Use for all: it becomes the default for every type of that kind it can open. Windows guards the web browser and PDF " +
                   "defaults itself: if it refuses, that app's page in Windows Settings opens instead.",
        };
        note.SetResourceReference(StyleProperty, "Secondary");
        var more = new Button { Content = "All of Windows' default apps…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0) };
        more.Click += (_, _) => ShellUtil.Execute("ms-settings:defaultapps", "open", null);
        root.Children.Add(title); root.Children.Add(note); root.Children.Add(_rows); root.Children.Add(more);
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    public void RefreshPage() => Build();

    private void Build()
    {
        _rows.Children.Clear();
        foreach (var k in Kinds) _rows.Children.Add(Row(k));
    }

    private FrameworkElement Row(Kind k)
    {
        var current = k.Types.Select(t => (type: t, app: DefaultApps.CurrentApp(t))).ToList();
        string main = current[0].app;
        var others = current.Where(a => a.app != main).ToList();

        var icon = new Image { Width = 32, Height = 32, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        if (DefaultApps.CurrentExe(k.Types[0]) is { Length: > 0 } exe) { try { icon.Source = Programs.IconFor(exe); } catch { } }
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = k.Name, FontWeight = FontWeights.SemiBold, FontSize = 14 });
        text.Children.Add(new TextBlock { Text = main.Length > 0 ? main : "Nothing chosen (Windows asks each time)", TextTrimming = TextTrimming.CharacterEllipsis });
        if (others.Count > 0)
        {
            var odd = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "Not yet: " + string.Join(", ", others.Select(o => $"{o.type} ({(o.app.Length > 0 ? o.app : "nothing")})")) };
            odd.SetResourceReference(StyleProperty, "Secondary");
            text.Children.Add(odd);
        }

        // the apps that can open this kind, the current one first chosen
        var apps = DefaultApps.AppsFor(k.Types);
        var pick = new ComboBox { Width = 220, VerticalAlignment = VerticalAlignment.Center };
        foreach (var a in apps) pick.Items.Add(new Choice(a.Name, a));
        pick.SelectedIndex = Math.Max(0, apps.FindIndex(a => a.Name.Equals(main, StringComparison.OrdinalIgnoreCase)));
        var use = new Button { Content = "Use for all", Margin = new Thickness(8, 0, 0, 0), IsEnabled = apps.Count > 0, ToolTip = $"Make the chosen app the default for every {k.Name.ToLowerInvariant()} type it can open" };
        use.Click += (_, _) => { if (pick.SelectedItem is Choice c) Use(k, c.App); };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        buttons.Children.Add(pick); buttons.Children.Add(use);

        var line = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left); DockPanel.SetDock(buttons, Dock.Right);
        line.Children.Add(icon); line.Children.Add(buttons); line.Children.Add(text);
        var card = new Border { Child = line, Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(14, 10, 14, 10) };
        card.SetResourceReference(StyleProperty, "Card");
        return card;
    }

    /// <summary>Makes <paramref name="app"/> the default for each type of the kind it can open; types Windows refuses go
    /// to the app's page in Windows Settings.</summary>
    private void Use(Kind k, DefaultApps.App app)
    {
        if (!DefaultApps.ChecksumMatchesWindows())
        {
            MessageBox.Show(Window.GetWindow(this), "This version of Windows signs default apps differently, so FileHub won't change them. Windows' Default apps page opens instead.", "Default apps");
            ShellUtil.Execute(app.SettingsLink ?? "ms-settings:defaultapps", "open", null);
            return;
        }
        // a type the app doesn't list (Notepad lists only .txt) takes its ProgId for a file type of this kind: same app, same command
        string? any = app.ProgIds.Where(p => !DefaultApps.IsLink(p.Key)).Select(p => p.Value).FirstOrDefault();
        var choices = k.Types.Select(t => (t, pid: app.ProgIds.GetValueOrDefault(t) ?? (DefaultApps.IsLink(t) ? null : any)))
                             .Where(c => c.pid != null).Select(c => new KeyValuePair<string, string>(c.t, c.pid!));
        var refused = DefaultApps.Set(choices);
        Log.Info($"Default apps: {k.Name} → {app.Name}{(refused.Count > 0 ? ", Windows refused " + string.Join(" ", refused) : "")}");
        Build();
        if (refused.Count > 0)
        {
            MessageBox.Show(Window.GetWindow(this), $"Windows wouldn't let FileHub set {string.Join(", ", refused)} (it guards those itself). Its settings page for {app.Name} opens next: choose it there for those.", "Default apps");
            ShellUtil.Execute(app.SettingsLink ?? "ms-settings:defaultapps", "open", null);
        }
    }

}
