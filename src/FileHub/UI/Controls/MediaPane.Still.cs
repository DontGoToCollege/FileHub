using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileHub.Core.Shell;
using FileHub.Platform;
using FileHub.UI.Common;

namespace FileHub.UI.Controls;

/// <summary>The media pane's stand-in until mpv's first frame: the video's own frame (read ahead for the neighbours),
/// so stepping between videos never shows a black or empty stage.</summary>
public partial class MediaPane
{
    // the shown video's and its neighbours' frames; a read still queued for one that's gone is skipped
    private readonly ConcurrentDictionary<string, Task<BitmapSource?>> _stills = new();
    private static readonly SemaphoreSlim StillGate = new(2);
    private BitmapSource? _stillFrame;   // the shown video's, once read
    private bool _noStill;               // read and there's none (HDR, unreadable): the thumbnail stands in

    private static string StillKey(FileItem i, double pos) => FormattableString.Invariant($"{i.FullPath}|{i.ModifiedUtc.Ticks}|{pos:0.###}");

    private Task<BitmapSource?> Still(FileItem item, double pos)
    {
        string key = StillKey(item, pos), path = item.FullPath;
        if (_stills.TryGetValue(key, out var have)) return have;
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var window = Window.GetWindow(this);   // the stage can't outgrow it, and Full window opens from a narrow pane
        int Px(double dip) => Math.Clamp((int)(dip * dpi), 320, 2560);
        int w = Px(window?.ActualWidth ?? 1280), h = Px(window?.ActualHeight ?? 720);
        var go = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _stills[key] = go.Task;
        Task.Run(async () =>
        {
            await StillGate.WaitAsync();
            try { go.SetResult(_stills.ContainsKey(key) ? VideoStill.Read(path, pos, w, h) : null); }
            finally { StillGate.Release(); }
        });
        return go.Task;
    }

    /// <summary>Reads the frames a step could land on, and drops the rest (three frames at most per pane).</summary>
    private void PrefetchStills(string current)
    {
        var keep = new HashSet<string> { current };
        if (_state != ViewerState.Closed && Neighbor != null)
            foreach (int dir in new[] { 1, -1 })
                if (Neighbor(dir) is { } f && IsVideo(f) && !DriveState.IsAsleep(f.FullPath)) { keep.Add(StillKey(f, 0)); Still(f, 0); }
        foreach (var k in _stills.Keys) if (!keep.Contains(k)) _stills.TryRemove(k, out _);
    }

    /// <summary>Reads the shown video's frame and puts it on screen when it's there. Until then what's on screen stays
    /// (the last video's frame in the player, or the last picture).</summary>
    private void StandInFor(FileItem item, double pos, bool button)
    {
        var read = Still(item, pos);
        PrefetchStills(StillKey(item, pos));
        _noStill = false;
        if (read.IsCompleted) { _stillFrame = read.Result; _noStill = _stillFrame == null; StandIn(button); return; }
        // Play has to be there at once; with nothing else to keep, the thumbnail carries it
        if (button && _view?.HasPicture != true) _view?.ShowPlaceholder(_videoThumb, null, true, "Play");
        read.ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            if (_video != item) return;
            _stillFrame = t.Result; _noStill = _stillFrame == null;
            if (_videoStage == "play") StandIn(true);
            else if (_videoStage == "placeholder") StandIn(false);
        }), TaskScheduler.Default);
    }

    /// <summary>The stand-in (the frame, else the thumbnail) goes under the player, and once it's drawn the player hides.</summary>
    private void StandIn(bool button)
    {
        if (_view is not { } view) return;
        bool held = _host is { } h && h.User == this && h.Visibility == Visibility.Visible;
        if (_stillFrame == null && !button)
        {
            if (held) return;   // the last frame stays until mpv's next one
            if (view.HasPicture) { view.HideButton(); return; }
        }
        view.Visibility = Visibility.Visible;
        if (_stillFrame != null) view.ShowStill(_stillFrame, button, "Play");
        else view.ShowPlaceholder(IsFull(_state) && !button && !_noStill ? null : _videoThumb, null, button, "Play");
        if (held) HideHostWhenDrawn();
    }

    private void HideHostWhenDrawn()
    {
        if (_host is not { } h) return;
        var item = _video;
        AfterRender(() => { if (_video == item && h.User == this && _videoStage != "video") h.Visibility = Visibility.Hidden; });
    }

    /// <summary>Runs once WPF has drawn what was just changed (the second rendering pass from now).</summary>
    private static void AfterRender(Action then)
    {
        int frames = 0;
        EventHandler tick = null!;
        tick = (_, _) => { if (++frames < 2) return; CompositionTarget.Rendering -= tick; then(); };
        CompositionTarget.Rendering += tick;
    }
}
