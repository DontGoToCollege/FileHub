using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FileHub.Core.Settings;
using FileHub.UI.Common;
using FileHub.UI.Controls;

namespace FileHub.UI.Explorer;

/// <summary>The quick preview over the pane's folder (Space): what it shows follows the selection, and its keys move the selection on.</summary>
public partial class ExplorerPane
{
    private QuickPreview? _quick;
    private FileItem? _quickAt;   // three or more selected: the one shown
    private int _quickPlace;      // where the shown file is in the list, should it go

    private static bool Same(FileItem a, FileItem b) => string.Equals(a.FullPath, b.FullPath, StringComparison.OrdinalIgnoreCase);
    private List<FileItem> QuickSelection() => FileList.SelectedItems.Where(i => !i.IsVirtual).ToList();

    /// <summary>The selected files in the list's order (a closed group's aren't in it: then as they are).</summary>
    private List<FileItem> QuickOrder(List<FileItem> sel)
    {
        var set = sel.ToHashSet();
        var order = FileList.Inner.Items.OfType<FileItem>().Where(set.Contains).ToList();
        return order.Count < sel.Count ? sel : order;
    }

    /// <summary>One selected: that; two: both; more: the one shown, at first the one with the focus.</summary>
    private List<FileItem> QuickItems()
    {
        var sel = QuickSelection();
        if (sel.Count < 3) _quickAt = null;
        if (sel.Count == 1) _quickPlace = Math.Max(0, FileList.Inner.Items.IndexOf(sel[0]));
        if (sel.Count < 2) return sel;
        var order = QuickOrder(sel);
        if (sel.Count == 2) return order;
        var was = _quickAt ?? FileList.FocusedItem;
        _quickAt = order.FirstOrDefault(i => was != null && Same(i, was)) ?? order[0];
        return new() { _quickAt };
    }

    /// <summary>Space: false when there's nothing to preview, or the viewer or the tiles have the window (it then keeps its meaning).</summary>
    private bool OpenQuickPreview()
    {
        if (IsTile || IsFull(_viewerState) || _quick is { IsOpen: true } || QuickItems() is not { Count: > 0 } items) return false;
        if (_quick == null)
        {
            _quick = new QuickPreview { Neighbor = dir => QuickNext(dir) };
            _quick.CloseRequested += () => CloseQuickPreview();
            _quick.Command += QuickCommand;
            Grid.SetRowSpan(_quick, 4);
            ((Grid)Content).Children.Add(_quick);
            Unloaded += (_, _) => CloseQuickPreview(keys: false);
            // the keys went to the search box, the address bar or the tree: the preview is done
            GotKeyboardFocus += (_, e) =>
            {
                if (_quick.IsOpen && !(e.NewFocus is MenuItem or System.Windows.Controls.ContextMenu) && !_quick.IsKeyboardFocusWithin && !FileList.IsKeyboardFocusWithin) CloseQuickPreview(keys: false);
            };
        }
        Media.GiveUpPlayer();
        Media.VideoCommand("pause");   // sound in the side pane
        _quick.Show(items);
        return true;
    }

    /// <summary>Closes it (nothing when it isn't open); the side pane catches up, and with <paramref name="keys"/> the list has the keys again.</summary>
    public void CloseQuickPreview(bool keys = true)
    {
        if (_quick is not { IsOpen: true } q) return;
        var at = _quickAt ?? FileList.SelectedItem;
        _quickAt = null;
        q.Close();
        (Window.GetWindow(this) as ExplorerWindow)?.KeepOnePlayer();
        UpdateSelectionStatus();
        if (keys && at != null) FileList.Reveal(at);
    }

    /// <summary>The selection changed: an open preview shows it instead of the side pane.</summary>
    private bool FollowQuickPreview()
    {
        if (_quick is not { IsOpen: true } q) return false;
        if (QuickItems() is { Count: > 0 } items) q.Show(items); else q.CheckGone();
        return true;
    }

