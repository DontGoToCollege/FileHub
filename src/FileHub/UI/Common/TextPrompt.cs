using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FileHub.UI.Common;

/// <summary>A one-line text question (a name for a saved search), or null when cancelled.</summary>
public static class TextPrompt
{
    public static string? Ask(DependencyObject owner, string title, string label, string initial = "")
    {
        var box = new TextBox { Text = initial, MinWidth = 360, Margin = new Thickness(0, 6, 0, 12) };
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80, Margin = new Thickness(8, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = label });
        panel.Children.Add(box);
        panel.Children.Add(buttons);
        var w = new Window
        {
            Title = title, Content = panel, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, Owner = Window.GetWindow(owner),
            FontFamily = (FontFamily)Application.Current.FindResource("UIFont"), FontSize = 13,
        };
        w.SetResourceReference(Control.BackgroundProperty, "WindowBackgroundBrush");
        w.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        ok.Click += (_, _) => w.DialogResult = true;
        w.Loaded += (_, _) => { ThemeManager.ApplyToWindow(w); box.Focus(); box.SelectAll(); };
        ScreenFit.Attach(w);
        return w.ShowDialog() == true && box.Text.Trim().Length > 0 ? box.Text.Trim() : null;
    }
}
