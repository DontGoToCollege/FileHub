using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FileHub.UI.Common;

namespace FileHub.UI.Tools;

/// <summary>Making a redacted or a smaller copy of a PDF: what to leave out, the button that asks for the new name, and
/// then what happened (for a redaction, whether any of the removed words are still in it). PdfView does the work.</summary>
internal sealed class PdfCopyWindow : Window
{
    private readonly StackPanel _panel = new() { Margin = new Thickness(16), Width = 440 };
    private readonly List<CheckBox> _choices = new();
    private readonly TextBlock _result = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Button _go, _show, _close;
    private Action? _open;

    /// <summary>For tests: what the window says.</summary>
    public string Says => _result.Text;
    public bool Working { get; private set; }

    /// <summary><paramref name="make"/> gets the ticks and a target (null: ask for one); it answers what to say and how to
    /// show the copy, or null when no name was chosen.</summary>
    public PdfCopyWindow(string title, string intro, IReadOnlyList<(string Name, string Says, bool On)> choices, string button,
        Func<bool[], string?, Task<(string Text, Action? Open)?>> make)
    {
        Title = title;
        _panel.Children.Add(new TextBlock { Text = intro, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        foreach (var (name, says, on) in choices)
        {
            var box = new CheckBox { Name = name, Content = says, IsChecked = on, Margin = new Thickness(0, 3, 0, 3) };
            _choices.Add(box);
            _panel.Children.Add(box);
        }
        _panel.Children.Add(_result);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        Button Add(string name, string says, Action click)
        {
            var b = new Button { Name = name, Content = says, MinWidth = 80, Margin = new Thickness(8, 0, 0, 0) };
            b.Click += (_, _) => click();
            row.Children.Add(b);
            return b;
        }
        _make = make;
        _go = Add("PdfCopyGo", button, () => _ = Go(null));
        _show = Add("PdfCopyShow", "Show the copy", () => { _open?.Invoke(); Close(); });
        _close = Add("PdfCopyClose", "Cancel", Close);
        _close.IsCancel = true;
        _go.IsDefault = true;
        _show.Visibility = Visibility.Collapsed;
        _panel.Children.Add(row);
        Content = _panel;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = (FontFamily)Application.Current.FindResource("UIFont");
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        Loaded += (_, _) => ThemeManager.ApplyToWindow(this);
        ScreenFit.Attach(this);
    }

    private readonly Func<bool[], string?, Task<(string Text, Action? Open)?>> _make;

    /// <summary>--viewer pdf copy &lt;file&gt;: the button, with the name given.</summary>
    public void MakeTo(string target) => _ = Go(target);

    private async Task Go(string? target)
    {
        if (Working) return;
        Working = true;
        _go.IsEnabled = false;
        _show.Visibility = Visibility.Collapsed;
        _result.Visibility = Visibility.Visible;
        _result.Text = "Working…";
        try
        {
            var done = await _make(_choices.Select(c => c.IsChecked == true).ToArray(), target);
            if (done is not { } said) { _result.Visibility = Visibility.Collapsed; return; }
            _result.Text = said.Text;
            _open = said.Open;
            if (_open != null)
            {
                _show.Visibility = Visibility.Visible;
                _go.Visibility = Visibility.Collapsed;
                _close.Content = "Close";
                foreach (var c in _choices) c.IsEnabled = false;
            }
        }
        catch (Exception e)
        {
            Platform.Log.Warn("PDF copy: " + e.Message);
            _result.Text = "The copy couldn't be made: " + e.Message;
        }
        finally { Working = false; _go.IsEnabled = true; }
    }
}
