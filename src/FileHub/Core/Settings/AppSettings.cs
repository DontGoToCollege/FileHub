using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FileHub.Core.Settings;

public abstract class SettingsBase : Extensible, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        SettingsStore.Touched();   // saved by itself a second later
    }
}

public enum ThemeMode { System, Light, Dark }
public enum ViewMode { Details, List, SmallIcons, MediumIcons, LargeIcons, ExtraLargeIcons }
public enum ShellMenuMode { Inline, Submenu, Hidden }
public enum StartMenuPosition { Left, Center }
public enum StartMenuStyle { Tiles, List, Classic }
public enum StartTileSize { Small, Medium, Large }

public sealed class GeneralSettings : SettingsBase
{
    private ThemeMode _theme = ThemeMode.System;
    private bool _startWithWindows;
    private string _hubHotkey = "Ctrl+Alt+Space";
    private bool _showTrayIcon = true;
    private bool _keepRunningInBackground = true;

    public ThemeMode Theme { get => _theme; set => Set(ref _theme, value); }
    public bool StartWithWindows { get => _startWithWindows; set => Set(ref _startWithWindows, value); }
    public string HubHotkey { get => _hubHotkey; set => Set(ref _hubHotkey, value); }
    public bool ShowTrayIcon { get => _showTrayIcon; set => Set(ref _showTrayIcon, value); }
    public bool KeepRunningInBackground { get => _keepRunningInBackground; set => Set(ref _keepRunningInBackground, value); }
    /// <summary>Rebound keyboard shortcuts (Shortcuts.All id → gesture); ones left at their default aren't stored.</summary>
    public Dictionary<string, string> Shortcuts { get; set; } = new();
    /// <summary>Keys the owner gave menu entries (MenuCatalog.KeyFor → gesture, "" for none); the rest aren't stored.</summary>
    public Dictionary<string, string> MenuKeys { get; set; } = new();
    /// <summary>Other keys for the ActionTable's own "=" keys ("previewprev#0" → gesture); the rest aren't stored.</summary>
    public Dictionary<string, string> FixedKeys { get; set; } = new();
    /// <summary>Sections of Hub → Shortcuts folded up (place ids).</summary>
    public List<string> FoldedShortcuts { get; set; } = new();
    private bool _openSaveStrip = true;
    /// <summary>FileHub's strip under other programs' Open and Save windows.</summary>
    public bool OpenSaveStrip { get => _openSaveStrip; set => Set(ref _openSaveStrip, value); }
    /// <summary>Programs whose Open and Save windows get no strip ("photoshop.exe").</summary>
    public List<string> OpenSaveSkip { get; set; } = new();
    private bool _keepUpToDate = true;
    /// <summary>FileHub gets its own new versions and installs them when it starts (Core\Update).</summary>
    public bool KeepUpToDate { get => _keepUpToDate; set => Set(ref _keepUpToDate, value); }
}

public sealed class IndexSettings : SettingsBase
{
    private bool _indexAllFixedDrives = true;
    private bool _indexRemovableDrives;
    private bool _rebuildOnStartup;
    private int _rebuildIntervalHours = 24;
    private bool _contentIndexing = true;
    private int _contentMaxMB = 4;
    private bool _metadataIndexing = true;
    private bool _thumbnailCaching = true;
    private bool _realTimeIndexing = true;

