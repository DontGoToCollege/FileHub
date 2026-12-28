using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FileHub.Core.Keys;
using FileHub.Core.Settings;
using FileHub.UI.Common;
using FileHub.UI.Controls;

namespace FileHub.UI.Explorer;

/// <summary>The Explorer window's keyboard shortcuts, media keys and mouse back/forward buttons.</summary>
public partial class ExplorerWindow : IKeySurface, IKeyTipHost
{
    /// <summary>A key tip is pressed somewhere: its pane is the active one, as for a click.</summary>
    void IKeyTipHost.Pressing(DependencyObject at)
    {
        for (var d = at; d != null; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
            if (d is ExplorerPane p) { PaneFocused(SlotOf(p)); return; }
    }

    bool IKeyTipHost.Elsewhere(DependencyObject at)
    {
        // the other pane's buttons and another tab's close button: the action's key wouldn't act on them; nor on the search
        // box while a PDF has the keys, where Ctrl+F is its own Find
        if (at is TextBox { Name: "SearchBox" } && KeyArea() == Area.Pdf) return true;
        for (var d = at; d != null; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
            if (d is ExplorerPane p && p != _active?.Pane || d is ListBoxItem { IsSelected: false, DataContext: not FileItem }) return true;
        return false;
    }

    IKeyTipDrawer? IKeyTipHost.Drawer() => _active?.Pane.Media.VideoBadges();

    /// <summary>The viewer's area while its keys are live (by what it shows), else the Explorer's.</summary>
    public Area? KeyArea()
    {
        if (_active?.Pane is not { } pane || !KeyStack().Contains("viewer")) return Area.Explorer;
        var media = pane.PreviewViewerWithKeys ?? pane.Media;
        return media.IsPdfShown ? Area.Pdf : media.IsVideoShown || media.IsAudioShown ? Area.Video : pane.MediaItem != null ? Area.Picture : Area.Explorer;
    }

    /// <summary>A box that's being typed in (a password box isn't a TextBoxBase).</summary>
    private static bool InTextBox => Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox || PdfView.IsFieldEditor(Keyboard.FocusedElement);

    /// <summary>The viewer with uosc's subtitle search open, when the keys are meant for it: it has them, or it fills the
    /// window. Beside the list with the list in use, Enter opens the file as ever.</summary>
    private MediaPane? SearchWithKeys => !InTextBox && _active?.Pane is { } p && p.SubtitleSearch is { } s
        && (s.IsKeyboardFocusWithin || p.ViewerState is ViewerState.Full or ViewerState.Fullscreen) ? s : null;

    protected override void OnPreviewTextInput(TextCompositionEventArgs e)
    {
        if (SearchWithKeys is { } search) { search.SubtitleType(e.Text); e.Handled = true; }
        base.OnPreviewTextInput(e);
    }

    static ExplorerWindow() => KeyDispatcher.Install();

    /// <summary>Any key ends a snap drag; Esc does only that.</summary>
    bool IKeySurface.BeforeKey(Key key) => CancelSnapDrag() && key == Key.Escape;

    /// <summary>Where the keys are: the focused part of the active pane, plus what has them without focus (a viewer that
    /// fills the window, crop mode, a slideshow, the quick preview, the tiles).</summary>
    public IReadOnlyList<string> KeyStack()
    {
        var stack = new List<string>(8);
        if (SearchWithKeys != null) stack.Add("subtitles");
        if (_active?.Pane is { } pane)
        {
            var focus = Keyboard.FocusedElement;
            bool text = InTextBox, full = pane.ViewerState is ViewerState.Full or ViewerState.Fullscreen, viewer = pane.Media.IsKeyboardFocusWithin;
            if (!text) { stack.Add("crop"); stack.Add("slideshow"); }
            // the quick preview's keys, also from its own read-only text; not while its password box is typed in
            bool preview = pane.QuickPreviewOpen && focus is not (TextBox { IsReadOnly: false } or PasswordBox);
            if (preview) stack.Add("preview");
            // a clicked preview card is the viewer then, and the list under it still takes what the preview leaves
            bool card = pane.PreviewViewerWithKeys != null;
            if (text) stack.Add("text");
            if (!text && (full || viewer || card)) stack.Add("markup");   // a PDF's marks take Delete and Esc first
            if (!text && _tiled) stack.Add("tile");
            if (full || viewer || card) { stack.Add("video"); stack.Add("pdf"); stack.Add("viewer"); }
            if (!text && pane.FileList.Inner.IsKeyboardFocusWithin || preview && pane.PreviewHasKeys) stack.Add("list");
        }
        stack.Add("explorer");
        return stack;
    }

    public KeyResult RunKey(KeyAction action, string gesture, bool repeat)
    {
        static KeyResult If(bool used) => used ? KeyResult.Used : KeyResult.NotHere;
        var pane = _active?.Pane;
        bool text = InTextBox;
        // a focused divider's arrows, and Esc while it is dragged, are the divider's
        if (Keyboard.FocusedElement is GridSplitter divider && (gesture is "Left" or "Right" or "Up" or "Down" || divider.IsDragging && gesture == "Esc")) return KeyResult.Widget;
        if (action.Id == "closepick")
        {
            if (!Picking || text) return KeyResult.NotHere;
            Close();
            return KeyResult.Used;
        }
        if (action.Id.StartsWith("sort.", StringComparison.Ordinal))
        {
            var by = action.Id[5..];
            pane?.Execute(by == "Ascending" ? "sortdir:asc" : by == "Descending" ? "sortdir:desc" : "sort:" + by);
            return If(pane != null);
        }
        if (pane != null)
        {
            var media = pane.Media;
            // the PDF keys and Copy act on the viewer that has the keys: a clicked preview card, else the side pane's
            var card = pane.PreviewViewerWithKeys;
            var pdf = card ?? media;
            bool full = pane.ViewerState is ViewerState.Full or ViewerState.Fullscreen, viewer = media.IsKeyboardFocusWithin;
            if (action.Place == "preview")
            {
                // Plain only for opening (the Ctrl of Ctrl+E isn't a new tab): Delete pumps messages, and keys read then keep theirs
                var did = KeyResult.NotHere;
                if (action.Id == "previewopen") KeyInput.Plain(() => did = pane.QuickPreviewKey(action, gesture, repeat));
                else did = pane.QuickPreviewKey(action, gesture, repeat);
                return did;
            }
            switch (action.Id)
            {
                case "subtitles.key": return If(SearchWithKeys?.SubtitleKey(gesture) == true);
                // while cropping, Space is the crop bar's button, not play/pause
                case "crop.key": return media.CropKey(gesture, viewer) ? KeyResult.Used : gesture == "Space" && media.IsCropping && (viewer || full) ? KeyResult.Widget : KeyResult.NotHere;
                case "slideshow.key": return If(media.SlideKey(gesture));
                case "markdelete": return If(pdf.PdfMarkDelete());
                case "markescape": return If(pdf.PdfMarkEscape());
                case "tileleave": TileEsc(); return KeyResult.Used;   // snap layout: Esc acts on the active tile, not the window
                case "tilefullscreen": if (full) return KeyResult.NotHere; ToggleTilesFullscreen(); return KeyResult.Used;
                case "pdfundo" or "pdfredo": return If(!text && pdf.PdfUndo(action.Id == "pdfredo"));
                case "pdffind": return If(pdf.PdfFind());   // also from a box: Ctrl+F in the find bar goes back to it
                case "pdfsidebar": return !text && pdf.IsKeyboardFocusWithin && pdf.PdfSidebarHasKeys ? KeyResult.Widget : KeyResult.NotHere;
                case "pdfselectall" or "pdfescape" or "pdffindnext" or "pdffindprev" or "pdflineup" or "pdflinedown" or "pdfpageup" or "pdfpagedown" or "pdftop" or "pdfbottom":
                    return If(!text && pdf.PdfKey(action.Id));
                case "viewerback":
                    if (!full) return KeyResult.NotHere;
                    if (_tiled && !text) { TileEsc(); return KeyResult.Used; }
                    return If(RunMediaShortcut("viewerleave", pane));
                // the same keys as the file redo: pdfredo has had them, so with nothing to redo there they stay the files'
                case "viewerredo" when Shortcuts.Is("redo", gesture): return KeyResult.NotHere;
                // beside the list with the list in use, Space plays and pauses, unless a name is being typed to jump to it
                case "listplay":
                    return If(gesture == "Space" && pane.ViewerState == ViewerState.Split && !pane.FileList.TypingAhead && (media.IsVideoShown || media.IsAudioShown) && media.VideoCommand("toggle"));
            }
            // Open in new window's own key opens the folder picked in the list, as its menu entry does; Ctrl+N the one shown
            if (action.Id == "newwindow" && gesture == Shortcuts.Get("newwindow~2") && !text && pane.FileList.Inner.IsKeyboardFocusWithin
                && pane.FileList.SelectedItems is [{ IsDirectory: true, IsVirtual: false } chosen])
            {
                App.ShowExplorer(chosen.FullPath, newWindow: true);
                return KeyResult.Used;
            }
            if (action.Place == "list") return pane.FileList.RunKey(action, gesture, repeat);
            // a preview card copies, opens with and shows in folder: the other viewer keys would reach the side pane behind it
            if (action.Place is "video" or "pdf" or "viewer") return If(!text && (card == null ? RunMediaShortcut(action.Id, pane) : action.Id switch
            {
                "viewercopy" => card.PictureCommand("copy"),
                "vieweropenwith" => card.AskWindow("openwith"),
                "viewerfolder" => card.AskWindow("showinfolder"),
                _ => false,
            }));
        }
        RunShortcut(action.Id, pane);   // a window shortcut keeps its key even when it has nothing to do
        return KeyResult.Used;
    }

    /// <summary>A "Media viewer" key; false when it does nothing here (Esc in Split keeps its usual meaning).</summary>
    public static bool RunMediaShortcut(string id, ExplorerPane pane)
    {
        var m = pane.Media;
        if (id is "viewernextfile" or "viewerprevfile")
        {
            if (!m.IsVideoShown && !m.IsAudioShown) return false;
            m.MarkAudioStep();   // a playing audio file: the next one plays too
            return pane.StepMedia(id == "viewernextfile" ? 1 : -1, inSplit: true);
        }
        // a video key with no video or audio file keeps its usual meaning (the audio player takes the ones it has)
        bool V(string cmd, double arg = 0) => (m.IsVideoShown || m.IsAudioShown) && m.VideoCommand(cmd, arg);
        switch (id)
        {
            case "viewerplay" or "viewerplay2": return V("toggle");
            case "viewerseekfwd": return V("seekby", 5);
            case "viewerseekback": return V("seekby", -5);
            case "viewerjumpfwd": return V("seekby", 10);
            case "viewerjumpback": return V("seekby", -10);
            case "viewervolup": return V("volumeby", 5);
            case "viewervoldown": return V("volumeby", -5);
            case "viewerframe": return V("frame");
            case "viewerframeback": return V("frameback");
            case "viewerfaster": return V("speedby", 1.1);
            case "viewerslower": return V("speedby", 1 / 1.1);
            case "viewermute": return V("mute");
            case "viewersubs": return V("subs");
            case "viewernextsub": return V("nextsub");
            case "viewernextaudio": return V("nextaudio");
            case "viewershot": return V("screenshot");
            // F: Split → Full window; in Full window and fullscreen it toggles fullscreen, like F11 (owner, 2026-12-21)
            case "viewerfull": if (pane.ViewerState is ViewerState.Full or ViewerState.Fullscreen) { pane.ToggleFullscreen(); return true; } if (pane.ViewerState != ViewerState.Split) return false; pane.SetViewerState(ViewerState.Full); return true;
            case "viewerfullscreen": pane.ToggleFullscreen(); return true;
            case "viewerframeless":
                if (pane.ViewerState is not (ViewerState.Full or ViewerState.Fullscreen)) return false;
                AppSettings.Current.Viewer.Frameless = !AppSettings.Current.Viewer.Frameless; AppSettings.Current.Save();
                (GetWindow(pane) as ExplorerWindow)?.ApplyFrameless();
                pane.Media.ApplyChrome();
                return true;
            case "viewerleave": return pane.LeaveViewer();
            case "snapleft" or "snapright": return (GetWindow(pane) as ExplorerWindow)?.Snap(pane, id == "snapleft" ? Controls.TileSide.Left : Controls.TileSide.Right) == true;
            case "viewernext": pane.StepMedia(1); return pane.ViewerState is ViewerState.Full or ViewerState.Fullscreen;
            case "viewerprev": pane.StepMedia(-1); return pane.ViewerState is ViewerState.Full or ViewerState.Fullscreen;
            // pictures only: with none shown the key keeps its usual meaning (Ctrl+C copies the file)
            case "viewerfit": return pane.Media.PictureCommand("fit");
            case "viewer100": return pane.Media.PictureCommand("actual");
            case "viewerfitpage": return pane.Media.PictureCommand("fitpage");
            case "viewerrotate": return pane.Media.PictureCommand("rotate");
            case "viewerrotateleft": return pane.Media.PictureCommand("rotateleft");
            case "viewerzoomin" or "viewerzoomin2": return pane.Media.PictureCommand("zoomin");
            case "viewerzoomout" or "viewerzoomout2": return pane.Media.PictureCommand("zoomout");
            case "viewerfliph": return pane.Media.PictureCommand("fliph");
            case "viewerflipv": return pane.Media.PictureCommand("flipv");
            case "viewerinfo": return pane.Media.PictureCommand("info");
            case "viewercopy": return pane.Media.PictureCommand("copy");
            case "viewerhud": return pane.Media.ToggleHud();
            case "viewerslideshow": return pane.Media.ToggleSlideshow();
            case "viewercrop": return pane.Media.CropByKey(video: false);
            case "viewervideocrop": return pane.Media.CropByKey(video: true);
            case "vieweropenwith": return pane.ViewerCommand("openwith");
            case "viewerfolder": return pane.ViewerCommand("showinfolder");
            case "viewerproperties": return (m.IsVideoShown || m.IsAudioShown) && pane.ViewerCommand("properties");
            case "pdfhighlight": return m.IsPdfShown && m.PictureCommand("highlight");
            case "pdfunderline": return m.IsPdfShown && m.PictureCommand("underline");
            case "pdfstrike": return m.IsPdfShown && m.PictureCommand("strikeout");
            case "pdfnote": return m.IsPdfShown && m.PictureCommand("editnote");
            case "pdfcopylink": return m.IsPdfShown && m.PictureCommand("copylink");
            case "viewerprint": return pane.Media.IsPdfShown && pane.Media.PictureCommand("print");
            case "viewersave": return pane.Media.IsPdfShown && pane.Media.PictureCommand("save");
            case "viewersaveas": return pane.Media.IsPdfShown && pane.Media.PictureCommand("saveas");
            case "viewerredo": return pane.Media.IsPdfShown && pane.Media.PictureCommand("redo");
            case "viewermarkup": return pane.Media.IsPdfShown && pane.Media.PictureCommand("markup");
        }
        return false;
    }

    /// <summary>Test mode (--window-command): a window shortcut id (newtab, closetab, nexttab, dual…), or tearoff, focusleft, focusright.</summary>
    public void TestCommand(string id)
    {
        switch (id)
        {
            case "tearoff": if (_active != null) TearOff(_active); break;
            case "focusleft" or "focusright": PaneFocused(id == "focusright" ? 1 : 0); break;
            case "snapleft" or "snapright": if (ActivePane is { } sp) Snap(sp, id == "snapleft" ? Controls.TileSide.Left : Controls.TileSide.Right); break;
            case "closetile": if (_tiled && _active != null) CloseTab(_active); break;
            case "closewindow": Close(); break;
            case var z when z.StartsWith("size=", StringComparison.Ordinal): if (z[5..].Split('x') is [var sw, var sh]) { Width = double.Parse(sw); Height = double.Parse(sh); } break;
            case var t when t.StartsWith("tile=", StringComparison.Ordinal): if (_tiled && int.TryParse(t[5..], out int n) && n >= 1 && n <= _shown.Count) FocusTile(_shown[n - 1]); break;
            case var h when h.StartsWith("hit=", StringComparison.Ordinal): if (h[4..].Split(',') is [var hx, var hy]) TestHit(double.Parse(hx, System.Globalization.CultureInfo.InvariantCulture), double.Parse(hy, System.Globalization.CultureInfo.InvariantCulture)); break;
            case var s when s.StartsWith("swap=", StringComparison.Ordinal): if (s[5..].Split(',') is [var a, var b]) SwapTiles(int.Parse(a) - 1, int.Parse(b) - 1); break;
            case var d when d.StartsWith("divider=", StringComparison.Ordinal):   // a divider dragged: divider=<dx> (the first) or divider=<n>,<dx or dy> (DIPs)
                var part = d[8..].Split(',');
                if (WindowDividers(this).ElementAtOrDefault(part.Length > 1 ? int.Parse(part[0]) - 1 : 0) is { } bar)
                {
                    double by = double.Parse(part[^1], System.Globalization.CultureInfo.InvariantCulture);
                    bar.RaiseEvent(new System.Windows.Controls.Primitives.DragStartedEventArgs(0, 0));
                    bar.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(by, by));
                    bar.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(0, 0, false));
                }
                break;
            default: RunShortcut(id, ActivePane); break;
        }
    }

