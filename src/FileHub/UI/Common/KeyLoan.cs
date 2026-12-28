using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using FileHub.Platform;

namespace FileHub.UI.Common;

/// <summary>
/// The keyboard, lent to a surface that never takes it by itself (the taskbar, the Open/Save strip): where it was, and
/// giving it back. A test copy only ever does this on the test's own hidden desktop.
/// </summary>
public static class KeyLoan
{
    public readonly record struct Was(IntPtr Window, IInputElement? Element);

    public static Was Now() => new(Native.GetForegroundWindow(), Keyboard.FocusedElement);

    public static bool Take(Window w)
    {
        if (App.TestMode) { if (!App.TestTakeFocus(w)) return false; }
        else
        {
            var h = new WindowInteropHelper(w).Handle;
            if (!Native.ForceForeground(h)) return false;
            SetFocus(h);   // WPF leaves a no-activate window without the focus
        }
        Keyboard.Focus(w);
        return true;
    }

    public static void GiveBack(Was was)
    {
        if (!App.TestMode) { if (was.Window != IntPtr.Zero) Native.ForceForeground(was.Window); return; }
        // a test copy's "before" is one of its own windows
        var to = was.Element is DependencyObject d ? Window.GetWindow(d) : null;
        if (to != null && App.TestTakeFocus(to)) Keyboard.Focus(was.Element);
        Log.Info("Test keys given back to " + (to?.Title ?? "nothing"));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr hwnd);
}

/// <summary>An accent outline round the item the keys are on. Drawn over it, so nothing changes size or look without it.</summary>
public sealed class KeyMark : Adorner
{
    private KeyMark(UIElement on) : base(on) => IsHitTestVisible = false;

    /// <summary>Moves <paramref name="mark"/> to <paramref name="on"/>; null takes it away.</summary>
    public static void Set(ref KeyMark? mark, UIElement? on)
    {
        if (mark != null) AdornerLayer.GetAdornerLayer(mark.AdornedElement)?.Remove(mark);
        mark = null;
        if (on != null && AdornerLayer.GetAdornerLayer(on) is { } layer) layer.Add(mark = new KeyMark(on));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = AdornedElement.RenderSize;
        if (size.Width < 2 || size.Height < 2) return;
        dc.DrawRoundedRectangle(null, new Pen((Brush)FindResource("AccentBrush"), 2), new Rect(1, 1, size.Width - 2, size.Height - 2), 4, 4);
    }
}