    /// <summary>Apply file-system changes to the index as they happen (FileSystemWatcher). Off = index only changes on rebuild.</summary>
    public bool RealTimeIndexing { get => _realTimeIndexing; set => Set(ref _realTimeIndexing, value); }
    public bool IndexAllFixedDrives { get => _indexAllFixedDrives; set => Set(ref _indexAllFixedDrives, value); }
    public bool IndexRemovableDrives { get => _indexRemovableDrives; set => Set(ref _indexRemovableDrives, value); }
    /// <summary>Drives switched off in Index &amp; database (DriveRecord keys): handled like unplugged ones, their data kept.</summary>
    public List<string> ExcludedDrives { get; set; } = new();
    /// <summary>Explicit roots (used when IndexAllFixedDrives is false, or in addition to drives).</summary>
    public List<string> Roots { get; set; } = new();
    /// <summary>Folder names (e.g. "node_modules") or full paths to skip.</summary>
    public List<string> Excludes { get; set; } = new() { "$Recycle.Bin", "System Volume Information" };
    public bool RebuildOnStartup { get => _rebuildOnStartup; set => Set(ref _rebuildOnStartup, value); }
    private bool _useChangeJournal;
    /// <summary>At start, catch up on changes made while FileHub was closed from NTFS's change journal (needs admin rights) instead of a timed full rebuild.</summary>
    public bool UseChangeJournal { get => _useChangeJournal; set => Set(ref _useChangeJournal, value); }
    public int RebuildIntervalHours { get => _rebuildIntervalHours; set => Set(ref _rebuildIntervalHours, value); }
    public bool ContentIndexing { get => _contentIndexing; set => Set(ref _contentIndexing, value); }
    public int ContentMaxMB { get => _contentMaxMB; set => Set(ref _contentMaxMB, value); }
    private bool _pictureText = true;
    /// <summary>Find text in pictures and scanned PDFs (Core\Indexing\OcrIndexer).</summary>
    public bool PictureText { get => _pictureText; set => Set(ref _pictureText, value); }
    private string _contentPrefix = "3 4";
    /// <summary>Word starts the content index keeps ready-made lists for ("3 4" = 3- and 4-letter starts; "" none). Used
    /// when the content index is next made; Hub → Index &amp; database applies a change by re-reading every document.
    /// Only the digits 2-4 are kept: it goes into the table's SQL.</summary>
    public string ContentPrefix { get => _contentPrefix; set => Set(ref _contentPrefix, string.Join(" ", (value ?? "").Where(ch => ch is >= '2' and <= '4').Distinct().Order())); }
    public List<string> ContentExtensions { get; set; } = new()
    {
        "txt","md","log","json","xml","yaml","yml","ini","cfg","conf","toml","csv","rtf","html","htm","css","js","ts","jsx","tsx",
        "cs","csproj","sln","vb","fs","py","java","kt","c","cpp","h","hpp","rs","go","rb","php","swift","sql","ps1","psm1","bat","cmd","sh",
        "docx","xlsx","pptx","pdf","reg","nfo","srt","vtt",
        "zip","cbz","7z","rar"   // the names of what's inside
    };
    public bool MetadataIndexing { get => _metadataIndexing; set => Set(ref _metadataIndexing, value); }
    public List<string> MetadataExtensions { get; set; } = new()
    {
        "jpg","jpeg","png","gif","bmp","tif","tiff","heic","webp","mp4","mkv","avi","mov","wmv","m4v","mp3","flac","wav","m4a","wma","ogg","aac",
        "docx","xlsx","pptx","pdf","doc","xls","ppt","exe","dll"
    };
    public bool ThumbnailCaching { get => _thumbnailCaching; set => Set(ref _thumbnailCaching, value); }
    private int _thumbQuality = 70, _memCacheCount = 4000, _memCacheMB = 200;
    private bool _memCacheBySize = true;
    /// <summary>JPEG quality (30-100) of thumbnails stored in thumbs.db from now on; see-through ones stay PNG.</summary>
    public int ThumbQuality { get => _thumbQuality; set => Set(ref _thumbQuality, Math.Clamp(value, 30, 100)); }
    private int _webpQuality = 80;
    /// <summary>WebP quality (50-100) the manual "Compact thumbnails" job remakes thumbnails at; see-through ones are lossless.</summary>
    public int WebpQuality { get => _webpQuality; set => Set(ref _webpQuality, Math.Clamp(value, 50, 100)); }
    /// <summary>The compact job, kept so it resumes after a restart: drive roots ("F:\") still to do (the first one is under
    /// way, done up to path CompactCursor), at quality CompactQuality. Empty = no job.</summary>
    public List<string> CompactDrives { get; set; } = new();
    public string CompactCursor { get; set; } = "";
    public int CompactQuality { get; set; } = 80;
    /// <summary>Drive roots whose thumbnails were compacted, and at what WebP quality (thumbnails made since are JPEG).</summary>
    public Dictionary<string, int> WebpDrives { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Thumbnails and icons kept in RAM: limited by total size (MemCacheMB) or by how many (MemCacheCount).</summary>
    public bool MemCacheBySize { get => _memCacheBySize; set => Set(ref _memCacheBySize, value); }
    public int MemCacheCount { get => _memCacheCount; set => Set(ref _memCacheCount, Math.Max(50, value)); }
    public int MemCacheMB { get => _memCacheMB; set => Set(ref _memCacheMB, Math.Max(16, value)); }
    private bool _getLibrary = true;
    /// <summary>FileHub gets its missing decoders (Hub → Dependencies) by itself at startup.</summary>
    public bool GetLibrary { get => _getLibrary; set => Set(ref _getLibrary, value); }
}

public sealed class SearchSettings : SettingsBase
{
    private int _maxResults = 5000;
    private bool _matchPath;
    private bool _matchCase;
    private bool _regexMode;
    private bool _wholeWord;

