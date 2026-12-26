using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FileHub.Core.Settings;
using FileHub.Platform;

namespace FileHub.UI.Controls;

/// <summary>The media pane's slideshow: fullscreen, the folder's next picture every few seconds, the screen kept awake.</summary>
public partial class MediaPane
{
    // It only drives what the viewer already has: the list's next file (pictures only while it runs, so the prefetch
    // holds the next picture), and the viewer's own fullscreen and back buttons.

    private DispatcherTimer? _slides;          // null: no slideshow
    private readonly Stopwatch _slideClock = new();
    private ViewerState _slideFrom;
    private string? _slideShown, _slideAsked;
    private bool _slidePaused, _slideAwake;
    private Window? _slideWindow;

    public bool IsSlideshow => _slides != null;
    internal static double? TestSlideSeconds;   // test mode: a shorter time per picture

    private bool CanSlide => !IsPreview && _state != ViewerState.Closed && _current is { } c && IsPicture(c) && !IsCropping;

    public bool ToggleSlideshow()
    {
        if (IsSlideshow) { EndSlideshow(); return true; }
        if (!CanSlide) return false;
        _slideFrom = _state;
        _slides = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _slides.Tick += (_, _) => SlideTick();
        _slidePaused = false; _slideShown = _current!.FullPath; _slideAsked = null;
        if (_state != ViewerState.Fullscreen) VideoMessage?.Invoke(new[] { "fullscreen" });
        if (_view?.Kind == "asleep") ViewNow();   // starting it is a real action: the drive may wake (off this thread)
        if ((_slideWindow = Window.GetWindow(this)) is { } w) { w.Deactivated += SlideWindowGone; w.Closed += SlideWindowGone; }
        KeepScreenOn(true);
        Prefetch();   // again: the neighbours are pictures only from here
        _slideClock.Restart();
        _slides.Start();
        Log.Info($"Slideshow: started at {_current.Name}");
        return true;
    }

    /// <summary>Ends it and puts back the view it started from.</summary>
    private void EndSlideshow()
    {
        StopSlideshow();
        if (_state != ViewerState.Fullscreen || _slideFrom == ViewerState.Fullscreen) return;
        VideoMessage?.Invoke(new[] { _slideFrom == ViewerState.Split ? "back" : "fullscreen" });
    }

    /// <summary>The timer goes and the screen is Windows' again; the view stays as it is.</summary>
    public void StopSlideshow()
    {
        if (_slides == null) return;
        _slides.Stop(); _slides = null;
        if (_slideWindow is { } w) { w.Deactivated -= SlideWindowGone; w.Closed -= SlideWindowGone; _slideWindow = null; }
        KeepScreenOn(false);
        Log.Info("Slideshow: ended");
    }

    private void SlideWindowGone(object? sender, EventArgs e) => StopSlideshow();

    private void SlideTick()
    {
        // left fullscreen some other way, or something else was opened
        if (_state != ViewerState.Fullscreen || _current is not { } now || !IsPicture(now)) { StopSlideshow(); return; }
        if (now.FullPath != _slideShown) { _slideShown = now.FullPath; _slideClock.Restart(); Log.Info($"Slideshow: shows {now.Name}"); return; }
        if (_slidePaused) return;
        if (_shownKey != null && _pending.ContainsKey(_shownKey)) { _slideClock.Restart(); return; }   // its time starts once it's sharp
        if (_slideClock.Elapsed.TotalSeconds < (TestSlideSeconds ?? AppSettings.Current.Viewer.SlideshowSeconds)) return;
        if (Neighbor?.Invoke(1) is not { } next) return;   // the only picture
        string key = KeyOf(next);
        // the shown picture stays until the next one is decoded (or couldn't be: the viewer then says why)
        if (!_cache.ContainsKey(key) && (_slideAsked != key || _pending.ContainsKey(key)))
        {
            _slideAsked = _nextKey = key;   // _nextKey: Trim keeps it
            Decode(key, next.FullPath);
            return;
        }
        _slideAsked = null;
        VideoMessage?.Invoke(new[] { "next" });
    }

