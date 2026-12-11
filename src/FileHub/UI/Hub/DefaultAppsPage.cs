using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using FileHub.Core.Shell;
using FileHub.Platform;

namespace FileHub.UI.Hub;

/// <summary>
/// Windows' default apps by kind (videos, music, photos, web, email, PDF, text): what each opens with now, and a
/// Change button. Windows lets only its own "Select an app" box change a default (the choice is signed), so Change opens
/// that box for the kind's main type and then for each of its other types still opening elsewhere, one after another.
/// </summary>
public sealed class DefaultAppsPage : UserControl, IRefreshablePage
{
    private sealed record Kind(string Name, string[] Types);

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
            Text = "What Windows opens each kind of file and link with, everywhere (FileHub, Explorer, other programs). Change opens Windows' own " +
                   "\"Select an app\" box (the only way Windows allows): pick the app and click Always. If other types of that kind still open " +
                   "elsewhere, the box comes up for each of them in turn, so one pass sets them all. Cancel stops.",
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
        var apps = k.Types.Select(t => (type: t, app: AppName(t))).ToList();
        string main = apps[0].app;
        var others = apps.Where(a => a.app != main).ToList();

        var icon = new Image { Width = 32, Height = 32, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        if (Exe(k.Types[0]) is { Length: > 0 } exe) { try { icon.Source = Programs.IconFor(exe); } catch { } }
        var name = new TextBlock { Text = k.Name, FontWeight = FontWeights.SemiBold, FontSize = 14 };
        var app = new TextBlock { Text = main.Length > 0 ? main : "Nothing chosen (Windows asks each time)", TextTrimming = TextTrimming.CharacterEllipsis };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(name); text.Children.Add(app);
        if (others.Count > 0)
        {
            var odd = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = "Not yet: " + string.Join(", ", others.Select(o => $"{o.type} ({(o.app.Length > 0 ? o.app : "nothing")})")),
            };
            odd.SetResourceReference(StyleProperty, "Secondary");
            text.Children.Add(odd);
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        if (others.Count > 0 && main.Length > 0)
        {
            var match = new Button { Content = $"Match the other {others.Count}…", Margin = new Thickness(0, 0, 8, 0), ToolTip = $"Set the types listed to {main} too" };
            match.Click += (_, _) => Change(k, othersOnly: true);
            buttons.Children.Add(match);
        }
        var change = new Button { Content = "Change…", MinWidth = 90 };
        change.Click += (_, _) => Change(k, othersOnly: false);
        buttons.Children.Add(change);

        var line = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left); DockPanel.SetDock(buttons, Dock.Right);
        line.Children.Add(icon); line.Children.Add(buttons); line.Children.Add(text);
        var card = new Border { Child = line, Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(14, 10, 14, 10) };
        card.SetResourceReference(StyleProperty, "Card");
        return card;
    }

    /// <summary>Windows' box for the main type (unless only the others are being matched), then for each other type
    /// not opening with what the main one does now.</summary>
    private void Change(Kind k, bool othersOnly)
    {
        IntPtr owner = new WindowInteropHelper(Window.GetWindow(this)).Handle;
        if (!othersOnly && !Ask(owner, k.Types[0])) { Build(); return; }
        string chosen = AppName(k.Types[0]);
        foreach (var t in k.Types.Skip(1))
            if (chosen.Length > 0 && AppName(t) != chosen && !Ask(owner, t)) break;
        Build();
    }

    /// <summary>Windows' "Select an app" box for one type, set to always use the pick; false if it was cancelled.</summary>
    private static bool Ask(IntPtr owner, string type)
    {
        bool link = !type.StartsWith('.');
        var info = new OPENASINFO
        {
            pcszFile = type,
            oaifInFlags = 0x1 | 0x2 | 0x8 | (link ? 0x40 : 0),   // ALLOW_REGISTRATION | REGISTER_EXT | FORCE_REGISTRATION | URL_PROTOCOL
        };
        int hr = SHOpenWithDialog(owner, ref info);
        if (hr != 0 && hr != unchecked((int)0x800704C7)) Log.Warn($"Default apps: Windows' box for {type} failed (0x{hr:X8})");
        return hr == 0;
    }

    private static string Query(string type, int what)
    {
        int flags = 0x400 | (type.StartsWith('.') ? 0 : 0x1000);   // INIT_IGNOREUNKNOWN (| IS_PROTOCOL)
        uint n = 512;
        var sb = new StringBuilder((int)n);
        return Native.AssocQueryStringW(flags, what, type, null, sb, ref n) == 0 ? sb.ToString() : "";
    }

    private static string AppName(string type) => Query(type, 4);   // ASSOCSTR_FRIENDLYAPPNAME
    private static string Exe(string type) => Query(type, 2);       // ASSOCSTR_EXECUTABLE

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OPENASINFO { public string pcszFile; public string? pcszClass; public int oaifInFlags; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHOpenWithDialog(IntPtr hwnd, ref OPENASINFO info);
}
