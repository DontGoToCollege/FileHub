using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FileHub.UI.Common;

/// <summary>"Save changes?" when a tab or window with an unsaved PDF is closed (Save, Discard or Cancel), and the questions before deleting.</summary>
public static class AskSaveWindow
{
    /// <summary>True: save. False: discard. Null: cancel.</summary>
    public static Task<bool?> Ask(Window owner, IReadOnlyList<string> names)
        => Show(owner, names.Count == 1 ? $"Save your changes to {names[0]}?" : $"Save your changes to these {names.Count} files?\n\n" + string.Join("\n", names.Take(10)),
            ("PdfAskSave", "Save", true), ("PdfAskDiscard", "Discard", false), ("PdfAskCancel", "Cancel", null));

    public static Task Tell(Window owner, string text) => Show(owner, text, ("PdfAskOk", "OK", null));

    /// <summary>A question about deleting, answered before this returns. No is the default, and closing the box is No.</summary>
    public static bool Confirm(Window? owner, string title, string text, string yes)
    {
        var answer = Show(owner, text, title, ("DeleteYes", yes, true), ("DeleteNo", "Cancel", null));
        if (!answer.IsCompleted)   // in test mode the box isn't modal
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            answer.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }
        return answer.Result == true;
    }

    private static Task<bool?> Show(Window owner, string text, params (string Name, string Says, bool? Answer)[] choices) => Show(owner, text, null, choices);

    /// <summary>With a <paramref name="title"/> of its own it's a warning: Enter takes the last choice, not the first.</summary>
    private static Task<bool?> Show(Window? owner, string text, string? title, params (string Name, string Says, bool? Answer)[] choices)
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var panel = new StackPanel { Margin = new Thickness(16), MaxWidth = 460 };
        panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14), MinWidth = 320 });
        panel.Children.Add(buttons);
        var w = new Window
        {
            Title = title ?? "Unsaved changes", Content = panel, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner, ShowInTaskbar = owner == null, Owner = owner,
            FontFamily = (FontFamily)Application.Current.FindResource("UIFont"), FontSize = 13,
        };
        w.SetResourceReference(Control.BackgroundProperty, "WindowBackgroundBrush");
        w.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        var done = new TaskCompletionSource<bool?>();
        bool? answer = null;   // closing the box is Cancel
        foreach (var (name, says, value) in choices)
        {
            var b = new Button { Name = name, Content = says, MinWidth = 80, Margin = new Thickness(8, 0, 0, 0), IsDefault = buttons.Children.Count == (title == null ? 0 : choices.Length - 1), IsCancel = value == null };
            b.Click += (_, _) => { answer = value; w.Close(); };
            buttons.Children.Add(b);
        }
        w.Closed += (_, _) => done.TrySetResult(answer);
        w.Loaded += (_, _) => ThemeManager.ApplyToWindow(w);
        ScreenFit.Attach(w);
        if (App.TestMode) App.Present(w);
        else w.ShowDialog();
        return done.Task;
    }
}
