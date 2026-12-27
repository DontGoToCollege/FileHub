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
    /// <summary>Shown before the folder's name at the top of Explorer windows: "FileHub 0.3.68 - Downloads".</summary>
    public static readonly string TitlePrefix = "FileHub " + Version + " - ";
    public static AppSettings Settings { get; private set; } = null!;
    public static IndexService Index { get; private set; } = null!;
    public static MetaDb Db { get; private set; } = null!;
    public static SearchEngine Search { get; private set; } = null!;
    public static ShellImaging Imaging { get; private set; } = null!;
    public static ImageLoader Images { get; private set; } = null!;
    public static ContentIndexer Content { get; private set; } = null!;
    public static ThumbDb Thumbs { get; private set; } = null!;
    public static ThumbIndexer ThumbPass { get; private set; } = null!;
    public static OcrDb OcrText { get; private set; } = null!;
    public static OcrIndexer OcrPass { get; private set; } = null!;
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
        StartupLog.Lap("WPF start");
        Core.Search.Calc.SelfCheck();   // debug builds only
        var args = e.Args;
        // a copy with a name of its own is always a test: without this, one started without --test rewrote the owner's sign-in task and folder entry
        TestMode = args.Contains("--test", StringComparer.OrdinalIgnoreCase) || Environment.GetEnvironmentVariable("FILEHUB_INSTANCE") is { Length: > 0 };
        FileHub.UI.Taskbar.TaskbarManager.TestTray = TestMode && args.Contains("--test-tray", StringComparer.OrdinalIgnoreCase);
        Platform.ExplorerTakeover.TestTakeover = TestMode && args.Contains("--test-takeover", StringComparer.OrdinalIgnoreCase);
        TestDialogs = TestMode && args.Contains("--test-dialogs", StringComparer.OrdinalIgnoreCase);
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
        StartupLog.Lap("single instance");
        Paths.PrepareDataDir();
        StartupLog.Lap("data folder");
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
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => { Log.Error("Unhandled exception", ex.ExceptionObject as Exception); FileHub.UI.Taskbar.TaskbarManager.EmergencyRestore(); Log.Flush(); };
        TaskScheduler.UnobservedTaskException += (_, ex) => { Log.Error("Unobserved task exception", ex.Exception); ex.SetObserved(); };

        Log.Info($"FileHub {Version} starting ({string.Join(" ", args)})");
        UiWatchdog.Start(Dispatcher);
        Settings = AppSettings.Load();
        // a window closed before FileHub exited (or crashed) stays closed: only tabs still open at Exit come back
        if (!Settings.Explorer.LastTabsOpenAtExit) Settings.Explorer.LastTabs.Clear();
        Settings.Explorer.LastTabsOpenAtExit = false;   // this run's Exit sets it again if a window is still open then
        StartupLog.Lap("settings");
        ThemeManager.Apply(Settings.General.Theme);
        StartupLog.Lap("theme");

        Db = new MetaDb(Paths.MetaDbFile);
        Thumbs = new ThumbDb(Paths.ThumbDbFile);
        OcrText = new OcrDb(Paths.OcrDbFile);
        Db.KeptText = OcrText.Text;
        Imaging = new ShellImaging(Thumbs) { DiskCacheEnabled = Settings.Index.ThumbnailCaching };
        Imaging.SetMemoryLimit(Settings.Index.MemCacheBySize, Settings.Index.MemCacheCount, Settings.Index.MemCacheMB);
        Images = new ImageLoader(Imaging);
        Index = new IndexService(Settings);
        Index.MoveRows = (from, to, progress) => { long m = Db.MovePrefix(from, to, progress); Thumbs.MovePrefix(from, to, n => progress(m + n)); OcrText.MovePrefix(from, to); };
        Index.DropRows = prefix => { Db.RemovePrefix(prefix); Thumbs.Remove(prefix); OcrText.Remove(prefix); };
        Search = new SearchEngine(Index, Db);
        Content = new ContentIndexer(Index, Db, Settings);
        // the journal catch-up, a rebuild and the content and thumbnail passes wait until the UI is up (searching the
        // snapshot doesn't): at sign-in they fought the first windows for the disk
        var uiUp = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Index.HeavyWorkAfter = uiUp.Task;
        Index.Start();
        ThumbPass = new ThumbIndexer(Index, Thumbs, Settings, Content);
        OcrPass = new OcrIndexer(Index, Db, OcrText, Settings, Content, ThumbPass);
        // a folder of videos shown before the pass reaches it: the length comes from the index, not an extra read of each
        ShellImaging.LengthOf = p => Content.Durations(new[] { p }).TryGetValue(p, out var s) ? ShellImaging.ParseLength(s) : null;
        // at sign-in the passes wait 20 s more, so the disk and CPU go to the desktop
        _ = Task.Run(async () =>
        {
            await Task.WhenAny(uiUp.Task, Task.Delay(60_000));
            if (logon) await Task.Delay(20_000);
            Content.Start(); ThumbPass.Start(); OcrPass.Start(); FileHub.UI.Common.IndexingStatus.StartProgressFile(); WpdService.StartWatching();   // a phone plugged in is indexed for search
        });
        if (Settings.Index.GetLibrary && Library.All.Any(p => !p.Installed))
            _ = Task.Run(async () => { foreach (var p in Library.All.Where(p => !p.Installed)) if (await Library.GetAsync(p)) LibraryAdded(); });

        _hook = new KeyboardHook(Dispatcher);
        _hook.StartMenuRequested += ToggleStartMenu;
        StartButton = new StartButtonHook();
        StartButton.StartRequested += () => Dispatcher.BeginInvoke(ToggleStartMenu);
        _hotkeys = new HotkeyManager();
        StartupLog.Lap("index, images and hooks");
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) => { if (e.Category == Microsoft.Win32.UserPreferenceCategory.General) ShellPaths.RefreshEnvironment(); };   // WM_SETTINGCHANGE "Environment"
        WhenShellReady(async () =>
        {
            await Dispatcher.Yield(DispatcherPriority.Background);   // a step of its own: in one go the start held the window's thread for a second
            if (_exiting) return;
            StartupLog.Lap("until Explorer's taskbar is there");
            _tray = new TrayIcon();
            StartupLog.Lap("tray icon");
            ApplySettings();
            await FileHub.UI.Taskbar.TaskbarManager.FirstBars;
            if (_exiting) return;
            StartupLog.Lap("rest of settings");
            Log.Info($"Ready {(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds:F0} ms after the process started");
            StartupLog.Report("Ready");
            Core.Update.Updater.Started();
            _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                StartupLog.Lap("first paint");
                PrewarmStartMenu();
                StartupLog.Lap("Start menu prewarm");
                StartupLog.Report("idle UI");
                KeepSpare();
                // a copy or move that was cut off (crash, power cut): said once, nothing carries on by itself
                if (!TestMode || args.Contains("--filework-report", StringComparer.OrdinalIgnoreCase))
                    _ = Task.Run(() => { if (FileRecord.Leftovers(FileRecord.Dir) is { Count: > 0 } left) { Log.Warn("Cut-off file work: " + string.Join(" | ", left.Take(50))); UI.Tools.FileReportWindow.Show("Copying or moving was cut off", left); } });
                uiUp.TrySetResult();
            });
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
                case "--move-data" when i + 1 < args.Length: MoveDataTo(args[++i], interactive: false); return;
                case "--filework-report": any = true; break;   // read at start
                case "--test-dialogs": break;   // read at start
                case "--test-asleep" when i + 1 < args.Length: i++; break;   // read at start (DriveState.TestAsleep)
                default:
                    if (a.StartsWith("--")) { HandleTestHook(args, ref i, ref any); break; }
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
    /// <summary>--test-dialogs: the Open/Save strip also in test mode, where it is otherwise off (it would sit under the owner's windows).</summary>
    private static bool TestDialogs;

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
        // a window asked for while FileHub sits in the background can find it in efficiency mode (slow cores, about 3x)
        Native.FullSpeed(true);
        _ = Task.Delay(2000).ContinueWith(_ => Native.FullSpeed(false));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        OpenLog.Begin();
        ExplorerWindow win;
        ExplorerTab? tab = null;
        // a folder from outside never breaks into a window in the snap layout: it gets another one (only bringing a window up doesn't care)
        var existing = app._explorers.LastOrDefault(w => w.IsLoaded && !w.Picking && (path == null || !w.IsTiled));
        if (existing != null && !newWindow)
        {
            win = existing;
            if (path != null) tab = win.OpenTab(path).Tab;
        }
        else
        {
            bool restoreTabs = app._explorers.Count == 0 && !newWindow;
            if (app.TakeSpare(tabsToRestore: restoreTabs && path == null && Settings.Explorer.RestoreTabs && Settings.Explorer.LastTabs.Count > 0) is { } spare) { win = spare; tab = win.Use(path); }
            else
            {
                win = new ExplorerWindow(path, restoreTabs);
                tab = win.Tabs.FirstOrDefault()?.Tab;
            }
            OpenLog.Lap("tabs on screen");
            AddExplorer(win);
        }
        if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
        Present(win);
        if (selectPath != null && tab != null) tab.RequestSelect(selectPath, alsoSelect);
        OpenLog.Lap("shown");
        app.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => OpenLog.Lap("layout and first draw"));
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
        Instance.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            OpenLog.Lap("rest until idle");
            string steps = OpenLog.End();
            if (sw.ElapsedMilliseconds > 100 || TestMode) Log.Info($"Slow {what} open: {sw.ElapsedMilliseconds} ms" + (steps.Length > 0 ? $" ({steps})" : ""));
        });

    /// <summary>
    /// Runs <paramref name="then"/> once Explorer's taskbar exists. Started at sign-in FileHub can beat it, and the tray icon,
    /// the Start button hook and FileHub's own taskbar (whose Shell_TrayWnd must not come before Explorer's) all need it.
    /// </summary>
    private void WhenShellReady(Action then)
    {
        if (TestMode || Native.ExplorerTray() != IntPtr.Zero) { then(); return; }   // tests run on a hidden desktop, which has no taskbar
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

    private static Task _shellWrites = Task.CompletedTask;

    public static void ApplySettings()
    {
        var app = Instance;
        var s = Settings;
        ThemeManager.Apply(s.General.Theme);
        if (!TestMode)   // off the UI thread, one after another: at sign-in starting the guard and the registry can be slow
        {
            bool verb = s.Explorer.OpenFoldersInFileHub;
            _shellWrites = _shellWrites.ContinueWith(_ => StartupLog.Timed("folder handler and PATH",
                () => { ShellPaths.SetFolderHandler(verb); ShellPaths.PutOnPath(); }), TaskScheduler.Default);   // also refreshes the exe path after a move
        }
        if (!TestMode || Platform.ExplorerTakeover.TestTakeover) Platform.ExplorerTakeover.Set(s.Explorer.OpenFoldersInFileHub);   // "show in folder" from other programs
        FileHub.UI.OpenSave.OpenSaveStrips.Set(s.General.OpenSaveStrip && (!TestMode || TestDialogs));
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
        if (app._hook != null && !TestMode)   // a test copy must never take the owner's Win key or hotkeys
        {
            app._hook.ReplaceStartMenu = startTap;
            app._hook.SetChords(chords);
            // FileHub's own shortcuts beat every other program while a FileHub window is in front (owner's rule, 2026-12-14)
            // media viewer keys and the quick preview's (Space) stay out (plain letters must type), except bare F1-F24, which never type (F11 went to AutoHotkey)
            var appKeys = Shortcuts.All.Where(d => d.Group != Shortcuts.Global).Select(d => (d.Id == "quickpreview" ? Shortcuts.MediaViewer : d.Group, Shortcuts.Get(d.Id)))
                .Select(g => HotkeyManager.TryParse(g.Item2, out uint m, out uint v) && (g.Item1 != Shortcuts.MediaViewer || (m == 0 && v is >= 0x70 and <= 0x87)) ? (m, v) : (0u, 0u))
                .Concat(s.Explorer.SortHotkeys.Values.Select(g => HotkeyManager.TryParse(g, out uint m, out uint v) ? (m, v) : (0u, 0u)))
                .Where(k => k.Item2 != 0).Distinct().ToList();
            app._hook.SetAppKeys(appKeys);
            app.Activated -= app.HookToFront; app.Activated += app.HookToFront;
            app._hookWanted = startTap || chords.Count > 0 || appKeys.Count > 0;
            if (app._hookWanted || app._hook.Record != null) app._hook.Install(); else app._hook.Uninstall();
            hookActive = app._hook.IsInstalled;
        }
        if (app._hotkeys != null && !TestMode)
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
        // after what's being drawn: Windows' tray can keep the caller waiting on a busy Explorer
        app.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => { if (app._tray != null && !app._exiting) StartupLog.Timed("tray icon shown", () => app._tray.Visible = Settings.General.ShowTrayIcon); });
        if (!TestMode) ShellUtil.SetStartWithWindows(s.General.StartWithWindows);   // a test build must never become the one that starts with Windows
        Imaging.DiskCacheEnabled = s.Index.ThumbnailCaching;
        Imaging.SetMemoryLimit(s.Index.MemCacheBySize, s.Index.MemCacheCount, s.Index.MemCacheMB);
        app._start?.BuildPinned();
        // the Classic style (from Springboard): theme, the other style's window closed, Start button clicks, Explorer helper
        if (s.StartMenu.Style == StartMenuStyle.Classic) app._start?.HideMenu(); else app._classic?.HideMenu();
        app._classic?.ApplyTheme(StartTheme.Find(s.StartMenu.ClassicTheme));
        StartupLog.Lap("shortcuts and shell");
        FileHub.UI.Taskbar.TaskbarManager.Apply();
        if (StartButton != null)
        {
            // never in test mode: the hook would swallow the owner's real clicks on Start; not needed while FileHub's taskbar replaces Windows'
            if (s.StartMenu.ReplaceStartButton && !TestMode && !FileHub.UI.Taskbar.TaskbarManager.Running) StartButton.Install(); else StartButton.Uninstall();
        }
        if (s.StartMenu.ExplorerHelper && !TestMode) { if (app._explorerHelper == null) { var helper = app._explorerHelper = new ExplorerHelper(); app.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { if (app._explorerHelper == helper) helper.Start(); }); } }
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
        // the new copy waits a minute for this one, and a copy or move can take longer
        string? error = Core.Shell.FileJob.Active.Count > 0 ? "Files are still being copied, moved or deleted. Try again when that's done." : Paths.ScheduleMove(folder);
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
    /// <summary>Windows is shutting down or signing out: nothing may ask anything.</summary>
    public static bool WindowsClosing { get; private set; }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        WindowsClosing = true;
        Core.Update.UpdateSwap.Closing();
        FileJob.CancelAll(3000);   // stops between two safe steps; its record tells the next start
        Core.Shell.VideoCropper.CancelAll();
        Core.Shell.Cropper.WaitForSaves();
        Core.Shell.CropFiles.DropAll();
        foreach (var w in _explorers) w.CommitPdfs();   // a field being typed in goes to its draft
        Core.Pdf.PdfDocs.Drain(3000);
        // Windows ends the process from here without closing the windows or running OnExit
        foreach (var w in _explorers) foreach (var t in w.Tabs) t.Pane.PersistColumns();
        Settings?.Save();
        Index?.SaveIfChanged();
        base.OnSessionEnding(e);
    }

    public static void ExitApp()
    {
        var app = Instance;
        if (app._exiting) return;
        if (WaitForFileWork()) return;
        app._exiting = true;
        Core.Update.UpdateSwap.Closing();
        // Exit always ends the process: if something holds it up (a long database write), stop anyway after 15 s.
        // Safe: meta.db and thumbs.db use a write-ahead log, so an unfinished write is simply rolled back
        new Thread(() => { Thread.Sleep(15000); Log.Warn("Exit took over 15 s; ending the process"); Log.Flush(); System.Diagnostics.Process.GetCurrentProcess().Kill(); }) { IsBackground = true }.Start();
        try { Settings.Save(); } catch { }
        try { Core.Shell.MpvPlayer.KillAll(); } catch { }   // before any window (and its video host) is destroyed
        try { app._start?.Close(); } catch { }
        try { app._classic?.Close(); } catch { }
        foreach (var w in app._explorers.ToList()) { try { w.Close(); } catch { } }
        try { app._hub?.Close(); } catch { }
        try { Core.Pdf.PdfDocs.Drain(5000); } catch { }   // a form change still being applied gets its draft
        app.Shutdown();
    }

    private static DispatcherTimer? _exitWhenDone;

    /// <summary>File work is going on: Exit waits for it, so nothing is cut off halfway (its window has Cancel). True when Exit has to wait.</summary>
    private static bool WaitForFileWork()
    {
        if (FileJob.Active.Count == 0) return false;
        if (_exitWhenDone != null) return true;
        Log.Info("Exit waits for file work: " + string.Join(", ", FileJob.Active.Select(j => j.Title)));
        _exitWhenDone = new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, (_, _) =>
        {
            if (FileJob.Active.Count > 0) return;
            _exitWhenDone?.Stop(); _exitWhenDone = null;
            ExitApp();
        }, Instance.Dispatcher);
        // not a message box: the work can't end under one, so FileHub would never close
        UI.Tools.FileReportWindow.Show("FileHub is still working on files", FileJob.Active.Select(j => j.Title).Concat(new[] { "", "It closes by itself when that's done." }).ToList(),
            "Keep it open", () => { _exitWhenDone?.Stop(); _exitWhenDone = null; });
        return true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        VideoCropper.CancelAll();
        Cropper.WaitForSaves();
        CropFiles.DropAll();
        try
        {
            _shellWrites.Wait(5000);   // one still on its way must not put the verb back
            // folders open in Explorer while FileHub is closed (the guard covers crashes); never from a second launch that only passed
            // its folder on: that took the entry away from the running copy at the first folder opened (seen 2026-12-23)
            if (!TestMode && _single is { IsFirstInstance: true }) ShellPaths.SetFolderHandler(false);
            Settings?.Save();
            Index?.SaveIfChanged();
            _hook?.Dispose();
            StartButton?.Dispose();
            FileHub.UI.Taskbar.TaskbarManager.Stop();   // Windows' taskbars back
            _explorerHelper?.Dispose();   // takes the helper back out of Explorer
            _hotkeys?.Dispose();
            _tray?.Dispose();
            Content?.Dispose();
            ThumbPass?.Dispose();
            OcrPass?.Dispose();
            Images?.Dispose();
            Index?.Dispose();
            Db?.Dispose();
            Thumbs?.Dispose();
            OcrText?.Dispose();
            _single?.Dispose();
        }
        catch (Exception ex) { Log.Error("Shutdown error", ex); }
        Log.Info("FileHub exited");
        base.OnExit(e);
    }
}
