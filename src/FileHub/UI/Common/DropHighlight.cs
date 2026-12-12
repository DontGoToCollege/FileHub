using System.Windows;

namespace FileHub.UI.Common;

/// <summary>Lights up the row, tile, tree folder or address-bar part a drag would drop into (the styles in Styles.xaml
/// draw it); one at a time across the app.</summary>
public static class DropHighlight
{
    public static readonly DependencyProperty IsTargetProperty =
        DependencyProperty.RegisterAttached("IsTarget", typeof(bool), typeof(DropHighlight), new PropertyMetadata(false));
    public static bool GetIsTarget(DependencyObject d) => (bool)d.GetValue(IsTargetProperty);
    public static void SetIsTarget(DependencyObject d, bool value) => d.SetValue(IsTargetProperty, value);

    private static DependencyObject? _current;

    /// <summary>Lights <paramref name="target"/> (null: nothing).</summary>
    public static void Show(DependencyObject? target)
    {
        if (ReferenceEquals(target, _current)) return;
        _current?.ClearValue(IsTargetProperty);
        _current = target;
        target?.SetValue(IsTargetProperty, true);
    }
}
