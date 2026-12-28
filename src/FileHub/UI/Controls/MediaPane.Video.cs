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

/// <summary>The media pane's video player (and animated pictures): mpv host, HUD, mute, menu and video commands.</summary>
public partial class MediaPane
{
    // ------------------------------------------------------------------ the video player (and animated pictures)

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
        bool click = !resume && !IsFull(_state) && !IsPreview && AppSettings.Current.Viewer.Autoplay == VideoAutoplay.ClickToPlay;
        _videoStage = asleep ? "asleep" : click ? "play" : "placeholder";
        view.Visibility = Visibility.Visible;
        // the player may still show the last video's frame: it stays until this one's frame, or mpv's, is there
        if (asleep) { view.ShowPlaceholder(_videoThumb, null, true, "Play"); HideHostWhenDrawn(); }
        else StandInFor(item, resume ? _resume!.Value.pos : 0, click);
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
        var r = _loading = _resume is { } x && x.path == item.FullPath ? x : default; _resume = null;
        _videoStage = "placeholder"; _videoError = null; _firstFrameMs = -1; _firstWarm = null;
        if (_videoAnimated) h.Visibility = Visibility.Hidden;   // until mpv's first frame: the picture's own is under it
        else StandIn(false);
        // a tile new to the sound doesn't take it from the one being listened to
        if (!_videoAnimated && AppSettings.Current.Viewer.Muted == false && TiledWindow is { } tiled && tiled.Tabs.Any(t => t.Pane.Media != this && t.Pane.Media.Sounding)) _silenced = true;
        _mutedByUs = WantMute(); _muteSetAt = Environment.TickCount64;
        if (!_mutedByUs && !_videoAnimated) TakeSound();
        h.Player.Showing = true;
        h.Player.Load(item.FullPath, r.pos, r.paused, _mutedByUs, loop: _videoAnimated || AppSettings.Current.Viewer.Loop, volume: _videoAnimated ? null : AppSettings.Current.Viewer.Volume);
        h.Player.SetProperty("user-data/filehub/full", IsFull(_state));   // uosc shows Back to files by it
        h.Player.SetProperty("user-data/filehub/preview", IsPreview);   // and no Crop
        if (!_videoAnimated) ApplyVideoHud(h.Player);
    }

    /// <summary>Play (a sleeping drive's or click-to-play's button, Enter, Retry): a real action, so the drive wakes, then the video loads, once.</summary>
    private void PlayNow()
    {
        if (_video is not { } item || _videoStage is not ("asleep" or "play" or "stopped")) return;
        bool slept = _videoStage == "asleep";
        if (slept) _view?.Waking();
        _videoStage = "waking";
        DriveState.WhenAwake(new[] { item.FullPath }, Dispatcher, () =>
        {
            if (_video != item || _videoStage != "waking") return;
            if (slept) _readInfo?.Invoke(true);
            LoadVideo();
        });
    }

    /// <summary>The shown video goes (another file, nothing, the viewer closing): mpv stops, the picture view is back.</summary>
    private void HideVideo()
    {
        _rest.Stop();
        if (_video == null) return;
        _video = null; _videoAnimated = false; _videoStage = "none"; _videoError = null; _videoThumb = null; _stillFrame = null;
        if (_host is { } h && h.User == this)
        {
            h.Player.Showing = false; h.Player.Stop();
            // hidden after this turn: another video taking its place keeps the frame up until it has its own
            Dispatcher.BeginInvoke(() => { if (h.User == this && (_video == null || _videoAnimated && _videoStage != "video")) h.Visibility = Visibility.Hidden; }, DispatcherPriority.Send);
        }
        if (_view != null) _view.Visibility = Visibility.Visible;
        SetVideoSpeed(false);
    }

    private void ShowVideoError(string stage, string reason, string? action, string? text = null)
    {
        _cropWanted = null;
        if (_video != null) FileOpenLog.Shown(_video.FullPath, "can't play");
        _rest.Stop();
        if (IsPreview && stage == "error" && Library.Mpv.Installed) { CantShow?.Invoke(); return; }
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

    /// <summary>When this pane was last used (tile made active, player taken): the lowest gives up its player first.</summary>
    public long UsedAt { get; private set; }
    private static long _uses;
    public void Used() => UsedAt = ++_uses;
    /// <summary>The player is loading or showing this pane's video.</summary>
    public bool Needs(VideoHost h) => _host == h && _video != null && _videoStage is "placeholder" or "video";

    /// <summary>A video host of the window's (and its mpv), moved into this pane; a pane that had it keeps its thumbnail and a Play button.</summary>
    private VideoHost? ClaimHost()
    {
        if (Window.GetWindow(this) is not UI.Explorer.ExplorerWindow w) return null;
        // a tab torn off into a window with no player brings the one it was using along
        if (w.Videos.Count == 0 && _host is { Closing: false } mine && mine.User == this && mine.OwnerWindow is UI.Explorer.ExplorerWindow from && from != w && from.Videos.Remove(mine))
        { mine.OwnerWindow = w; w.Videos.Add(mine); }
        if (w.PlayerFor(this) is not { Closing: false } h) return null;
        Used();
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

    /// <summary>Another pane took this one's player: this one shows its thumbnail and Play, and plays on from the same place.</summary>
    internal void LostVideo(VideoHost h)
    {
        if (_video is not { } item || _videoStage is "error" or "stopped" or "asleep") return;   // those stay as they are
        _rest.Stop();
        if (_videoStage == "video") _resume = (item.FullPath, h.Player.Number("time-pos") ?? 0, h.Player.Flag("pause") ?? false);
        else if (_videoStage == "placeholder" && _loading.path == item.FullPath) _resume = _loading;   // taken before it got there
        SetVideoSpeed(false);
        if (_view != null) _view.Visibility = Visibility.Visible;
        if (_videoAnimated) { _video = null; _videoAnimated = false; _videoStage = "none"; return; }   // its first frame stays
        _videoStage = "play";
        _view?.ShowPlaceholder(_videoThumb, null, true, "Play");
        if (_resume is { } r) StandInFor(item, r.pos, true);   // the frame it was at
    }

    private (string path, double pos, bool paused)? VideoResume() =>
        _video is { } v && !_videoAnimated && _videoStage == "video" && Player is { } p ? (v.FullPath, p.Number("time-pos") ?? 0, p.Flag("pause") ?? false) : _resume;

    private static void ApplyVideoHud(MpvPlayer p) => p.Command("script-message-to", "uosc", "set-min-visibility", AppSettings.Current.Viewer.VideoHud ? "1" : "0", "timeline,controls");

    /// <summary>The picture HUD; its toolbar only in Full window and fullscreen, and never over a video's placeholder.</summary>
    private void ApplyPictureHud() => _view?.SetHud(AppSettings.Current.Viewer.PictureHud, IsFull(_state) && !IsVideoShown);

    /// <summary>H: the shown video's or picture's HUD on/off, each remembered on its own. False when neither is shown.</summary>
    public bool ToggleHud()
    {
        if (IsPdfShown) { _pdf!.ToggleToolbar(); return true; }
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
        if (_videoAnimated || (p.Flag("mute") ?? _mutedByUs) == false) return;
        _muteSetAt = Environment.TickCount64;
        ChooseMute(false);
        p.SetProperty("mute", false);
    }

    private bool WantMute() => StartsMuted(_videoAnimated, _silenced || _quiet, AppSettings.Current.Viewer.Muted, AppSettings.Current.Viewer.Autoplay);

    /// <summary>Animated pictures and a tile without the sound are muted; else the user's last choice; before they ever
    /// made one, muted unless the setting says with sound (Split and Full window alike, owner's call 2026-12-20).</summary>
    public static bool StartsMuted(bool animated, bool silenced, bool? chosen, VideoAutoplay autoplay) => animated || silenced || (chosen ?? autoplay != VideoAutoplay.WithSound);

    /// <summary>The shown video muted or unmuted to match, on a viewer state change.</summary>
    private void ApplyMute()
    {
        if (Player is not { } p || _videoStage is not ("video" or "placeholder")) return;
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
        h.ResetPan();
        if (!IsCropping) h.Visibility = Visibility.Visible;
        AfterRender(() => { if (_videoStage == "video" && h.User == this && _view != null) _view.Visibility = Visibility.Collapsed; });   // under it until it's drawn
        SetVideoSpeed(true);
        CropIfWanted();
        string name = Path.GetFileName(path);
        Log.Info($"Viewer video: {name} first frame {ms} ms ({(warm ? "warm" : "cold")}, file open at {h.Player.LoadedMs} ms) on {FileOpenLog.Drive(path)}");
        FileOpenLog.Shown(path);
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
    /// <summary>A double-click on a video clear of the close section: the side pane expands; else fullscreen and back,
    /// or with the frameless setting nothing.</summary>
    internal void OnVideoDoubleClick()
    {
        if (_state == ViewerState.Split) ExpandRequested?.Invoke();
        else if (IsFull(_state) && !AppSettings.Current.Viewer.Frameless) VideoMessage?.Invoke(new[] { "fullscreen" });
    }

    /// <summary>A double-click at <paramref name="p"/> of a stage (Full window, fullscreen, a tile; not the side pane): in
    /// its top-left section the viewer closes, back to the files.</summary>
    internal bool CloseAt(Point p, double w, double h, double scale = 1)
    {
        if (!IsFull(_state) || !EdgeSwipe.InCloseSection(p.X, p.Y, w, h, scale)) return false;
        BackRequested?.Invoke();
        return true;
    }

    /// <summary>The same for a point of the screen over this pane's stage: the frameless window's caption strip, where
    /// Windows gets the double-click. <paramref name="act"/> false: only says whether it would.</summary>
    internal bool CloseAtScreen(Point screen, bool act = true)
    {
        if (!IsFull(_state) || !StageHost.IsVisible) return false;
        var p = StageHost.PointFromScreen(screen);
        if (p.X >= StageHost.ActualWidth || p.Y >= StageHost.ActualHeight) return false;
        return act ? CloseAt(p, StageHost.ActualWidth, StageHost.ActualHeight) : EdgeSwipe.InCloseSection(p.X, p.Y, StageHost.ActualWidth, StageHost.ActualHeight);
    }

    /// <summary>A double-click in the picture view: true when the viewer took it (closed it, or it's a video's waiting
    /// picture, which acts as the video does); else it zooms.</summary>
    internal bool PictureDoubleClick(Point p, double w, double h)
    {
        if (CloseAt(p, w, h)) return true;
        if (!IsFull(_state) || _video == null || _videoAnimated) return false;
        OnVideoDoubleClick();
        return true;
    }
    /// <summary>uosc's "Search online" for subtitles (or its download) is open: it gets the keys and the wheel, since mpv
    /// takes none of them itself.</summary>
    internal bool IsSearchingSubtitles => IsVideoShown && Player?.Prop("user-data/uosc/menu/type") is { ValueKind: JsonValueKind.String } m
                                          && m.GetString()!.StartsWith("download-subtitles", StringComparison.Ordinal);

    /// <summary>A key that isn't a character, sent to the search; false = not one it takes.</summary>
    internal bool SubtitleKey(string gesture)
    {
        string? key = gesture switch
        {
            "Esc" => "ESC", "Enter" => "ENTER", "Tab" => "TAB", "Space" or "Shift+Space" => "SPACE",
            "Backspace" => "BS", "Ctrl+Backspace" => "Ctrl+BS", "Shift+Backspace" => "Shift+BS", "Delete" => "DEL", "Ctrl+Delete" => "Ctrl+DEL",
            "Left" => "LEFT", "Right" => "RIGHT", "Ctrl+Left" => "Ctrl+LEFT", "Ctrl+Right" => "Ctrl+RIGHT", "Up" => "UP", "Down" => "DOWN",
            "Home" => "HOME", "End" => "END", "PageUp" => "PGUP", "PageDown" => "PGDWN", "Ctrl+V" => "Ctrl+v", _ => null,
        };
        if (key != null) Player?.Command("keypress", key);
        return key != null;
    }

    internal void SubtitleType(string text)
    {
        foreach (var c in text.EnumerateRunes())
            if (!System.Text.Rune.IsControl(c)) Player?.Command("keypress", c.Value == ' ' ? "SPACE" : c.ToString());
    }

    internal void OnVideoWheel(int delta, bool overVolume)
    {
        if (IsSearchingSubtitles) { Player?.Command("keypress", delta > 0 ? "WHEEL_UP" : "WHEEL_DOWN"); return; }
        if (AppSettings.Current.Viewer.WheelSeeks && !overVolume) Player?.Command("seek", delta > 0 ? 5 : -5, "relative+exact");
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
        var menu = new ContextMenu().For(Core.Keys.Area.Video);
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
        if (IsFull(_state))
        {
            Item(menu, "Snap left", () => Send("snapleft"), keys: Key("snapleft"));
            Item(menu, "Snap right", () => Send("snapright"), keys: Key("snapright"));
        }
        Item(menu, "Screenshot", () => VideoCommand("screenshot"), keys: Key("viewershot"));
        if (CanCropVideo) Item(menu, "Crop", StartCrop);
        if (_videoAnimated) SlideshowMenu(menu);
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
        if (IsCropping) return false;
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
            case "mute":
                bool mute = !(p.Flag("mute") ?? _mutedByUs); _muteSetAt = Environment.TickCount64;
                if (_videoAnimated) _mutedByUs = mute; else ChooseMute(mute);
                p.SetProperty("mute", mute); break;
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
            ["firstFrameMs"] = _firstFrameMs, ["warm"] = _firstWarm, ["silenced"] = _silenced, ["chosenMute"] = AppSettings.Current.Viewer.Muted,
            ["time-pos"] = P("time-pos"), ["duration"] = P("duration"), ["pause"] = P("pause"), ["mute"] = P("mute"), ["volume"] = P("volume"), ["speed"] = P("speed"),
            ["video-params"] = P("video-params"), ["video-target-params"] = P("video-target-params"), ["hwdec-current"] = P("hwdec-current"),
            ["estimated-frame-number"] = P("estimated-frame-number"), ["mouse-pos"] = P("mouse-pos"), ["menu"] = P("user-data/uosc/menu/type"), ["badges"] = P("user-data/filehub/badged"), ["osd-dimensions"] = P("osd-dimensions"), ["display-hidpi-scale"] = P("display-hidpi-scale"), ["track-list"] = tracks,
        };
    }
}
