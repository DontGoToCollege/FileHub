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
    private static System.Windows.Threading.DispatcherTimer? _clear;

    /// <summary>Lights <paramref name="target"/> (null: nothing). Another target lights at once; going dark waits a moment,
    /// so a drag jiggling along an edge (WPF sends DragLeave/DragOver pairs between child elements, gaps between tiles)
    /// doesn't make the highlight flicker.</summary>
    public static void Show(DependencyObject? target)
    {
        if (target == null)
        {
            if (_current == null) return;
            _clear ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(120), System.Windows.Threading.DispatcherPriority.Normal,
                (_, _) => { _clear!.Stop(); Set(null); }, System.Windows.Threading.Dispatcher.CurrentDispatcher);
            if (!_clear.IsEnabled) _clear.Start();
            return;
        }
        _clear?.Stop();
        Set(target);
    }

    private static void Set(DependencyObject? target)
    {
        if (ReferenceEquals(target, _current)) return;
        _current?.ClearValue(IsTargetProperty);
        _current = target;
        target?.SetValue(IsTargetProperty, true);
    }
}