    /// <summary>A key while the preview is open; true when it was used. With it closed, the list opens it (FileListControl.QuickPreviewKey).</summary>
    public bool QuickPreviewKey(string gesture, bool repeat = false)
    {
        if (_quick is not { IsOpen: true } q) return false;
        if (gesture == "Esc" || Shortcuts.Is("quickpreview", gesture) && !FileList.TypingAhead) { if (!repeat) CloseQuickPreview(); return true; }
        if (Shortcuts.Is("open", gesture))
        {
            var f = _quickAt ?? FileList.SelectedItem;
            CloseQuickPreview();
            if (f != null && !repeat) OnItemActivated(f);
            return true;
        }
        // of several selected only one is seen: Delete shows them all first instead of deleting what isn't on screen
        if ((Shortcuts.Is("delete", gesture) || Shortcuts.Is("permanentdelete", gesture)) && QuickSelection().Count > 2) { CloseQuickPreview(); return true; }
        // the list with the keys opens its box, and a queued hand-back would commit it at once
        if (Shortcuts.Is("rename", gesture)) { CloseQuickPreview(keys: !FileList.Inner.IsKeyboardFocusWithin); return false; }
        if (gesture is not ("Left" or "Up" or "Right" or "Down")) return q.Scroll(gesture);
        QuickStep(gesture is "Right" or "Down" ? 1 : -1, byRow: gesture is "Up" or "Down");
        return true;
    }

    private void QuickStep(int dir, bool byRow = false)
    {
        if (QuickNext(dir, byRow) is not { } next) return;
        if (_quickAt == null) { FileList.SelectItem(next); return; }   // the preview follows the selection
        _quickAt = next;
        FileList.Inner.ScrollIntoView(next);
        _quick!.Show(new[] { next });
    }

    /// <summary>The file an arrow goes to: the next or previous in the list's order (in icon views Up and Down go by row), or
    /// among the selected ones when there are three or more. Null at the ends, and with two side by side.</summary>
    private FileItem? QuickNext(int dir, bool byRow = false)
    {
        var sel = QuickSelection();
        if (sel.Count == 2) return null;
        if (sel.Count > 2)
        {
            var order = QuickOrder(sel);
            int at = _quickAt == null ? -1 : order.FindIndex(i => Same(i, _quickAt));
            return at < 0 ? null : order.ElementAtOrDefault(at + dir);
        }
        var shown = FileList.Inner.Items;
        // the shown file was deleted: on from where it was
        int i = sel.Count == 1 ? shown.IndexOf(sel[0]) : dir > 0 ? _quickPlace - 1 : _quickPlace;
        int next = byRow && sel.Count == 1 && FileList.RowStep(i, dir) is { } row ? row : NextFile(shown.Count, i, dir, false, j => shown[j] is FileItem { IsVirtual: false });
        return next < 0 ? null : shown[next] as FileItem;
    }

    /// <summary>The viewer's own buttons and menu in the card.</summary>
    private void QuickCommand(string cmd, FileItem item)
    {
        switch (cmd)
        {
            case "next" or "prev": QuickStep(cmd == "next" ? 1 : -1); break;
            case "full" or "fullscreen": CloseQuickPreview(keys: false); OpenInViewer(item); if (cmd == "fullscreen") ToggleFullscreen(); break;
            case "showinfolder": CloseQuickPreview(); ShowInFolder(item.FullPath); break;
            case "openwith" or "properties": ExecuteFor(cmd, new[] { item }); break;
            case "back": CloseQuickPreview(); break;
        }
    }

    /// <summary>The pane's viewer and those of an open preview.</summary>
    /// <summary>The viewer (side pane or preview) with uosc's subtitle search open, or null.</summary>
    internal MediaPane? SubtitleSearch => Viewers.FirstOrDefault(m => m.IsSearchingSubtitles);

    internal IEnumerable<MediaPane> Viewers => _quick == null ? new[] { Media } : _quick.Viewers.Prepend(Media);

    /// <summary>Nothing is being watched: no preview, no viewer in the whole window, no video or sound beside the list.</summary>
    internal bool IsAtRest => _quick is not { IsOpen: true } && !IsFull(_viewerState) && !(_viewerState == ViewerState.Split && (Media.IsVideoShown || Media.IsAudioShown));

    internal bool QuickPreviewOpen => _quick is { IsOpen: true };

    /// <summary>For --focus preview: the open preview's viewer.</summary>
    internal MediaPane? TestPreview => _quick is { IsOpen: true } q ? q.Viewers.FirstOrDefault() : null;

    /// <summary>For --viewer-state.</summary>
    public Dictionary<string, object?>? QuickPreviewInfo() => _quick?.Info();
}
