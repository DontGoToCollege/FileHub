using FileHub.Platform;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.UI.Common;

namespace FileHub.UI.Controls;

/// <summary>Where an Explorer pane's media pane is: hidden, beside the list, filling the pane, or the whole screen.</summary>
public enum ViewerState { Closed, Split, Full, Fullscreen }

public partial class MediaPane : UserControl
{
    private FileItem? _current;
    private int _version;
    private ViewerState _state;
    private bool _fullSpeed;

    public event Action? BackRequested, ExpandRequested, CloseRequested;
    private bool _tile;
    /// <summary>How many tiles share the picture memory budget (1: not tiled).</summary>
    public int Sharing { get; set; } = 1;

    /// <summary>The pane is (or stops being) a tile of the snap layout.</summary>
    public void SetTile(bool on)
    {
        _tile = on;
        if (!on) Sharing = 1;
        if (!on && TiledWindow == null) { _silenced = false; ApplyMute(); }   // the only one left: back to the user's own choice
        CloseTileBtn.Visibility = on && IsFull(_state) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The tile is closing: whatever it shows goes now, not when WPF gets round to unloading it.</summary>
    public void DropMedia() => Release();

    public void SetActiveLine(bool on) => ActiveLine.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    private void CloseTileBtn_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    /// <summary>For --viewer-state: a tile's player and decoded picture.</summary>
    public string TileInfo() => $"video={(_video == null ? "-" : _videoStage)} holds={_host?.User == this} {(Player is { } p ? $"pid={p.Pid} t={p.Number("time-pos"):0.00} paused={p.Flag("pause")} " : "")}{SoundInfo()}decoded={(StageHost.Visibility == Visibility.Visible && _view?.DecodedSize is (var w, var h) && w > 0 ? $"{w}x{h}" : "-")}";
    /// <summary>Show in folder (the path): the pane leaves the viewer and selects it in its folder.</summary>
    public event Action<string>? ShowInFolderRequested;
    /// <summary>The next (+1) or previous (-1) file in the list's on-screen order, for prefetching.</summary>
    public Func<int, FileItem?>? Neighbor;

    public MediaPane()
    {
        InitializeComponent();
        _panes.Add(this, this);
        // a click anywhere on it gives it the keys (handled clicks too: buttons handle theirs)
        AddHandler(MouseDownEvent, new MouseButtonEventHandler((_, _) => { if (!IsKeyboardFocusWithin) Focus(); }), true);
        // a tab or window going away drops every bitmap; coming back shows the item again
        // a video stops (a parked host keeps playing, with sound) and comes back where it was, paused or not
        Unloaded += (_, _) => { var item = _current; var resume = VideoResume(); Release(); _reshow = item; _resume = resume; SetFullSpeed(false); DetachHost(); WatchNameTip(false); };
        _rest = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _rest.Tick += (_, _) => LoadVideo();
        WireBarDrag(HeaderBar);
        Loaded += (_, _) => { ApplyChrome(); SetFullSpeed(IsFull(_state)); if (_reshow is { } i) { _reshow = null; if (_current == null) Show(i); } };   // something else may have been shown meanwhile
    }

    private FileItem? _reshow;
    private static bool IsFull(ViewerState s) => s is ViewerState.Full or ViewerState.Fullscreen;

    /// <summary>Fullscreen and frameless Full window: no header row (Back to files, info) and no left border line, so the
    /// picture or video runs edge to edge. Esc and I still work. Called again when T flips frameless.</summary>
    public void ApplyChrome()
    {
        bool bare = IsPreview || _state == ViewerState.Fullscreen || (_state == ViewerState.Full && AppSettings.Current.Viewer.Frameless);
        HeaderBar.Visibility = bare ? Visibility.Collapsed : Visibility.Visible;
        WatchNameTip(bare && !IsPreview);
        Frame.BorderThickness = IsFull(_state) || IsPreview ? default : new Thickness(1, 0, 0, 0);
    }

    /// <summary>Shows the header button that fits the state: Back in Full window, Expand in Split.</summary>
    public void SetState(ViewerState s)
    {
        bool wasFull = IsFull(_state);
        if (s != _state) SnapCancel();
        _state = s;
        CloseTileBtn.Visibility = _tile && IsFull(s) ? Visibility.Visible : Visibility.Collapsed;
        BackToFiles.Visibility = s == ViewerState.Full ? Visibility.Visible : Visibility.Collapsed;
        ExpandBtn.Visibility = s == ViewerState.Split ? Visibility.Visible : Visibility.Collapsed;
        ApplyChrome();
        SetFullSpeed(IsFull(s));
        _view?.SetFullscreen(s == ViewerState.Fullscreen);
        _pdf?.SetFullscreen(s == ViewerState.Fullscreen);
        ApplyPictureHud();
        Player?.SetProperty("user-data/filehub/full", IsFull(s));
        if (s == ViewerState.Closed) Release();
        else if (_video != null && !_videoAnimated)
        {
            // click-to-play: Full window plays. A tile going Full ⇄ fullscreen doesn't: a waiting one lost the player to another tile
            if (IsFull(s) && !(_tile && wasFull) && _videoStage == "play" && !IsCropping && !DriveState.IsAsleep(_video.FullPath)) PlayNow();
            else ApplyMute();
        }
        if (s != ViewerState.Closed) _audio?.FullChanged(IsFull(s));
        LayoutStage();
    }

    private void SetFullSpeed(bool on)
    {
        if (on == _fullSpeed) return;
        _fullSpeed = on;
        Native.FullSpeed(on);
    }

    private void BackToFiles_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke();
    private void ExpandBtn_Click(object sender, RoutedEventArgs e) => ExpandRequested?.Invoke();
    private void InfoBtn_Click(object sender, RoutedEventArgs e) => _view?.ToggleInfo();


    /// <summary>The list opened this file in the viewer: notes what's already on screen; the rest reports as it arrives.</summary>
    public void LogOpen(FileItem item)
    {
        bool mine = _current?.FullPath == item.FullPath;
        bool shown = mine && (_video != null ? _videoStage == "video" : IsAudioShown ? _audio!.Stage == "playing"
            : IsPdf(item) ? IsPdfShown && _pdf!.FirstShown : StageHost.Visibility == Visibility.Visible && _sharpMs >= 0);
        bool thumb = mine && StageHost.Visibility == Visibility.Visible && (_video != null ? _videoThumb != null : _view?.Source != null);
        FileOpenLog.Viewer(item.FullPath, thumb, shown);
    }

    public void Show(FileItem? item)
    {
        // the same file again (a selection event that changed nothing): no flicker; a new modified time reloads
        // a playing video that changed on disk is left playing
        // (a PDF form with unsaved changes, or just saved by the viewer itself, isn't reloaded either)
        if (item != null && _current != null && !item.IsVirtual && item.FullPath == _current.FullPath && (item.ModifiedUtc == _current.ModifiedUtc || _video != null || IsPdfShown && _pdf!.KeepsFile(item.ModifiedUtc) || _turned == (item.FullPath, item.ModifiedUtc.Ticks))) { _current = item; if (_video != null) _video = item; return; }
        SnapCancel();   // the file under a drag changed
        CancelCrop();
        if (_current != null && _current.FullPath != item?.FullPath) { FileOpenLog.Closed(_current.FullPath); TurnSaver.Flush(); }
        if (item != null && item.FullPath != _cropWanted) _cropWanted = null;
        _current = item;
        bool plain = _plain; _plain = false;
        int v = ++_version;
        if (item == null || item.IsVirtual)
        {
            HideVideo(); HideAudio(); HidePdf(); HidePicture();
            _reshow = null;
            Placeholder.Visibility = Visibility.Visible; Body.Visibility = Visibility.Collapsed;
            return;
        }
        Placeholder.Visibility = Visibility.Collapsed; Body.Visibility = Visibility.Visible;
        NameText.Text = item.Name;
        TypeText.Text = item.IsDirectory ? "File folder" : $"{item.TypeName} · {item.SizeText}";
        TextPreview.Visibility = Visibility.Collapsed;
        Thumb.Source = IsPreview ? App.Imaging.Stored(item.FullPath, item.IsDirectory, 256, item.ModifiedUtc.Ticks) : null;

        var props = new List<KeyValuePair<string, string>>
        {
            new("Location", item.Location),
            new("Modified", item.ModifiedText),
            new("Created", item.CreatedText),
        };
        if (!item.IsDirectory) props.Add(new("Size", $"{item.SizeText} ({item.Size:N0} bytes)"));
        if (item.AttributesText.Length > 0) props.Add(new("Attributes", item.AttributesText));
        Props.ItemsSource = props;

        bool pic = !plain && IsPicture(item), vid = !plain && !pic && IsVideo(item), aud = !plain && !pic && !vid && IsAudio(item);
        if (!vid) HideVideo();
        if (!aud) HideAudio();
        bool pdf = !plain && !pic && !vid && !aud && IsPdf(item);
        if (!pdf) HidePdf();
        if (vid) ShowVideo(item, props); else if (pic) ShowPicture(item, props); else if (aud) ShowAudio(item, props); else if (pdf) ShowPdf(item, props); else HidePicture();
        ApplyPictureHud();
        ShowLeftBar();
        CropIfWanted();

        string path = item.FullPath; bool dir = item.IsDirectory; long mod = item.ModifiedUtc.Ticks; string ext = item.Extension;
        // woken: run again from a wake's callback, never re-checking (what the index didn't know is read now)
        void Read(bool woken) => Task.Run(() =>
        {
            var img = pic || vid || aud || pdf ? null : App.Imaging.GetImage(path, dir, 256, true, mod);
            Dictionary<string, string>? extra = null;
            string? text = null;
            bool asleep = !woken && DriveState.IsAsleep(path);   // a sleeping drive: what the index knows, nothing read from the disk
            if (dir && IsPreview) extra = IndexedContents(path);
            if (!dir)
            {
                try
                {
                    var json = App.Db.GetPropsJson(path);
                    extra = json != null ? JsonSerializer.Deserialize<Dictionary<string, string>>(json) : asleep ? null : PropertyReader.Read(path);
                }
                catch { }
                if (!asleep && !IsPreview && (FileTypes.IsIn("code", ext) || FileTypes.IsIn("document", ext) && ext is "txt" or "md" or "csv" or "log"))
                {
                    try
                    {
                        if (new FileInfo(path).Length < 512 * 1024)
                        {
                            var raw = File.ReadAllText(path);
                            text = raw.Length > 4000 ? raw[..4000] + "…" : raw;
                            if (text.Contains('\0')) text = null;
                        }
                    }
                    catch { }
                }
            }
            Dispatcher.BeginInvoke(() =>
            {
                if (v != _version) return;
                if (img != null || !IsPreview) Thumb.Source = img;
                if (extra != null && extra.Count > 0)
                {
                    var merged = props.ToList();
                    foreach (var kv in extra) if (kv.Key is not ("Width" or "Height" or "FrameWidth" or "FrameHeight")) merged.Add(new(kv.Key, kv.Value));
                    Props.ItemsSource = merged;
                    if (pic || vid) _view?.SetInfo(item.Name, merged);
                    if (aud) _audio?.SetTags(merged);
                }
                if (text != null) { TextPreview.Text = text; TextPreview.Visibility = Visibility.Visible; }
            });
        });
        _readInfo = Read;
        Read(false);
    }

    private Action<bool>? _readInfo;   // the shown file's thumbnail, tags and details, read off the window's thread

    private PictureView? _view;
    private string? _shownKey, _nextKey, _prevKey;
    private System.Diagnostics.Stopwatch _showClock = new();
    private long _placeholderMs = -1, _sharpMs = -1;
    private CancellationTokenSource? _fullCts;
    // screen-fit decodes: finished ones (current and prefetched, under the budget) and ones still running
    private readonly Dictionary<string, DecodedPicture> _cache = new();
    private readonly Dictionary<string, (Task<DecodedPicture?> task, CancellationTokenSource cts)> _pending = new();
    private static readonly SemaphoreSlim Gate = new(2);   // at most 2 decodes at once, every pane together
    private const long BudgetBytes = 256L << 20;
    private static bool _maxRead;
    private VideoHost? _host;               // the window's video host, as this pane last used it
    private FileItem? _video;               // the video or animated picture shown
    private bool _videoAnimated;
    private string _videoStage = "none";    // placeholder (until mpv's first frame), video, asleep, play (waits for Play), waking, error, stopped
    private string? _videoError;
    private BitmapSource? _videoThumb;
    private long _firstFrameMs = -1, _muteSetAt;
    private bool? _firstWarm;
    private readonly DispatcherTimer _rest;   // a video loads once the selection has rested 200 ms (fast browsing starts no loads)
    private (string path, double pos, bool paused)? _resume;
    private (string path, double pos, bool paused) _loading;   // the place the load under way resumes at (path null: none)
    private bool _silenced;                 // another tile has the sound: muted by FileHub, whatever the user's choice
    private bool _mutedByUs, _videoSpeed;
    /// <summary>For --viewer-state.</summary>
    public Dictionary<string, object?> ViewerInfo()
    {
        var v = StageHost.Visibility == Visibility.Visible ? _view : null;
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        return new()
        {
            ["stage"] = _video != null ? _videoStage : IsAudioShown ? "audio" : IsPdfShown ? "pdf" : v?.Kind ?? "none", ["pdf"] = IsPdfShown ? _pdf!.Info() : null, ["mpv"] = _video != null ? MpvInfo() : null, ["audio"] = _audio is { IsShown: true } au ? au.Info() : null, ["audioEngine"] = AudioView.EngineInfo(), ["decodedSize"] = v is { DecodedSize: var (dw, dh) } ? $"{dw}x{dh}" : null,
            ["trueSize"] = v is { TrueSize: var (tw, th) } ? $"{tw}x{th}" : null, ["zoom"] = v == null ? null : Math.Round(v.ZoomPercent, 1),
            ["rotation"] = v?.Rotation, ["frames"] = v?.Frames, ["error"] = v?.Error, ["infoShown"] = v?.InfoShown,
            ["prefetchCount"] = _cache.Count, ["prefetchMB"] = Math.Round(_cache.Values.Sum(d => d.Bytes) / 1048576.0, 1), ["pendingDecodes"] = _pending.Count,
            ["nameTip"] = NameTipInfo(), ["placeholderMs"] = _placeholderMs, ["sharpMs"] = _sharpMs, ["edge"] = EdgeInfo(), ["crop"] = _crop?.Info(), ["cropJobs"] = UI.Tools.CropProgressWindow.Info(), ["privateMB"] = me.PrivateMemorySize64 >> 20,
        };
    }
}