    public int MaxResults { get => _maxResults; set => Set(ref _maxResults, value); }
    public bool MatchPath { get => _matchPath; set => Set(ref _matchPath, value); }
    public bool MatchCase { get => _matchCase; set => Set(ref _matchCase, value); }
    public bool RegexMode { get => _regexMode; set => Set(ref _regexMode, value); }
    public bool WholeWord { get => _wholeWord; set => Set(ref _wholeWord, value); }
    /// <summary>Recent queries, newest first.</summary>
    public List<string> History { get; set; } = new();
    public List<SavedSearch> Saved { get; set; } = new();
}

public sealed class SavedSearch : Extensible
{
    public string Name { get; set; } = "";
    public string Query { get; set; } = "";
}

public sealed class ColumnSpec : Extensible
{
    public string Key { get; set; } = "Name";
    public double Width { get; set; } = 300;
}

/// <summary>An Explorer window's place and size in WPF units, kept in settings.json.</summary>
public sealed class SavedWindow : Extensible
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }
}

public sealed class FolderView : Extensible
{
    public ViewMode View { get; set; } = ViewMode.Details;
    public string SortBy { get; set; } = "Name";
    public bool SortDescending { get; set; }
    /// <summary>The levels after SortBy, which break its ties; null = one level.</summary>
    public List<FileHub.Core.Search.SortLevel>? ThenBy { get; set; }
    public List<ColumnSpec> Columns { get; set; } = new();
    /// <summary>This folder's own Sort by list; null = the default list.</summary>
    public List<string>? SortChoices { get; set; }
    /// <summary>Group by (a FileGroups key); "" = no groups.</summary>
    public string GroupBy { get; set; } = "";
}

public enum VideoAutoplay { Muted, WithSound, ClickToPlay }
public enum PdfZoom { FitWidth, FitPage, Actual }

/// <summary>How a picture first shows (Hub → Media viewer). FitIfLarger: fits, never enlarged past 100%.</summary>
public enum PictureZoom { FitIfLarger, Fit, Actual, FitWidth, FitHeight }

/// <summary>The media viewer's video player (Hub → Media viewer).</summary>
public sealed class ViewerSettings : SettingsBase
{
    /// <summary>How a PDF not seen yet this session opens.</summary>
    public PdfZoom PdfOpensAt { get; set; }
    private VideoAutoplay _autoplay = VideoAutoplay.ClickToPlay;
    private bool _hardwareDecoding = true;
    /// <summary>A video selected with the side pane open: plays muted, with sound, or waits for Play (the default; muted, owner's call 2026-12-20). Full window plays it, muted unless WithSound. Never on a sleeping drive.</summary>
    public VideoAutoplay Autoplay { get => _autoplay; set => Set(ref _autoplay, value); }
    /// <summary>mpv decodes on the GPU (<c>--hwdec=auto-safe</c>); off: in software. Applies from the next video.</summary>
    public bool HardwareDecoding { get => _hardwareDecoding; set => Set(ref _hardwareDecoding, value); }
    private bool _videoHud = true, _pictureHud = true;
    /// <summary>H in the video player: uosc's timeline, control bar and volume stay shown (true, the default) or show only near the mouse.</summary>
    public bool VideoHud { get => _videoHud; set => Set(ref _videoHud, value); }
    /// <summary>H in the picture viewer: the info panel (Full window), the badge and the zoom readout shown (the default) or hidden. Apart from VideoHud (owner's call 2026-12-20).</summary>
    public bool PictureHud { get => _pictureHud; set => Set(ref _pictureHud, value); }
    private double _volume = 100;
    /// <summary>The last volume a video was set to (mpv's 0-130): every video starts at it.</summary>
    public double Volume { get => _volume; set => Set(ref _volume, value); }
    private bool? _muted;
    /// <summary>The user's own last mute or unmute of a video; null until they make one (then <see cref="Autoplay"/> decides).
    /// FileHub's own mutes (tiles, autoplay) are never stored here.</summary>
    public bool? Muted { get => _muted; set => Set(ref _muted, value); }
    private PictureZoom _pictureZoom;
    /// <summary>The zoom a picture opens at, and keeps while the window is resized until zoomed by hand.</summary>
    public PictureZoom PictureZoom { get => _pictureZoom; set => Set(ref _pictureZoom, value); }
    private bool _cropSaveAsCopy = true;
    /// <summary>Crop's "Save as copy" tick: ticked the first time, then the last choice.</summary>
    public bool CropSaveAsCopy { get => _cropSaveAsCopy; set => Set(ref _cropSaveAsCopy, value); }
    private int _slideshowSeconds = 5;
    /// <summary>The slideshow's time per picture (its menu: 3, 5, 10 or 30).</summary>
    public int SlideshowSeconds { get => _slideshowSeconds; set => Set(ref _slideshowSeconds, value); }
    private bool _loopFiles = true;
    /// <summary>Stepping past the last file goes back to the first, and before the first to the last.</summary>
    public bool LoopFiles { get => _loopFiles; set => Set(ref _loopFiles, value); }
    private bool _frameless;
    /// <summary>T: Full window without FileHub's title bar or frame; the top strip of the picture or video still drags the window.</summary>
    public bool Frameless { get => _frameless; set => Set(ref _frameless, value); }
    private bool _loop;
    /// <summary>Videos loop: uosc's loop button sets it, and it's kept across videos and restarts.</summary>
    public bool Loop { get => _loop; set => Set(ref _loop, value); }
    private bool _wheelSeeks;
    /// <summary>The mouse wheel over a video seeks 5 s instead of changing the volume.</summary>
    public bool WheelSeeks { get => _wheelSeeks; set => Set(ref _wheelSeeks, value); }
}

