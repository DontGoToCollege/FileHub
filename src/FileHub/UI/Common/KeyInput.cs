using System.Windows.Input;
using System.Windows.Interop;
using FileHub.Platform;

namespace FileHub.UI.Common;

/// <summary>
/// The modifiers and repeat flag of the key in hand. Key handlers read them here, not from the keyboard, so the test
/// switch --press can send a key through the real handlers with no real input.
/// </summary>
public static class KeyInput
{
    private static (ModifierKeys Mods, bool Repeat)? _sent;

    private static ModifierKeys? _handed;

    public static ModifierKeys Modifiers => _plain ? ModifierKeys.None : _sent?.Mods ?? _handed ?? Keyboard.Modifiers;

    private static bool _plain;

    /// <summary>Runs what a key or a menu entry asked for with no modifier counted: the Ctrl of Ctrl+E is part of the key, not
    /// a Ctrl+click that opens a new tab.</summary>
    public static void Plain(Action run)
    {
        bool was = _plain;
        _plain = true;
        try { run(); }
        finally { _plain = was; }
    }

    /// <summary>The key in hand came from the hook with a Ctrl that is no longer down for WPF's own boxes.</summary>
    public static bool CtrlOnlyHanded => _handed == ModifierKeys.Control && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control);

    /// <summary>The keyboard hook posts a key it took with its modifiers in the message: a busy window would otherwise read
    /// them after they were let go. They hold until the next message.</summary>
    public static void Watch() => ComponentDispatcher.ThreadFilterMessage += (ref MSG msg, ref bool _) =>
        _handed = msg.message is 0x100 or 0x104 ? KeyboardHook.Handed(msg.lParam.ToInt64()) : null;   // WM_KEYDOWN, WM_SYSKEYDOWN
    public static bool Repeat(KeyEventArgs e) => _sent?.Repeat ?? e.IsRepeat;

    /// <summary>A --press key is going through: nothing it does may write the owner's clipboard.</summary>
    public static bool Sent => _sent != null;

    public static void Send(ModifierKeys mods, bool repeat, Action press)
    {
        _sent = (mods, repeat);
        try { press(); }
        finally { _sent = null; }
    }
}
