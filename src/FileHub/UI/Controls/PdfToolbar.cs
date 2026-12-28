using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using FileHub.Core.Pdf;

namespace FileHub.UI.Controls;

/// <summary>The PDF viewer's second toolbar row, open while marking up: the tools, the colours, delete and the list of
/// comments. It only asks; PdfView does the work.</summary>
internal sealed class PdfToolbar : Border
{
    private readonly WrapPanel _row = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(4, 0, 4, 2) };
    private readonly Dictionary<PdfMarkKind, (Button Button, Border Armed)> _tools = new();
    private readonly List<(uint Color, Button Button, Ellipse Ring)> _swatches = new();
    private readonly Button _delete;

    public event Action<PdfMarkKind>? Tool;
    public event Action<uint>? Color;
    public event Action? Delete, Comments, Reduce;
    /// <summary>A click anywhere on the row: the viewer takes the keys, so Delete and Ctrl+Z mean the markup.</summary>
    public event Action? Used;

    public static readonly (uint Value, string Name)[] Colours =
    {
        (0xFFFFD400, "Yellow"), (0xFF35B84A, "Green"), (0xFF1E88E5, "Blue"), (0xFFE752A0, "Pink"), (0xFFE03030, "Red"), (0xFF000000, "Black"),
    };

    public PdfToolbar()
    {
        Child = _row;
        BorderThickness = new Thickness(0, 0, 0, 1);
        Visibility = Visibility.Collapsed;
        SetResourceReference(BackgroundProperty, "CardBackgroundBrush");
        SetResourceReference(BorderBrushProperty, "BorderBrush");
        PreviewMouseDown += (_, _) => Used?.Invoke();
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(this, true);

        Add(PdfMarkKind.Highlight, "PdfHighlight", "\uE7E6", "Highlight", "Highlight text");
        Add(PdfMarkKind.Underline, "PdfUnderline", "\uE8DC", "Underline", "Underline text");
        Add(PdfMarkKind.Strikeout, "PdfStrikeout", "\uEDE0", "Strikethrough", "Cross text out");
        Add(PdfMarkKind.Pen, "PdfPen", "\uEDC6", "Pen", "Draw");
        Add(PdfMarkKind.Arrow, "PdfArrow", "\uE72A", "Arrow", "Arrow");
        Add(PdfMarkKind.Box, "PdfBox", "\uE739", "Box", "Box");
        Add(PdfMarkKind.Circle, "PdfCircle", "\uEA3A", "Circle", "Circle");
        Add(PdfMarkKind.Note, "PdfNote", "\uE70B", "Note", "Note");
        Add(PdfMarkKind.Text, "PdfText", "\uE8D2", "Add text", "Add text");
        Add(PdfMarkKind.Picture, "PdfPicture", "\uEB9F", "Add picture", "Add a picture");
        Add(PdfMarkKind.Signature, "PdfSign", "Sign", "Signature", "Add your signature (right-click to change it)");
        _tools[PdfMarkKind.Arrow].Button.RenderTransformOrigin = new Point(0.5, 0.5);
        _tools[PdfMarkKind.Arrow].Button.RenderTransform = new RotateTransform(-45);

        Add(PdfMarkKind.Retype, "PdfRetype", "Fix text", "Fix text", "Fix a typo in the page's own text (the old wording stays inside the file)");
        Add(PdfMarkKind.Redact, "PdfRedact", "Redact", "Redact", "Mark areas to remove for good, in a new copy of the file");

        foreach (var (value, name) in Colours)
        {
            var dot = new Ellipse { Width = 14, Height = 14, Fill = Frozen(value) };
            var ring = new Ellipse { Width = 20, Height = 20, StrokeThickness = 2, Visibility = Visibility.Hidden };
            ring.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
            var b = Plain("PdfColor" + name, new Grid { Children = { ring, dot } }, name, name);
            b.Width = 24;
            b.Click += (_, _) => Color?.Invoke(value);
            _row.Children.Add(b);
            _swatches.Add((value, b, ring));
        }
        _delete = Plain("PdfMarkDelete", "\uE74D", "Delete", "Delete markup");
        _delete.Click += (_, _) => Delete?.Invoke();
        _row.Children.Add(_delete);
        var list = Plain("PdfComments", "\uE90A", "List of comments and markup", "Comments");
        list.Click += (_, _) => Comments?.Invoke();
        _row.Children.Add(list);
        var reduce = Plain("PdfReduce", "Reduce size", "Save a smaller copy", "Reduce file size");
        reduce.Click += (_, _) => Reduce?.Invoke();
        _row.Children.Add(reduce);
    }

    /// <summary>The signature button, for its right-click menu.</summary>
    public Button Sign => _tools[PdfMarkKind.Signature].Button;

    private static Brush Frozen(uint argb)
    {
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        brush.Freeze();
        return brush;
    }

    private static Button Plain(string name, object content, string tip, string says)
    {
        var b = new Button { Name = name, Content = content, ToolTip = tip, Focusable = false };
        b.SetResourceReference(StyleProperty, content is string { Length: 1 } || content is Grid ? "IconButton" : "CommandButton");
        AutomationProperties.SetName(b, says);
        Common.KeyDispatcher.SetTipKey(b, name switch { "PdfMarkDelete" => "viewerdelete", "PdfHighlight" => "pdfhighlight", "PdfUnderline" => "pdfunderline", "PdfStrikeout" => "pdfstrike", _ => Common.KeyDispatcher.None });
        return b;
    }

    private void Add(PdfMarkKind kind, string name, string content, string says, string tip)
    {
        var b = Plain(name, content, tip, says);
        b.Click += (_, _) => Tool?.Invoke(kind);
        var armed = new Border { BorderThickness = new Thickness(0, 0, 0, 2), Child = b, BorderBrush = Brushes.Transparent };
        _row.Children.Add(armed);
        _tools[kind] = (b, armed);
    }

    /// <summary>The armed tool underlined, the current colour ringed; delete and colours greyed with nothing to apply to.</summary>
    public void Show(PdfMarkKind armed, uint color, bool canDelete, bool canColour)
    {
        foreach (var (kind, (button, line)) in _tools)
        {
            if (kind == armed) line.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            else line.BorderBrush = Brushes.Transparent;
            AutomationProperties.SetItemStatus(button, kind == armed ? "on" : "");
        }
        foreach (var (value, button, ring) in _swatches)
        {
            ring.Visibility = value == color && canColour ? Visibility.Visible : Visibility.Hidden;
            button.IsEnabled = canColour;
            button.Opacity = canColour ? 1 : 0.35;
        }
        _delete.IsEnabled = canDelete;
    }
}