    /// <summary>The slideshow's keys, before anything else gets them; false when none runs or it's not one of them.</summary>
    public bool SlideKey(string gesture)
    {
        if (!IsSlideshow) return false;
        if (gesture == "Space")
        {
            _slidePaused = !_slidePaused;
            KeepScreenOn(!_slidePaused);
            _slideClock.Restart();
            Log.Info(_slidePaused ? "Slideshow: paused" : "Slideshow: carries on");
            return true;
        }
        if (Shortcuts.Is("viewerleave", gesture)) { EndSlideshow(); return true; }
        bool next = Shortcuts.Is("viewernext", gesture);
        if (!next && !Shortcuts.Is("viewerprev", gesture)) return false;
        _slideClock.Restart();
        VideoMessage?.Invoke(new[] { next ? "next" : "prev" });
        return true;
    }

    /// <summary>"Slideshow" in a picture's right-click menu, and while it runs the time per picture.</summary>
    internal void SlideshowMenu(ContextMenu menu)
    {
        foreach (var old in menu.Items.OfType<MenuItem>().Where(m => m.Tag as string == "slideshow").ToList()) menu.Items.Remove(old);
        if (!IsSlideshow && !CanSlide) return;
        var show = new MenuItem { Header = "Slideshow", Tag = "slideshow", IsChecked = IsSlideshow, InputGestureText = Shortcuts.Get("viewerslideshow") };
        show.Click += (_, _) => ToggleSlideshow();
        menu.Items.Add(show);
        if (!IsSlideshow) return;
        var time = new MenuItem { Header = "Time per picture", Tag = "slideshow" };
        foreach (int s in new[] { 3, 5, 10, 30 })
        {
            var mi = new MenuItem { Header = $"{s} seconds", IsChecked = AppSettings.Current.Viewer.SlideshowSeconds == s };
            mi.Click += (_, _) => SetSlideSeconds(s);
            time.Items.Add(mi);
        }
        menu.Items.Add(time);
    }

    private void SetSlideSeconds(int s)
    {
        AppSettings.Current.Viewer.SlideshowSeconds = s;
        AppSettings.Current.Save();
        _slideClock.Restart();
    }

    /// <summary>--viewer slideshow start|menu|time=&lt;test seconds&gt;|pick=&lt;menu seconds&gt;.</summary>
    internal void SlideshowTest(string what)
    {
        if (what == "start") { if (!ToggleSlideshow()) Log.Warn("--viewer slideshow: no picture shown"); }
        else if (what.StartsWith("time=", StringComparison.Ordinal)) TestSlideSeconds = double.Parse(what[5..], System.Globalization.CultureInfo.InvariantCulture);
        else if (what.StartsWith("pick=", StringComparison.Ordinal)) SetSlideSeconds(int.Parse(what[5..]));
        else if (what == "menu")
        {
            var m = new ContextMenu();
            SlideshowMenu(m);
            Log.Info("Test slideshow menu: " + string.Join(" | ", m.Items.OfType<MenuItem>().Select(i =>
                $"{i.Header}{(i.IsChecked ? "*" : "")}{(i.Items.Count > 0 ? " [" + string.Join(", ", i.Items.OfType<MenuItem>().Select(s => s.Header + (s.IsChecked ? "*" : ""))) + "]" : "")}")));
        }
    }

    // ---- the screen stays on, as it does for a playing video (mpv's own stop-screensaver asks Windows the same way)

    private static int _keepingOn;   // every pane's slideshow runs on the one UI thread the request belongs to

    private void KeepScreenOn(bool on)
    {
        if (on == _slideAwake) return;
        _slideAwake = on;
        _keepingOn += on ? 1 : -1;
        const uint Continuous = 0x80000000, System = 1, Display = 2;
        uint was = SetThreadExecutionState(_keepingOn > 0 ? Continuous | System | Display : Continuous);
        Log.Info($"Slideshow: screen {(on ? "kept on" : "given back")}{(was == 0 ? " (Windows refused)" : "")}");
    }

    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
}
