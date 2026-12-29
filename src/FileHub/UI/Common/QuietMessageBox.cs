/// <summary>WPF's MessageBox, without its sound in test mode (a test copy must never be heard).</summary>
global using MessageBox = FileHub.UI.Common.QuietMessageBox;
using System.Windows;
using Wpf = System.Windows.MessageBox;

namespace FileHub.UI.Common;

/// <summary>Stands in for <see cref="System.Windows.MessageBox"/> everywhere (the global using below): the icon is what plays
/// Windows' sound, so a test copy shows none.</summary>
internal static class QuietMessageBox
{
    private static MessageBoxImage Icon(MessageBoxImage i) => App.TestMode ? MessageBoxImage.None : i;

    public static MessageBoxResult Show(string text) => Wpf.Show(text);
    public static MessageBoxResult Show(string text, string caption) => Wpf.Show(text, caption);
    public static MessageBoxResult Show(Window owner, string text, string caption) => Wpf.Show(owner, text, caption);
    public static MessageBoxResult Show(string text, string caption, MessageBoxButton button, MessageBoxImage icon, MessageBoxResult result = MessageBoxResult.None)
        => Wpf.Show(text, caption, button, Icon(icon), result);
    public static MessageBoxResult Show(Window owner, string text, string caption, MessageBoxButton button, MessageBoxImage icon, MessageBoxResult result = MessageBoxResult.None)
        => Wpf.Show(owner, text, caption, button, Icon(icon), result);
}
