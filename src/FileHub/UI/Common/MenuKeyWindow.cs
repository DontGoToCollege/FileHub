using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FileHub.Core.Settings;
using FileHub.Platform;

namespace FileHub.UI.Common;

/// <summary>Right-click on a menu entry: the key it has in menus. The next key pressed is saved; Automatic gives FileHub's
/// own back. Esc, Enter, Space, Tab and the arrows stay the menu's.</summary>
public static class MenuKeyWindow
{
    public static void Show(Window? owner, string entry, string label, string now)
    {
        var note = new TextBlock { Text = $"Now: {(now.Length > 0 ? now : "no key")}. Press the new key.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 12) };
        var auto = new Button { Name = "MenuKeyReset", Content = "Automatic", MinWidth = 90 };
        var none = new Button { Name = "MenuKeyNone", Content = "No key", MinWidth = 80, Margin = new Thickness(8, 0, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80, Margin = new Thickness(8, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(auto); buttons.Children.Add(none); buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(16), Width = 340 };
        panel.Children.Add(new TextBlock { Text = $"Key for \"{label}\" in menus", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(note);
        panel.Children.Add(buttons);
        var w = new Window
        {
            Title = "Menu key", Content = panel, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen, Owner = owner,
            FontFamily = (FontFamily)Application.Current.FindResource("UIFont"), FontSize = 13,
        };
        NameScope.SetNameScope(w, new NameScope());
        w.RegisterName(auto.Name, auto); w.RegisterName(none.Name, none);
        w.SetResourceReference(Control.BackgroundProperty, "WindowBackgroundBrush");
        w.SetResourceReference(Control.ForegroundProperty, "TextBrush");

        void Save(string? gesture)
        {
            MenuKeys.SetKey(entry, gesture);
            w.Close();
        }
        auto.Click += (_, _) => Save(null);
        none.Click += (_, _) => Save("");
        cancel.Click += (_, _) => w.Close();
        w.PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
            if (key == Key.Escape) { e.Handled = true; w.Close(); return; }
            if (key is Key.Enter or Key.Space or Key.Tab) return;   // the buttons'
            e.Handled = true;
            if (key is Key.Left or Key.Right or Key.Up or Key.Down) { note.Text = "The arrows stay the menu's own: press another key."; return; }
            Save(ListEditorWindow.FormatGesture(KeyInput.Modifiers, key));
        };
        w.Loaded += (_, _) => { ThemeManager.ApplyToWindow(w); auto.Focus(); if (App.TestMode) Log.Info($"Menu key window: {entry}"); };
        ScreenFit.Attach(w);
        w.Show();
    }
}
