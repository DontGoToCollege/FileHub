using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FileHub.Core.Settings;
using FileHub.UI.Common;
using FileHub.UI.Controls;

namespace FileHub.UI.Explorer;

/// <summary>The Explorer window's keyboard shortcuts, media keys and mouse back/forward buttons.</summary>
public partial class ExplorerWindow
{
    /// <summary>The owner's sort hotkeys (Sort options): "sort:&lt;key&gt;" or "sortdir:asc/desc", or null.</summary>
    private static string? SortHotkeyCommand(Key key)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return null;
        // in a text box, Ctrl+Alt is AltGr (typing characters) and plain keys are typing
        var mods = Keyboard.Modifiers;
        if (InTextBox && (mods == ModifierKeys.None || mods.HasFlag(ModifierKeys.Control | ModifierKeys.Alt) || mods == ModifierKeys.Shift)) return null;
        string g = ListEditorWindow.FormatGesture(mods, key);
        foreach (var (k, v) in AppSettings.Current.Explorer.SortHotkeys)
            if (string.Equals(v, g, StringComparison.OrdinalIgnoreCase))
                return k == "Ascending" ? "sortdir:asc" : k == "Descending" ? "sortdir:desc" : "sort:" + k;
        return null;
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

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control), shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;   // with Alt held WPF reports Key.System
        var pane = _active?.Pane;
        // any key ends a snap drag; Esc does only that
        if (key is not (Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt) && CancelSnapDrag() && key == Key.Escape)
        { _escUsed = true; e.Handled = true; base.OnPreviewKeyDown(e); return; }
        // uosc's subtitle search is open over a video: the keys are its until it closes
        if (SearchWithKeys is { } search)
        {
            if (search.SubtitleKey(ListEditorWindow.FormatGesture(Keyboard.Modifiers, key))) { if (key == Key.Escape) _escUsed = true; e.Handled = true; base.OnPreviewKeyDown(e); return; }
            // a character (AltGr's too) is no shortcut: left alone, it arrives in OnPreviewTextInput
            if ((Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift || ctrl && alt) && key is not (>= Key.F1 and <= Key.F24 or >= Key.BrowserBack and <= Key.LaunchApplication2))
            { base.OnPreviewKeyDown(e); return; }
        }
        if (pane != null && !InTextBox && (pane.Media.CropKey(ListEditorWindow.FormatGesture(Keyboard.Modifiers, key), false) || pane.Media.SlideKey(ListEditorWindow.FormatGesture(Keyboard.Modifiers, key))))
        { if (key == Key.Escape) _escUsed = true; e.Handled = true; base.OnPreviewKeyDown(e); return; }
        // the quick preview's keys, also from its own read-only text; not while its password box is typed in
        if (pane != null && !(Keyboard.FocusedElement is TextBox { IsReadOnly: false } or PasswordBox) && pane.QuickPreviewKey(ListEditorWindow.FormatGesture(Keyboard.Modifiers, key), e.IsRepeat))
        { if (key == Key.Escape) _escUsed = true; e.Handled = true; base.OnPreviewKeyDown(e); return; }
        // Hub → Shortcuts bindings; in a text box plain, Shift and AltGr keys are typing, and Ctrl+Z and Ctrl+Y there are the typing's
        bool inText = InTextBox;
        var mods = Keyboard.Modifiers;
        bool typing = inText && ((mods is ModifierKeys.None or ModifierKeys.Shift) && key is not (>= Key.F1 and <= Key.F24 or Key.BrowserBack or Key.BrowserForward) || mods.HasFlag(ModifierKeys.Control | ModifierKeys.Alt));   // Ctrl+Alt is AltGr
        string? bound = typing ? null
            : Shortcuts.Match(ListEditorWindow.FormatGesture(mods, key), "reopentab", "newtab", "closetab", "nexttab", "prevtab", "undo", "redo", "dual", "newfolder",
                "newwindow", "address", "search", "preview", "copypath", "refresh", "back", "forward", "up",
                "tab1", "tab2", "tab3", "tab4", "tab5", "tab6", "tab7", "tab8", "tab9", "view1", "view2", "view3", "view4", "view5", "view6",
                "address2", "search2", "undo2", "back2", "forward2", "help", "collapsegroups", "expandgroups", "compare");
        if (bound is "undo" or "redo" && inText && mods == ModifierKeys.Control) bound = null;
        bool viewerFull = pane?.ViewerState is ViewerState.Full or ViewerState.Fullscreen;
        // a PDF's markup takes Delete and Esc first: with something selected, Delete is never the file's
        if (!inText && pane != null && MarkupKey(pane, ListEditorWindow.FormatGesture(mods, key), pane.Media.IsKeyboardFocusWithin))
        { if (key == Key.Escape) _escUsed = true; e.Handled = true; base.OnPreviewKeyDown(e); return; }
        if (viewerFull && bound is "back" or "back2") bound = "viewerleave";   // Alt+Left leaves Full window instead of going back a folder
        // Ctrl+Z undoes (and Ctrl+Y redoes) in a PDF form while its viewer has the keys
        if (bound is "undo" or "undo2" or "redo" && !inText && pane != null && (viewerFull || pane.Media.IsKeyboardFocusWithin) && pane.Media.PdfUndo(bound == "redo")) { e.Handled = true; base.OnPreviewKeyDown(e); return; }
        // Ctrl+F finds in the PDF while its viewer has the keys (in Full window and fullscreen it always does)
        if (bound == "search" && pane != null && (viewerFull || pane.Media.IsKeyboardFocusWithin) && pane.Media.PdfFind()) { e.Handled = true; base.OnPreviewKeyDown(e); return; }
        string g = ListEditorWindow.FormatGesture(mods, key is >= Key.NumPad0 and <= Key.NumPad9 ? Key.D0 + (key - Key.NumPad0) : key);   // numpad digits act as top-row ones
        // snap layout: Esc acts on the active tile (not the window), F11 works from a folder tile too
        bool leave = bound == "viewerleave" || bound == null && Shortcuts.Is("viewerleave", g);
        if (!e.IsRepeat) _escUsed = false;
        else if (leave && !inText && (_tiled || _escUsed)) { e.Handled = true; base.OnPreviewKeyDown(e); return; }   // a held Esc counts once
        if (_tiled && pane != null && !inText && Keyboard.FocusedElement is not GridSplitter { IsDragging: true })   // a divider being dragged takes its own Esc
        {
            if (leave) { _escUsed = true; TileEsc(); e.Handled = true; base.OnPreviewKeyDown(e); return; }
            if (!viewerFull && bound == null && Shortcuts.Is("viewerfullscreen", g)) { ToggleTilesFullscreen(); e.Handled = true; base.OnPreviewKeyDown(e); return; }
        }
        if (pane != null && !inText && (bound == "viewerleave" ? RunMediaShortcut(bound, pane) : bound == null && MediaKey(pane, g, pane.Media.IsKeyboardFocusWithin, pane.FileList.IsKeyboardFocusWithin)))
        { e.Handled = true; base.OnPreviewKeyDown(e); return; }
        if (pane != null && SortHotkeyCommand(key) is { } sortCmd) { pane.Execute(sortCmd); e.Handled = true; }
        else if (bound != null) { RunShortcut(bound, pane); e.Handled = true; }
        else if (key == Key.Escape && Picking && !inText) { Close(); e.Handled = true; }
        base.OnPreviewKeyDown(e);
    }

    /// <summary>Delete and Esc for the marks on a PDF, while its viewer has the keys (in Full window and fullscreen it
    /// always does). True when used.</summary>
    public static bool MarkupKey(ExplorerPane pane, string gesture, bool viewerFocused)
        => (viewerFocused || pane.ViewerState is ViewerState.Full or ViewerState.Fullscreen) && pane.Media.PdfMarkKey(gesture);

    /// <summary>A key for the media viewer: in Full window and fullscreen always, in Split only while the viewer has the
    /// keys, except play/pause (Space), which also works from the list unless the user is typing a name to jump to it.
    /// True when it was used.</summary>
    public static bool MediaKey(ExplorerPane pane, string gesture, bool viewerFocused, bool listFocused)
    {
        if (pane.Media.CropKey(gesture, viewerFocused) || pane.Media.SlideKey(gesture)) return true;
        if (pane.ViewerState is ViewerState.Full or ViewerState.Fullscreen || viewerFocused)
        {
            if (viewerFocused && pane.Media.PdfSidebarKey(gesture)) return false;
            if (pane.Media.PdfScroll(gesture)) return true;   // Up/Down, Page Up/Down, Space, Home/End scroll a PDF
            foreach (var id in MediaIds)
                if (Shortcuts.Is(id, gesture) && RunMediaShortcut(id, pane)) return true;
            return false;
        }
        return pane.ViewerState == ViewerState.Split && listFocused && !pane.FileList.TypingAhead && (pane.Media.IsVideoShown || pane.Media.IsAudioShown)
               && gesture == "Space" && Shortcuts.Is("viewerplay", gesture) && pane.Media.VideoCommand("toggle");
    }

    /// <summary>One of the "Media viewer" keys (crop mode swallows them).</summary>
    internal static bool IsMediaGesture(string gesture) => MediaIds.Any(id => Shortcuts.Is(id, gesture));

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
