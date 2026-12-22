/// <summary>The window titles other programs (the owner's AutoHotkey scripts) tell FileHub's windows apart by. Kept together: the planned hotkey settings will reuse these names.</summary>
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.UI.Controls;

namespace FileHub.UI.Common;

public static class WindowTitles
{
    public const string VideoPlayer = "FileHub Video Player", ImageViewer = "FileHub Image Viewer",
                        AudioPlayer = "FileHub Audio Player", PdfViewer = "FileHub PDF Viewer", ContextMenu = "FileHub Context Menu";

    /// <summary>An Explorer window's title: "&lt;viewer&gt; - &lt;file&gt;" while the viewer is what it shows (<paramref name="viewed"/>),
    /// else the folder's name, which existing scripts match.</summary>
    public static string For(string folder, FileItem? viewed)
    {
        if (viewed == null) return folder;
        string? kind = MediaPane.IsPicture(viewed) ? ImageViewer : MediaPane.IsVideo(viewed) ? VideoPlayer
                     : MediaPane.IsAudio(viewed) ? AudioPlayer : MediaPane.IsPdf(viewed) ? PdfViewer : null;
        return kind == null ? folder : $"{kind} - {viewed.Name}";
    }

    // set by the shared ContextMenu style: WPF's popup windows have no title of their own
    public static readonly DependencyProperty NamePopupProperty =
        DependencyProperty.RegisterAttached("NamePopup", typeof(bool), typeof(WindowTitles), new PropertyMetadata(false, OnNamePopup));
    public static void SetNamePopup(DependencyObject d, bool value) => d.SetValue(NamePopupProperty, value);
    public static bool GetNamePopup(DependencyObject d) => (bool)d.GetValue(NamePopupProperty);

    private static void OnNamePopup(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not System.Windows.Controls.ContextMenu menu || e.NewValue is not true) return;
        menu.Opened += (_, _) => Name(menu);
        // a submenu is a popup window of its own
        menu.AddHandler(MenuItem.SubmenuOpenedEvent, new RoutedEventHandler((_, a) =>
        {
            if (a.OriginalSource is MenuItem m)
                m.Dispatcher.BeginInvoke(() => { if (m.ItemContainerGenerator.ContainerFromIndex(0) is Visual first) Name(first); }, DispatcherPriority.Loaded);
        }));
    }

    private static void Name(Visual inPopup)
    {
        if (PresentationSource.FromVisual(inPopup) is HwndSource popup) SetWindowTextW(popup.Handle, ContextMenu);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetWindowTextW(IntPtr hwnd, string text);
}
