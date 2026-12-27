using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.UI.Common;

namespace FileHub.UI.Tools;

/// <summary>A list of lines about file work: what a job didn't do, what a cut-off job left behind, or a yes/no question about a few files.</summary>
public sealed class FileReportWindow : Window
{
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
    private bool _yes;

    private FileReportWindow(string title, IReadOnlyList<string> lines, string? above)
    {
        Title = title;
        Dress(this);
        Width = 680; SizeToContent = SizeToContent.Height; MaxHeight = 620;
        ShowActivated = false;
        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(_buttons, Dock.Bottom); root.Children.Add(_buttons);
        if (above != null) { var t = new TextBlock { Text = above, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) }; DockPanel.SetDock(t, Dock.Top); root.Children.Add(t); }
        root.Children.Add(new TextBox { Name = "ReportText", Text = string.Join(Environment.NewLine, lines), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 480, Padding = new Thickness(6) });
        Content = root;
    }

    internal static void Dress(Window w)
    {
        w.WindowStartupLocation = WindowStartupLocation.CenterScreen; w.UseLayoutRounding = true;
        w.FontFamily = (FontFamily)Application.Current.FindResource("UIFont"); w.FontSize = 13;
        w.SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        w.SetResourceReference(ForegroundProperty, "TextBrush");
        w.Loaded += (_, _) => ThemeManager.ApplyToWindow(w);
        ScreenFit.Attach(w);
    }

    private void Button(string name, string says, bool yes, bool cancel)
    {
        var b = new Button { Name = name, Content = says, MinWidth = 90, Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(8, 0, 0, 0), IsCancel = cancel };
        b.Click += (_, _) => { _yes = yes; Close(); };
        _buttons.Children.Add(b);
    }

    /// <summary>Shows it without taking the focus and without waiting. Nothing when there's no window to show it with (the headless commands).</summary>
    /// <param name="callOff">a second button, for what happens by itself later; <paramref name="calledOff"/> is what it does</param>
    public static void Show(string title, IReadOnlyList<string> lines, string? callOff = null, Action? calledOff = null)
    {
        if (Application.Current is not { } app || App.WindowsClosing) return;
        app.Dispatcher.BeginInvoke(() =>
        {
            var w = new FileReportWindow(title, lines, null);
            w.Button("ReportClose", callOff == null ? "Close" : "OK", false, true);
            if (callOff != null) { w.Button("ReportCallOff", callOff, true, false); w.ShowActivated = true; w.Closed += (_, _) => { if (w._yes) calledOff?.Invoke(); }; }
            if (App.TestMode) App.Present(w); else w.Show();
        });
    }

    public static bool Confirm(IntPtr owner, string title, string above, IReadOnlyList<string> lines, string yes, string no)
    {
        var w = new FileReportWindow(title, lines, above);
        w.Button("ReportYes", yes, true, false);
        w.Button("ReportNo", no, false, true);
        Wait(w, owner);
        return w._yes;
    }

    /// <summary>Shows a question over its owner and waits for the answer; in test mode off-screen, without focus.</summary>
    internal static void Wait(Window w, IntPtr owner)
    {
        if (App.TestMode)
        {
            var frame = new DispatcherFrame();
            w.Closed += (_, _) => frame.Continue = false;
            App.Present(w);
            Dispatcher.PushFrame(frame);
            return;
        }
        w.ShowActivated = true;
        if (owner != IntPtr.Zero) { new WindowInteropHelper(w).Owner = owner; w.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        w.ShowDialog();
    }
}