/// <summary>The media viewer's audio player, kept apart from the video player's settings (owner, 2026-12-21).</summary>
public sealed class AudioSettings : SettingsBase
{
    private double _volume = 100;
    private bool _loop;
    /// <summary>The volume every audio file plays at (mpv's 0-130), kept across files and restarts.</summary>
    public double Volume { get => _volume; set => Set(ref _volume, value); }
    /// <summary>The audio file repeats; kept across files and restarts.</summary>
    public bool Loop { get => _loop; set => Set(ref _loop, value); }
}

public sealed class ExplorerSettings : SettingsBase
{
    private ViewMode _defaultView = ViewMode.Details;
    private bool _showHidden;
    private bool _showSystem;
    private bool _showExtensions = true;
    private bool _showTypeBadges = true;
    private bool _fullPathInTitle;
    private bool _openFoldersInNewWindow = true;
    private bool _openFoldersInFileHub;
    private bool _foldersFirst = true;
    private string _startLocation = "::Home";
    private bool _showNavigationPane = true;
    private bool _showPreviewPane;
    private double _mediaPaneWidth = 300;
    private bool _useIndexForSearch = true;
    private string _terminalCommand = "wt.exe -d \"%1\"";

    public ViewMode DefaultView { get => _defaultView; set => Set(ref _defaultView, value); }
    public string DefaultSortBy { get; set; } = "Name";
    public bool DefaultSortDescending { get; set; }
    public List<FileHub.Core.Search.SortLevel>? DefaultThenBy { get; set; }
    /// <summary>Sort changes apply to every folder (the default sort) instead of being remembered per folder.</summary>
    public bool SortAllFolders { get; set; }
    /// <summary>Which sorts the Sort by menus show (keys as in ContextMenuBuilder.SortKeys); folders may have their own list.</summary>
    public List<string> SortChoices { get; set; } = FileHub.Core.Search.SortFields.DefaultChoices();
    /// <summary>Sort key (or "Ascending"/"Descending") → hotkey text such as "Ctrl+Alt+1".</summary>
    public Dictionary<string, string> SortHotkeys { get; set; } = FileHub.Core.Search.SortFields.DefaultHotkeys();
    public List<ColumnSpec> DefaultColumns { get; set; } = new()
    {
        new() { Key = "Name", Width = 340 }, new() { Key = "Modified", Width = 150 }, new() { Key = "Type", Width = 150 }, new() { Key = "Size", Width = 90 }
    };
    public bool ShowHidden { get => _showHidden; set => Set(ref _showHidden, value); }
    public bool ShowSystem { get => _showSystem; set => Set(ref _showSystem, value); }
    public bool ShowExtensions { get => _showExtensions; set => Set(ref _showExtensions, value); }
    /// <summary>The default program's small icon in the corner of thumbnails.</summary>
    public bool ShowTypeBadges { get => _showTypeBadges; set => Set(ref _showTypeBadges, value); }
    public bool FullPathInTitle { get => _fullPathInTitle; set => Set(ref _fullPathInTitle, value); }
    /// <summary>A folder opened by another program (a script, a shortcut, a double-click in Windows) gets its own window, not a tab.</summary>
    public bool OpenFoldersInNewWindow { get => _openFoldersInNewWindow; set => Set(ref _openFoldersInNewWindow, value); }
    /// <summary>Windows opens folders and drives (double-clicks, scripts, shortcuts) in FileHub instead of Explorer.</summary>
    public bool OpenFoldersInFileHub { get => _openFoldersInFileHub; set => Set(ref _openFoldersInFileHub, value); }
    public bool FoldersFirst { get => _foldersFirst; set => Set(ref _foldersFirst, value); }
    public string StartLocation { get => _startLocation; set => Set(ref _startLocation, value); }
    public bool ShowNavigationPane { get => _showNavigationPane; set => Set(ref _showNavigationPane, value); }
    public bool ShowPreviewPane { get => _showPreviewPane; set => Set(ref _showPreviewPane, value); }
    /// <summary>The media pane's width beside the list (Split), set by dragging its divider.</summary>
    public double MediaPaneWidth { get => _mediaPaneWidth; set => Set(ref _mediaPaneWidth, value); }
    public bool UseIndexForSearch { get => _useIndexForSearch; set => Set(ref _useIndexForSearch, value); }
    public string TerminalCommand { get => _terminalCommand; set => Set(ref _terminalCommand, value); }
    public List<string> QuickAccess { get; set; } = new();
    /// <summary>Folders last shown in FileHub, newest first (the Open/Save strip offers them).</summary>
    public List<string> RecentFolders { get; set; } = new();
    private bool _restoreTabs = true;
    private bool _openEachFolderInNewTab;
    private bool _copyAcrossDrives = true;
    /// <summary>Dragging files to another drive copies them, as Windows does (Shift still moves); off: it moves them.</summary>
    public bool CopyAcrossDrives { get => _copyAcrossDrives; set => Set(ref _copyAcrossDrives, value); }
    private bool _fastFileWork = true;
    /// <summary>Copy, move, delete and unzip with FileHub's own engine; off = Windows' own for all of it.</summary>
    public bool FastFileWork { get => _fastFileWork; set => Set(ref _fastFileWork, value); }
    private bool _checkCopies;
    /// <summary>FileHub's own engine reads every copy back from the disk and compares it, as a move to another drive always is.</summary>
    public bool CheckCopies { get => _checkCopies; set => Set(ref _checkCopies, value); }
    /// <summary>Opening a folder inside FileHub (double-click, Enter) opens it in a new tab instead of in the same tab.</summary>
    public bool OpenEachFolderInNewTab { get => _openEachFolderInNewTab; set => Set(ref _openEachFolderInNewTab, value); }
    /// <summary>A new Explorer window (with no folder asked for) reopens the tabs the last one closed with.</summary>
    public bool RestoreTabs { get => _restoreTabs; set => Set(ref _restoreTabs, value); }
    public List<string> LastTabs { get; set; } = new();
    public int LastActiveTab { get; set; }
    /// <summary>LastTabs came from a window still open when FileHub exited; otherwise the next start forgets them.</summary>
    public bool LastTabsOpenAtExit { get; set; }
    private bool _openZipAsFolder = true;
    /// <summary>Double-clicking a .zip browses inside it like a folder (off: its default program opens it).</summary>
    public bool OpenZipAsFolder { get => _openZipAsFolder; set => Set(ref _openZipAsFolder, value); }
    private bool _openMediaInFileHub = true;
    /// <summary>Enter or a double-click on a picture opens FileHub's viewer in Full window (off: its default app). Videos follow with the video player.</summary>
    public bool OpenMediaInFileHub { get => _openMediaInFileHub; set => Set(ref _openMediaInFileHub, value); }
    private bool _openPdfInFileHub = true;
    /// <summary>Enter or a double-click on a PDF opens FileHub's viewer in Full window (off: its default app).</summary>
    public bool OpenPdfInFileHub { get => _openPdfInFileHub; set => Set(ref _openPdfInFileHub, value); }
    /// <summary>Where and how big the last Explorer window was when it closed; new windows open the same way (null: the default).</summary>
    public SavedWindow? LastWindow { get; set; }
    /// <summary>How many file actions the History menu keeps (and Alt+Z can undo), 1-100.</summary>
    public int HistoryLength { get; set; } = 10;
    /// <summary>Per-folder saved views keyed by full path.</summary>
    public Dictionary<string, FolderView> FolderViews { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class CustomMenuItem : SettingsBase
{
    private string _label = "New item";
    private string _command = "";
    private string _arguments = "\"%1\"";
    private string _extensions = "";
    private bool _forFiles = true;
    private bool _forFolders = true;
    private bool _forBackground;
    private bool _enabled = true;
    private bool _runAsAdmin;

    public string Label { get => _label; set => Set(ref _label, value); }
    /// <summary>Program to run. %1 = selected path, %D = directory, %N = name, %* = all selected paths quoted.</summary>
    public string Command { get => _command; set => Set(ref _command, value); }
    public string Arguments { get => _arguments; set => Set(ref _arguments, value); }
    /// <summary>Semicolon/comma separated extensions (no dot). Empty = all.</summary>
    public string Extensions { get => _extensions; set => Set(ref _extensions, value); }
    public bool ForFiles { get => _forFiles; set => Set(ref _forFiles, value); }
    public bool ForFolders { get => _forFolders; set => Set(ref _forFolders, value); }
    public bool ForBackground { get => _forBackground; set => Set(ref _forBackground, value); }
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
    public bool RunAsAdmin { get => _runAsAdmin; set => Set(ref _runAsAdmin, value); }
}

public sealed class ContextMenuSettings : SettingsBase
{
    private ShellMenuMode _shellMode = ShellMenuMode.Inline;
    private bool _showBuiltIns = true;
    private bool _showOpenTerminal = true;
    private bool _showCopyPath = true;
    private bool _showOpenInHub = true;

    public ShellMenuMode ShellMode { get => _shellMode; set => Set(ref _shellMode, value); }
    public bool ShowBuiltIns { get => _showBuiltIns; set => Set(ref _showBuiltIns, value); }
    public bool ShowOpenTerminal { get => _showOpenTerminal; set => Set(ref _showOpenTerminal, value); }
    public bool ShowCopyPath { get => _showCopyPath; set => Set(ref _showCopyPath, value); }
    public bool ShowOpenInHub { get => _showOpenInHub; set => Set(ref _showOpenInHub, value); }
    /// <summary>Shell items whose label contains one of these strings are hidden.</summary>
    public List<string> HiddenShellItems { get; set; } = new();
    /// <summary>
    /// Per kind of right-clicked thing ("ext:txt", "files", "folders", "mixed", "background"): the owner's order and
    /// hidden entries for that menu ("Context menu…" item).
    /// </summary>
    public Dictionary<string, MenuLayout> Layouts { get; set; } = new();
    /// <summary>"Copy/Send": folders offered under Copy, programs (.exe) under Send.</summary>
    public List<string> FavoriteFolders { get; set; } = new();
    public List<string> FavoritePrograms { get; set; } = new();
    public List<CustomMenuItem> Items { get; set; } = new()
    {
        new CustomMenuItem { Label = "Open in Notepad", Command = "notepad.exe", Arguments = "\"%1\"", ForFolders = false, Extensions = "txt;log;md;json;xml;ini;cfg;cs;js;ps1;bat" },
    };
}

/// <summary>Context menu entries (by label; separators as "---1", "---2"…) in the owner's order, and the hidden ones.</summary>
public sealed class MenuLayout : Extensible
{
    public List<string> Order { get; set; } = new();
    public List<string> Hidden { get; set; } = new();
}

public sealed class PinnedItem : SettingsBase
{
    private string _label = "";
    private string _path = "";
    private string _arguments = "";
    public string Label { get => _label; set => Set(ref _label, value); }
    public string Path { get => _path; set => Set(ref _path, value); }
    public string Arguments { get => _arguments; set => Set(ref _arguments, value); }
    private int _order;
    /// <summary>1-based place in the list, shown in Settings; the list's order is what's saved.</summary>
    [JsonIgnore] public int Order { get => _order; set => Set(ref _order, value); }
}

public sealed class StartMenuSettings : SettingsBase
{
    private bool _replaceWinKey = true;
    private bool _replaceWinE = true;
    private StartMenuPosition _position = StartMenuPosition.Left;
    private int _maxSearchResults = 8;
    private bool _showPowerButtons = true;
    private bool _showUserName = true;
    private bool _searchContent = true;

    public bool ReplaceWinKey { get => _replaceWinKey; set => Set(ref _replaceWinKey, value); }
    public bool ReplaceWinE { get => _replaceWinE; set => Set(ref _replaceWinE, value); }
    public StartMenuPosition Position { get => _position; set => Set(ref _position, value); }
    public int MaxSearchResults { get => _maxSearchResults; set => Set(ref _maxSearchResults, value); }
    public bool ShowPowerButtons { get => _showPowerButtons; set => Set(ref _showPowerButtons, value); }
    public bool ShowUserName { get => _showUserName; set => Set(ref _showUserName, value); }
    public bool SearchContent { get => _searchContent; set => Set(ref _searchContent, value); }
    private bool _showRecentApps;
    /// <summary>The Classic menu lists recently opened programs under the pins (off: only pins).</summary>
    public bool ShowRecentApps { get => _showRecentApps; set => Set(ref _showRecentApps, value); }
    private string _webSearchUrl = "https://www.google.com/search?q=%s";
    /// <summary>The Start menu's "Search the web" row; %s is replaced with the search text.</summary>
    public string WebSearchUrl { get => _webSearchUrl; set => Set(ref _webSearchUrl, value); }
    private bool _replaceStartButton = true;
    private bool _explorerHelper;
    private string _classicTheme = "Dark";
    /// <summary>A left click on the taskbar's Start button opens FileHub's menu (from Springboard).</summary>
    public bool ReplaceStartButton { get => _replaceStartButton; set => Set(ref _replaceStartButton, value); }
    /// <summary>Load FileHub's helper DLL into Explorer (from Springboard; groundwork for taskbar features, does nothing visible yet).</summary>
    public bool ExplorerHelper { get => _explorerHelper; set => Set(ref _explorerHelper, value); }
    /// <summary>Theme of the Classic style (StartTheme name).</summary>
    public string ClassicTheme { get => _classicTheme; set => Set(ref _classicTheme, value); }
    /// <summary>Apps opened from the Start menu (search or All apps), newest first.</summary>
    public List<PinnedItem> RecentApps { get; set; } = new();

    // layout (defaults = the original look)
    private StartMenuStyle _style = StartMenuStyle.Classic;
    private StartTileSize _tileSize = StartTileSize.Medium;
    private bool _searchAtBottom, _showFolders = true;
    private int _menuWidth = 640, _menuHeight = 700;
    /// <summary>Tiles = icon grid with folder chips; List = two columns (pinned list, folders) like classic start menus.</summary>
    public StartMenuStyle Style { get => _style; set => Set(ref _style, value); }
    public StartTileSize TileSize { get => _tileSize; set => Set(ref _tileSize, value); }
    public bool SearchAtBottom { get => _searchAtBottom; set => Set(ref _searchAtBottom, value); }
    public bool ShowFolders { get => _showFolders; set => Set(ref _showFolders, value); }
    public int MenuWidth { get => _menuWidth; set => Set(ref _menuWidth, Math.Clamp(value, 380, 1400)); }
    public int MenuHeight { get => _menuHeight; set => Set(ref _menuHeight, Math.Clamp(value, 400, 1400)); }

    /// <summary>Which Windows known folders to show as shortcuts.</summary>
    public List<string> WindowsFolders { get; set; } = new() { "Desktop", "Documents", "Downloads", "Pictures", "Music", "Videos", "This PC" };
    public List<PinnedItem> Pinned { get; set; } = new()
    {
        new PinnedItem { Label = "File Hub", Path = "::Hub" },
        new PinnedItem { Label = "Explorer", Path = "::Explorer" },
        new PinnedItem { Label = "Settings", Path = "ms-settings:" },
        new PinnedItem { Label = "Terminal", Path = "wt.exe" },
        new PinnedItem { Label = "Notepad", Path = "notepad.exe" },
        new PinnedItem { Label = "Calculator", Path = "calc.exe" },
    };
}

public enum TaskbarEdge { Bottom, Top, Left, Right }
public enum TaskButtonStyle { IconAndTitle, IconOnly }
public enum TaskbarWindowsShown { ThisMonitor, AllMonitors }

/// <summary>FileHub's own taskbar (0.4.0). Shared settings here; edge and size are per monitor, as Windows does it.</summary>
public sealed class TaskbarSettings : SettingsBase
{
    private bool _enabled, _autoHide, _locked = true, _showSeconds, _showDate = true, _showDayOfWeek, _weekNumbers;
    private bool _trayOnAllMonitors, _showVolume = true, _showNetwork = true, _showBattery = true, _showDesktopButton = true;
    private TaskButtonStyle _buttonStyle = TaskButtonStyle.IconAndTitle;
    private TaskbarWindowsShown _windowsShown = TaskbarWindowsShown.ThisMonitor;
    private int _buttonMaxWidth = 200, _firstDayOfWeek = -1;
    private string _timeFormat = "", _dateFormat = "";

    /// <summary>On: FileHub's bars replace Windows' taskbars (which are hidden and given back when it's off or FileHub exits).</summary>
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
    public bool AutoHide { get => _autoHide; set => Set(ref _autoHide, value); }
    public bool Locked { get => _locked; set => Set(ref _locked, value); }
    public TaskButtonStyle ButtonStyle { get => _buttonStyle; set => Set(ref _buttonStyle, value); }
    public int ButtonMaxWidth { get => _buttonMaxWidth; set => Set(ref _buttonMaxWidth, Math.Clamp(value, 60, 600)); }
    public TaskbarWindowsShown WindowsShown { get => _windowsShown; set => Set(ref _windowsShown, value); }
    public bool TrayOnAllMonitors { get => _trayOnAllMonitors; set => Set(ref _trayOnAllMonitors, value); }
    public bool ShowVolume { get => _showVolume; set => Set(ref _showVolume, value); }
    public bool ShowNetwork { get => _showNetwork; set => Set(ref _showNetwork, value); }
    public bool ShowBattery { get => _showBattery; set => Set(ref _showBattery, value); }
    public bool ShowDesktopButton { get => _showDesktopButton; set => Set(ref _showDesktopButton, value); }
    private bool _groupWindows = true;
    /// <summary>One button per app for all its windows (hover shows each, clicks go through them), as Windows does.</summary>
    public bool GroupWindows { get => _groupWindows; set => Set(ref _groupWindows, value); }
    private bool _matchSizes = true;
    /// <summary>Every monitor's bar the same height (top/bottom) and width (left/right): resizing one resizes them all.</summary>
    public bool MatchSizes { get => _matchSizes; set => Set(ref _matchSizes, value); }
    /// <summary>Tray icons by owner program (file name, lower case): true = always on the taskbar, false = always in the ^ overflow.
    /// Programs not listed follow Windows' own "Other system tray icons" switches.</summary>
    public Dictionary<string, bool> TrayIcons { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Tray icon order by owner program (file name), as dragged; programs not listed follow in the order they appeared.</summary>
    public List<string> TrayOrder { get; set; } = new();
    /// <summary>Pinned apps, in order: a shortcut, a program or shell:AppsFolder\&lt;AppUserModelID&gt;. Null until first
    /// filled from Windows' own taskbar pins.</summary>
    public List<string>? Pins { get; set; }
    /// <summary>The bar's order, as last dragged: pins ("pin:" + their path) and other apps (AppUserModelID, else program
    /// path) together. New windows of an app take its place, so the order survives restarts.</summary>
    public List<string> TaskOrder { get; set; } = new();
    public bool ShowSeconds { get => _showSeconds; set => Set(ref _showSeconds, value); }
    public bool ShowDate { get => _showDate; set => Set(ref _showDate, value); }
    public bool ShowDayOfWeek { get => _showDayOfWeek; set => Set(ref _showDayOfWeek, value); }
    /// <summary>.NET format strings; empty = Windows' short time / short date.</summary>
    public string TimeFormat { get => _timeFormat; set => Set(ref _timeFormat, value ?? ""); }
    public string DateFormat { get => _dateFormat; set => Set(ref _dateFormat, value ?? ""); }
    public bool WeekNumbers { get => _weekNumbers; set => Set(ref _weekNumbers, value); }
    /// <summary>0 = Sunday … 6 = Saturday; -1 = Windows' choice.</summary>
    public int FirstDayOfWeek { get => _firstDayOfWeek; set => Set(ref _firstDayOfWeek, Math.Clamp(value, -1, 6)); }
    /// <summary>Per monitor, keyed by its device name (\\.\DISPLAY1).</summary>
    public Dictionary<string, TaskbarMonitorSettings> Monitors { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Whether Windows' taskbar auto-hid before FileHub's took over, so turning it off gives that back.</summary>
    public bool? ExplorerAutoHideBefore { get; set; }

    public TaskbarMonitorSettings For(string device)
    {
        if (!Monitors.TryGetValue(device, out var m)) Monitors[device] = m = new TaskbarMonitorSettings();
        return m;
    }
}

public sealed class TaskbarMonitorSettings : Extensible
{
    public bool Show { get; set; } = true;
    public TaskbarEdge Edge { get; set; } = TaskbarEdge.Bottom;
    /// <summary>Thickness in DIPs for a bottom/top bar and for a left/right one (they're remembered apart, like Windows 10).</summary>
    public int Height { get; set; } = 40;
    public int Width { get; set; } = 80;
}

public sealed class AppSettings : SettingsBase
{
    public GeneralSettings General { get; set; } = new();
    public IndexSettings Index { get; set; } = new();
    public SearchSettings Search { get; set; } = new();
    public ExplorerSettings Explorer { get; set; } = new();
    public ViewerSettings Viewer { get; set; } = new();
    public AudioSettings Audio { get; set; } = new();
    public ContextMenuSettings ContextMenu { get; set; } = new();
    public StartMenuSettings StartMenu { get; set; } = new();
    public TaskbarSettings Taskbar { get; set; } = new();
    /// <summary>Settings format: SettingsMigrations raises older files one step at a time. Files from before it have none,
    /// so it starts at 0.</summary>
    public int Version { get; set; }
    /// <summary>FileHub-level "open with" overrides: extension (no dot) -> program path.</summary>
    public Dictionary<string, string> Associations { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonIgnore] public static AppSettings Current { get; private set; } = new();
    public static event Action? Saved;

    public static AppSettings Load() => Current = SettingsStore.Load();

    /// <summary>Writes settings.json if anything changed. Changes also get saved by themselves (SettingsStore).</summary>
    public void Save()
    {
        if (SettingsStore.Save(this)) Saved?.Invoke();
    }
}