    /// <summary>The visible dividers between a window's panes (not the ones inside a pane), for tests.</summary>
    public static IEnumerable<GridSplitter> WindowDividers(DependencyObject root)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (c is ExplorerPane) continue;
            if (c is GridSplitter { IsVisible: true } g) yield return g;
            foreach (var found in WindowDividers(c)) yield return found;
        }
    }

    private void RunShortcut(string id, ExplorerPane? pane)
    {
        switch (id)
        {
            case "reopentab": if (_closed.Count > 0 && RoomForTile()) OpenTab(_closed.Pop()); break;
            case "newtab": if (RoomForTile()) OpenTab(_active?.Tab.Path); break;
            case "closetab": if (_active != null) CloseTab(_active); break;
            case "nexttab": case "prevtab":
                var order = _tiled ? _shown : Tabs.ToList();   // tiled: round the tiles
                if (order.Count > 1 && _active != null)
                    Activate(order[(order.IndexOf(_active) + (id == "prevtab" ? order.Count - 1 : 1)) % order.Count]);
                break;
            case "dual": ToggleDual(); break;
            case ['t', 'a', 'b', var d] when char.IsDigit(d): if (d - '1' < (_tiled ? _shown.Count : Tabs.Count)) Activate(_tiled ? _shown[d - '1'] : Tabs[d - '1']); break;
            case ['v', 'i', 'e', 'w', var v] when char.IsDigit(v): pane?.Execute("view:" + ContextMenuBuilder.ViewModes[v - '1'].Mode); break;
            case "address2": pane?.BeginAddressEdit(); break;
            case "search2": pane?.FocusSearch(); break;
            case "undo2": pane?.Execute("undo"); break;
            case "back2": pane?.Execute("back"); break;
            case "forward2": pane?.Execute("forward"); break;
            case "help": App.ShowHub(null, "help"); break;
            case "newwindow": App.ShowExplorer(_active?.Tab.Path, newWindow: true); break;
            case "address": pane?.BeginAddressEdit(); break;
            case "search": pane?.FocusSearch(); break;
            case "preview": pane?.TogglePreview(); break;
            default: pane?.Execute(id); break;   // undo, redo, newfolder, copypath, refresh, back, forward, up, collapse/expand groups
        }
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.XButton1) { _active?.Pane.Execute("back"); e.Handled = true; }
        else if (e.ChangedButton == MouseButton.XButton2) { _active?.Pane.Execute("forward"); e.Handled = true; }
        base.OnPreviewMouseDown(e);
    }
}
