using System.IO;
using System.Windows;
using System.Windows.Threading;
using FileHub.Core.Database;
using FileHub.Core.Indexing;
using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.Platform;
using FileHub.UI;
using FileHub.UI.Common;
using FileHub.UI.Explorer;
using FileHub.UI.Hub;
using FileHub.UI.Start;

namespace FileHub;

/// <summary>The --test command-line hooks (--viewer, --click, --snap…) and the helpers they drive.</summary>
public partial class App
{
    /// <summary>The test switches of <see cref="HandleArgs"/> (each needs --test), which calls this for any other "--" argument.</summary>
    private void HandleTestHook(string[] args, ref int i, ref bool any)
    {
        switch (args[i].ToLowerInvariant())
        {
            case "--jumplist" when TestMode:   // logs every window's jump list, for checking without a right-click
                foreach (var t in FileHub.UI.Taskbar.TaskList.Items)
                    foreach (var (cat, items) in FileHub.UI.Taskbar.JumpList.For(t.Hwnd))
                        Log.Info($"Jump list '{t.Title}' {cat}: {string.Join(" | ", items.Select(j => j.Separator ? "---" : j.Title + (j.Icon == null ? "" : "*")))}");
                any = true; break;
            case "--tray-dump" when TestMode:   // logs every tray icon: key (GUID or window:id), owner, tooltip
                foreach (var ti in FileHub.UI.Taskbar.TaskbarManager.Tray?.Items ?? [])
                    Log.Info($"Tray icon {ti.Key} {ti.Exe} hidden={ti.Hidden} promoted={ti.Promoted} v{ti.Version} '{ti.Tip.Replace('\n', ' ')}'");
                any = true; break;
            case "--defaults-selftest" when TestMode:   // checks the UserChoice checksum and a set on a made-up type, then removes it
            {
                using (var ow = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(@"Software\Classes\.fhtest\OpenWithProgids"))   // two apps compete: unset until a UserChoice picks one
                { ow.SetValue("inifile", Array.Empty<byte>(), Microsoft.Win32.RegistryValueKind.None); ow.SetValue("VLC.avi", Array.Empty<byte>(), Microsoft.Win32.RegistryValueKind.None); }
                string before = FileHub.Core.Shell.DefaultApps.CurrentProgId(".fhtest");
                bool matches = FileHub.Core.Shell.DefaultApps.ChecksumMatchesWindows();
                bool set = matches && FileHub.Core.Shell.DefaultApps.Set(new Dictionary<string, string> { [".fhtest"] = "txtfilelegacy" }).Count == 0;
                Log.Info($"Defaults self-test: checksum matches Windows = {matches}; .fhtest was '{before}', set = {set} (now '{FileHub.Core.Shell.DefaultApps.CurrentProgId(".fhtest")}'); " +
                         $"apps for videos: {string.Join(", ", FileHub.Core.Shell.DefaultApps.AppsFor(new[] { ".mp4", ".avi", ".mkv" }).Select(a => $"{a.Name} [{string.Join(" ", a.ProgIds.Keys)}]"))}");
                using (var uc = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.fhtest\UserChoice"))
                {
                    uint n = 512; var sb = new System.Text.StringBuilder(512);
                    int hr = Native.AssocQueryStringW(0, 20, ".fhtest", null, sb, ref n);
                    Log.Info($"Defaults self-test detail: UserChoice ProgId={uc?.GetValue("ProgId")} Hash={uc?.GetValue("Hash")}; raw lookup hr={hr:X8} '{sb}'; .txt is '{FileHub.Core.Shell.DefaultApps.CurrentProgId(".txt")}'");
                }
                Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.fhtest", false);
                Microsoft.Win32.Registry.LocalMachine.DeleteSubKeyTree(@"Software\Classes\.fhtest", false);   // (this PC runs UAC off: Windows reads only HKLM classes)
                any = true; break;
            }
            case "--snap" when TestMode && i + 2 < args.Length:
                // PrintWindow comes back blank while the session isn't composing (locked, screen off); WPF can always render itself
                SnapTestWindow(args[i + 1], args[i + 2]); i += 2; any = true; break;
            case "--pane-command" when TestMode && i + 1 < args.Length:
            {
                // runs a menu command (group:Type, view:LargeIcons, collapsegroups…) in the newest Explorer window, as tests can't open menus;
                // logs how long it took until the window was idle again
                string paneCmd = args[++i]; var sw = System.Diagnostics.Stopwatch.StartNew();
                UI.Explorer.ExplorerWindow.Front?.ActivePane?.Execute(paneCmd);
                Dispatcher.BeginInvoke(() => Log.Info($"Test pane command {paneCmd}: {sw.ElapsedMilliseconds} ms"), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                any = true; break;
            }
            case "--viewer" when TestMode && i + 1 < args.Length:
            {
                // media pane state in the newest Explorer window: full, split, close, fullscreen, leave, next, prev; pictures: fit, actual,
                // rotate, rotateleft, zoom <factor>, copy, view (a sleeping drive's View/Play button), hold <n> <ms> (next n times, one every ms,
                // crop <what> (MediaPane.CropTest), PDFs: page <n>, fitpage, pdfretry (and fit, actual, zoom, rotate), pdf <command> [argument] (PdfView.Test), pointer/drag;
                // like holding →); videos: play, pause, toggle, seek <s>, seekby <s>, mute, volume <n>, freeze/thaw (suspend mpv), retry;
                string vCmd = args[++i]; var sw = System.Diagnostics.Stopwatch.StartNew();
                double vArg = vCmd is "zoom" or "seek" or "seekby" or "volume" or "volumeby" or "speed" or "speedby" or "sid" or "aid" or "page" && i + 1 < args.Length && double.TryParse(args[++i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var z) ? z : 0;
                if (vCmd is "pointer" or "drag" or "holddrag" or "bardrag" && (vCmd == "pointer" ? 3 : 5) is var pn && i + pn < args.Length)   // the mouse over the viewer's stage (MediaPane.TestPointer)
                { UI.Explorer.ExplorerWindow.Front?.ActivePane?.Media.TestPointer(vCmd, args[(i + 1)..(i + 1 + pn)]); i += pn; any = true; break; }
                if (vCmd == "hold" && i + 2 < args.Length && int.TryParse(args[i + 1], out int holdN) && int.TryParse(args[i + 2], out int holdMs))
                {
                    i += 2;
                    if (UI.Explorer.ExplorerWindow.Front?.ActivePane is { } hp) HoldViewerNext(hp, holdN, holdMs);
                    any = true; break;
                }
                if (UI.Explorer.ExplorerWindow.Front?.ActivePane is { } vp)
                    switch (vCmd)
                    {
                        case "pdf" when i + 1 < args.Length:
                        {
                            string pdfCmd = args[++i], pdfArg = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : "";
                            if (!vp.Media.PdfTest(pdfCmd, pdfArg)) Log.Warn($"--viewer pdf {pdfCmd}: not done");
                            break;
                        }
                        case "crop" when i + 1 < args.Length:   // MediaPane.CropTest
                            vp.Media.CropTest(args[++i]);
                            break;
                        case "slideshow" when i + 1 < args.Length:   // MediaPane.SlideshowTest
                            vp.Media.SlideshowTest(args[++i]);
                            break;
                        case "pdfretry":
                            if (!vp.Media.PictureCommand("retry")) Log.Warn("--viewer pdfretry: no PDF shown");
                            break;
                        case "fit" or "actual" or "rotate" or "rotateleft" or "zoom" or "copy" or "view" or "page" or "fitpage":
                            if (!vp.Media.PictureCommand(vCmd, vArg)) Log.Warn($"--viewer {vCmd}: no picture shown");
                            break;
                        case "input" when i + 1 < args.Length:   // a raw mpv input line (mouse 10 20, keypress MOUSE_LEAVE, set pause yes)
                            if (vp.Media.Player is { } ip) ip.Input(args[++i]); else Log.Warn("--viewer input: no video shown");
                            break;
                        case "play" or "pause" or "toggle" or "seek" or "seekby" or "mute" or "volume" or "freeze" or "thaw" or "retry"
                            or "volumeby" or "speed" or "speedby" or "sid" or "aid" or "frame" or "frameback" or "subs" or "nextsub" or "nextaudio" or "screenshot":
                            if (!vp.Media.VideoCommand(vCmd, vArg)) Log.Warn($"--viewer {vCmd}: no video shown");
                            break;
                        case "key" when i + 1 < args.Length:   // key <gesture> [viewer|list]: that part gets the keys, then as --press
                        {
                            string gesture = args[++i], focus = i + 1 < args.Length && args[i + 1] is "viewer" or "list" ? args[++i] : "";
                            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, () =>
                            {
                                if (focus != "") TestFocus(focus);
                                TestPress(gesture, false, used => Log.Info($"Test viewer key {gesture} ({(focus == "" ? "no focus" : focus)}): {(used ? "used" : "not used")}"));
                            });
                            break;
                        }
                        case "press" when i + 1 < args.Length && Enum.TryParse(args[i + 1], out System.Windows.Input.Key pressed):   // a real key event through the window: press <Key>
                            i++;
                            vp.Media.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(vp)!, 0, pressed) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
                            break;
                        case "type" when i + 1 < args.Length:   // characters typed in the viewer, as TextInput gives them
                            foreach (char ch in args[++i])
                                vp.Media.RaiseEvent(new System.Windows.Input.TextCompositionEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                                    new System.Windows.Input.TextComposition(System.Windows.Input.InputManager.Current, vp.Media, ch.ToString())) { RoutedEvent = System.Windows.Input.TextCompositionManager.PreviewTextInputEvent });
                            break;
                        case "select" when i + 1 < args.Length:   // files of the open folder, by name: a|b|c
                            foreach (var (name, n) in args[++i].Split('|').Select((x, n) => (x, n))) vp.FileList.SelectPath(Path.Combine(vp.Tab.Path, name), add: n > 0);
                            break;
                        case "listtype" when i + 1 < args.Length:   // types into the list's jump-to-name, as TextInput would
                            foreach (char ch in args[++i])
                                vp.FileList.Inner.RaiseEvent(new System.Windows.Input.TextCompositionEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                                    new System.Windows.Input.TextComposition(System.Windows.Input.InputManager.Current, vp.FileList.Inner, ch.ToString())) { RoutedEvent = System.Windows.Input.TextCompositionManager.TextInputEvent });
                            break;
                        case "menu":   // the video's right-click menu, built but not opened (a popup would take the focus)
                            Log.Info("Test video menu: " + string.Join(" | ", vp.Media.VideoMenu().Items.OfType<System.Windows.Controls.MenuItem>().Select(m =>
                                $"{m.Header}{(m.IsChecked ? "*" : "")}{(m.Items.Count > 0 ? " [" + string.Join(", ", m.Items.OfType<System.Windows.Controls.MenuItem>().Select(s => s.Header + (s.IsChecked ? "*" : ""))) + "]" : "")}")));
                            break;
                        case "full": vp.SetViewerState(UI.Controls.ViewerState.Full); break;
                        case "split": vp.SetViewerState(UI.Controls.ViewerState.Split); break;
                        case "close": vp.SetViewerState(UI.Controls.ViewerState.Closed); break;
                        case "fullscreen": vp.ToggleFullscreen(); break;
                        case "leave": vp.LeaveViewer(); break;
                        case "next": vp.StepMedia(1); break;
                        case "prev": vp.StepMedia(-1); break;
                    }
                Dispatcher.BeginInvoke(() => Log.Info($"Test viewer {vCmd}: {sw.ElapsedMilliseconds} ms"), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                any = true; break;
            }
            case "--subtitle-answers" when TestMode && i + 1 < args.Length:   // <folder>: OpenSubtitles' answers come from its files, no request goes out
                Core.Shell.Mpv.SubtitleWeb = Core.Shell.Mpv.NewSubtitleWeb(new MadeUpAnswers(args[++i])); any = true; break;
            case "--focus" when TestMode && i + 1 < args.Length:
                { string part = args[++i]; Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, () => TestFocus(part)); }   // after the focus moves already queued
                any = true; break;
            case "--press" when TestMode && i + 1 < args.Length:   // <chord> [--repeat]: a key through the real handlers (TestPress)
            {
                string chord = args[++i]; bool held = i + 1 < args.Length && args[i + 1] == "--repeat";
                if (held) i++;
                Dispatcher.BeginInvoke(() => TestPress(chord, held)); any = true; break;
            }
            case "--menu" when TestMode && i + 1 < args.Length:   // open [background] | dump <file> | close (TestMenu)
            {
                string does = args[++i]; string? with = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : null;
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, () => TestMenu(does, with)); any = true; break;
            }
            case "--post-key" when TestMode && i + 1 < args.Length:
                { string name = args[++i]; Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, () => TestPostKey(name)); }
                any = true; break;
            case "--start-captured" when TestMode && i + 1 < args.Length && Enum.TryParse(args[i + 1], out System.Windows.Input.Key captured):   // a key as the hook hands it to a passive Classic menu
                i++; _classic?.TestCaptured(captured); any = true; break;
            case "--global" when TestMode && i + 1 < args.Length:   // focus | traymenu: a global action, as the keyboard hook raises it
                { string id = args[++i]; Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, () => RunGlobal(id)); }
                any = true; break;
            case "--flyout" when TestMode: FileHub.UI.Taskbar.Flyout.TestShow(); any = true; break;   // the calendar, off-screen
            case "--open-save-strip" when TestMode:   // a strip under a window that isn't there
                FileHub.UI.OpenSave.OpenSaveStrip.TestShow(); any = true; break;
            case "--pick" when TestMode && i + 1 < args.Length:   // <folder>: a "Pick in FileHub" window on it
            {
                var pick = NewPickWindow(args[++i]); pick.StartPick("a test", f => Log.Info("Test picked " + f));
                TestTakeFocus(pick);   // the active window is the front one, which the next switches drive
                any = true; break;
            }
            case "--window-command" when TestMode && i + 1 < args.Length:
                UI.Explorer.ExplorerWindow.Front?.TestCommand(args[++i]); any = true; break;
            case "--open-bench" when TestMode && i + 2 < args.Length && int.TryParse(args[i + 2], out int opens):   // <folder> <times>: opens a window on it and closes it again; each open's steps are in the log
                OpenBench(args[i + 1], opens); i += 2; any = true; break;
            case "--viewer-state" when TestMode && i + 1 < args.Length:
                WriteViewerState(args[++i]); any = true; break;
            case "--click" when TestMode && i + 1 < args.Length:
                // raises a named button's Click without focusing or activating anything ("TitlePart:Name" picks the window)
                ClickTestButton(args[i + 1]); i += 1; any = true; break;
            case "--search-bench" when TestMode && i + 1 < args.Length:   // times name searches and GC on the real index (SearchBench)
                var benchOut = args[++i];
                SetPassPaused(false, true); SetPassPaused(true, true);   // the background passes would skew the timings
                _ = Task.Run(() => { while (Index.State != IndexState.Ready) Thread.Sleep(500); SearchBench.Run(benchOut); });
                any = true; break;
            case "--drag-probe" when TestMode && i + 2 < args.Length:   // hands a phone file's drag data to a folder's drop handler (no mouse) and logs what it accepts
            {
                string wpd = args[++i], dest = args[++i];
                var en = Core.Shell.WpdService.EntryOf(wpd);
                Platform.ShellDrag.Probe(new[] { new Platform.ShellDrag.VirtualFile(en?.Name ?? Core.Shell.WpdService.NameOf(wpd), en?.Size ?? 0, en?.ModifiedUtc ?? default, () => Core.Shell.WpdService.LocalCopy(wpd)) }, dest);
                any = true; break;
            }
            case "--test-overflow" when TestMode && i + 2 < args.Length && int.TryParse(args[i + 2], out int overflowSecs):   // <folder> <seconds>: watchers miss that long, then an overflow (IndexService.TestOverflowAsync)
                _ = Index.TestOverflowAsync(args[i + 1], overflowSecs); i += 2; any = true; break;
            case "--test-relist" when TestMode && i + 1 < args.Length && int.TryParse(args[i + 1], out int relists):   // <times>: every root listed again that often, as after overflows no journal can make up for
                _ = Index.TestRelistAsync(relists); i++; any = true; break;
            case "--find" when TestMode && i + 1 < args.Length:   // <words>: logs the files whose indexed contents have them
                string findWords = args[++i];
                _ = Task.Run(() => { var r = Db.SearchContent(findWords, 5000); Log.Info($"Test find '{findWords}': {r.Count} files: {string.Join(", ", r.Take(20).Select(System.IO.Path.GetFileName))}"); });
                any = true; break;
            case "--query-selftest" when TestMode:   // logs what the Query builder makes for every kind of line, and what the search makes of it
                QueryBuilderWindow.SelfTest(); any = true; break;
            case "--set-text" when TestMode && i + 2 < args.Length:
                // UI Automation's SetValue focuses the box (and so the window); this fills it without any focus change
                SetTestText(args[i + 1], args[i + 2]); i += 2; any = true; break;
            case "--file-op" when TestMode && i + 3 < args.Length:
            {
                // <copy|move|delete|rename> <target, - for a delete, the new name for a rename (several: numbered)> <source>...: as a paste (or the Delete key) does it, windows and all (the clipboard stays the owner's); logs the result
                string op = args[i + 1], into = args[i + 2]; var what = args[(i + 3)..]; i = args.Length; any = true;
                Dispatcher.BeginInvoke(() => Log.Info($"Test file work: {op switch
                {
                    "delete" => Core.Shell.FileOperations.Delete(IntPtr.Zero, what), "move" => Core.Shell.FileOperations.Move(IntPtr.Zero, what, into), "copy" => Core.Shell.FileOperations.Copy(IntPtr.Zero, what, into),
                    "rename" when what.Length == 1 => Core.Shell.FileOperations.Rename(IntPtr.Zero, what[0], into),
                    "rename" => Core.Shell.FileOperations.RenameMany(IntPtr.Zero, what.Select((w, n) => (w, System.IO.Path.Combine(System.IO.Path.GetDirectoryName(w)!, $"{into} {n + 1}{System.IO.Path.GetExtension(w)}"))).ToList()),
                    _ => false,
                }}; undo: {Core.Shell.ActionHistory.NextUndo?.Text}"));
                break;
            }
            case "--pane-files" when TestMode && i + 2 < args.Length:   // copy|move|rename|delete|compress|convert <path> [file or new name]...: ExplorerPane.TestFiles, in the front window
            {
                string how = args[i + 1], onto = args[i + 2]; var with = args[(i + 3)..]; i = args.Length; any = true;
                Dispatcher.BeginInvoke(() => UI.Explorer.ExplorerWindow.Front?.ActivePane?.TestFiles(how, onto, with));
                break;
            }
            case "--undo" when TestMode: Dispatcher.BeginInvoke(() => Log.Info("Test undo: " + Core.Shell.ActionHistory.UndoLatest(IntPtr.Zero))); any = true; break;
            case "--test-clipboard" when TestMode && i + 1 < args.Length:   // a .txt or picture file pasted instead of the owner's clipboard
                Core.Shell.PasteAsFile.TestClipboard = Path.GetFullPath(args[++i]); any = true; break;
            case "--address" when TestMode && i + 1 < args.Length:   // a line typed in the newest Explorer window's address bar, and Enter
                UI.Explorer.ExplorerWindow.Front?.ActivePane?.NavigateText(args[++i].Trim()); any = true; break;
            case "--redo" when TestMode: Dispatcher.BeginInvoke(() => Log.Info($"Test redo: {Core.Shell.ActionHistory.RedoLatest(IntPtr.Zero)}; undo: {Core.Shell.ActionHistory.NextUndo?.Text}; redo: {Core.Shell.ActionHistory.NextRedo?.Text}")); any = true; break;
            case "--other-drive" when TestMode: Core.Shell.FastFileWork.TestOtherDrive = true; any = true; break;   // moves from now on, as if to another drive
            case "--menu-sources" when TestMode && i + 1 < args.Length:
                // logs which program each right-click entry of this file comes from (the menu editor's From column)
                var sources = Core.Shell.ShellMenuSources.Resolve(new[] { args[++i] }, null);
                Log.Info("Menu sources: " + string.Join("; ", sources.Select(kv => kv.Key + " = " + kv.Value))); any = true; break;
        }
    }

    /// <summary>Each request is answered with the file named like its last part.</summary>
    private sealed class MadeUpAnswers(string folder) : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage ask, CancellationToken stop) =>
            Task.FromResult(new System.Net.Http.HttpResponseMessage { Content = new System.Net.Http.ByteArrayContent(File.ReadAllBytes(Path.Combine(folder, Path.GetFileName(ask.RequestUri!.AbsolutePath)))) });
    }

    /// <summary>--open-bench: opens and closes a window on a folder, one after another, a moment apart.</summary>
    private static async void OpenBench(string folder, int times)
    {
        for (int n = 0; n < times; n++)
        {
            ShowExplorer(folder, newWindow: true);
            var w = Instance._explorers[^1];
            await Task.Delay(1500);
            w.Close();
            await Task.Delay(500);
        }
        Log.Info("Open bench done");
    }

    /// <summary>--test: sets the text of a visible TextBox by x:Name, newest window first; "TitlePart:Name" picks the window.</summary>
    private static void SetTestText(string name, string text)
    {
        string? title = null;
        if (name.IndexOf(':') is int c and > 0) { title = name[..c]; name = name[(c + 1)..]; }
        foreach (var w in Current.Windows.Cast<Window>().Reverse())
            if (w.IsVisible && (title == null || w.Title.Contains(title, StringComparison.OrdinalIgnoreCase))
                && FindVisible<System.Windows.Controls.TextBox>(w, name) is { } box) { box.Text = text; return; }
        Log.Warn("--set-text: no visible text box named " + name);
    }

    /// <summary>--viewer hold: steps to the next file n times, one every ms, in-process (like holding →), then logs the total.</summary>
    private static void HoldViewerNext(UI.Explorer.ExplorerPane pane, int n, int ms)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew(); int done = 0;
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Max(1, ms)) };
        t.Tick += (_, _) =>
        {
            if (done++ < n && pane.StepMedia(1)) return;
            t.Stop();
            Current.Dispatcher.BeginInvoke(() => Log.Info($"Test viewer hold: {done - 1} steps in {sw.ElapsedMilliseconds} ms"), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        };
        t.Start();
    }

    /// <summary>--viewer-state: the newest Explorer window's media pane and layout as JSON, read as text by tests.</summary>
    private static void WriteViewerState(string file)
    {
        var w = UI.Explorer.ExplorerWindow.Front; var p = w?.ActivePane;
        if (w == null || p == null) { File.WriteAllText(file, "{}"); return; }
        var list = p.FileList.Inner; var sel = p.FileList.SelectedItem;
        bool inView = false;
        if (sel != null && list.ItemContainerGenerator.ContainerFromItem(sel) is FrameworkElement c && c.IsVisible)
        {
            var top = c.TranslatePoint(default, list).Y;
            inView = top >= 0 && top + c.ActualHeight <= list.ActualHeight;
        }
        var state = new Dictionary<string, object?>
        {
            ["state"] = p.ViewerState.ToString(), ["mediaWidth"] = p.Media.ActualWidth, ["listWidth"] = p.ListBorder.ActualWidth, ["navWidth"] = p.NavCol.ActualWidth,
            ["windowMediaWidth"] = w.MediaWidth, ["savedMediaWidth"] = AppSettings.Current.Explorer.MediaPaneWidth,
            ["listVisible"] = p.ListBorder.IsVisible, ["navVisible"] = p.NavTree.IsVisible, ["toolbarVisible"] = p.ToolbarRow.IsVisible, ["commandBarVisible"] = p.CommandBar.IsVisible,
            ["statusBarVisible"] = p.StatusBar.IsVisible, ["tabRowVisible"] = w.TabRow.IsVisible, ["host2Visible"] = w.Tiles.Shown.Count > 1 && w.Tiles.Shown[1].IsVisible,
            ["captionRowHeight"] = w.CaptionRow.ActualHeight, ["captionText"] = w.CaptionTitle.Text, ["windowTitle"] = w.Title,
            ["shown"] = p.MediaItem?.FullPath, ["selected"] = sel?.FullPath, ["selectedInView"] = inView,
            ["mediaFocused"] = p.Media.IsKeyboardFocusWithin, ["listFocused"] = list.IsKeyboardFocusWithin,
        };
        AddLayout(state);
        state["quickPreview"] = p.QuickPreviewInfo();
        foreach (var kv in p.Media.ViewerInfo()) state[kv.Key] = kv.Value;
        // the window's player whichever pane holds it (ghost-audio checks after a tab switch)
        var vh = w.Videos.FirstOrDefault(v => v.User == p.Media) ?? w.Videos.FirstOrDefault();   // the active pane's player
        if (vh?.Player is { } wp)
            state["windowMpv"] = new Dictionary<string, object?> { ["pid"] = wp.Pid, ["alive"] = wp.Alive, ["pause"] = wp.Prop("pause"), ["time-pos"] = wp.Prop("time-pos"),
                                                                   ["idle"] = wp.Prop("time-pos") == null, ["showing"] = wp.Showing, ["heldBy"] = vh.User == p.Media ? "this pane" : vh.User == null ? "none" : "another pane" };
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(state, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>--viewer-state: every Explorer window's tabs, the panes it shows and the dividers between them, window coordinates.</summary>
    private static void AddLayout(Dictionary<string, object?> state)
    {
        string Box(FrameworkElement e, Window w) { var o = e.TranslatePoint(default, w); return $"{o.X:0.##},{o.Y:0.##} {e.ActualWidth:0.##}x{e.ActualHeight:0.##}"; }
        state["windows"] = Current.Windows.OfType<UI.Explorer.ExplorerWindow>().Where(w => w.IsLoaded && !w.IsSpare).Select(w => new Dictionary<string, object?>
        {
            ["tabs"] = string.Join(" | ", w.Tabs.Select(t => (t.IsActive ? "*" : "") + t.Title)),
            ["panes"] = w.Tabs.Where(t => t.Pane.IsVisible).Select(t => $"{t.Title}{(t.Pane == w.ActivePane ? "*" : "")} {t.Pane.ViewerState} {Box(t.Pane, w)}").OrderBy(x => x, StringComparer.Ordinal).ToList(),
            ["dividers"] = UI.Explorer.ExplorerWindow.WindowDividers(w).Select(d => Box(d, w)).ToList(),
            ["client"] = $"{w.Root.ActualWidth:0}x{w.Root.ActualHeight:0}",
            ["tiles"] = w.TileInfo(), ["fullscreen"] = w.TilesFullscreen, ["players"] = w.Videos.Count, ["snap"] = w.SnapInfo(),
        }).ToList();
    }

    private static void ClickTestButton(string name)
    {
        string? title = null;
        if (name.IndexOf(':') is int c and > 0) { title = name[..c]; name = name[(c + 1)..]; }
        foreach (var w in Current.Windows.Cast<Window>().Reverse())
            if (w.IsVisible && (title == null || w.Title.Contains(title, StringComparison.OrdinalIgnoreCase))
                && FindVisible<System.Windows.Controls.Primitives.ButtonBase>(w, name) is { } b)
            {
                if (b is System.Windows.Controls.Primitives.ToggleButton t) t.IsChecked = t.IsChecked != true;
                b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, b));
                return;
            }
        Log.Warn("--click: no visible button named " + name);
    }

    /// <summary>--test: saves the newest visible window whose title contains <paramref name="title"/> as a PNG.</summary>
    private static void SnapTestWindow(string title, string file)
    {
        var w = Current.Windows.Cast<Window>().Reverse().FirstOrDefault(x => x.IsVisible && x.Title.Contains(title, StringComparison.OrdinalIgnoreCase));
        if (w is not { } root) { Log.Warn("--snap: no visible window titled " + title); return; }
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(root);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
        using var fs = File.Create(file);
        png.Save(fs);
    }

    private static T? FindVisible<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (c is T t && t.Name == name && t.IsVisible) return t;
            if (FindVisible<T>(c, name) is { } found) return found;
        }
        return null;
    }
}
