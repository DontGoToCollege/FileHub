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

    public event Action? BackRequested, ExpandRequested;
    /// <summary>Show in folder (the path): the pane leaves the viewer and selects it in its folder.</summary>
    public event Action<string>? ShowInFolderRequested;
    /// <summary>The next (+1) or previous (-1) file in the list's on-screen order, for prefetching.</summary>
    public Func<int, FileItem?>? Neighbor;

    public MediaPane()
    {
        InitializeComponent();
        // a click anywhere on it gives it the keys (handled clicks too: buttons handle theirs)
        AddHandler(MouseDownEvent, new MouseButtonEventHandler((_, _) => { if (!IsKeyboardFocusWithin) Focus(); }), true);
        // a tab or window going away drops every bitmap; coming back shows the item again
        // a video stops (a parked host keeps playing, with sound) and comes back where it was, paused or not
        Unloaded += (_, _) => { var item = _current; var resume = VideoResume(); Release(); _reshow = item; _resume = resume; SetFullSpeed(false); DetachHost(); };
        _rest = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _rest.Tick += (_, _) => LoadVideo();
        Loaded += (_, _) => { SetFullSpeed(IsFull(_state)); if (_reshow is { } i) { _reshow = null; Show(i); } };
    }

    private FileItem? _reshow;
    private static bool IsFull(ViewerState s) => s is ViewerState.Full or ViewerState.Fullscreen;

    /// <summary>Fullscreen and frameless Full window: no header row (Back to files, info) and no left border line, so the
    /// picture or video runs edge to edge. Esc and I still work. Called again when T flips frameless.</summary>
    public void ApplyChrome()
    {
        bool bare = _state == ViewerState.Fullscreen || (_state == ViewerState.Full && AppSettings.Current.Viewer.Frameless);
        HeaderBar.Visibility = bare ? Visibility.Collapsed : Visibility.Visible;
        Frame.BorderThickness = IsFull(_state) ? default : new Thickness(1, 0, 0, 0);
    }

    /// <summary>Shows the header button that fits the state: Back in Full window, Expand in Split.</summary>
    public void SetState(ViewerState s)
    {
        _state = s;
        BackToFiles.Visibility = s == ViewerState.Full ? Visibility.Visible : Visibility.Collapsed;
        ExpandBtn.Visibility = s == ViewerState.Split ? Visibility.Visible : Visibility.Collapsed;
        ApplyChrome();
        SetFullSpeed(IsFull(s));
        _view?.SetFullscreen(s == ViewerState.Fullscreen);
        ApplyPictureHud();
        Player?.SetProperty("user-data/filehub/full", IsFull(s));
        if (s == ViewerState.Closed) Release();
        else if (_video != null && !_videoAnimated)
        {
            if (IsFull(s) && _videoStage == "play" && !DriveState.IsAsleep(_video.FullPath)) PlayNow();   // click-to-play: Full window plays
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


    public void Show(FileItem? item)
    {
        // the same file again (a selection event that changed nothing): no flicker; a new modified time reloads
        // a playing video that changed on disk is left playing
        if (item != null && _current != null && !item.IsVirtual && item.FullPath == _current.FullPath && (item.ModifiedUtc == _current.ModifiedUtc || _video != null)) { _current = item; if (_video != null) _video = item; return; }
        _current = item;
        int v = ++_version;
        if (item == null || item.IsVirtual)
        {
            HideVideo(); HideAudio(); HidePicture();
            Placeholder.Visibility = Visibility.Visible; Body.Visibility = Visibility.Collapsed;
            return;
        }
        Placeholder.Visibility = Visibility.Collapsed; Body.Visibility = Visibility.Visible;
        NameText.Text = item.Name;
        TypeText.Text = item.IsDirectory ? "File folder" : $"{item.TypeName} · {item.SizeText}";
        TextPreview.Visibility = Visibility.Collapsed;
        Thumb.Source = null;

        var props = new List<KeyValuePair<string, string>>
        {
            new("Location", item.Location),
            new("Modified", item.ModifiedText),
            new("Created", item.CreatedText),
        };
        if (!item.IsDirectory) props.Add(new("Size", $"{item.SizeText} ({item.Size:N0} bytes)"));
        if (item.AttributesText.Length > 0) props.Add(new("Attributes", item.AttributesText));
        Props.ItemsSource = props;

        bool pic = IsPicture(item), vid = !pic && IsVideo(item), aud = !pic && !vid && IsAudio(item);
        if (!vid) HideVideo();
        if (!aud) HideAudio();
        if (vid) ShowVideo(item, props); else if (pic) ShowPicture(item, props); else if (aud) ShowAudio(item, props); else HidePicture();
        ApplyPictureHud();

        string path = item.FullPath; bool dir = item.IsDirectory; long mod = item.ModifiedUtc.Ticks; string ext = item.Extension;
        Task.Run(() =>
        {
            var img = pic || vid || aud ? null : App.Imaging.GetImage(path, dir, 256, true, mod);
            Dictionary<string, string>? extra = null;
            string? text = null;
            bool asleep = DriveState.IsAsleep(path);   // a sleeping drive: what the index knows, nothing read from the disk
            if (!dir)
            {
                try
                {
                    var json = App.Db.GetPropsJson(path);
                    extra = json != null ? JsonSerializer.Deserialize<Dictionary<string, string>>(json) : asleep ? null : PropertyReader.Read(path);
                }
                catch { }
                if (!asleep && (FileTypes.IsIn("code", ext) || FileTypes.IsIn("document", ext) && ext is "txt" or "md" or "csv" or "log"))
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
                Thumb.Source = img;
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
    }

    // ------------------------------------------------------------------ the picture viewer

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

    public static bool IsPicture(FileItem i) => !i.IsDirectory && !i.IsVirtual && !i.IsDevice && !i.InArchive && PictureDecoder.Handles(i.Extension);
    public static bool IsMedia(FileItem i) => IsPicture(i) || IsVideo(i) || IsAudio(i);
    private static string KeyOf(FileItem i) => i.FullPath + "|" + i.ModifiedUtc.Ticks;

    private PictureView EnsureView()
    {
        if (!_maxRead)
        {
            _maxRead = true;
            var m = RenderCapability.MaxHardwareTextureSize;   // UI thread only
            if (m.Width >= 1024 && m.Height >= 1024) PictureDecoder.MaxTexture = (int)Math.Min(m.Width, m.Height);
        }
        if (_view != null) return _view;
        _view = new PictureView();
        _view.SetFullscreen(_state == ViewerState.Fullscreen);
        ApplyPictureHud();
        _view.NeedFull += LoadFull; _view.CanStep = CanStep;
        _view.ToolRequested += c => VideoMessage?.Invoke(new[] { c });   // the toolbar's window buttons go where the video's do
        _view.CopyRequested += CopyImage;
        _view.OpenWithRequested += OpenWith;
        _view.ShowInFolderRequested += () => { if (_current != null) ShowInFolderRequested?.Invoke(_current.FullPath); };
        _view.ViewRequested += ViewNow;
        _view.ActionRequested += OnStageAction;
        StageHost.Children.Add(_view);
        return _view;
    }

    private void LayoutStage()
    {
        bool pic = StageHost.Visibility == Visibility.Visible;
        StageRow.Height = pic ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        InfoRow.Height = pic ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        PropsScroll.MaxHeight = pic ? 220 : double.PositiveInfinity;
        // in Full window and fullscreen the info overlay replaces the details below
        PropsScroll.Visibility = pic && IsFull(_state) ? Visibility.Collapsed : Visibility.Visible;
        ThumbBox.Visibility = pic ? Visibility.Collapsed : Visibility.Visible;
        InfoBtn.Visibility = pic && !IsAudioShown && _state != ViewerState.Fullscreen ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowPicture(FileItem item, IReadOnlyList<KeyValuePair<string, string>> props)
    {
        _shownSince = true;
        _showClock = System.Diagnostics.Stopwatch.StartNew();
        _fullCts?.Cancel();
        var view = EnsureView();
        if (StageHost.Visibility != Visibility.Visible) { StageHost.Visibility = Visibility.Visible; LayoutStage(); }
        string key = KeyOf(item), path = item.FullPath;
        _shownKey = key; _placeholderMs = _sharpMs = -1;
        // latest wins: what was decoding for anything else stops
        foreach (var (k, p) in _pending.ToList()) if (k != key) { p.cts.Cancel(); _pending.Remove(k); }
        view.SetInfo(item.Name, props);
        if (_cache.TryGetValue(key, out var hit))   // prefetched
        {
            view.ShowPlaceholder(null, null, asleep: false);
            _placeholderMs = _showClock.ElapsedMilliseconds;
            view.ShowSharp(hit);
            _sharpMs = _showClock.ElapsedMilliseconds;
            Animate(item, hit);
            Prefetch();
            return;
        }
        bool raw = PictureDecoder.IsRaw(item.Extension), asleep = !raw && DriveState.IsAsleep(path);
        // shortcut: camera RAW shows its stored thumbnail until RAW previews come (phase 5)
        view.ShowPlaceholder(App.Imaging.Stored(path, false, 256, item.ModifiedUtc.Ticks), raw ? "Preview (camera RAW)" : null, asleep);
        _placeholderMs = _showClock.ElapsedMilliseconds;
        if (raw || asleep)   // asleep: selecting isn't a real action, so nothing is read; View wakes it
        {
            if (_placeholderMs > 16) Log.Info($"Slow viewer: {item.Name} placeholder {_placeholderMs} ms");
            return;
        }
        Decode(key, path);
    }

    private void HidePicture()
    {
        if (StageHost.Visibility != Visibility.Visible) return;
        _fullCts?.Cancel();
        // the prefetch cache stays: stepping clears the selection for a moment, and Release drops it when the viewer closes
        _view?.Clear();
        _shownKey = null;
        StageHost.Visibility = Visibility.Collapsed;
        LayoutStage();
    }

    /// <summary>Viewer closed or gone: every bitmap dropped, pending work cancelled, memory handed back soon.</summary>
    private bool _shownSince;   // a picture was shown since the last Release: its memory goes back to Windows soon after
    private void Release()
    {
        bool had = _shownSince; _shownSince = false;
        HideVideo(); _resume = null; _userMuted = null;
        HideAudio(); HidePicture();
        foreach (var p in _pending.Values) p.cts.Cancel();
        _pending.Clear(); _cache.Clear();
        _view?.Clear();
        _current = null; _reshow = null;
        if (had) Native.ReleaseMemorySoon("viewer closed");
    }

    /// <summary>The decode size: the window's long side (the stage can't outgrow it, and Full window opens from a
    /// narrow pane) in device pixels.</summary>
    private int TargetSide()
    {
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double side = Math.Max(StageHost.ActualWidth, StageHost.ActualHeight);
        if (Window.GetWindow(this) is { } w) side = Math.Max(side, Math.Max(w.ActualWidth, w.ActualHeight));
        return (int)Math.Ceiling((side > 0 ? side : 1920) * dpi);
    }

    /// <summary>A screen-fit decode in the background (or the one already running for it); when done it joins the cache
    /// and, if it's still the shown file, replaces the placeholder.</summary>
    private void Decode(string key, string path)
    {
        if (_pending.ContainsKey(key) || _cache.ContainsKey(key)) return;
        var cts = new CancellationTokenSource(); var ct = cts.Token; int side = TargetSide();
        var task = Task.Run(async () =>
        {
            try
            {
                await Gate.WaitAsync(ct);
                try { return PictureDecoder.Decode(path, side, ct); } finally { Gate.Release(); }
            }
            catch (OperationCanceledException) { return null; }
            catch (Exception e) { return new DecodedPicture(null, 0, 0, 0, e.Message, false); }
        });
        _pending[key] = (task, cts);
        task.ContinueWith(t => Dispatcher.BeginInvoke(() => Done(key, path, t.Result, task, ct)), TaskScheduler.Default);
    }

    private void Done(string key, string path, DecodedPicture? d, Task task, CancellationToken ct)
    {
        if (_pending.TryGetValue(key, out var p) && p.task == task) _pending.Remove(key);
        if (d == null || ct.IsCancellationRequested) return;   // cancelled: not shown, not logged
        if (d.Image != null) _cache[key] = d;
        if (key == _shownKey && _view is { Kind: "placeholder" or "none" or "asleep" })
        {
            _view.ShowSharp(d);
            _sharpMs = _showClock.ElapsedMilliseconds;
            if (_placeholderMs > 16 || _sharpMs > (d.ViaFfmpeg ? 400 : 100))
                Log.Info($"Slow viewer: {Path.GetFileName(path)} placeholder {_placeholderMs} ms, sharp {_sharpMs} ms");
            if (d.Image == null) Log.Info($"Viewer can't open {path}: {d.Error}");
            if (_current is { } cur && KeyOf(cur) == key) Animate(cur, d);
            Prefetch();
        }
        Trim();
    }

    /// <summary>The next and previous pictures in on-screen order, screen-fit only; never on a sleeping drive.</summary>
    private void Prefetch()
    {
        _nextKey = _prevKey = null;
        if (_state == ViewerState.Closed || Neighbor == null) return;
        foreach (int dir in new[] { 1, -1 })
        {
            if (Neighbor(dir) is not { } f || !IsPicture(f) || PictureDecoder.IsRaw(f.Extension) || DriveState.IsAsleep(f.FullPath)) continue;
            string key = KeyOf(f);
            if (dir > 0) _nextKey = key; else _prevKey = key;
            Decode(key, f.FullPath);
        }
        Trim();
    }

    /// <summary>Keeps the shown picture and its neighbours under the budget, counted over every bitmap the viewer holds.</summary>
    private void Trim()
    {
        foreach (var k in _cache.Keys.ToList()) if (k != _shownKey && k != _nextKey && k != _prevKey) _cache.Remove(k);
        long Held() => _cache.Values.Sum(d => d.Bytes) + (_view?.Kind == "full" && _view.Source is { } b ? (long)b.PixelWidth * b.PixelHeight * 4 : 0);
        foreach (var k in new[] { _prevKey, _nextKey })
            if (Held() > BudgetBytes && k != null) _cache.Remove(k);
    }

    /// <summary>Zoomed past the screen-fit decode: the full resolution (still capped at the GPU's texture size).</summary>
    private void LoadFull()
    {
        if (_current is not { } item || _shownKey is not { } key) return;
        _fullCts?.Cancel();
        var cts = _fullCts = new CancellationTokenSource(); var ct = cts.Token;
        string path = item.FullPath;
        Task.Run(async () =>
        {
            try
            {
                await Gate.WaitAsync(ct);
                try { return PictureDecoder.Decode(path, PictureDecoder.MaxTexture, ct); } finally { Gate.Release(); }
            }
            catch (OperationCanceledException) { return null; }
        }).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            if (ct.IsCancellationRequested || key != _shownKey || t.Result?.Image is not { } full || _view?.Kind != "sharp") return;
            _view.SwapFull(full);
            _cache.Remove(key);   // the full one replaces it
            Trim();
        }), TaskScheduler.Default);
    }

    /// <summary>The sleeping drive's View button, Enter or a double-click: a real action, so the drive wakes, then the picture loads.</summary>
    public void ViewNow()
    {
        if (_video != null) { PlayNow(); return; }
        if (_audio is { IsShown: true } a) { a.Play(); return; }
        if (_current is not { } item || _view?.Kind != "asleep" || _shownKey is not { } key) return;
        _view.Waking();
        string path = item.FullPath;
        DriveState.WhenAwake(new[] { path }, Dispatcher, () => { if (key == _shownKey) Decode(key, path); });   // once, never re-checking
    }

    private IntPtr Hwnd => Window.GetWindow(this) is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero;

    private void OpenWith()
    {
        if (_current is not { } item) return;
        string path = item.FullPath; var hwnd = Hwnd;
        DriveState.WhenAwake(new[] { path }, Dispatcher, () => ShellUtil.OpenWith(path, hwnd));
    }

    /// <summary>Copy image: a full-resolution decode made off the UI thread, then put on the clipboard.</summary>
    private void CopyImage()
    {
        if (_current is not { } item || !IsPicture(item)) return;
        string path = item.FullPath;
        DriveState.WhenAwake(new[] { path }, Dispatcher, () => Task.Run(() => PictureDecoder.Decode(path, PictureDecoder.MaxTexture, CancellationToken.None))
            .ContinueWith(t => Dispatcher.BeginInvoke(() =>
            {
                if (t.Result.Image is not { } b) { Log.Info($"Copy image: can't decode {path}: {t.Result.Error}"); return; }
                try { Clipboard.SetImage(b); Log.Info($"Copy image: {Path.GetFileName(path)} {b.PixelWidth}×{b.PixelHeight}"); }
                catch (Exception e) { Log.Warn("Copy image: " + e.Message); }
            }), TaskScheduler.Default));
    }

    /// <summary>A picture command (keys, test hooks); false when no picture is shown, so the key keeps its usual meaning.</summary>
    public bool PictureCommand(string cmd, double arg = 0)
    {
        if (_view == null || StageHost.Visibility != Visibility.Visible || !_view.HasPicture) return false;
        switch (cmd)
        {
            case "fit": _view.Fit(); break;
            case "actual": _view.Actual(); break;
            case "rotate": _view.Rotate(1); break;
            case "rotateleft": _view.Rotate(-1); break;
            case "zoomin": _view.ZoomBy(1.2); break;   // one wheel notch
            case "zoomout": _view.ZoomBy(1 / 1.2); break;
            case "fliph": _view.Flip(true); break;
            case "flipv": _view.Flip(false); break;
            case "zoom": _view.ZoomBy(arg > 0 ? arg : 1); break;
            case "info": _view.ToggleInfo(); break;
            case "copy": CopyImage(); break;
            case "view": ViewNow(); break;
            default: return false;
        }
        return true;
    }

    // ------------------------------------------------------------------ the video player (and animated pictures)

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
    private bool? _userMuted;               // the user's own mute choice in this pane, once they made one
    private bool _mutedByUs, _videoSpeed;

    /// <summary>uosc's FileHub buttons: <c>script-message filehub &lt;cmd&gt; …</c> (the arguments after "filehub"), and the
    /// video menu's window commands (back, full, fullscreen, next, prev, showinfolder, openwith, properties).</summary>
    public event Action<string[]>? VideoMessage;
    /// <summary>A video is shown (not an animated picture, whose keys stay the picture's): video keys can go to it.</summary>
    public bool IsVideoShown => _video != null && !_videoAnimated;
    /// <summary>The window's player while this pane holds it: any mpv command or property (Command, SetProperty).</summary>
    public MpvPlayer? Player => _host?.User == this ? _host.Player : null;

    public static bool IsVideo(FileItem i) => !i.IsDirectory && !i.IsVirtual && !i.IsDevice && !i.InArchive && FileTypes.IsIn("video", i.Extension);

    private void ShowVideo(FileItem item, IReadOnlyList<KeyValuePair<string, string>> props)
    {
        HideVideo();
        _shownSince = true;
        _fullCts?.Cancel(); _shownKey = null;   // a picture decode still running is dropped when it lands
        var view = EnsureView();
        if (StageHost.Visibility != Visibility.Visible) { StageHost.Visibility = Visibility.Visible; LayoutStage(); }
        view.SetInfo(item.Name, props);
        _video = item; _videoAnimated = false; _firstFrameMs = -1; _firstWarm = null;
        _videoThumb = App.Imaging.Stored(item.FullPath, false, 256, item.ModifiedUtc.Ticks);
        bool resume = _resume?.path == item.FullPath;
        if (!Library.Mpv.Installed) { ShowVideoError("error", "the video player, mpv, isn't installed", "Install"); return; }
        bool asleep = DriveState.IsAsleep(item.FullPath);
        bool click = !resume && !IsFull(_state) && AppSettings.Current.Viewer.Autoplay == VideoAutoplay.ClickToPlay;
        // Full window: no stretched 256 px thumbnail while mpv loads (owner, 2026-12-21), just the dark stage until the first frame
        view.ShowPlaceholder(IsFull(_state) && !asleep ? null : _videoThumb, null, asleep || click, "Play");
        _videoStage = asleep ? "asleep" : click ? "play" : "placeholder";
        if (asleep || click) return;   // selecting isn't a real action on a sleeping drive: Play wakes it
        ClaimHost()?.Player.Start();   // the window's mpv starts (and warms up) while the selection rests
        if (resume) LoadVideo(); else _rest.Start();
    }

    /// <summary>An animated GIF/WebP/APNG: its first frame stays as the placeholder while mpv loads it, looped and muted.</summary>
    private void Animate(FileItem item, DecodedPicture d)
    {
        if (d.Frames <= 1 || d.Image == null || _video != null || !Library.Mpv.Installed) return;
        _video = item; _videoAnimated = true; _videoStage = "placeholder"; _firstFrameMs = -1; _firstWarm = null;
        ClaimHost()?.Player.Start();
        _rest.Start();
    }

    private void LoadVideo()
    {
        _rest.Stop();
        if (_video is not { } item || ClaimHost() is not { } h) return;
        var r = _resume is { } x && x.path == item.FullPath ? x : default; _resume = null;
        _videoStage = "placeholder"; _videoError = null; _firstFrameMs = -1; _firstWarm = null;
        if (!_videoAnimated && _view != null) { _view.Visibility = Visibility.Visible; _view.ShowPlaceholder(IsFull(_state) ? null : _videoThumb, null, false); }
        h.Visibility = Visibility.Hidden;   // until mpv's first frame
        _mutedByUs = WantMute(); _muteSetAt = Environment.TickCount64;
        h.Player.Showing = true;
        h.Player.Load(item.FullPath, r.pos, r.paused, _mutedByUs, loop: _videoAnimated || AppSettings.Current.Viewer.Loop, volume: _videoAnimated ? null : AppSettings.Current.Viewer.DefaultVolume);
        h.Player.SetProperty("user-data/filehub/full", IsFull(_state));   // uosc shows Back to files by it
        if (!_videoAnimated) ApplyVideoHud(h.Player);
    }

    /// <summary>Play (a sleeping drive's or click-to-play's button, Enter, Retry): a real action, so the drive wakes, then the video loads, once.</summary>
    private void PlayNow()
    {
        if (_video is not { } item || _videoStage is not ("asleep" or "play" or "stopped")) return;
        if (_videoStage == "asleep") _view?.Waking();
        _videoStage = "waking";
        DriveState.WhenAwake(new[] { item.FullPath }, Dispatcher, () => { if (_video == item) LoadVideo(); });
    }

    /// <summary>The shown video goes (another file, nothing, the viewer closing): mpv stops, the picture view is back.</summary>
    private void HideVideo()
    {
        _rest.Stop();
        if (_video == null) return;
        _video = null; _videoAnimated = false; _videoStage = "none"; _videoError = null; _videoThumb = null;
        if (_host?.User == this) { _host.Player.Showing = false; _host.Player.Stop(); _host.Visibility = Visibility.Hidden; }
        if (_view != null) _view.Visibility = Visibility.Visible;
        SetVideoSpeed(false);
    }

    private void ShowVideoError(string stage, string reason, string? action, string? text = null)
    {
        _rest.Stop();
        _videoStage = stage; _videoError = reason;
        if (_host?.User == this) { _host.Player.Showing = false; _host.Visibility = Visibility.Hidden; }
        SetVideoSpeed(false);
        if (_view != null) { _view.Visibility = Visibility.Visible; _view.ShowError(reason, action, text); }
    }

    private void OnStageAction()
    {
        if (_videoStage == "error" && !Library.Mpv.Installed) App.ShowHub(null, "dependencies");
        else if (_videoStage == "stopped") PlayNow();
    }

    /// <summary>The window's video host (and its one mpv), moved into this pane; the pane that had it keeps its thumbnail and a Play button.</summary>
    private VideoHost? ClaimHost()
    {
        if (Window.GetWindow(this) is not UI.Explorer.ExplorerWindow w) return null;
        // a tab torn off into a window with no player brings the one it was using along
        if (w.Video == null && _host is { Closing: false } mine && mine.User == this && mine.OwnerWindow is UI.Explorer.ExplorerWindow from && from != w && from.Video == mine)
        { from.Video = null; mine.OwnerWindow = w; w.Video = mine; }
        var h = w.Video ??= new VideoHost(w);
        if (h.Closing) return null;
        if (h.User != this) { h.User?.LostVideo(h); h.User = this; }
        _host = h;
        if (h.Parent != StageHost)
        {
            (h.Parent as Panel)?.Children.Remove(h);
            h.Visibility = Visibility.Hidden;
            StageHost.Children.Add(h);   // the first time, WPF makes its window here (mpv needs it for --wid)
        }
        return h;
    }

    /// <summary>The tab is leaving the window (switch, close, tear-off): the host is parked by WPF, its window and mpv's kept.</summary>
    private void DetachHost() { if (_host != null && _host.Parent == StageHost) StageHost.Children.Remove(_host); }

    /// <summary>The window's other pane started a video: this one shows its thumbnail and Play, and plays on from the same place.</summary>
    internal void LostVideo(VideoHost h)
    {
        if (_video is not { } item || _videoStage is "error" or "stopped" or "asleep") return;   // those stay as they are
        _rest.Stop();
        if (_videoStage == "video") _resume = (item.FullPath, h.Player.Number("time-pos") ?? 0, h.Player.Flag("pause") ?? false);
        SetVideoSpeed(false);
        if (_view != null) _view.Visibility = Visibility.Visible;
        if (_videoAnimated) { _video = null; _videoAnimated = false; _videoStage = "none"; return; }   // its first frame stays
        _videoStage = "play";
        _view?.ShowPlaceholder(_videoThumb, null, true, "Play");
    }

    private (string path, double pos, bool paused)? VideoResume() =>
        _video is { } v && !_videoAnimated && _videoStage == "video" && Player is { } p ? (v.FullPath, p.Number("time-pos") ?? 0, p.Flag("pause") ?? false) : _resume;

    private static void ApplyVideoHud(MpvPlayer p) => p.Command("script-message-to", "uosc", "set-min-visibility", AppSettings.Current.Viewer.VideoHud ? "1" : "0", "timeline,controls,volume");

    /// <summary>The picture HUD; its toolbar only in Full window and fullscreen, and never over a video's placeholder.</summary>
    private void ApplyPictureHud() => _view?.SetHud(AppSettings.Current.Viewer.PictureHud, IsFull(_state) && !IsVideoShown);

    /// <summary>H: the shown video's or picture's HUD on/off, each remembered on its own. False when neither is shown.</summary>
    public bool ToggleHud()
    {
        var v = AppSettings.Current.Viewer;
        if (IsVideoShown) { v.VideoHud = !v.VideoHud; if (Player is { } p) ApplyVideoHud(p); }
        else if (_view != null && StageHost.Visibility == Visibility.Visible && _view.HasPicture) { v.PictureHud = !v.PictureHud; ApplyPictureHud(); }
        else return false;
        AppSettings.Current.Save();
        return true;
    }

    /// <summary>A volume change unmutes (keys, wheel; uosc's slider does the same in Volume.lua), as the user's own choice.</summary>
    private void Unmute(MpvPlayer p)
    {
        if ((p.Flag("mute") ?? _mutedByUs) == false) return;
        _userMuted = _mutedByUs = false; _muteSetAt = Environment.TickCount64;
        p.SetProperty("mute", false);
    }

    /// <summary>The player's "Make this volume the default" button: every video starts at this volume from now on.</summary>
    public void SaveDefaultVolume()
    {
        if (Player is not { } p || p.Number("volume") is not double v) return;
        AppSettings.Current.Viewer.DefaultVolume = Math.Round(v);
        AppSettings.Current.Save();
        p.Command("show-text", $"Default volume: {Math.Round(v)}%", 1500);
    }

    private bool WantMute() => _videoAnimated || (_userMuted ?? AppSettings.Current.Viewer.Autoplay != VideoAutoplay.WithSound);

    /// <summary>Muted (Split and Full window alike, owner's call 2026-12-20) unless the setting says with sound or the user chose themselves (a mute FileHub didn't ask for, from uosc or a key).</summary>
    private void ApplyMute()
    {
        if (Player is not { } p || _videoStage is not ("video" or "placeholder")) return;
        if (_videoStage == "video" && Environment.TickCount64 - _muteSetAt > 500 && p.Flag("mute") is { } now && now != _mutedByUs) _userMuted = now;
        bool want = WantMute();
        if (want == _mutedByUs) return;
        _mutedByUs = want; _muteSetAt = Environment.TickCount64;
        p.SetProperty("mute", want);
    }

    private void SetVideoSpeed(bool on)
    {
        if (on == _videoSpeed) return;
        _videoSpeed = on;
        Native.FullSpeed(on);
    }

    internal void OnFirstFrame(VideoHost h, string path, long ms, bool warm)
    {
        if (h != _host || h.User != this || _video?.FullPath != path || _videoStage != "placeholder") return;
        _videoStage = "video"; _firstFrameMs = ms; _firstWarm = warm;
        h.Visibility = Visibility.Visible;
        if (_view != null) _view.Visibility = Visibility.Collapsed;
        SetVideoSpeed(true);
        string name = Path.GetFileName(path);
        Log.Info($"Viewer video: {name} first frame {ms} ms ({(warm ? "warm" : "cold")}, file open at {h.Player.LoadedMs} ms)");
        // budget 250 ms: a warm load is ~60 ms of mpv plus ~100 ms opening the audio device for each file (measured 2026-12-20)
        if (warm && ms > 250) Log.Info($"Slow viewer: {name} first frame {ms} ms");
    }

    internal void OnLoadFailed(VideoHost h, string path, string why)
    {
        if (h != _host || h.User != this || _video?.FullPath != path) return;
        Log.Info($"Viewer can't play {path}: {why}");
        if (_videoAnimated) HideVideo();   // the first frame stays
        else ShowVideoError("error", why, null);
    }

    internal void OnStopped(VideoHost h, string why)
    {
        if (h != _host || h.User != this || _video is not { } item || _videoStage is not ("placeholder" or "video")) return;
        _resume = (item.FullPath, h.Player.Number("time-pos") ?? 0, h.Player.Flag("pause") ?? false);
        if (_videoAnimated) HideVideo();
        else ShowVideoError("stopped", why, "Retry", "Playback stopped");
    }

    internal void OnClientMessage(VideoHost h, string[] args)
    {
        if (h.User == this && args.Length > 0 && args[0] == "filehub") VideoMessage?.Invoke(args[1..]);
    }

    internal void OnVideoCenterClick() { if (_videoStage == "video" && !_videoAnimated) Player?.Command("cycle", "pause"); }
    internal void OnLoopChanged(bool on) { if (_videoAnimated || AppSettings.Current.Viewer.Loop == on) return; AppSettings.Current.Viewer.Loop = on; AppSettings.Current.Save(); }
    internal void OnVideoClick() { if (!IsKeyboardFocusWithin) Focus(); }
    internal void OnVideoDoubleClick() { if (_state == ViewerState.Full) BackRequested?.Invoke(); else if (_state == ViewerState.Split) ExpandRequested?.Invoke(); }
    internal void OnVideoWheel(int delta)
    {
        if (AppSettings.Current.Viewer.WheelSeeks) Player?.Command("seek", delta > 0 ? 5 : -5, "relative+exact");
        else if (Player is { } p) { Unmute(p); p.Command("add", "volume", delta > 0 ? 5 : -5); }
    }

    internal void OnVideoRightClick()
    {
        var menu = VideoMenu();
        menu.PlacementTarget = this; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;   // a popup window of its own, so it shows over the video
    }

    /// <summary>The video's right-click menu (built from mpv's current tracks, speed and mute).</summary>
    internal ContextMenu VideoMenu()
    {
        var menu = new ContextMenu();
        var p = Player;
        MenuItem Item(ItemsControl to, string header, Action a, bool check = false, string? keys = null)
        {
            var mi = new MenuItem { Header = header, IsChecked = check, InputGestureText = keys ?? "" };
            mi.Click += (_, _) => a();
            to.Items.Add(mi);
            return mi;
        }
        string Key(string id) => Shortcuts.Get(id);
        void Send(string cmd) => VideoMessage?.Invoke(new[] { cmd });
        bool paused = p?.Flag("pause") ?? true;
        Item(menu, paused ? "Play" : "Pause", () => VideoCommand("toggle"), keys: Key("viewerplay"));
        Item(menu, "Mute", () => VideoCommand("mute"), p?.Flag("mute") ?? false, Key("viewermute"));
        var tracks = Tracks();
        var subs = new MenuItem { Header = "Subtitles", IsEnabled = tracks.Any(t => t.type == "sub") };
        Item(subs, "Off", () => VideoCommand("sid", 0), !tracks.Any(t => t.type == "sub" && t.selected));
        foreach (var t in tracks.Where(t => t.type == "sub")) Item(subs, t.label, () => VideoCommand("sid", t.id), t.selected);
        menu.Items.Add(subs);
        var audio = new MenuItem { Header = "Audio track", IsEnabled = tracks.Count(t => t.type == "audio") > 1 };
        foreach (var t in tracks.Where(t => t.type == "audio")) Item(audio, t.label, () => VideoCommand("aid", t.id), t.selected);
        menu.Items.Add(audio);
        var speed = new MenuItem { Header = "Speed" };
        double now = p?.Number("speed") ?? 1;
        foreach (var s in new[] { 0.5, 1, 1.25, 1.5, 2 }) Item(speed, s == 1 ? "Normal" : $"{s}×", () => VideoCommand("speed", s), Math.Abs(now - s) < 0.01);
        menu.Items.Add(speed);
        menu.Items.Add(new Separator());
        if (_state == ViewerState.Split) Item(menu, "Full window", () => Send("full"), keys: Key("viewerfull"));
        else Item(menu, "Back to files", () => Send("back"));
        Item(menu, _state == ViewerState.Fullscreen ? "Leave fullscreen" : "Fullscreen", () => Send("fullscreen"), keys: Key("viewerfullscreen"));
        Item(menu, "Screenshot", () => VideoCommand("screenshot"), keys: Key("viewershot"));
        menu.Items.Add(new Separator());
        Item(menu, "Show in folder", () => Send("showinfolder"));
        Item(menu, "Open with…", () => Send("openwith"));
        Item(menu, "Properties", () => Send("properties"), keys: Shortcuts.Get("properties"));
        return menu;
    }

    /// <summary>mpv's audio and subtitle tracks, labelled for a menu.</summary>
    private List<(long id, string type, string label, bool selected)> Tracks()
    {
        var list = new List<(long, string, string, bool)>();
        if (Player?.Prop("track-list") is not { ValueKind: JsonValueKind.Array } tl) return list;
        foreach (var t in tl.EnumerateArray())
        {
            string? S(string k) => t.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            if (S("type") is not ("audio" or "sub") || !t.TryGetProperty("id", out var idv) || !idv.TryGetInt64(out long id)) continue;
            var parts = new[] { S("title"), S("lang"), S("codec") }.Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
            if (t.TryGetProperty("external", out var ext) && ext.ValueKind == JsonValueKind.True) parts.Add("external");
            list.Add((id, S("type")!, parts.Count > 0 ? string.Join(" · ", parts) : $"Track {id}", t.TryGetProperty("selected", out var sel) && sel.ValueKind == JsonValueKind.True));
        }
        return list;
    }

    /// <summary>A video command (keys, test hooks); false when no video is shown, so the key keeps its usual meaning.</summary>
    public bool VideoCommand(string cmd, double arg = 0)
    {
        if (_audio is { IsShown: true } a) return a.Command(cmd, arg);   // the audio player takes the same keys
        if (_video == null) return false;
        if (cmd is "retry" or "view" || cmd is "toggle" or "play" && _videoStage is "play" or "asleep" or "stopped") { PlayNow(); return true; }
        if (Player is not { } p) return false;
        switch (cmd)
        {
            case "play": p.SetProperty("pause", false); break;
            case "pause": p.SetProperty("pause", true); break;
            case "toggle": p.Command("cycle", "pause"); break;
            case "volumeby": Unmute(p); p.Command("add", "volume", arg); break;
            case "frame": p.Command("frame-step"); break;
            case "frameback": p.Command("frame-back-step"); break;
            case "speed": p.SetProperty("speed", arg); break;
            case "speedby": p.Command("multiply", "speed", arg); break;
            case "sid": p.SetProperty("sid", arg > 0 ? arg : "no"); break;
            case "aid": p.SetProperty("aid", arg); break;
            case "subs":   // on/off: off if one is showing, else the first track
                var tracks = Tracks().Where(t => t.type == "sub").ToList();
                if (tracks.Count == 0) return false;
                p.SetProperty("sid", tracks.Any(t => t.selected) ? "no" : tracks[0].id);
                break;
            case "nextsub": p.Command("cycle", "sub"); break;
            case "nextaudio": p.Command("cycle", "audio"); break;
            case "screenshot": p.Command("screenshot"); Log.Info($"Viewer screenshot of {Path.GetFileName(_video.FullPath)} to {Mpv.ScreenshotDir}"); break;
            case "seek": p.Command("seek", arg, "absolute+exact"); break;
            case "seekby": p.Command("seek", arg, "relative+exact"); break;   // keyframe seeks jumped many seconds on sparse-keyframe files
            case "mute": _userMuted = _mutedByUs = !(p.Flag("mute") ?? _mutedByUs); _muteSetAt = Environment.TickCount64; p.SetProperty("mute", _mutedByUs); break;
            case "volume": Unmute(p); p.SetProperty("volume", arg); break;
            case "freeze": p.Freeze(true); break;
            case "thaw": p.Freeze(false); break;
            default: return false;
        }
        return true;
    }

    private Dictionary<string, object?> MpvInfo()
    {
        var p = _host?.Player; bool mine = _host?.User == this;
        object? P(string n) => mine ? p?.Prop(n) : null;
        var tracks = mine && p?.Prop("track-list") is { ValueKind: JsonValueKind.Array } tl
            ? tl.EnumerateArray().Select(t => string.Join(" ", new[] { "id", "type", "codec", "lang", "title", "external", "selected" }
                .Where(k => t.TryGetProperty(k, out _)).Select(k => $"{k}={t.GetProperty(k)}"))).ToList() : null;
        return new()
        {
            ["pid"] = p?.Pid, ["alive"] = p?.Alive, ["holdsPlayer"] = mine, ["stage"] = _videoStage, ["error"] = _videoError, ["animated"] = _videoAnimated,
            ["firstFrameMs"] = _firstFrameMs, ["warm"] = _firstWarm, ["userMuted"] = _userMuted,
            ["time-pos"] = P("time-pos"), ["duration"] = P("duration"), ["pause"] = P("pause"), ["mute"] = P("mute"), ["volume"] = P("volume"), ["speed"] = P("speed"),
            ["video-params"] = P("video-params"), ["video-target-params"] = P("video-target-params"), ["hwdec-current"] = P("hwdec-current"),
            ["estimated-frame-number"] = P("estimated-frame-number"), ["mouse-pos"] = P("mouse-pos"), ["osd-dimensions"] = P("osd-dimensions"), ["display-hidpi-scale"] = P("display-hidpi-scale"), ["track-list"] = tracks,
        };
    }

    /// <summary>For --viewer-state.</summary>
    public Dictionary<string, object?> ViewerInfo()
    {
        var v = StageHost.Visibility == Visibility.Visible ? _view : null;
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        return new()
        {
            ["stage"] = _video != null ? _videoStage : IsAudioShown ? "audio" : v?.Kind ?? "none", ["mpv"] = _video != null ? MpvInfo() : null, ["audio"] = _audio is { IsShown: true } au ? au.Info() : null, ["audioEngine"] = AudioView.EngineInfo(), ["decodedSize"] = v is { DecodedSize: var (dw, dh) } ? $"{dw}x{dh}" : null,
            ["trueSize"] = v is { TrueSize: var (tw, th) } ? $"{tw}x{th}" : null, ["zoom"] = v == null ? null : Math.Round(v.ZoomPercent, 1),
            ["rotation"] = v?.Rotation, ["frames"] = v?.Frames, ["error"] = v?.Error, ["infoShown"] = v?.InfoShown,
            ["prefetchCount"] = _cache.Count, ["prefetchMB"] = Math.Round(_cache.Values.Sum(d => d.Bytes) / 1048576.0, 1), ["pendingDecodes"] = _pending.Count,
            ["placeholderMs"] = _placeholderMs, ["sharpMs"] = _sharpMs, ["edge"] = EdgeInfo(), ["privateMB"] = me.PrivateMemorySize64 >> 20,
        };
    }
}
