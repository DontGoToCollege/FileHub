using System.Windows;
using System.Windows.Controls;
using FileHub.Core.Shell;

namespace FileHub.UI.Controls;

/// <summary>What the folder comparison says about a row: a sign and a short word ("↑ newer"), over a tile the sign alone. Its tooltip
/// tells the rest. Empty and without a size while nothing is compared (one binding a row).</summary>
public sealed class MarkLabel : Border
{
    public static readonly DependencyProperty MarkProperty = DependencyProperty.Register(nameof(Mark), typeof(CompareMark), typeof(MarkLabel), new PropertyMetadata(null, (d, _) => ((MarkLabel)d).Show()));
    public CompareMark? Mark { get => (CompareMark?)GetValue(MarkProperty); set => SetValue(MarkProperty, value); }

    /// <summary>Over an icon: only the sign, on a background of its own.</summary>
    public bool Tile { get => _tile; set { _tile = value; Show(); } }   // the mark may be there already
    private bool _tile;

    public MarkLabel() => Visibility = Visibility.Collapsed;

    public static (string Sign, string Word, string Brush) Look(CompareKind k) => k switch
    {
        CompareKind.OnlyHere => ("+", "only here", "AccentBrush"),
        CompareKind.Newer => ("↑", "newer", "SuccessBrush"),
        CompareKind.Older => ("↓", "older", "WarningBrush"),
        CompareKind.OtherSize => ("≠", "size", "TextBrush"),
        CompareKind.Inside => ("≠", "inside", "TextBrush"),
        CompareKind.Contents => ("≠", "contents", "TextBrush"),
        CompareKind.Unread => ("?", "not read", "TextBrush"),
        _ => ("=", "same", "TextSecondaryBrush"),
    };

    private void Show()
    {
        if (Mark is not { } mark) { Visibility = Visibility.Collapsed; Child = null; ToolTip = null; return; }
        var (sign, word, brush) = Look(mark.Kind);
        var text = new TextBlock { Text = Tile ? sign : sign + " " + word, FontSize = Tile ? 14 : 12, FontWeight = mark.Kind == CompareKind.Same ? FontWeights.Normal : FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        text.SetResourceReference(TextBlock.ForegroundProperty, brush);
        if (Tile)
        {
            text.TextAlignment = TextAlignment.Center;
            System.Windows.Automation.AutomationProperties.SetName(text, word);
            Width = double.NaN; MinWidth = 20; Padding = new Thickness(3, 0, 3, 1); CornerRadius = new CornerRadius(4); BorderThickness = new Thickness(1);
            SetResourceReference(BackgroundProperty, "MenuBackgroundBrush"); SetResourceReference(BorderBrushProperty, "BorderBrush");
        }
        else { Width = 84; Background = System.Windows.Media.Brushes.Transparent; }   // the names stay in line; hit by the pointer all over
        Child = text;
        ToolTip = mark.Tip;
        Visibility = Visibility.Visible;
    }
}
