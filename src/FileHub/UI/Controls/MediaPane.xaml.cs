using FileHub.Platform;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using FileHub.Core.Search;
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
        Unloaded += (_, _) => { var item = _current; Release(); _reshow = item; SetFullSpeed(false); };
        Loaded += (_, _) => { SetFullSpeed(IsFull(_state)); if (_reshow is { } i) { _reshow = null; Show(i); } };
    }

    private FileItem? _reshow;
    private static bool IsFull(ViewerState s) => s is ViewerState.Full or ViewerState.Fullscreen;

    /// <summary>Shows the header button that fits the state: Back in Full window, Expand in Split.</summary>
    public void SetState(ViewerState s)
    {
        _state = s;
        BackToFiles.Visibility = s == ViewerState.Full ? Visibility.Visible : Visibility.Collapsed;
        ExpandBtn.Visibility = s == ViewerState.Split ? Visibility.Visible : Visibility.Collapsed;
        SetFullSpeed(IsFull(s));
        _view?.SetFullscreen(s == ViewerState.Fullscreen);
        if (s == ViewerState.Closed) Release();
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
        if (item != null && _current != null && !item.IsVirtual && item.FullPath == _current.FullPath && item.ModifiedUtc == _current.ModifiedUtc) { _current = item; return; }
        _current = item;
        int v = ++_version;
        if (item == null || item.IsVirtual)
        {
            HidePicture();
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

        bool pic = IsPicture(item);
        if (pic) ShowPicture(item, props); else HidePicture();

        string path = item.FullPath; bool dir = item.IsDirectory; long mod = item.ModifiedUtc.Ticks; string ext = item.Extension;
        Task.Run(() =>
        {
            var img = pic ? null : App.Imaging.GetImage(path, dir, 256, true, mod);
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
                    if (pic) _view?.SetInfo(item.Name, merged);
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

    private static bool IsPicture(FileItem i) => !i.IsDirectory && !i.IsVirtual && !i.IsDevice && !i.InArchive && PictureDecoder.Handles(i.Extension);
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
        _view.NeedFull += LoadFull;
        _view.CopyRequested += CopyImage;
        _view.OpenWithRequested += OpenWith;
        _view.ShowInFolderRequested += () => { if (_current != null) ShowInFolderRequested?.Invoke(_current.FullPath); };
        _view.ViewRequested += ViewNow;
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
        InfoBtn.Visibility = pic && _state != ViewerState.Fullscreen ? Visibility.Visible : Visibility.Collapsed;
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
        HidePicture();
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
            case "zoom": _view.ZoomBy(arg > 0 ? arg : 1); break;
            case "info": _view.ToggleInfo(); break;
            case "copy": CopyImage(); break;
            case "view": ViewNow(); break;
            default: return false;
        }
        return true;
    }

    /// <summary>For --viewer-state.</summary>
    public Dictionary<string, object?> ViewerInfo()
    {
        var v = StageHost.Visibility == Visibility.Visible ? _view : null;
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        return new()
        {
            ["stage"] = v?.Kind ?? "none", ["decodedSize"] = v is { DecodedSize: var (dw, dh) } ? $"{dw}x{dh}" : null,
            ["trueSize"] = v is { TrueSize: var (tw, th) } ? $"{tw}x{th}" : null, ["zoom"] = v == null ? null : Math.Round(v.ZoomPercent, 1),
            ["rotation"] = v?.Rotation, ["frames"] = v?.Frames, ["error"] = v?.Error, ["infoShown"] = v?.InfoShown,
            ["prefetchCount"] = _cache.Count, ["prefetchMB"] = Math.Round(_cache.Values.Sum(d => d.Bytes) / 1048576.0, 1), ["pendingDecodes"] = _pending.Count,
            ["placeholderMs"] = _placeholderMs, ["sharpMs"] = _sharpMs, ["privateMB"] = me.PrivateMemorySize64 >> 20,
        };
    }
}
