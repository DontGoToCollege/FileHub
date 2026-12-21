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

public partial class App : Application
{
    public static readonly string Version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "?";
    /// <summary>Shown before the folder's name at the top of Explorer windows: "FileHub - ver. 0.3.68 - Downloads".</summary>
    public static readonly string TitlePrefix = "FileHub - ver. " + Version + " - ";
    public static AppSettings Settings { get; private set; } = null!;
    public static IndexService Index { get; private set; } = null!;
    public static MetaDb Db { get; private set; } = null!;
    public static SearchEngine Search { get; private set; } = null!;
    public static ShellImaging Imaging { get; private set; } = null!;
    public static ImageLoader Images { get; private set; } = null!;
    public static ContentIndexer Content { get; private set; } = null!;
    public static ThumbDb Thumbs { get; private set; } = null!;
    public static ThumbIndexer ThumbPass { get; private set; } = null!;
    public static bool HubHotkeyRegistered { get; private set; }

    private static App Instance => (App)Current;
    private SingleInstance? _single;
    private KeyboardHook? _hook;
    private HotkeyManager? _hotkeys;
    private TrayIcon? _tray;
    private int _hubHotkeyId;
    private readonly List<ExplorerWindow> _explorers = new();
    private HubWindow? _hub;
    private StartMenuWindow? _start;
    private ClassicStartMenu? _classic;
    private ExplorerHelper? _explorerHelper;
    /// <summary>Catches clicks on the taskbar's Start button (from Springboard); installed when the setting is on.</summary>
    internal static StartButtonHook? StartButton { get; private set; }
    private bool _exiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Core.Search.Calc.SelfCheck();   // debug builds only
        var args = e.Args;
        TestMode = args.Contains("--test", StringComparer.OrdinalIgnoreCase);
        FileHub.UI.Taskbar.TaskbarManager.TestTray = TestMode && args.Contains("--test-tray", StringComparer.OrdinalIgnoreCase);
        Platform.ExplorerTakeover.TestTakeover = TestMode && args.Contains("--test-takeover", StringComparer.OrdinalIgnoreCase);
        int asleepArg = Array.FindIndex(args, a => a.Equals("--test-asleep", StringComparison.OrdinalIgnoreCase));
        if (TestMode && asleepArg >= 0 && asleepArg + 1 < args.Length && args[asleepArg + 1].Length > 0) Platform.DriveState.TestAsleep = char.ToUpperInvariant(args[asleepArg + 1][0]);

        _single = new SingleInstance();
        // --restart: the old instance is still shutting down (saving the index), so wait for it instead of forwarding
        bool restart = args.Contains("--restart", StringComparer.OrdinalIgnoreCase);
        if (!_single.TryAcquire(restart ? 60_000 : 0))
        {
            SingleInstance.SendToRunningInstance(args);
            Shutdown();
            return;
        }
        Paths.PrepareDataDir();
        // full speed while starting (Windows parks a windowless tray app on its slow cores), back to normal after 30 s
        bool logon = args.Contains("--logon", StringComparer.OrdinalIgnoreCase);
        Native.FullSpeed(true);
        try { System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.AboveNormal; } catch { }
        _ = Task.Delay(30_000).ContinueWith(_ =>
        {
            Native.FullSpeed(false);
            try { System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.Normal; } catch { }
        });

