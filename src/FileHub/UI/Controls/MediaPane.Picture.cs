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

/// <summary>The media pane's picture viewer: decode cache, prefetch, full resolution and picture commands.</summary>
public partial class MediaPane
{
    // ------------------------------------------------------------------ the picture viewer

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
        _view = new PictureView { Pane = this };
        _view.SetFullscreen(_state == ViewerState.Fullscreen);
        ApplyPictureHud();
        _view.NeedFull += LoadFull; _view.CanStep = CanStep;
        _view.CanSnap = () => IsFull(_state) && !IsVideoShown;
        _view.ToolRequested += c => VideoMessage?.Invoke(new[] { c });   // the toolbar's window buttons go where the video's do
        _view.CanCrop = () => CanCropPicture;
        _view.CropRequested += StartCrop;
        _view.TurnPressed += TurnPressed;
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
        PropsScroll.Visibility = pic && (IsFull(_state) || IsPreview) ? Visibility.Collapsed : Visibility.Visible;
        ThumbBox.Visibility = pic ? Visibility.Collapsed : Visibility.Visible;
        InfoBtn.Visibility = pic && !IsAudioShown && !IsPdfShown && _asleepPdf == null && _state != ViewerState.Fullscreen ? Visibility.Visible : Visibility.Collapsed;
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
            view.Owed(TurnSaver.Owed(path) * 90);
            _placeholderMs = _showClock.ElapsedMilliseconds;
            view.ShowSharp(hit);
            _sharpMs = _showClock.ElapsedMilliseconds;
            FileOpenLog.Shown(path);
            Animate(item, hit);
            Prefetch();
            return;
        }
        bool asleep = DriveState.IsAsleep(path);
        view.ShowPlaceholder(App.Imaging.Stored(path, false, 256, item.ModifiedUtc.Ticks), null, asleep);
        view.Owed(TurnSaver.Owed(path) * 90);
        _placeholderMs = _showClock.ElapsedMilliseconds;
        if (asleep)   // selecting isn't a real action, so nothing is read; View wakes it
        {
            if (_placeholderMs > 16) Log.Info($"Slow viewer: {item.Name} placeholder {_placeholderMs} ms");
            return;
        }
        Decode(key, path);
    }

    private void HidePicture()
    {
        TurnSaver.Flush();
        CancelCrop();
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
        StopSlideshow();
        CancelCrop();
        SnapCancel();
        if (_current != null) FileOpenLog.Closed(_current.FullPath);
        bool had = _shownSince; _shownSince = false;
        HideVideo(); _resume = null; _silenced = false; _stills.Clear();
        HideAudio(); HidePdf(); HidePicture();
        foreach (var p in _pending.Values) p.cts.Cancel();
        _pending.Clear(); _cache.Clear();
        _view?.Clear();
        _current = null; _reshow = null; _cropWanted = null;
        if (had) Native.ReleaseMemorySoon("viewer closed");
    }

    /// <summary>The decode size: the window's long side (the stage can't outgrow it, and Full window opens from a
    /// narrow pane) in device pixels.</summary>
    private int TargetSide()
    {
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double side = Math.Max(StageHost.ActualWidth, StageHost.ActualHeight);
        // a tile decodes for its own size (the stage is still sliding open here); a tile that grows asks for the full one as it zooms
        if (_tile) { if (Parent is FrameworkElement area) side = Math.Max(side, Math.Max(area.ActualWidth, area.ActualHeight)); }
        else if (Window.GetWindow(this) is { } w) side = Math.Max(side, Math.Max(w.ActualWidth, w.ActualHeight));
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
        else if (key == _shownKey && PictureDecoder.IsRaw(FileTypes.ExtensionOf(path)) && _view is { Kind: "placeholder" or "none" or "asleep" } && _current is { } it)   // a RAW without a JPEG in it: the stored thumbnail stays
        {
            Log.Info($"Viewer: no full-size picture in {path}: {d.Error}");
            _view.ShowPlaceholder(App.Imaging.Stored(path, false, 256, it.ModifiedUtc.Ticks), "Preview (camera RAW)", asleep: false);
            CropIfWanted();
            FileOpenLog.Shown(path);
            Prefetch();
            return;
        }
        if (key == _swapKey && key == _shownKey && _view != null)   // the turned file, over the bitmap turned on screen
        {
            _swapKey = null;
            _view.SwapTurned(d, TurnSaver.Owed(path) * 90);
            CropIfWanted();
        }
        else if (key == _shownKey && _view is { Kind: "placeholder" or "none" or "asleep" })
        {
            _view.ShowSharp(d);
            _sharpMs = _showClock.ElapsedMilliseconds;
            if (_placeholderMs > 16 || _sharpMs > (d.ViaFfmpeg ? 400 : 100))
                Log.Info($"Slow viewer: {Path.GetFileName(path)} placeholder {_placeholderMs} ms, sharp {_sharpMs} ms");
            if (d.Image == null) Log.Info($"Viewer can't open {path}: {d.Error}");
            if (d.Image == null) _cropWanted = null;
            FileOpenLog.Shown(path, d.Image == null ? "can't open" : null);
            CropIfWanted();
            if (_current is { } cur && KeyOf(cur) == key) Animate(cur, d);
            Prefetch();
            if (d.Image == null && IsPreview) CantShow?.Invoke();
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
            if (Neighbor(dir) is not { } f || !IsPicture(f) || DriveState.IsAsleep(f.FullPath)) continue;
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
            if (Held() > BudgetBytes / Sharing && k != null) _cache.Remove(k);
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
        if (_asleepPdf is { } pdf) { WakePdf(pdf); return; }
        if (_current is not { } item || _view?.Kind != "asleep" || _shownKey is not { } key) return;
        _view.Waking();
        string path = item.FullPath;
        DriveState.WhenAwake(new[] { path }, Dispatcher, () =>   // once, never re-checking
        {
            if (key != _shownKey) return;
            _showClock.Restart(); _placeholderMs = 0;   // the load's own time, not how long the card sat there
            _readInfo?.Invoke(true);
            Decode(key, path);
        });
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
        if (KeyInput.Sent) { Log.Info($"Test clipboard: copy image {Path.GetFileName(path)} (not touched)"); return; }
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
        if (IsCropping) return false;
        if (IsPdfShown) return _pdf!.Command(cmd, arg);   // the same keys: fit, 100%, zoom, turn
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
}
