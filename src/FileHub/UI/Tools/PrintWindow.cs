using System.Drawing.Printing;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileHub.Core.Pdf;
using FileHub.Platform;
using FileHub.UI.Common;

namespace FileHub.UI.Tools;

/// <summary>Print a PDF: printer, copies, pages, size, sides and greyscale, beside a preview of each sheet. The printer is
/// asked about itself off the window's thread, and the printing is a helper process's (<see cref="PdfPrintJob"/>).</summary>
public sealed class PrintWindow : Window
{
    private const string PdfPrinter = "Microsoft Print to PDF";
    private const double BoxW = 320, BoxH = 420;   // the preview's largest paper, in DIPs
    private static string? _lastPrinter;           // this session

    private sealed record Printer(PrintSheet Sheet, string Paper, bool Duplex, bool Colour, bool DefaultColour, Duplex Sides);

    private readonly string _path;
    private readonly string? _password;
    private readonly ComboBox _printers = new() { Name = "PrintPrinter" };
    private readonly TextBox _copies = new() { Name = "PrintCopies", Text = "1", Width = 60, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _pages = new() { Name = "PrintPages" };
    private readonly RadioButton _fit = new() { Name = "PrintFit", Content = "Fit to the page", IsChecked = true, GroupName = "size" };
    private readonly RadioButton _actual = new() { Name = "PrintActual", Content = "Actual size", GroupName = "size" };
    private readonly ComboBox _sides = new() { Name = "PrintSides", ItemsSource = new[] { "One side", "Both sides, flip on the long edge", "Both sides, flip on the short edge" }, SelectedIndex = 0 };
    private readonly CheckBox _grey = new() { Name = "PrintGrey", Content = "Greyscale" };
    private readonly CheckBox _picture = new() { Name = "PrintPicture", Content = "Print as picture",
        ToolTip = "Sends each page as a 300 dpi picture: for a printer that gets text or drawings wrong" };
    private readonly Button _go = new() { Name = "PrintGo", Content = "Print", IsDefault = true, MinWidth = 90 };
    private readonly Button _cancel = new() { Name = "PrintCancel", Content = "Cancel", IsCancel = true, MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _prev = new() { Name = "PrintPrev", Content = "‹", MinWidth = 32 };
    private readonly Button _next = new() { Name = "PrintNext", Content = "›", MinWidth = 32 };
    private readonly TextBlock _sheetText = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
    private readonly TextBlock _paperText = new() { HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.7 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _paper = new() { Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Canvas _sheet = new();
    private readonly Canvas _area = new() { ClipToBounds = true };   // the printable area
    private readonly Image _image = new() { Stretch = Stretch.Fill };
    private readonly StackPanel _options = new() { Width = 260, Margin = new Thickness(0, 0, 16, 0) };

    private PdfClient? _client;
    private (float W, float H)[]? _sizes;
    private Printer? _info;
    private PdfJob? _wanted;
    private PdfPrintJob? _job;
    private int _at, _query;
    private string? _problem;

    /// <summary>Where a printer that writes files writes (null: Windows asks). Set by tests.</summary>
    public string? Output { get; set; }

    public PrintWindow(string path, string? password, int page)
    {
        (_path, _password, _at) = (path, password, page);
        Title = "Print - " + Path.GetFileName(path);
        SizeToContent = SizeToContent.WidthAndHeight; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        FontFamily = (FontFamily)FindResource("UIFont"); FontSize = 13; UseLayoutRounding = true;

        void Row(string label, Control c)
        {
            _options.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 4) });
            System.Windows.Automation.AutomationProperties.SetName(c, label);
            _options.Children.Add(c);
        }
        Row("Printer", _printers);
        Row("Copies", _copies);
        Row("Pages (blank: all; or 1-3, 5, 8-)", _pages);
        _options.Children.Add(new TextBlock { Text = "Size", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 4) });
        _options.Children.Add(_fit);
        _options.Children.Add(_actual);
        Row("Sides", _sides);
        _grey.Margin = new Thickness(0, 12, 0, 0); _picture.Margin = new Thickness(0, 8, 0, 0);
        _options.Children.Add(_grey);
        _options.Children.Add(_picture);

        _area.Children.Add(_image);
        _sheet.Children.Add(_area);
        _paper.Child = _sheet;
        _paper.BorderBrush = Brushes.Gray; _paper.BorderThickness = new Thickness(1);
        var steps = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 2), Children = { _prev, _sheetText, _next } };
        var preview = new StackPanel { Width = BoxW + 20, Children = { new Grid { Height = BoxH + 4, Children = { _paper } }, steps, _paperText } };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { _go, _cancel } };
        var bottom = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Right);
        bottom.Children.Add(buttons); bottom.Children.Add(_status);
        var top = new StackPanel { Orientation = Orientation.Horizontal, Children = { _options, preview } };
        Content = new StackPanel { Margin = new Thickness(16), Width = 260 + 16 + BoxW + 20, Children = { top, bottom } };

        _printers.SelectionChanged += (_, _) => AskPrinter();
        _copies.TextChanged += (_, _) => Refresh();
        _pages.TextChanged += (_, _) => Refresh();
        _fit.Checked += (_, _) => Refresh();
        _actual.Checked += (_, _) => Refresh();
        _grey.Checked += (_, _) => Refresh();
        _grey.Unchecked += (_, _) => Refresh();
        _prev.Click += (_, _) => { _at--; Refresh(); };
        _next.Click += (_, _) => { _at++; Refresh(); };
        _go.Click += (_, _) => Print();
        _cancel.Click += (_, _) => { if (_job != null) { _status.Text = "Stopping…"; _job.Cancel(); } else Close(); };
        Loaded += (_, _) => { ThemeManager.ApplyToWindow(this); if (!App.TestMode) _copies.Focus(); Load(); };   // Esc and Enter work at once
        ScreenFit.Attach(this);
        Closed += (_, _) => { _job?.Cancel(); _client?.Dispose(); };
        Refresh();
    }

    private void Load()
    {
        // the preview is drawn as the viewer draws: by a helper of its own
        var client = _client = new PdfClient(_path, _password);
        client.Opened = sizes => Dispatcher.BeginInvoke(() => { _sizes = sizes; Refresh(); });
        client.Failed = (_, why) => Dispatcher.BeginInvoke(() => { _problem = "Can't open this file: " + why; _sizes = null; Refresh(); });
        client.Rendered = (job, bitmap) => Dispatcher.BeginInvoke(() =>
        {
            if (job == _wanted) _image.Source = bitmap != null && _grey.IsChecked == true ? Grey(bitmap) : bitmap;
        });
        client.Start();
        Task.Run(() =>
        {
            var names = new List<string>();
            string preferred = "";
            try
            {
                names.AddRange(PrinterSettings.InstalledPrinters.Cast<string>());
                preferred = new PrinterSettings().PrinterName;
            }
            catch (Exception e) { Log.Warn("Listing printers: " + e.Message); }
            Dispatcher.BeginInvoke(() =>
            {
                _printers.ItemsSource = names;
                _printers.SelectedItem = new[] { _lastPrinter, preferred }.FirstOrDefault(n => n != null && names.Contains(n)) ?? names.FirstOrDefault();
                if (names.Count == 0) { _problem = "No printer is installed."; Refresh(); }
            });
        });
    }

    /// <summary>The paper and what the printer can do; asking a printer that's off the network can take seconds.</summary>
    private void AskPrinter()
    {
        if (_printers.SelectedItem is not string name) return;
        int query = ++_query;
        _info = null;
        Refresh();
        Task.Run(() =>
        {
            Printer? info = null;
            try
            {
                var s = new PrinterSettings { PrinterName = name };
                if (s.IsValid)
                {
                    var page = s.DefaultPageSettings;
                    var area = page.PrintableArea;
                    var paper = page.PaperSize;
                    info = new Printer(new PrintSheet(paper.Width, paper.Height, (int)area.X, (int)area.Y, (int)area.Width, (int)area.Height, 100, 100),
                        paper.PaperName, s.CanDuplex, s.SupportsColor, page.Color, s.Duplex);
                }
            }
            catch (Exception e) { Log.Warn($"Printer {name}: {e.Message}"); }
            Dispatcher.BeginInvoke(() =>
            {
                if (query != _query) return;
                _info = info;
                _problem = info == null ? "That printer isn't available." : null;
                if (info != null)
                {
                    _sides.IsEnabled = info.Duplex;
                    _sides.SelectedIndex = !info.Duplex ? 0 : info.Sides == Duplex.Vertical ? 1 : info.Sides == Duplex.Horizontal ? 2 : 0;
                    _grey.IsEnabled = info.Colour;
                    _grey.IsChecked = !info.Colour || !info.DefaultColour;
                }
                Refresh();
            });
        });
    }

    private int Copies => int.TryParse(_copies.Text.Trim(), out int n) && n is >= 1 and <= PdfPrint.MaxCopies ? n : 0;
    private int[]? Pages => _sizes == null ? null : PdfPrint.ParsePages(_pages.Text, _sizes.Length);

    /// <summary>The preview, the status line and whether Print can be pressed.</summary>
    private void Refresh()
    {
        var pages = Pages;
        if (_job == null)
        {
            _status.Text = _problem ?? (_sizes == null ? "Opening…" : pages == null ? $"Pages are 1 to {_sizes.Length}." :
                Copies == 0 ? $"Copies are 1 to {PdfPrint.MaxCopies}." : _info == null ? "Asking the printer…" : "");
            _go.IsEnabled = _status.Text.Length == 0;
        }
        _at = pages == null ? _at : Math.Clamp(_at, 0, pages.Length - 1);
        _prev.IsEnabled = pages != null && _at > 0;
        _next.IsEnabled = pages != null && _at < pages.Length - 1;
        if (pages == null || _info == null || _sizes == null)
        {
            _paper.Visibility = Visibility.Hidden; _sheetText.Text = _paperText.Text = ""; _wanted = null; return;
        }

        var (w, h) = _sizes[pages[_at]];
        var sheet = w > h ? _info.Sheet.Turned() : _info.Sheet;
        double k = Math.Min(BoxW / sheet.PaperW, BoxH / sheet.PaperH);
        _paper.Visibility = Visibility.Visible;
        _sheet.Width = sheet.PaperW * k; _sheet.Height = sheet.PaperH * k;
        _area.Width = sheet.AreaW * k; _area.Height = sheet.AreaH * k;
        Canvas.SetLeft(_area, sheet.OffX * k); Canvas.SetTop(_area, sheet.OffY * k);
        var at = PdfPrint.Place(w, h, sheet, _actual.IsChecked == true);
        _image.Width = at.W * k; _image.Height = at.H * k;
        Canvas.SetLeft(_image, at.X * k); Canvas.SetTop(_image, at.Y * k);
        _sheetText.Text = $"Page {pages[_at] + 1}  ({_at + 1} of {pages.Length})";
        _paperText.Text = $"{_info.Paper}, {(w > h ? "landscape" : "portrait")}";

        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double px = at.W * k * dpi, py = at.H * k * dpi, small = Math.Min(1, 2048 / Math.Max(px, py));
        int fw = Math.Max(1, (int)(px * small)), fh = Math.Max(1, (int)(py * small));
        var job = new PdfJob(pages[_at], fw, fh, 0, 0, fw, fh, 0);
        if (job.Page != _wanted?.Page) _image.Source = null;
        bool same = job == _wanted && _image.Source is BitmapSource shown && (shown.Format == PixelFormats.Gray8) == (_grey.IsChecked == true);
        _wanted = job;
        if (!same) _client?.Want(new[] { job });
    }

    private static BitmapSource Grey(BitmapSource colour)
    {
        var grey = new FormatConvertedBitmap(colour, PixelFormats.Gray8, null, 0);
        grey.Freeze();
        return grey;
    }

    private void Print()
    {
        if (_job != null || Pages is not { } pages || Copies == 0 || _info == null || _printers.SelectedItem is not string printer) return;
        _lastPrinter = printer;
        var job = new PdfPrintJob(_path, _password, new PrintOptions(printer, pages, Copies, _actual.IsChecked == true,
            (PrintSides)(_info.Duplex ? _sides.SelectedIndex : 0), _grey.IsChecked == true, _picture.IsChecked == true, Output));
        _job = job;
        _options.IsEnabled = _go.IsEnabled = false;
        _status.Text = "Sending to the printer…";
        job.Progress = (done, total) => Dispatcher.BeginInvoke(() => { if (_job == job) _status.Text = $"Sent page {done} of {total}…"; });
        job.Done = (outcome, message) => Dispatcher.BeginInvoke(() =>
        {
            if (_job != job) return;
            _job = null;
            if (outcome == PrintOutcome.Done) { Close(); return; }
            _options.IsEnabled = true;
            Refresh();
            _status.Text = outcome == PrintOutcome.Cancelled ? "Printing was cancelled." : message;
        });
        job.Start();
    }

    /// <summary>For --viewer pdf printset key=value (tests can't open a drop-down: that takes the focus).</summary>
    public bool Set(string key, string value)
    {
        switch (key)
        {
            case "printer": if (value == "pdf") value = PdfPrinter; _printers.SelectedItem = value; return Equals(_printers.SelectedItem, value);
            case "copies": _copies.Text = value; return true;
            case "pages": _pages.Text = value; return true;
            case "actual": _actual.IsChecked = value == "1"; _fit.IsChecked = value != "1"; return true;
            case "sides": _sides.SelectedIndex = int.Parse(value); return true;
            case "grey": _grey.IsChecked = value == "1"; return true;
            case "picture": _picture.IsChecked = value == "1"; return true;
            default: return false;
        }
    }

    public Dictionary<string, object?> Info() => new()
    {
        ["printer"] = _printers.SelectedItem, ["status"] = _status.Text, ["canPrint"] = _go.IsEnabled, ["sheet"] = _sheetText.Text, ["paper"] = _paperText.Text,
        ["preview"] = _image.Source is BitmapSource b ? $"{b.PixelWidth}x{b.PixelHeight} {b.Format}" : null, ["printing"] = _job != null,
    };
}
