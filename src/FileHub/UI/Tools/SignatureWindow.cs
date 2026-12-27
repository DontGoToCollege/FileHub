using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileHub.Core.Pdf;
using FileHub.Platform;
using FileHub.UI.Common;

namespace FileHub.UI.Tools;

/// <summary>A picture ready to put into a PDF: a JPEG file (RawWidth 0) or BGRA pixels where some are see-through.</summary>
public sealed record PdfPicture(byte[] Data, int RawWidth, int RawHeight, double Width, double Height)
{
    private const int LongSide = 2400;

    /// <summary>A picture file, upright, no bigger than a page needs. Width and Height are its pixels.</summary>
    public static PdfPicture Load(string file) => Of(Read(file));

    /// <summary>The file read whole (never held open) and turned the way its camera says.</summary>
    public static BitmapSource Read(string file)
    {
        var bytes = System.IO.File.ReadAllBytes(file);
        var first = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
        int turn = 0;
        try { turn = first.Metadata is BitmapMetadata m && m.GetQuery("/app1/ifd/{ushort=274}") is ushort o ? o switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 } : 0; }
        catch (NotSupportedException) { }   // formats with no such thing
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(bytes);
        if (Math.Max(first.PixelWidth, first.PixelHeight) > LongSide)
        {
            if (first.PixelWidth >= first.PixelHeight) image.DecodePixelWidth = LongSide; else image.DecodePixelHeight = LongSide;
        }
        image.EndInit();
        BitmapSource upright = turn == 0 ? image : new TransformedBitmap(image, new RotateTransform(turn));
        upright.Freeze();
        return upright;
    }

    public static byte[] Pixels(BitmapSource source)
    {
        var flat = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[flat.PixelWidth * flat.PixelHeight * 4];
        flat.CopyPixels(pixels, flat.PixelWidth * 4, 0);
        return pixels;
    }

    private static PdfPicture Of(BitmapSource source)
    {
        var pixels = Pixels(source);
        int w = source.PixelWidth, h = source.PixelHeight;
        for (int i = 3; i < pixels.Length; i += 4)
            if (pixels[i] != 255) return new(pixels, w, h, w, h);
        // nothing see-through: a JPEG keeps a photo small
        var jpeg = new JpegBitmapEncoder { QualityLevel = 85 };
        jpeg.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(source, PixelFormats.Bgr24, null, 0)));
        var file = new MemoryStream();
        jpeg.Save(file);
        return new(file.ToArray(), 0, 0, w, h);
    }

    /// <summary>Added text the PDF's own font can't write, drawn by Windows. Width and Height are in points.</summary>
    public static PdfPicture OfText(string text, double size, uint color)
    {
        bool rightToLeft = text.FirstOrDefault(char.IsLetter) is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFEFC';
        var brush = new SolidColorBrush(Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color));
        double scale = 4;
        FormattedText Lay() => new(text, CultureInfo.CurrentUICulture, rightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), size * scale, brush, 1.0) { LineHeight = size * scale * PdfAnnots.LineSpacing };
        var laid = Lay();
        double longest = Math.Max(laid.Width, laid.Height);
        if (longest > 4000) { scale *= 4000 / longest; laid = Lay(); }
        int w = Math.Clamp((int)Math.Ceiling(laid.WidthIncludingTrailingWhitespace + size * scale * 0.2), 1, 4096);
        int h = Math.Clamp((int)Math.Ceiling(text.Split('\n').Length * size * scale * PdfAnnots.LineSpacing), 1, 4096);
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen()) dc.DrawText(laid, new Point(rightToLeft ? w - size * scale * 0.1 : size * scale * 0.1, 0));
        var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        return new(Pixels(bitmap), w, h, w / scale, h / scale);
    }
}

/// <summary>Your signature, made once and kept in FileHub's data folder: drawn with the mouse or a pen, or taken from a
/// picture of one (its white paper made clear).</summary>
public sealed class SignatureWindow : Window
{
    public static string File => Path.Combine(Paths.DataDir, "signature.png");

    private static SignatureWindow? _open;
    private readonly InkCanvas _ink = new() { Background = Brushes.White };
    private readonly Image _picture = new() { Stretch = Stretch.Uniform, Margin = new Thickness(6), Visibility = Visibility.Collapsed };
    private readonly Button _save = new() { Name = "PdfSignSave", Content = "Save", MinWidth = 80, Margin = new Thickness(8, 0, 0, 0), IsDefault = true, IsEnabled = false };
    private BitmapSource? _chosen;

    public static void Open(Window? owner, Action saved)
    {
        if (_open != null) { if (!App.TestMode) _open.Activate(); return; }
        var w = _open = new SignatureWindow(owner, saved);
        w.Closed += (_, _) => _open = null;
        if (App.TestMode) App.Present(w);
        else w.ShowDialog();
    }