        DispatcherUnhandledException += (_, ex) =>
        {
            ex.Handled = true;
            // Windows' compositor restarting (a GPU driver reset under heavy load) makes WPF's window frames throw for a
            // moment; the windows redraw once it's back, so this is no error to show (2026-12-19: four boxes in two seconds)
            if (ex.Exception is System.Runtime.InteropServices.COMException { HResult: unchecked((int)0x80263001) or unchecked((int)0xD0000701) })
            { Log.Warn("Desktop composition restarted: " + ex.Exception.Message); return; }
            Log.Error("Unhandled UI exception", ex.Exception);
            if (!TestMode) try { MessageBox.Show(ex.Exception.Message, "FileHub - unexpected error", MessageBoxButton.OK, MessageBoxImage.Error); } catch { }
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => { Log.Error("Unhandled exception", ex.ExceptionObject as Exception); FileHub.UI.Taskbar.TaskbarManager.EmergencyRestore(); };
        TaskScheduler.UnobservedTaskException += (_, ex) => { Log.Error("Unobserved task exception", ex.Exception); ex.SetObserved(); };

        Log.Info($"FileHub {Version} starting ({string.Join(" ", args)})");
        UiWatchdog.Start(Dispatcher);
        Settings = AppSettings.Load();
        // a window closed before FileHub exited (or crashed) stays closed: only tabs still open at Exit come back
        if (!Settings.Explorer.LastTabsOpenAtExit) Settings.Explorer.LastTabs.Clear();
        Settings.Explorer.LastTabsOpenAtExit = false;   // this run's Exit sets it again if a window is still open then
        ThemeManager.Apply(Settings.General.Theme);

        Db = new MetaDb(Paths.MetaDbFile);
        Thumbs = new ThumbDb(Paths.ThumbDbFile);
        Imaging = new ShellImaging(Thumbs) { DiskCacheEnabled = Settings.Index.ThumbnailCaching };
        Imaging.SetMemoryLimit(Settings.Index.MemCacheBySize, Settings.Index.MemCacheCount, Settings.Index.MemCacheMB);
        Images = new ImageLoader(Imaging);
        Index = new IndexService(Settings);
        Index.MoveRows = (from, to, progress) => { long m = Db.MovePrefix(from, to, progress); Thumbs.MovePrefix(from, to, n => progress(m + n)); };
        Search = new SearchEngine(Index, Db);
        Content = new ContentIndexer(Index, Db, Settings);
        Index.Start();
        ThumbPass = new ThumbIndexer(Index, Thumbs, Settings, Content);
        // a folder of videos shown before the pass reaches it: the length comes from the index, not an extra read of each
        ShellImaging.LengthOf = p => Content.Durations(new[] { p }).TryGetValue(p, out var s) ? ShellImaging.ParseLength(s) : null;
        // at sign-in the content and thumbnail passes wait, so the disk and CPU go to the desktop and FileHub's own start
        if (logon) _ = Task.Delay(20_000).ContinueWith(_ => { Content.Start(); ThumbPass.Start(); WpdService.StartWatching(); });
        else { Content.Start(); ThumbPass.Start(); WpdService.StartWatching(); }   // a phone plugged in is indexed for search
        if (Settings.Index.GetLibrary && Library.All.Any(p => !p.Installed))
            _ = Task.Run(async () => { foreach (var p in Library.All.Where(p => !p.Installed)) if (await Library.GetAsync(p)) LibraryAdded(); });

        _hook = new KeyboardHook(Dispatcher);
        _hook.StartMenuRequested += ToggleStartMenu;
        StartButton = new StartButtonHook();
        StartButton.StartRequested += () => Dispatcher.BeginInvoke(ToggleStartMenu);
        _hotkeys = new HotkeyManager();
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) => { if (e.Category == Microsoft.Win32.UserPreferenceCategory.General) ShellPaths.RefreshEnvironment(); };   // WM_SETTINGCHANGE "Environment"
        WhenShellReady(() =>
        {
            _tray = new TrayIcon();
            ApplySettings();
            Log.Info($"Ready {(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds:F0} ms after the process started");
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, PrewarmStartMenu);
        });

        _single.ArgsReceived += a => Dispatcher.BeginInvoke(() => { Log.Info("Launched by another program: " + string.Join(" ", a)); HandleArgs(a, false); });
        _single.QueryHandler = q => q == "selected"
            ? Dispatcher.Invoke(() => ExplorerWindow.Front?.ActivePane is { } p ? string.Join("\r\n", p.SelectedPaths) : "\0")   // \0: no window
            : "";
        _single.StartServer();
        HandleArgs(args, true);
    }

    private void HandleArgs(string[] args, bool initial)
    {
        bool any = false;
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            switch (a.ToLowerInvariant())
            {
                case "--tray": case "--background": case "--logon": any = true; break;
                case "--hub": ShowHub(i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : null); any = true; break;
                case "--start": ToggleStartMenu(); any = true; break;
                case "--page" when i + 1 < args.Length: ShowHub(null, args[++i]); any = true; break;   // e.g. --page startmenu
                case "--show": ShowExplorer(); any = true; break;
                case "--rebuild": _ = Index.RebuildAsync(); any = true; break;
                case "--exit": ExitApp(); return;
                case "--jumplist" when TestMode:   // logs every window's jump list, for checking without a right-click
                    foreach (var t in FileHub.UI.Taskbar.TaskList.Items)
                        foreach (var (cat, items) in FileHub.UI.Taskbar.JumpList.For(t.Hwnd))
                            Log.Info($"Jump list '{t.Title}' {cat}: {string.Join(" | ", items.Select(j => j.Separator ? "---" : j.Title + (j.Icon == null ? "" : "*")))}");
                    any = true; break;
                case "--tray-dump" when TestMode:   // logs every tray icon: key (GUID or window:id), owner, tooltip
                    foreach (var ti in FileHub.UI.Taskbar.TaskbarManager.Tray?.Items ?? [])
                        Log.Info($"Tray icon {ti.Key} {ti.Exe} hidden={ti.Hidden} promoted={ti.Promoted} v{ti.Version} '{ti.Tip.Replace('\n', ' ')}'");
                    any = true; break;
                // the Explorer right-click tools, for scripts and test runs
                case "--duplicates": Present(new FileHub.UI.Tools.DuplicatesWindow(i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : null)); any = true; break;
                case "--similar": Present(new FileHub.UI.Tools.DuplicatesWindow(i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : null, similar: true)); any = true; break;
                case "--spacemap" when i + 1 < args.Length: Present(new FileHub.UI.Tools.SpaceMapWindow(args[++i])); any = true; break;
                case "--import-device": Present(new FileHub.UI.Tools.ImportDeviceWindow(i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : null)); any = true; break;
                case "--checksums" when i + 1 < args.Length: Present(new FileHub.UI.Tools.ChecksumWindow(args[(i + 1)..].TakeWhile(x => !x.StartsWith("--")).ToList())); i = args.Length; any = true; break;
                case "--properties" when i + 1 < args.Length && !args[i + 1].StartsWith("--"):   // FileHub's index-only Properties (what a sleeping drive gets)
                {
                    var propsPaths = args[(i + 1)..].TakeWhile(x => !x.StartsWith("--")).ToList(); i += propsPaths.Count;
                    Present(new FileHub.UI.Tools.PropertiesWindow(propsPaths, () => FileHub.Core.Shell.ShellUtil.ShowProperties(propsPaths[0]))); any = true; break;
                }
                case "--taskbar-settings": FileHub.UI.Taskbar.TaskbarSettingsWindow.Open(); any = true; break;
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
                case "--move-data" when i + 1 < args.Length: MoveDataTo(args[++i], interactive: false); return;
                case "--test-asleep" when i + 1 < args.Length: i++; break;   // read at start (DriveState.TestAsleep)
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
                    // like holding →); videos: play, pause, toggle, seek <s>, seekby <s>, mute, volume <n>, freeze/thaw (suspend mpv), retry;
                    string vCmd = args[++i]; var sw = System.Diagnostics.Stopwatch.StartNew();
                    double vArg = vCmd is "zoom" or "seek" or "seekby" or "volume" or "volumeby" or "speed" or "speedby" or "sid" or "aid" && i + 1 < args.Length && double.TryParse(args[++i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var z) ? z : 0;
                    if (vCmd is "pointer" or "drag" && (vCmd == "pointer" ? 3 : 5) is var pn && i + pn < args.Length)   // the mouse over the viewer's stage (MediaPane.TestPointer)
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
                            case "fit" or "actual" or "rotate" or "rotateleft" or "zoom" or "copy" or "view":
                                if (!vp.Media.PictureCommand(vCmd, vArg)) Log.Warn($"--viewer {vCmd}: no picture shown");
                                break;
                            case "input" when i + 1 < args.Length:   // a raw mpv input line (mouse 10 20, keypress MOUSE_LEAVE, set pause yes)
                                if (vp.Media.Player is { } ip) ip.Input(args[++i]); else Log.Warn("--viewer input: no video shown");
                                break;
                            case "play" or "pause" or "toggle" or "seek" or "seekby" or "mute" or "volume" or "freeze" or "thaw" or "retry"
                                or "volumeby" or "speed" or "speedby" or "sid" or "aid" or "frame" or "frameback" or "subs" or "nextsub" or "nextaudio" or "screenshot":
                                if (!vp.Media.VideoCommand(vCmd, vArg)) Log.Warn($"--viewer {vCmd}: no video shown");
                                break;
                            case "key" when i + 1 < args.Length:   // a key as the window routes it: key <gesture> [viewer|list] (which has the keys)
                            {
                                string gesture = args[++i], focus = i + 1 < args.Length && args[i + 1] is "viewer" or "list" ? args[++i] : "";
                                Log.Info($"Test viewer key {gesture} ({(focus == "" ? "no focus" : focus)}): {(UI.Explorer.ExplorerWindow.MediaKey(vp, gesture, focus == "viewer", focus == "list") ? "used" : "not used")}");
                                break;
                            }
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
                case "--window-command" when TestMode && i + 1 < args.Length:
                    UI.Explorer.ExplorerWindow.Front?.TestCommand(args[++i]); any = true; break;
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
                case "--query-selftest" when TestMode:   // logs what the Query builder makes for every kind of line, and what the search makes of it
                    QueryBuilderWindow.SelfTest(); any = true; break;
                case "--set-text" when TestMode && i + 2 < args.Length:
                    // UI Automation's SetValue focuses the box (and so the window); this fills it without any focus change
                    SetTestText(args[i + 1], args[i + 2]); i += 2; any = true; break;
                case "--menu-sources" when TestMode && i + 1 < args.Length:
                    // logs which program each right-click entry of this file comes from (the menu editor's From column)
                    var sources = Core.Shell.ShellMenuSources.Resolve(new[] { args[++i] }, null);
                    Log.Info("Menu sources: " + string.Join("; ", sources.Select(kv => kv.Key + " = " + kv.Value))); any = true; break;
                default:
                    if (a.StartsWith("--")) break;
                    any = true;
                    bool nw = Settings.Explorer.OpenFoldersInNewWindow;   // folders other programs open: a window each, like Explorer
                    if (a.StartsWith("::") && !a.StartsWith("::{")) { ShowExplorer(a, nw); break; }   // FileHub's own places (::Home)
                    // Explorer's switches, so scripts written for explorer.exe work: /select,<path>  /e,<path>  /root,<path>  /n
                    bool select = false; string target = a;
                    while (target.StartsWith('/'))
                    {
                        int comma = target.IndexOf(',');
                        if ((comma < 0 ? target : target[..comma]).Equals("/select", StringComparison.OrdinalIgnoreCase)) select = true;
                        target = comma < 0 ? "" : target[(comma + 1)..].TrimStart();
                        if (target.Length == 0 && i + 1 < args.Length) target = args[++i];
                    }
                    if (target.Length == 0) { ShowExplorer(); break; }
                    // an unquoted path with spaces arrives in pieces (Run, filehub.exe shell:My Music): Explorer reads its
                    // whole command line as one path, so the longest run of pieces that makes a place wins
                    if (!Opens(target))
                        for (int j = args.Length - 1; j > i; j--)
                        {
                            string joined = target + " " + string.Join(" ", args[(i + 1)..(j + 1)]);
                            if (Opens(joined)) { target = joined; i = j; break; }
                        }
                    if (ShellPaths.IsThisPc(target)) { ShowExplorer(ExplorerTab.ThisPcPath, nw); break; }
                    if (ZipFolder.IsInside(target) || NetworkPlaces.IsServer(target.TrimEnd('\\'))) { ShowExplorer(target.TrimEnd('\\'), nw); break; }   // inside a zip, or a computer's shares
                    if (RecycleBin.IsBinName(target)) { ShowExplorer(RecycleBin.Path, nw); break; }   // shell:RecycleBinFolder, ::{645FF040-â€¦}
                    if (ShellPaths.Resolve(target) is { } path)
                    {
                        if (ExplorerTab.FolderExists(path) && !select) ShowExplorer(path, nw);
                        else ShowExplorer(Path.GetDirectoryName(path) ?? path, nw, selectPath: path);
                    }
                    else if (ShellPaths.IsShellName(target)) StartMenuWindow.Launch("explorer.exe", "\"" + target + "\"");   // Control Panel and other places with nothing on disk
                    else { ShowHub(string.Join(" ", args[i..])); i = args.Length; }   // anything else is a search query
                    break;
            }
        }
        if (!any) ShowExplorer();
    }

    /// <summary>A command-line argument FileHub can open as a place (a folder, file, This PC, the Recycle Bin).</summary>
    private static bool Opens(string target) => ShellPaths.IsThisPc(target) || RecycleBin.IsBinName(target) || ShellPaths.Resolve(target) != null;

    // ------------------------------------------------------------------ windows

    /// <summary>
    /// --test (first launch only): windows open off-screen, never activate and are never topmost, and the start menu
    /// stays open without focus, so Claude can drive FileHub with UI Automation and capture it with PrintWindow
    /// while the owner keeps using the PC. See the project CLAUDE.md for the recipe.
    /// </summary>
    public static bool TestMode { get; private set; }

    /// <summary>Shows a window in front with focus, or in --test mode off-screen without focus.</summary>
    public static void Present(Window w)
    {
        if (TestMode)
        {
            w.ShowActivated = false; w.Topmost = false;
            w.WindowStartupLocation = WindowStartupLocation.Manual; w.Left = -20000; w.Top = 0;
            MakeNoActivate(w);
            w.Show();
            return;
        }
        w.Show(); w.Activate();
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
            ["statusBarVisible"] = p.StatusBar.IsVisible, ["tabRowVisible"] = w.TabRow.IsVisible, ["host2Visible"] = w.Host2.IsVisible && w.Host2.Content != null,
            ["captionRowHeight"] = w.CaptionRow.ActualHeight, ["captionText"] = w.CaptionTitle.Text, ["windowTitle"] = w.Title,
            ["shown"] = p.MediaItem?.FullPath, ["selected"] = sel?.FullPath, ["selectedInView"] = inView,
            ["mediaFocused"] = p.Media.IsKeyboardFocusWithin, ["listFocused"] = list.IsKeyboardFocusWithin,
        };
        foreach (var kv in p.Media.ViewerInfo()) state[kv.Key] = kv.Value;
        // the window's player whichever pane holds it (ghost-audio checks after a tab switch)
        if (w.Video?.Player is { } wp)
            state["windowMpv"] = new Dictionary<string, object?> { ["pid"] = wp.Pid, ["alive"] = wp.Alive, ["pause"] = wp.Prop("pause"), ["time-pos"] = wp.Prop("time-pos"),
                                                                   ["idle"] = wp.Prop("time-pos") == null, ["showing"] = wp.Showing, ["heldBy"] = w.Video.User == p.Media ? "this pane" : w.Video.User == null ? "none" : "another pane" };
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(state, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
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

    /// <summary>--test: the window can never become active, so FileHub's own focus calls can't pull it in front of the owner's work.</summary>
    /// <summary>Hands plain key presses to the Classic Start menu while it is open but not active (null stops it).</summary>
    public static void SetStartKeyCapture(Action<uint, string>? capture) { if (Instance._hook != null) Instance._hook.KeyCapture = capture; }

    /// <summary>Hub → Shortcuts: the next key combination pressed anywhere (Win ones too) goes to record, through the
    /// keyboard hook (installed for the recording if no setting needs it); null stops recording.</summary>
    public static void RecordShortcut(Action<System.Windows.Input.ModifierKeys, System.Windows.Input.Key>? record)
    {
        var hook = Instance._hook;
        if (hook == null) return;
        hook.Record = record;
        if (record != null) hook.Install();
        else if (!Instance._hookWanted) hook.Uninstall();
    }
    private bool _hookWanted;
    private void HookToFront(object? sender, EventArgs e) => _hook?.MoveToFront();

    public static void MakeNoActivate(Window w)
    {
        var h = new System.Windows.Interop.WindowInteropHelper(w).EnsureHandle();
        long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
        if ((ex & Native.WS_EX_NOACTIVATE) == 0) Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, new IntPtr(ex | Native.WS_EX_NOACTIVATE));
    }

    /// <summary>A folder opened from outside Explorer (the Start menu, like other programs): a window of its own while
    /// "Open folders from the Start menu and other programs in a new window" is on, else a tab in the last window.</summary>
    public static void OpenFolderWindow(string? path = null, string? selectPath = null, IReadOnlyList<string>? alsoSelect = null) => ShowExplorer(path, Settings.Explorer.OpenFoldersInNewWindow, selectPath, alsoSelect);

    /// <summary><paramref name="alsoSelect"/>: more items selected along with <paramref name="selectPath"/> (a taken-over Explorer window's selection).</summary>
    public static void ShowExplorer(string? path = null, bool newWindow = false, string? selectPath = null, IReadOnlyList<string>? alsoSelect = null)
    {
        var app = Instance;
        app.Dispatcher.VerifyAccess();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        ExplorerWindow win;
        ExplorerTab? tab = null;
        var existing = app._explorers.LastOrDefault(w => w.IsLoaded);
        if (existing != null && !newWindow)
        {
            win = existing;
            if (path != null) tab = win.OpenTab(path).Tab;
        }
        else
        {
            win = new ExplorerWindow(path, restoreTabs: app._explorers.Count == 0 && !newWindow);
            tab = win.Tabs.FirstOrDefault()?.Tab;
            AddExplorer(win);
        }
        if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
        Present(win);
        if (selectPath != null && tab != null) tab.RequestSelect(selectPath, alsoSelect);
        LogSlowOpen("Explorer window", sw);
    }

    /// <summary>Shows a new Explorer window and keeps track of it (also for a tab dragged out into a window of its own).</summary>
    public static void AddExplorer(ExplorerWindow win)
    {
        var app = Instance;
        app._explorers.Add(win);
        win.Closed += (_, _) => { app._explorers.Remove(win); app.MaybeExit(); };
        Present(win);
    }

    public static void ShowHub(string? query = null, string? page = null)
    {
        var app = Instance;
        if (app._hub == null || !app._hub.IsLoaded)
        {
            app._hub = new HubWindow();
            app._hub.Closed += (_, _) => { app._hub = null; app.MaybeExit(); };
            Present(app._hub);
        }
        if (app._hub.WindowState == WindowState.Minimized) app._hub.WindowState = WindowState.Normal;
        Present(app._hub);
        app._hub.Navigate(page ?? "search", query);
    }

    // ------------------------------------------------------------------ start menu pins (shared by every context menu)

    /// <summary>The Terminal pin ("wt.exe") shows as PowerShell where Windows Terminal is missing, so it matches either.</summary>
    private static bool PinIs(PinnedItem p, string path) =>
        string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase) || string.Equals(ShellUtil.TerminalTarget(p.Path), path, StringComparison.OrdinalIgnoreCase);

    public static bool IsPinnedToStart(string path) => Settings.StartMenu.Pinned.Any(p => PinIs(p, path));

    public static void PinToStart(string path, string? label = null)
    {
        if (IsPinnedToStart(path)) return;
        label ??= Directory.Exists(path) ? Path.GetFileName(path.TrimEnd('\\')) : Path.GetFileNameWithoutExtension(path);
        Settings.StartMenu.Pinned.Add(new PinnedItem { Label = label.Length > 0 ? label : path, Path = path });
        Settings.Save();
        Instance._start?.BuildPinned();
    }

    public static void UnpinFromStart(string path)
    {
        if (Settings.StartMenu.Pinned.RemoveAll(p => PinIs(p, path)) == 0) return;
        Settings.Save();
        Instance._start?.BuildPinned();
    }

    /// <summary>The Classic menu reloads its pins each time it opens; the tile menu needs telling.</summary>
    public static void RefreshPins() => Instance._start?.BuildPinned();

    /// <summary>Shows a theme on the Classic menu (live preview from the theme editor).</summary>
    public static void ApplyClassicTheme(StartTheme t) => Instance._classic?.ApplyTheme(t);

    public static bool IsStartMenuOpen => Instance._classic?.IsVisible == true || Instance._start?.IsVisible == true;

    public static void ToggleStartMenu()
    {
        var app = Instance;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        if (Settings.StartMenu.Style == StartMenuStyle.Classic)
        {
            app._classic ??= new ClassicStartMenu();
            app._classic.Toggle();
        }
        else
        {
            app._start ??= new StartMenuWindow();
            app._start.Toggle();
        }
        LogSlowOpen("Start menu", sw);
    }

    /// <summary>Builds the Start menu while FileHub is idle after starting, so the first Win key press only shows it.</summary>
    private void PrewarmStartMenu()
    {
        if (Settings.StartMenu.Style == StartMenuStyle.Classic) (_classic ??= new ClassicStartMenu()).Prewarm();
        else new System.Windows.Interop.WindowInteropHelper(_start ??= new StartMenuWindow()).EnsureHandle();
    }

    /// <summary>Logs an open that took over 100 ms, counted until WPF has laid it out and drawn it.</summary>
    private static void LogSlowOpen(string what, System.Diagnostics.Stopwatch sw) =>
        Instance.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => { if (sw.ElapsedMilliseconds > 100) Log.Info($"Slow {what} open: {sw.ElapsedMilliseconds} ms"); });

    /// <summary>
    /// Runs <paramref name="then"/> once Explorer's taskbar exists. Started at sign-in FileHub can beat it, and the tray icon,
    /// the Start button hook and FileHub's own taskbar (whose Shell_TrayWnd must not come before Explorer's) all need it.
    /// </summary>
    private void WhenShellReady(Action then)
    {
        if (Native.ExplorerTray() != IntPtr.Zero) { then(); return; }
        Log.Info("Waiting for Explorer's taskbar");
        var waited = System.Diagnostics.Stopwatch.StartNew();
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        t.Tick += (_, _) =>
        {
            if (Native.ExplorerTray() == IntPtr.Zero && waited.Elapsed < TimeSpan.FromSeconds(60)) return;   // no Explorer at all: go on anyway
            t.Stop();
            Log.Info($"Explorer's taskbar came after {waited.ElapsedMilliseconds} ms");
            then();
        };
        t.Start();
    }

    private void MaybeExit()
    {
        if (_exiting) return;
        if (!Settings.General.KeepRunningInBackground && _explorers.Count == 0 && _hub == null) ExitApp();
    }

    // ------------------------------------------------------------------ settings side effects

    public static void ApplySettings()
    {
        var app = Instance;
        var s = Settings;
        ThemeManager.Apply(s.General.Theme);
        if (!TestMode) { ShellPaths.SetFolderHandler(s.Explorer.OpenFoldersInFileHub); ShellPaths.PutOnPath(); }   // also refreshes the exe path after a move
        if (!TestMode || Platform.ExplorerTakeover.TestTakeover) Platform.ExplorerTakeover.Set(s.Explorer.OpenFoldersInFileHub);   // "show in folder" from other programs
        // The Hub hotkey is captured by the low-level hook so it wins over apps that registered the
        // same combination (e.g. Claude desktop owns Ctrl+Alt+Space). RegisterHotKey is only a fallback.
        // Hub → Shortcuts rebinds all three; the Start menu's "Win" is a tap of the key, anything else a combination like the others.
        bool hubParsed = HotkeyManager.TryParse(s.General.HubHotkey, out uint hubMods, out uint hubVk);
        string startKeys = Shortcuts.Get("start");
        bool startTap = s.StartMenu.ReplaceWinKey && string.Equals(startKeys, "Win", StringComparison.OrdinalIgnoreCase);
        var chords = new List<(uint, uint, Action)>();
        if (hubParsed) chords.Add((hubMods, hubVk, () => ShowHub()));
        if (s.StartMenu.ReplaceWinE && HotkeyManager.TryParse(Shortcuts.Get("explorer"), out uint exMods, out uint exVk)) chords.Add((exMods, exVk, () => ShowExplorer()));
        if (s.StartMenu.ReplaceWinKey && !startTap && HotkeyManager.TryParse(startKeys, out uint stMods, out uint stVk)) chords.Add((stMods, stVk, ToggleStartMenu));
        bool hookActive = false;
        if (app._hook != null)
        {
            app._hook.ReplaceStartMenu = startTap;
            app._hook.SetChords(chords);
            // FileHub's own shortcuts beat every other program while a FileHub window is in front (owner's rule, 2026-12-14)
            // media viewer keys stay out (plain letters must type), except bare F1-F24, which never type (F11 went to AutoHotkey)
            var appKeys = Shortcuts.All.Where(d => d.Group != Shortcuts.Global).Select(d => (d.Group, Shortcuts.Get(d.Id)))
                .Select(g => HotkeyManager.TryParse(g.Item2, out uint m, out uint v) && (g.Group != Shortcuts.MediaViewer || (m == 0 && v is >= 0x70 and <= 0x87)) ? (m, v) : (0u, 0u))
                .Concat(s.Explorer.SortHotkeys.Values.Select(g => HotkeyManager.TryParse(g, out uint m, out uint v) ? (m, v) : (0u, 0u)))
                .Where(k => k.Item2 != 0).Distinct().ToList();
            app._hook.SetAppKeys(appKeys);
            app.Activated -= app.HookToFront; app.Activated += app.HookToFront;
            app._hookWanted = startTap || chords.Count > 0 || appKeys.Count > 0;
            if (app._hookWanted || app._hook.Record != null) app._hook.Install(); else app._hook.Uninstall();
            hookActive = app._hook.IsInstalled;
        }
        if (app._hotkeys != null)
        {
            app._hotkeys.Unregister(app._hubHotkeyId);
            app._hubHotkeyId = 0;
            if (hubParsed && hookActive) HubHotkeyRegistered = true;
            else
            {
                HubHotkeyRegistered = hubParsed && app._hotkeys.Register(s.General.HubHotkey, () => ShowHub(), out app._hubHotkeyId);
                if (!HubHotkeyRegistered && !string.IsNullOrWhiteSpace(s.General.HubHotkey)) Log.Warn("Could not register hub hotkey " + s.General.HubHotkey);
            }
        }
        if (app._tray != null) app._tray.Visible = s.General.ShowTrayIcon;
        if (!TestMode) ShellUtil.SetStartWithWindows(s.General.StartWithWindows);   // a test build must never become the one that starts with Windows
        Imaging.DiskCacheEnabled = s.Index.ThumbnailCaching;
        Imaging.SetMemoryLimit(s.Index.MemCacheBySize, s.Index.MemCacheCount, s.Index.MemCacheMB);
        app._start?.BuildPinned();
        // the Classic style (from Springboard): theme, the other style's window closed, Start button clicks, Explorer helper
        if (s.StartMenu.Style == StartMenuStyle.Classic) app._start?.HideMenu(); else app._classic?.HideMenu();
        app._classic?.ApplyTheme(StartTheme.Find(s.StartMenu.ClassicTheme));
        FileHub.UI.Taskbar.TaskbarManager.Apply();
        if (StartButton != null)
        {
            // never in test mode: the hook would swallow the owner's real clicks on Start; not needed while FileHub's taskbar replaces Windows'
            if (s.StartMenu.ReplaceStartButton && !TestMode && !FileHub.UI.Taskbar.TaskbarManager.Running) StartButton.Install(); else StartButton.Uninstall();
        }
        if (s.StartMenu.ExplorerHelper && !TestMode) { if (app._explorerHelper == null) { app._explorerHelper = new ExplorerHelper(); app._explorerHelper.Start(); } }
        else if (app._explorerHelper != null) { var h = app._explorerHelper; app._explorerHelper = null; Task.Run(h.Dispose); }
    }

    // ------------------------------------------------------------------ indexing controls (shared by Explorer and Hub toggles)

    public static bool IndexingPaused => Index.Paused;
    public static bool RealTimeIndexing => Settings.Index.RealTimeIndexing;
    public static event Action? IndexControlChanged;

    /// <summary>Raised after saved searches are added or removed, so open Explorer windows refresh their nav pane.</summary>
    public static event Action? SavedSearchesChanged;
    public static void NotifySavedSearchesChanged() => SavedSearchesChanged?.Invoke();

    /// <summary>A decoder joined the library: files that got no thumbnail before are tried again with it.</summary>
    public static void LibraryAdded()
    {
        Thumbs.RetryFailed();
        Imaging.ClearMemory();
        ThumbPass.RequestFullPass();
    }

    /// <summary>Pauses/resumes all background indexing: crawl, live file changes (queued meanwhile) and content/metadata extraction.</summary>
    public static void SetIndexingPaused(bool paused)
    {
        if (Index.Paused == paused) return;
        Index.SetPaused(paused);
        Content.Paused = paused || ContentPaused;
        ThumbPass.Paused = paused || ThumbsPaused;
        IndexControlChanged?.Invoke();
    }

    /// <summary>Contents & metadata or thumbnails paused on their own (Hub → Index & database, until FileHub exits); they stay
    /// paused when all indexing resumes.</summary>
    public static bool ContentPaused { get; private set; }
    public static bool ThumbsPaused { get; private set; }

    public static void SetPassPaused(bool thumbs, bool paused)
    {
        if (thumbs) { if (ThumbsPaused == paused) return; ThumbsPaused = paused; ThumbPass.Paused = paused || Index.Paused; }
        else { if (ContentPaused == paused) return; ContentPaused = paused; Content.Paused = paused || Index.Paused; }
        Log.Info($"{(thumbs ? "Thumbnails" : "Content indexing")} {(paused ? "paused" : "resumed")} on its own");
        IndexControlChanged?.Invoke();
    }

    /// <summary>Turns real-time (watcher-based) indexing of new/changed/deleted files on or off; persisted.</summary>
    public static void SetRealTimeIndexing(bool on)
    {
        if (Settings.Index.RealTimeIndexing == on) return;
        Index.SetRealTime(on);
        Settings.Save();
        IndexControlChanged?.Invoke();
    }

    /// <summary>Schedules the data folder move, then restarts: the move itself runs at startup, before anything opens the data.</summary>
    public static void MoveDataTo(string folder, bool interactive)
    {
        string? error = Paths.ScheduleMove(folder);
        if (error != null)
        {
            Log.Warn("Move data folder: " + error);
            if (interactive) MessageBox.Show(error, "Move data folder", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Log.Info("Restarting to move the data folder to " + folder);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--tray --restart" + (TestMode ? " --test" : "")) { UseShellExecute = false });
        ExitApp();
    }

    public static bool Exiting => Instance._exiting;

    public static void ExitApp()
    {
        var app = Instance;
        if (app._exiting) return;
        app._exiting = true;
        // Exit always ends the process: if something holds it up (a long database write), stop anyway after 15 s.
        // Safe: meta.db and thumbs.db use a write-ahead log, so an unfinished write is simply rolled back
        new Thread(() => { Thread.Sleep(15000); Log.Warn("Exit took over 15 s; ending the process"); System.Diagnostics.Process.GetCurrentProcess().Kill(); }) { IsBackground = true }.Start();
        try { Settings.Save(); } catch { }
        try { Core.Shell.MpvPlayer.KillAll(); } catch { }   // before any window (and its video host) is destroyed
        try { app._start?.Close(); } catch { }
        try { app._classic?.Close(); } catch { }
        foreach (var w in app._explorers.ToList()) { try { w.Close(); } catch { } }
        try { app._hub?.Close(); } catch { }
        app.Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            if (!TestMode) ShellPaths.SetFolderHandler(false);   // folders open in Explorer while FileHub is closed (the guard covers crashes)
            Index?.SaveIfChanged();
            _hook?.Dispose();
            StartButton?.Dispose();
            FileHub.UI.Taskbar.TaskbarManager.Stop();   // Windows' taskbars back
            _explorerHelper?.Dispose();   // takes the helper back out of Explorer
            _hotkeys?.Dispose();
            _tray?.Dispose();
            Content?.Dispose();
            ThumbPass?.Dispose();
            Images?.Dispose();
            Index?.Dispose();
            Db?.Dispose();
            Thumbs?.Dispose();
            _single?.Dispose();
        }
        catch (Exception ex) { Log.Error("Shutdown error", ex); }
        Log.Info("FileHub exited");
        base.OnExit(e);
    }
}
