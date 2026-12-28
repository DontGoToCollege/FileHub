using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using FileHub.Platform;

namespace FileHub.UI.Common;

/// <summary>A control that draws clickable spots of its own (a PDF's links and fields): they get badges too.</summary>
public interface IKeyTipSource { IEnumerable<KeyTipSpot> KeyTipSpots(); }

/// <summary><paramref name="Area"/> in <paramref name="On"/>'s coordinates.</summary>
public sealed record KeyTipSpot(FrameworkElement On, Rect Area, string Name, Action Press);

/// <summary>A window told before a badge press where it goes, as a mouse press would tell it (the dual pane's focus).</summary>
public interface IKeyTipHost
{
    void Pressing(DependencyObject at);

    /// <summary>In a part of the window the action's key wouldn't act on (the other pane, another tab): no action badge.</summary>
    bool Elsewhere(DependencyObject at) => false;

    /// <summary>What draws its own badges over itself (the video player), while it shows its buttons.</summary>
    IKeyTipDrawer? Drawer() => null;
}

/// <summary>Buttons drawn by another window's program (uosc's, on the video): FileHub picks the badges, it draws them.</summary>
public interface IKeyTipDrawer
{
    FrameworkElement Element { get; }
    IEnumerable<(string Name, string Key, Action Press)> Buttons();
    /// <summary>Button name to badge text; null takes them off.</summary>
    void Show(Dictionary<string, string>? badges);
}

/// <summary>Finding what can be clicked, with no list of controls: by type, by mouse handlers, and only where a click would land.</summary>
public static partial class KeyTips
{
    private sealed record Target(FrameworkElement Element, Rect Area, string Name, string? Key, bool File, Action Press, string? Drawn = null);

    private static List<Target> Find(FrameworkElement root)
    {
        var found = new List<Target>();
        var view = new Rect(root.RenderSize);
        void Walk(DependencyObject d)
        {
            if (d is UIElement { IsVisible: false } or UIElement { Opacity: 0 } or UIElement { IsEnabled: false } or ScrollBar) return;
            if (d is IKeyTipSource source)
                foreach (var spot in source.KeyTipSpots())
                {
                    var area = spot.On.TransformToAncestor(root).TransformBounds(Rect.Intersect(spot.Area, new Rect(spot.On.RenderSize)));
                    area.Intersect(view);
                    if (!area.IsEmpty && area.Width >= 4 && area.Height >= 4 && Reach(root, spot.On, Middle(area)) != null) found.Add(new(spot.On, area, spot.Name, null, false, spot.Press));
                }
            if (d is FrameworkElement f && Clickable(f) && Spot(root, f, view) is { } t) found.Add(t);
            if (d is ComboBox or TextBoxBase or PasswordBox or Slider) return;   // their insides are theirs
            for (int i = 0, n = VisualTreeHelper.GetChildrenCount(d); i < n; i++) Walk(VisualTreeHelper.GetChild(d, i));
        }
        Walk(root);
        return found;
    }

