using System.IO;
using System.Windows;
using System.Windows.Controls;
using FileHub.Core.Settings;
using FileHub.Core.Shell;

namespace FileHub.UI.Hub;

/// <summary>
/// The media viewer's settings: how a video plays in the side pane, hardware decoding, opening pictures and videos in
/// FileHub, the mouse wheel over a video, and mpv (installed or not, and its settings folder for power users).
/// </summary>
public sealed class MediaViewerPage : UserControl, IRefreshablePage
{
    private readonly TextBlock _pdfium = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) };
    private readonly TextBlock _mpv = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

    public MediaViewerPage()
    {
        var v = AppSettings.Current.Viewer;
        var root = new StackPanel { Margin = new Thickness(24, 20, 24, 20), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
        var title = new TextBlock { Text = "Media viewer" };
        title.SetResourceReference(StyleProperty, "Title");
        root.Children.Add(title);

        root.Children.Add(Label("A video selected while the side pane is open"));
        var autoplay = new ComboBox { Name = "Autoplay", Width = 360, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12),
            ItemsSource = new[] { "Plays muted", "Plays with sound", "Waits for Play (muted)" }, SelectedIndex = (int)v.Autoplay };
        autoplay.SelectionChanged += (_, _) => { v.Autoplay = (VideoAutoplay)autoplay.SelectedIndex; v.Muted = null; Save(); };   // a new choice here beats the last mute button press
        root.Children.Add(autoplay);

        root.Children.Add(Check("HardwareDecoding", "Hardware decoding (the graphics card decodes videos; applies from the next video)", v.HardwareDecoding, b => v.HardwareDecoding = b));
        root.Children.Add(Check("OpenMedia", "Open pictures and videos in FileHub (Enter and double-click; off: in their default app)", AppSettings.Current.Explorer.OpenMediaInFileHub, b => AppSettings.Current.Explorer.OpenMediaInFileHub = b));

        root.Children.Add(Check("LoopFiles", "Go back to the first file after the last", v.LoopFiles, b => v.LoopFiles = b));

        root.Children.Add(Label("A picture opens at"));
        var zoom = new ComboBox { Name = "PictureZoom", Width = 360, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12),
            ItemsSource = new[] { "Fit to screen, never past 100% (default)", "Fit to screen (small pictures enlarged)", "100%", "Fit to width", "Fit to height" }, SelectedIndex = (int)v.PictureZoom };
        zoom.SelectionChanged += (_, _) => { v.PictureZoom = (PictureZoom)zoom.SelectedIndex; Save(); };
        root.Children.Add(zoom);

        root.Children.Add(Label("The mouse wheel over a video"));
        var wheel = new ComboBox { Name = "Wheel", Width = 360, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 16),
            ItemsSource = new[] { "Changes the volume", "Seeks 5 seconds" }, SelectedIndex = v.WheelSeeks ? 1 : 0 };
        wheel.SelectionChanged += (_, _) => { v.WheelSeeks = wheel.SelectedIndex == 1; Save(); };
        root.Children.Add(wheel);

        var deps = new Button { Content = "Dependencies", Margin = new Thickness(12, 0, 0, 0) };
        deps.Click += (_, _) => (Window.GetWindow(this) as HubWindow)?.Navigate("dependencies");
        var line = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(deps, Dock.Right);
        line.Children.Add(deps); line.Children.Add(_mpv);
        var card = new Border { Child = line, Margin = new Thickness(0, 0, 0, 10), Padding = new Thickness(14, 10, 14, 10) };
        card.SetResourceReference(StyleProperty, "Card");
        root.Children.Add(card);

        var edit = new Button { Name = "EditMpv", Content = "Edit mpv settings", HorizontalAlignment = HorizontalAlignment.Left,
            ToolTip = "Opens mpv's settings folder (mpv.conf, input.conf, scripts) in FileHub" };
        edit.Click += (_, _) => { Mpv.WriteConfig(); App.ShowExplorer(Mpv.ConfigDir, newWindow: true); };
        root.Children.Add(edit);
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0),
            Text = "FileHub's own buttons and colours are in script-opts\\uosc.conf, which FileHub rewrites; your own settings go in mpv.conf." };
        note.SetResourceReference(StyleProperty, "Secondary");
        root.Children.Add(note);

        root.Children.Add(Label("PDFs"));
        root.Children.Add(Check("OpenPdf", "Open PDFs in FileHub (Enter and double-click; off: in their default app, and Open with always offers others)", AppSettings.Current.Explorer.OpenPdfInFileHub, b => AppSettings.Current.Explorer.OpenPdfInFileHub = b));
        var pdfZoom = new ComboBox { Name = "PdfZoom", Width = 360, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8),
            ItemsSource = new[] { "Opens fitted to the width (default)", "Opens with the whole page in view", "Opens at 100%" }, SelectedIndex = (int)v.PdfOpensAt };
        pdfZoom.SelectionChanged += (_, _) => { v.PdfOpensAt = (PdfZoom)pdfZoom.SelectedIndex; Save(); };
        root.Children.Add(pdfZoom);
        root.Children.Add(_pdfium);

        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        void OnChanged() => Dispatcher.BeginInvoke(RefreshPage);
        Loaded += (_, _) => Library.Changed += OnChanged;
        Unloaded += (_, _) => Library.Changed -= OnChanged;
    }

    public void RefreshPage()
    {
        _pdfium.Text = Library.Pdfium.Installed ? "" : "PDFs open here once PDFium is installed (Dependencies).";
        _pdfium.Visibility = Library.Pdfium.Installed ? Visibility.Collapsed : Visibility.Visible;
        _mpv.Text = Library.Mpv.Installed ? $"The video player, mpv, is installed ({Library.Mpv.Version ?? "version unknown"})." : "The video player, mpv, isn't installed: videos can't play until it is.";
    }

    private static void Save() => AppSettings.Current.Save();

    private static TextBlock Label(string text) => new() { Text = text, Margin = new Thickness(0, 12, 0, 4), FontWeight = FontWeights.SemiBold };

    private static CheckBox Check(string name, string text, bool on, Action<bool> set)
    {
        var c = new CheckBox { Name = name, Content = text, IsChecked = on, Margin = new Thickness(0, 0, 0, 10) };
        c.Click += (_, _) => { set(c.IsChecked == true); Save(); };
        return c;
    }
}