    private SignatureWindow(Window? owner, Action saved)
    {
        Title = "Your signature";
        SizeToContent = SizeToContent.WidthAndHeight; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false;
        Owner = owner; WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        FontFamily = (FontFamily)Application.Current.FindResource("UIFont"); FontSize = 13;
        SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        Loaded += (_, _) => ThemeManager.ApplyToWindow(this);
        ScreenFit.Attach(this);

        _ink.DefaultDrawingAttributes = new DrawingAttributes { Color = Colors.Black, Width = 3, Height = 3, FitToCurve = true };
        _ink.StrokeCollected += (_, _) => _save.IsEnabled = true;
        var pad = new Border { Width = 480, Height = 180, BorderThickness = new Thickness(1), Child = new Grid { Children = { _ink, _picture } } };
        pad.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        Button Make(string name, string says, Action click)
        {
            var b = new Button { Name = name, Content = says, MinWidth = 80, Margin = new Thickness(0, 0, 8, 0) };
            b.Click += (_, _) => click();
            return b;
        }
        var cancel = new Button { Name = "PdfSignCancel", Content = "Cancel", MinWidth = 80, Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
        cancel.Click += (_, _) => Close();
        _save.Click += (_, _) =>
        {
            try { Keep(); }
            catch (Exception e) { Log.Warn("Signature not saved: " + e.Message); MessageBox.Show(this, "Couldn't save the signature: " + e.Message, Title); return; }
            Close();
            saved();
        };
        var buttons = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = false };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Children = { Make("PdfSignClear", "Clear", Clear), Make("PdfSignPicture", "Use a picture…", Choose) } };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Children = { _save, cancel } };
        DockPanel.SetDock(left, Dock.Left); DockPanel.SetDock(right, Dock.Right);
        buttons.Children.Add(left); buttons.Children.Add(right);
        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Children = { new TextBlock { Text = "Sign in the box, or use a picture of your signature.", Margin = new Thickness(0, 0, 0, 8) }, pad, buttons },
        };
    }

    private void Clear()
    {
        _ink.Strokes.Clear();
        _chosen = null;
        _picture.Visibility = Visibility.Collapsed;
        _ink.Visibility = Visibility.Visible;
        _save.IsEnabled = false;
    }

    private void Choose()
    {
        if (App.TestMode) return;
        var open = new Microsoft.Win32.OpenFileDialog { Title = "A picture of your signature", Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp|All files|*.*" };
        if (open.ShowDialog(this) == true) Use(open.FileName);
    }

    private void Use(string file)
    {
        try
        {
            var source = PdfPicture.Read(file);
            var pixels = PdfPicture.Pixels(source);
            PdfAnnots.ClearPaper(pixels);
            _chosen = BitmapSource.Create(source.PixelWidth, source.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, source.PixelWidth * 4);
        }
        catch (Exception e) { Log.Warn($"Signature picture {file}: {e.Message}"); MessageBox.Show(this, "Couldn't read that picture.", Title); return; }
        _picture.Source = _chosen;
        _picture.Visibility = Visibility.Visible;
        _ink.Visibility = Visibility.Collapsed;
        _save.IsEnabled = true;
    }

    /// <summary>Cut to the ink and written as a see-through PNG.</summary>
    private void Keep()
    {
        var source = _chosen;
        if (source == null)
        {
            var bounds = _ink.Strokes.GetBounds();
            var drawing = new DrawingVisual();
            using (var dc = drawing.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(3, 3));
                dc.PushTransform(new TranslateTransform(-bounds.X + 2, -bounds.Y + 2));
                _ink.Strokes.Draw(dc);
            }
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling((bounds.Width + 4) * 3), (int)Math.Ceiling((bounds.Height + 4) * 3), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(drawing);
            source = bitmap;
        }
        var cut = PdfAnnots.Inked(PdfPicture.Pixels(source), source.PixelWidth, source.PixelHeight);
        if (cut.IsEmpty) throw new InvalidDataException("there's nothing in it");
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(new CroppedBitmap(source, cut)));
        using var file = System.IO.File.Create(File);
        png.Save(file);
    }

    /// <summary>--viewer pdf signature &lt;picture | draw&gt;: the window's Use a picture (or a stroke drawn) and Save,
    /// without it showing.</summary>
    public static bool TestMake(string picture)
    {
        var w = new SignatureWindow(null, () => { });
        if (picture == "draw")
            w._ink.Strokes.Add(new Stroke(new System.Windows.Input.StylusPointCollection(Enumerable.Range(0, 60).Select(i => new Point(40 + i * 6, 90 + 30 * Math.Sin(i / 6.0)))), w._ink.DefaultDrawingAttributes));
        else
        {
            w.Use(picture);
            if (w._chosen == null) return false;
        }
        w.Keep();
        return true;
    }
}
