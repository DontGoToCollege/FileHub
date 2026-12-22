/// <summary>The media pane's part in a tiled window's limits: its sound (one tile at a time) and being paused when the videos drop frames.</summary>
using FileHub.UI.Explorer;

namespace FileHub.UI.Controls;

public partial class MediaPane
{
    /// <summary>When this tile last asked to be heard: the latest keeps the sound.</summary>
    internal long SoundAt { get; private set; }
    private static long _sounds;

    private ExplorerWindow? TiledWindow => System.Windows.Window.GetWindow(this) as ExplorerWindow is { IsTiled: true } w ? w : null;

    /// <summary>This pane is to be heard from now on; a tiled window silences its other tiles. Nothing outside tiles.</summary>
    private void TakeSound()
    {
        if (TiledWindow is not { } w) return;
        SoundAt = ++_sounds;
        w.TakeSound(this);
    }

    /// <summary>Heard now, or about to be (a load that's been sent unmuted). A shown video also by mpv's own word: it may
    /// have been unmuted with uosc's button before the window was tiled.</summary>
    internal bool Sounding => _audio is { Audible: true }
                              || _video != null && !_videoAnimated && !_rest.IsEnabled && _host?.User == this
                              && (_videoStage == "placeholder" && !_mutedByUs || _videoStage == "video" && (!_mutedByUs || _host.Player.Flag("mute") == false));

    /// <summary>Another tile has the sound: a video is muted (and stays so until the user unmutes it), audio pauses.</summary>
    internal void Silence()
    {
        bool audio = _audio is { Audible: true };
        if (audio) _audio!.Command("pause");
        if (_userMuted != false && (audio || !Sounding)) return;   // nothing to take back
        _userMuted = _mutedByUs = true; _muteSetAt = Environment.TickCount64;
        if (_video != null && !_videoAnimated) Player?.SetProperty("mute", true);
    }

    /// <summary>mpv's mute changed. FileHub's own changes are known already; the rest are the user's (uosc's button and
    /// volume slider). Only tiles care at once: elsewhere the next state change picks it up (ApplyMute).</summary>
    internal void OnMuteChanged(VideoHost h, bool muted)
    {
        if (h != _host || h.User != this || _videoStage != "video" || _videoAnimated || TiledWindow == null) return;
        // the same as asked for, or a report from before FileHub's own change just now
        if (muted == _mutedByUs || Environment.TickCount64 - _muteSetAt < 300) return;
        _userMuted = _mutedByUs = muted; _muteSetAt = Environment.TickCount64;
        if (!muted) TakeSound();
    }

    /// <summary>A video (not an animated picture) is running in this pane, so it can be paused to spare the others.</summary>
    internal bool PlayingVideo => IsVideoShown && _videoStage == "video" && Player?.Flag("pause") == false;

    internal long DroppedFrames => (long)((Player?.Number("frame-drop-count") ?? 0) + (Player?.Number("decoder-frame-drop-count") ?? 0));

    /// <summary>Paused because the videos together can't keep up; said on the video itself (mpv draws it).</summary>
    internal void PauseForDrops()
    {
        Player?.SetProperty("pause", true);
        Player?.Command("show-text", "Paused: too many videos for this PC to play at once", 6000);
    }

    internal string? TileFile => _video?.Name;

    private string SoundInfo() => Player is { } p && _video != null ? $"mute={p.Flag("mute")} dropped={DroppedFrames} " : _audio is { IsShown: true } a ? $"audible={a.Audible} " : "";
}