    private static Point Middle(Rect r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    /// <summary>The element's badge, if a click could land on it now (not scrolled away, clipped or covered).</summary>
    private static Target? Spot(FrameworkElement root, FrameworkElement f, Rect view)
    {
        // a tree item's own row, not the items under it
        var part = f is TreeViewItem tree ? tree.Template?.FindName("PART_Header", tree) as FrameworkElement ?? f : f;
        var r = part.TransformToAncestor(root).TransformBounds(new Rect(part.RenderSize));
        r.Intersect(view);
        if (r.IsEmpty || r.Width < 4 || r.Height < 4) return null;
        double y = r.Y + r.Height / 2, inset = Math.Min(6, r.Width / 2);
        // the middle first; the ends, for a tab whose middle is its close button or an address bar full of folder names
        foreach (var x in new[] { r.X + r.Width / 2, r.Right - inset, r.X + inset })
            if (Reach(root, f, new Point(x, y)) is { } hit) return new(f, r, NameOf(f), KeyDispatcher.GetTipKey(f), f is ListBoxItem or TreeViewItem && f.DataContext is FileItem or Explorer.NavNode, PressOf(f, hit));
        return null;
    }

    private static DependencyObject? Parent(DependencyObject d) =>
        d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

    /// <summary>What a click at the point lands on, when that is <paramref name="f"/> and nothing clickable inside it.</summary>
    private static UIElement? Reach(FrameworkElement root, FrameworkElement f, Point at)
    {
        UIElement? hit = null;
        for (var d = root.InputHitTest(at) as DependencyObject; d != null; d = Parent(d))
        {
            hit ??= d as UIElement;
            if (d == f) return hit;
            if (d is FrameworkElement inner && inner.TemplatedParent != f && Clickable(inner)) return null;
        }
        return null;
    }

    public static bool Clickable(FrameworkElement f) => f switch
    {
        Thumb => false,
        ButtonBase or ComboBox or Slider or ListBoxItem or TreeViewItem or TabItem or DataGridRow or MenuItem or PasswordBox => true,
        TextBoxBase box => !box.IsReadOnly,
        Control => false,
        // a Border or TextBlock that listens for clicks: a tab, the address bar. Not a canvas (too tall) or a drag handle
        _ => f.ActualHeight <= 64 && !IsDragCursor(f.Cursor) && Listens(f),
    };

    private static bool IsDragCursor(Cursor? c) => c != null && (c == Cursors.SizeWE || c == Cursors.SizeNS || c == Cursors.SizeAll || c == Cursors.SizeNESW || c == Cursors.SizeNWSE);

    private static readonly PropertyInfo? Store = typeof(UIElement).GetProperty("EventHandlersStore", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly MethodInfo? Handlers = Store?.PropertyType.GetMethod("GetRoutedEventHandlers", BindingFlags.Instance | BindingFlags.Public);
    private static readonly MethodInfo? OnClick = typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly RoutedEvent[] Clicks =
    {
        UIElement.MouseLeftButtonDownEvent, UIElement.MouseLeftButtonUpEvent, UIElement.PreviewMouseLeftButtonDownEvent,
        UIElement.PreviewMouseLeftButtonUpEvent, Mouse.MouseDownEvent, Mouse.MouseUpEvent,
    };

    private static bool Listens(FrameworkElement f)
    {
        if (Store?.GetValue(f) is not { } store || Handlers == null) return false;
        bool Has(RoutedEvent e) => Handlers!.Invoke(store, new object[] { e }) != null;
        return !Has(UIElement.LostMouseCaptureEvent) && Clicks.Any(Has);   // watching the capture go: a drag handle
    }

    private static Action PressOf(FrameworkElement f, UIElement hit) => f switch
    {
        // what a click does: toggles, raises Click, runs the command (UI Automation's Toggle raises no Click)
        ButtonBase b => () => OnClick!.Invoke(b, null),
        ComboBox c => () => { c.Focus(); c.IsDropDownOpen = true; },
        TextBoxBase or PasswordBox or Slider => () => Keyboard.Focus(f),
        // a file list: select the row, Enter opens it (its mouse handlers ask where the pointer really is)
        ListBoxItem item when ItemsControl.ItemsControlFromItemContainer(item) is ListBox { SelectionMode: not SelectionMode.Single } list =>
            () => { list.UnselectAll(); item.IsSelected = true; item.Focus(); },
        // a Border gets the click itself: a scroller between it and the point would take it (the address bar's folder names)
        _ => () => Click(f is Control ? hit : f),
    };

    /// <summary>A left click as routed events, with no real input.</summary>
    private static void Click(UIElement at)
    {
        foreach (var e in new[] { Mouse.PreviewMouseDownEvent, Mouse.MouseDownEvent, Mouse.PreviewMouseUpEvent, Mouse.MouseUpEvent })
            at.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = e });
        if (Mouse.Captured != null) Mouse.Capture(null);
    }

    private static void Activate(string code, Target t)
    {
        if (!t.Element.IsVisible || !t.Element.IsEnabled) return;
        if (App.TestMode) Log.Info($"KeyTips: {code} -> {t.Name}");
        (Window.GetWindow(t.Element) as IKeyTipHost)?.Pressing(t.Element);
        t.Press();
    }

    /// <summary>What the log calls a badge's control.</summary>
    private static string NameOf(FrameworkElement f)
    {
        string? text = f.Name.Length > 0 ? f.Name : AutomationProperties.GetName(f) is { Length: > 0 } named ? named
            : f.ToolTip as string ?? (f as ContentControl)?.Content as string;
        // an icon button's content is a glyph; a row's or a menu button's name is the text in it
        if (text == null || text.Length == 1 && text[0] >= '\uE000') text = Text(f);
        return $"{f.GetType().Name} {text}".Replace('|', '/').ReplaceLineEndings(" ");

        static string Text(DependencyObject d)
        {
            if (d is TextBlock { Text: { Length: > 0 } t } && t[0] < '\uE000') return t;
            for (int i = 0, n = VisualTreeHelper.GetChildrenCount(d); i < n; i++)
                if (Text(VisualTreeHelper.GetChild(d, i)) is { Length: > 0 } found) return found;
            return "";
        }
    }
}
