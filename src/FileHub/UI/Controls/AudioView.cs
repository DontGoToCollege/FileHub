using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.Platform;
using FileHub.UI.Common;

namespace FileHub.UI.Controls;

/// <summary>
/// The media pane's audio player: cover art, title, artist and album, a seek bar, play/pause, previous/next file, volume,
/// mute and loop. Kept apart from the video player (owner, 2026-12-21: it will grow on its own). It plays through one
/// windowless mpv for all of FileHub (<see cref="MpvPlayer"/> with no video output), never a window's video mpv, so only
/// one audio file plays at a time: the last view to press Play holds it, and the one before shows Play again.
/// The UI thread only posts to mpv and reads the properties it last reported.
/// </summary>
public sealed class AudioView : Grid
{
    private static MpvPlayer? _engine;
    private static AudioView? _user;     // the view playing through the engine now
    private static bool _muted;          // kept across files while FileHub runs (not saved: a file opened tomorrow plays with sound)
    private static long _continueUntil;  // previous/next pressed while playing: the next file plays too, in the side pane as well

    private readonly Image _art = new() { Stretch = Stretch.Uniform, MaxWidth = 480, MaxHeight = 480, Visibility = Visibility.Collapsed };
    private readonly Viewbox _note;
    private readonly TextBlock _title = new() { FontSize = 18, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 2) };
    private readonly TextBlock _sub = new() { TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _status = new() { HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _elapsed = new() { Text = "0:00", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBlock _total = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    private readonly Slider _seek = new() { Name = "AudioSeek", Minimum = 0, Maximum = 1, IsMoveToPointEnabled = true, Focusable = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _volume = new() { Name = "AudioVolume", Minimum = 0, Maximum = 130, Width = 100, IsMoveToPointEnabled = true, Focusable = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _play, _prev, _next;
    private readonly ToggleButton _mute, _loop;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(600) };   // the volume is saved once the slider rests
    private FileItem? _item;
    private string _stage = "none";   // play (waits for Play), asleep, waking, loading, playing, missing (no mpv), error
    private string? _error, _artFrom;
    private int _gen;
    private bool _updating, _seeking;
    private long _playT0;

    /// <summary>The previous/next buttons ("prev", "next"): the pane steps the list as for a video's buttons.</summary>
    public event Action<string>? ToolRequested;
    /// <summary>This view starts to be heard (Play, resume, unmute): a tiled window silences its other tiles.</summary>
    public event Action? SoundStarted;
    /// <summary>Play woke the file's sleeping drive: what was left unread can be read now.</summary>
    public event Action? Woke;
    /// <summary>Holding the engine and not muted: pausing it is what silences this view.</summary>
    public bool Audible => Mine && !_muted && (_stage == "loading" || _engine?.Flag("pause") == false);
    public bool IsShown => _item != null;
    public string Stage => _stage;
    private bool Mine => _user == this && _stage is "loading" or "playing";

    public AudioView()
    {
        SetResourceReference(BackgroundProperty, "CardBackgroundBrush");
        Focusable = false;
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });   // the cover, then title, artist, status, seek bar, buttons
        for (int i = 0; i < 5; i++) RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var glyph = new TextBlock { Text = "\uE8D6", FontSize = 96, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        glyph.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        var noteBox = new Border { Width = 220, Height = 220, CornerRadius = new CornerRadius(12), Child = glyph };
        noteBox.SetResourceReference(Border.BackgroundProperty, "ControlBackgroundBrush");
        _note = new Viewbox { Child = noteBox, StretchDirection = StretchDirection.DownOnly };
        var artCell = new Grid { Margin = new Thickness(24, 24, 24, 0), Children = { _note, _art } };
        Children.Add(artCell);

        _sub.SetResourceReference(StyleProperty, "Secondary");
        _status.SetResourceReference(StyleProperty, "Caption");
        Add(_title, 1); Add(_sub, 2); Add(_status, 3);

        var seekRow = new Grid { MaxWidth = 560, Margin = new Thickness(24, 12, 24, 0) };
        seekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        seekRow.ColumnDefinitions.Add(new ColumnDefinition());
        seekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        SetColumn(_seek, 1); SetColumn(_total, 2);
        seekRow.Children.Add(_elapsed); seekRow.Children.Add(_seek); seekRow.Children.Add(_total);
        Add(seekRow, 4);

        Button Btn(string name, string glyphText, string tip, Action click, double size = 15)
        {
            var b = new Button { Name = name, Content = glyphText, ToolTip = tip, Focusable = false, FontSize = size };
            b.SetResourceReference(StyleProperty, "IconButton");
            System.Windows.Automation.AutomationProperties.SetName(b, tip);
            Common.KeyDispatcher.SetTipKey(b, name switch { "AudioPrevBtn" => "viewerprevfile", "AudioPlayBtn" => "viewerplay", "AudioNextBtn" => "viewernextfile", _ => Common.KeyDispatcher.None });
            b.Click += (_, _) => click();
            return b;
        }
        ToggleButton Toggle(string name, string glyphText, string tip)
        {
            var t = new ToggleButton { Name = name, Content = glyphText, ToolTip = tip, Focusable = false };
            t.SetResourceReference(StyleProperty, "IconToggle");
            System.Windows.Automation.AutomationProperties.SetName(t, tip);
            Common.KeyDispatcher.SetTipKey(t, name == "AudioMuteBtn" ? "viewermute" : Common.KeyDispatcher.None);
            return t;
        }
        _prev = Btn("AudioPrevBtn", "\uE892", "Previous file", () => Step("prev"));
        _play = Btn("AudioPlayBtn", "\uE768", "Play", () => Command("toggle"), 20);
        _play.Width = 48; _play.Height = 40;
        _next = Btn("AudioNextBtn", "\uE893", "Next file", () => Step("next"));
        _mute = Toggle("AudioMuteBtn", "\uE767", "Mute");
        _mute.Click += (_, _) => SetMute(_mute.IsChecked == true);
        _loop = Toggle("AudioLoopBtn", "\uE8EE", "Repeat");
        _loop.Click += (_, _) => SetLoop(_loop.IsChecked == true);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 24) };
        foreach (UIElement e in new UIElement[] { _prev, _play, _next, new Border { Width = 16 }, _mute, _volume, new Border { Width = 8 }, _loop }) buttons.Children.Add(e);
        Add(buttons, 5);

        _seek.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => _seeking = true));
        _seek.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => { _seeking = false; SeekTo(_seek.Value); }));
        _seek.ValueChanged += (_, e) =>
        {
            if (_updating) return;
            _elapsed.Text = AudioFile.FormatTime(e.NewValue);
            if (!_seeking) SeekTo(e.NewValue);   // a click on the bar; a drag seeks when it ends
        };
        _volume.ValueChanged += (_, e) => { if (!_updating) ApplyVolume(Math.Round(e.NewValue)); };
        _tick.Tick += (_, _) => Refresh();
        _save.Tick += (_, _) => { _save.Stop(); AppSettings.Current.Save(); };
    }

    private void Add(UIElement e, int row) { SetRow(e, row); Children.Add(e); }

    private static MpvPlayer Engine
    {
        get
        {
            if (_engine != null) return _engine;
            var e = _engine = new MpvPlayer(audioOnly: true);
            var ui = Application.Current.Dispatcher;
            e.FirstFrame += (path, ms, warm) => ui.BeginInvoke(() => _user?.OnStarted(path, ms, warm));
            e.LoadFailed += (path, why) => ui.BeginInvoke(() => _user?.OnFailed(path, why));
            e.Stopped += why => ui.BeginInvoke(() => { if (_user?._item is { } i) _user.OnFailed(i.FullPath, why); });
            return e;
        }
    }

    // ------------------------------------------------------------------ what the media pane calls

    /// <summary>Shows a file: at once from what's known (name, the props the pane has), then its tags and cover off the UI
    /// thread. <paramref name="play"/>: plays at once (Full window); else it waits for Play. Never wakes a sleeping drive.</summary>
    public void Show(FileItem item, IReadOnlyList<KeyValuePair<string, string>> props, bool play)
    {
        if (_user == this) StopEngine();
        _item = item; _error = null; _artFrom = null;
        int gen = ++_gen;
        SetTags(props);
        _updating = true;
        _seek.Maximum = 1; _seek.Value = 0; _elapsed.Text = "0:00";
        _volume.Value = AppSettings.Current.Audio.Volume;
        _updating = false;
        _mute.IsChecked = _muted; _loop.IsChecked = AppSettings.Current.Audio.Loop;
        _art.Source = null; _art.Visibility = Visibility.Collapsed; _note.Visibility = Visibility.Visible;
        string path = item.FullPath; long ticks = item.ModifiedUtc.Ticks;
        bool asleep = DriveState.IsAsleep(path);
        _stage = !Library.Mpv.Installed ? "missing" : asleep ? "asleep" : "play";
        LoadArt(path, ticks, gen, asleep);
        UpdateButtons();
        if (play && _stage == "play") Play();
    }

    private void LoadArt(string path, long ticks, int gen, bool asleep) =>
        Task.Run(() =>
        {
            // a sleeping drive: only what thumbs.db has, nothing read from the disk
            var (art, from) = asleep ? (null, "none") : AudioFile.Cover(path, 512);
            if (art == null && App.Imaging.StoredThumb(path, ticks) is { } stored && AudioFile.FromBytes(stored) is { } s) { art = s; from = "stored"; }
            return (art, from);
        }).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            if (gen != _gen || !t.IsCompletedSuccessfully) return;
            _artFrom = t.Result.from;
            if (t.Result.art is not { } b) return;
            _art.Source = b; _art.Visibility = Visibility.Visible; _note.Visibility = Visibility.Collapsed;
        }), TaskScheduler.Default);

    /// <summary>Title, artist and album from the file's metadata (the pane's props); the file name when it has no title.</summary>
    public void SetTags(IEnumerable<KeyValuePair<string, string>> props)
    {
        if (_item is not { } item) return;
        string? Get(string k) => props.FirstOrDefault(p => p.Key == k && !string.IsNullOrWhiteSpace(p.Value)).Value?.Trim();
        _title.Text = Get("Title") ?? Path.GetFileNameWithoutExtension(item.Name);
        _sub.Text = string.Join(" · ", new[] { Get("Artist"), Get("Album") }.Where(s => s != null));
        _sub.Visibility = _sub.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!Mine && Get("Duration") is { } d && ShellImaging.ParseLength(d) is double secs) _total.Text = AudioFile.FormatTime(secs);
        else if (!Mine) _total.Text = "";
    }

    /// <summary>The file goes (another file, nothing, the tab or viewer closing): its sound stops at once.</summary>
    public void Hide()
    {
        _gen++;
        if (_user == this) StopEngine();
        _tick.Stop();
        _item = null; _stage = "none";
        _art.Source = null;
    }

    /// <summary>Full window: a file waiting for Play plays (owner's call for videos too).</summary>
    public void FullChanged(bool full) { if (full && _stage == "play") Play(); }

    /// <summary>Play (button, Enter, Space, Full window): a real action, so a sleeping drive wakes first, then the file loads, once.</summary>
    public void Play()
    {
        if (_item is not { } item || _stage is not ("play" or "asleep" or "error")) return;
        bool slept = _stage == "asleep";
        if (slept) { _stage = "waking"; UpdateButtons(); }
        DriveState.WhenAwake(new[] { item.FullPath }, Dispatcher, () =>
        {
            if (_item != item) return;
            if (slept) { LoadArt(item.FullPath, item.ModifiedUtc.Ticks, _gen, asleep: false); Woke?.Invoke(); }
            Load(item);
        });
    }

    private void Load(FileItem item)
    {
        if (_user != null && _user != this) _user.Lost();
        _user = this;
        var a = AppSettings.Current.Audio;
        var e = Engine;
        e.Showing = true;
        _playT0 = Environment.TickCount64;
        e.Load(item.FullPath, 0, pause: false, mute: _muted, loop: a.Loop, volume: a.Volume);
        _stage = "loading"; _error = null;
        if (!_muted) SoundStarted?.Invoke();
        _tick.Start();
        UpdateButtons();
    }

    private void StopEngine()
    {
        _user = null;
        _tick.Stop();
        if (_engine is { } e) { e.Showing = false; e.Stop(); }   // pauses now, closes the file (and the audio device) a second later
    }

    /// <summary>Another view pressed Play: this one waits for Play again.</summary>
    private void Lost()
    {
        _tick.Stop();
        if (_stage is "loading" or "playing") _stage = "play";
        UpdateButtons();
    }

    private void Step(string dir)
    {
        MarkStep();
        ToolRequested?.Invoke(dir);
    }

    /// <summary>Previous/next file (buttons, Ctrl+Left/Right) while playing: the file stepped to plays as well.</summary>
    public void MarkStep() { if (Mine && _engine?.Flag("pause") != true) _continueUntil = Environment.TickCount64 + 1500; }

    /// <summary>True (once) when the file about to show was stepped to from a playing one.</summary>
    public static bool TakeContinue()
    {
        bool go = Environment.TickCount64 < _continueUntil;
        _continueUntil = 0;
        return go;
    }

    /// <summary>A media-viewer key or test hook; false for ones only a video has (frame steps, subtitles, screenshots).</summary>
    public bool Command(string cmd, double arg = 0)
    {
        if (_item == null) return false;
        switch (cmd)
        {
            case "toggle" or "play" or "view" or "retry":
                if (!Mine) Play();
                else
                {
                    if (!_muted && Engine.Flag("pause") == true) SoundStarted?.Invoke();
                    if (cmd == "toggle") Engine.Command("cycle", "pause");
                    else Engine.SetProperty("pause", false);
                }
                break;
            case "pause": if (Mine) Engine.SetProperty("pause", true); break;
            case "seekby": if (Mine) Engine.Command("seek", arg, "relative+exact"); break;
            case "seek": if (Mine) Engine.Command("seek", arg, "absolute+exact"); break;
            case "volumeby": SetVolume(_volume.Value + arg); break;
            case "volume": SetVolume(arg); break;
            case "mute": SetMute(!_muted); break;
            case "loop": SetLoop(!AppSettings.Current.Audio.Loop); break;
            default: return false;
        }
        Refresh();
        return true;
    }

    private void SeekTo(double s) { if (Mine) Engine.Command("seek", s, "absolute+exact"); }

    private void SetVolume(double v)
    {
        v = Math.Clamp(Math.Round(v), 0, _volume.Maximum);
        _updating = true; _volume.Value = v; _updating = false;
        ApplyVolume(v);
    }

    /// <summary>A volume change unmutes, as in the video player, and is remembered across files and restarts.</summary>
    private void ApplyVolume(double v)
    {
        AppSettings.Current.Audio.Volume = v;
        _save.Stop(); _save.Start();
        if (_muted) SetMute(false);
        if (Mine) Engine.SetProperty("volume", v);
    }

    private void SetMute(bool on)
    {
        _muted = on;
        _mute.IsChecked = on;
        _mute.Content = on ? "\uE74F" : "\uE767";
        if (Mine) Engine.SetProperty("mute", on);
        if (Mine && !on) SoundStarted?.Invoke();
    }

    private void SetLoop(bool on)
    {
        _loop.IsChecked = on;
        if (AppSettings.Current.Audio.Loop != on) { AppSettings.Current.Audio.Loop = on; AppSettings.Current.Save(); }
        if (Mine) Engine.SetProperty("loop-file", on ? "inf" : "no");
    }

    // ------------------------------------------------------------------ mpv's side (events come in on the UI thread)

    private void OnStarted(string path, long ms, bool warm)
    {
        if (_item?.FullPath != path || _stage != "loading") return;
        _stage = "playing";
        string name = Path.GetFileName(path);
        FileOpenLog.Shown(path);
        Log.Info($"Viewer audio: {name} playing {ms} ms after load ({(warm ? "warm" : "cold")}), {Environment.TickCount64 - _playT0} ms after Play");
        if (warm && ms > 250) Log.Info($"Slow viewer: {name} sound after {ms} ms");
        UpdateButtons();
    }

    private void OnFailed(string path, string why)
    {
        if (_item?.FullPath != path || _stage is not ("loading" or "playing")) return;
        FileOpenLog.Shown(path, "can't play");
        Log.Info($"Viewer can't play {path}: {why}");
        _stage = "error"; _error = why;
        _user = null; _tick.Stop();
        if (_engine is { } e) e.Showing = false;
        UpdateButtons();
    }

    /// <summary>The seek bar, times and buttons from what mpv last reported (no call to mpv).</summary>
    private void Refresh()
    {
        if (_user != this) { _tick.Stop(); return; }
        var e = Engine;
        _updating = true;
        if (e.Number("duration") is double d && d > 0) { _seek.Maximum = d; _total.Text = AudioFile.FormatTime(d); }
        if (!_seeking && e.Number("time-pos") is double t) { _seek.Value = Math.Min(t, _seek.Maximum); _elapsed.Text = AudioFile.FormatTime(t); }
        _updating = false;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        bool playing = Mine && _engine?.Flag("pause") == false;
        _play.Content = playing ? "\uE769" : "\uE768";
        _play.ToolTip = playing ? "Pause" : "Play";
        _play.IsEnabled = _stage != "missing";
        _mute.Content = _muted ? "\uE74F" : "\uE767";
        _status.Text = _stage switch
        {
            "missing" => "The player, mpv, isn't installed (Hub → Dependencies)",
            "asleep" => "The drive is asleep: Play wakes it",
            "waking" => "Waking the drive…",
            "error" => "Can't play this file: " + _error,
            _ => "",
        };
        _status.Visibility = _status.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>For --viewer-state: the audio mpv whoever holds it (after a file is left: paused at once, no time-pos once stopped).</summary>
    public static Dictionary<string, object?>? EngineInfo() => _engine is not { } e ? null : new()
    {
        ["pid"] = e.Pid, ["alive"] = e.Alive, ["held"] = _user != null, ["showing"] = e.Showing,
        ["pause"] = e.Flag("pause"), ["time-pos"] = e.Number("time-pos"),
    };

    /// <summary>For --viewer-state.</summary>
    public Dictionary<string, object?> Info()
    {
        var e = _user == this ? _engine : null;
        return new()
        {
            ["stage"] = _stage, ["error"] = _error, ["holdsPlayer"] = _user == this, ["pid"] = e?.Pid, ["alive"] = e?.Alive,
            ["title"] = _title.Text, ["subtitle"] = _sub.Text, ["art"] = _artFrom, ["muted"] = _muted,
            ["time-pos"] = e?.Number("time-pos"), ["duration"] = e?.Number("duration"), ["pause"] = e?.Flag("pause"),
            ["mute"] = e?.Flag("mute"), ["volume"] = e?.Number("volume"), ["loop-file"] = e?.Prop("loop-file")?.ToString(),
            ["settingsVolume"] = AppSettings.Current.Audio.Volume, ["settingsLoop"] = AppSettings.Current.Audio.Loop,
        };
    }
}
