using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.Core.Pdf;

namespace FileHub.UI.Controls;

/// <summary>The PDF viewer's overlays: the password box, the document properties card and the little note at the bottom
/// (a link's address, "Copied").</summary>
public sealed partial class PdfView
{
    private readonly PasswordBox _password = new() { Name = "PdfPassword", Width = 180, MaxLength = 127, MinHeight = 28, Padding = new Thickness(6, 3, 6, 3), VerticalContentAlignment = VerticalAlignment.Center };
    private StackPanel _passwordRow = null!;
    private readonly TextBlock _noteText = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Border _note = new()
    {
        Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
        Padding = new Thickness(8, 3, 8, 3), CornerRadius = new CornerRadius(0, 4, 0, 0), IsHitTestVisible = false,
    };
    private DispatcherTimer? _noteTime;
    private string? _noteShown, _linkShown;
    private readonly Grid _properties = new() { Margin = new Thickness(12, 10, 12, 10) };
    private Border _propertiesCard = null!;
    private List<KeyValuePair<string, string>>? _details;

    private FrameworkElement BuildPassword()
    {
        _password.SetResourceReference(Control.BackgroundProperty, "ControlBackgroundBrush");
        _password.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        _password.SetResourceReference(Control.BorderBrushProperty, "BorderBrush");
        _password.SetResourceReference(PasswordBox.CaretBrushProperty, "TextBrush");
        AutomationProperties.SetName(_password, "Password");
        _password.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Unlock(); }
            else if (e.Key == Key.Escape) { e.Handled = true; _password.Clear(); KeysBack?.Invoke(); }
        };
        return _passwordRow = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0),
            Visibility = Visibility.Collapsed, Children = { _password, TextButton("PdfUnlock", "Open", Unlock) },
        };
    }

    /// <summary>Opens the locked file with what's in the box. The password goes to the helper and is kept nowhere.</summary>
    private void Unlock()
    {
        if (_path == null || _problem != PdfProblem.Password || _password.Password.Length == 0) return;
        string password = _password.Password;
        _password.Clear();
        Reset();
        Message(null);
        _clock.Restart(); _firstMs = -1;
        _slow.Start();
        Connect(password);
        KeysBack?.Invoke();
    }

    private Border BuildNote()
    {
        _note.Child = _noteText;
        _note.SetResourceReference(Border.BackgroundProperty, "CardBackgroundBrush");
        return _note;
    }

    /// <summary>A short message at the bottom left.</summary>
    private void Note(string text, double seconds = 1.5)
    {
        if (_noteTime == null)
        {
            _noteTime = new DispatcherTimer();
            _noteTime.Tick += (_, _) => { _noteTime.Stop(); _noteShown = null; ShowNote(); };
        }
        _noteTime.Stop(); _noteTime.Interval = TimeSpan.FromSeconds(seconds); _noteTime.Start();
        _noteShown = text;
        ShowNote();
    }

    private void ShowLink(string? address) { _linkShown = address; ShowNote(); }

    private void ShowNote()
    {
        string? text = _linkShown ?? _noteShown;
        _noteText.Text = text ?? "";
        _note.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private Border BuildProperties()
    {
        _properties.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _properties.ColumnDefinitions.Add(new ColumnDefinition());
        var close = TextButton("PdfPropertiesClose", "Close", ToggleProperties);
        close.HorizontalAlignment = HorizontalAlignment.Right; close.Margin = new Thickness(0, 0, 12, 10);
        var body = new DockPanel();
        DockPanel.SetDock(close, Dock.Bottom);
        body.Children.Add(close);
        body.Children.Add(new ScrollViewer { Content = _properties, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _propertiesCard = new Border
        {
            Child = body, Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10), MaxWidth = 440, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
        };
        _propertiesCard.SetResourceReference(Border.BackgroundProperty, "CardBackgroundBrush");
        _propertiesCard.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        return _propertiesCard;
    }

    public void ToggleProperties()
    {
        if (_propertiesCard.Visibility == Visibility.Visible) { _propertiesCard.Visibility = Visibility.Collapsed; return; }
        if (_layout == null) return;
        _propertiesCard.Visibility = Visibility.Visible;
        if (_details == null) _client?.WantInfo();
        FillProperties();
    }

    private void DetailsArrived(List<KeyValuePair<string, string>> details)
    {
        _details = details;
        if (_propertiesCard.Visibility == Visibility.Visible) FillProperties();
    }

    private List<(string Label, string Value)> Properties()
    {
        var rows = new List<(string, string)> { ("File", Path.GetFileName(_path) ?? "") };
        if (_sizes != null && _layout != null)
        {
            var (w, h) = _sizes[_layout.Current(_y, ViewH)];
            rows.Add(("Pages", _sizes.Length.ToString("N0")));
            rows.Add(("Page size", $"{w / 72 * 25.4:0} × {h / 72 * 25.4:0} mm ({w / 72:0.##} × {h / 72:0.##} in)"));
        }
        foreach (var (key, value) in _details ?? new())
            rows.Add(key switch
            {
                "CreationDate" => ("Created", PdfText.Date(value)),
                "ModDate" => ("Changed", PdfText.Date(value)),
                "Creator" => ("Made with", value),
                "Producer" => ("PDF writer", value),
                "Version" => ("PDF version", value),
                "Protected" => ("Protected", value),
                "Size" => ("File size", long.TryParse(value, out long bytes) ? Core.Search.SizeRange.Format(bytes) : value),
                _ => (key, value),
            });
        return rows;
    }

    private void FillProperties()
    {
        _properties.Children.Clear();
        _properties.RowDefinitions.Clear();
        int row = 0;
        foreach (var (label, value) in Properties())
        {
            _properties.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = new TextBlock { Text = label, Margin = new Thickness(0, 2, 12, 2), Opacity = 0.7 };
            var text = new TextBox { Text = value, IsReadOnly = true, BorderThickness = default, Background = Brushes.Transparent, TextWrapping = TextWrapping.Wrap, Padding = default, Margin = new Thickness(0, 2, 0, 2), MinHeight = 0 };
            Grid.SetRow(name, row); Grid.SetRow(text, row); Grid.SetColumn(text, 1);
            _properties.Children.Add(name); _properties.Children.Add(text);
            row++;
        }
    }
}
