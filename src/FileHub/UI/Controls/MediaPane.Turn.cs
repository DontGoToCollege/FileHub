using System.Runtime.CompilerServices;

namespace FileHub.UI.Controls;

// A turn outside crop mode goes into the file (TurnSaver); here: which turns those are, and what the panes show once it's written.
public partial class MediaPane
{
    private static readonly ConditionalWeakTable<MediaPane, object> _panes = new();   // every pane there is, none kept alive by it
    private (string path, long ticks)? _turned;   // FileHub's own write: the list reporting it isn't a reason to load anew
    private string? _swapKey;                     // the written file decoding, to replace the bitmap that was turned on screen

    private void TurnPressed(int dir)
    {
        if (!IsPreview && _video == null && _current is { } item && IsPicture(item)) TurnSaver.Turn(item.FullPath, dir);
    }

    internal static void EveryTurned(string path, long ticks) { foreach (var (pane, _) in _panes.ToList()) pane.Turned(path, ticks); }
    internal static void EveryTurnRefused(string path, string why) { foreach (var (pane, _) in _panes.ToList()) pane.TurnRefused(path, why); }

    private bool Shows(string path) => _current is { } i && _video == null && _view != null && StageHost.Visibility == System.Windows.Visibility.Visible
        && i.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase);

    private void Turned(string path, long ticks)
    {
        // nothing decoded from the old file is of use
        string mine = path + "|";
        foreach (var k in _cache.Keys.Where(k => k.StartsWith(mine, StringComparison.OrdinalIgnoreCase)).ToList()) _cache.Remove(k);
        foreach (var (k, p) in _pending.Where(p => p.Key.StartsWith(mine, StringComparison.OrdinalIgnoreCase)).ToList()) { p.cts.Cancel(); _pending.Remove(k); }
        if (!Shows(path)) return;
        CancelCrop();   // its picture and box are of the file before the turn (another tile's turn, or Ctrl+Z)
        string shown = _current!.FullPath;
        _turned = (shown, ticks);
        _fullCts?.Cancel();
        _shownKey = _swapKey = shown + "|" + ticks;
        Decode(_shownKey, shown);
    }

    private void TurnRefused(string path, string why)
    {
        if (!Shows(path)) return;
        _view!.Note(why);
        CropIfWanted();
    }
}
