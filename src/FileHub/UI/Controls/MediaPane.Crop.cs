using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.Platform;

namespace FileHub.UI.Controls;

// Crop mode: the CropView over the stage, saving, and what Alt+Z takes back.
public partial class MediaPane
{
    private CropView? _crop;
    private bool _cropOpening;
    public bool IsCropping => _crop != null;
    /// <summary>A crop was saved (the new file, or the replaced one): the list selects it.</summary>
    public event Action<string>? CropSaved;

    private bool CanCropPicture => !IsPreview && _current is { } i && IsPicture(i) && _video == null && _view != null
        && (_view.Kind is "sharp" or "full" && _view.Frames <= 1 || _view.Kind is "placeholder" or "none" && PictureDecoder.IsRaw(i.Extension) && (_shownKey == null || !_pending.ContainsKey(_shownKey)));

    /// <summary>A file the list's right-click menu offers Crop for.</summary>
    public static bool CanCrop(UI.Common.FileItem i) => IsPicture(i) || IsVideo(i);

    private string? _cropWanted;

    /// <summary>Crop chosen in the file list: it starts once the picture, or the video's first frame, is there.</summary>
    public void CropWhenShown(string path)
    {
        // already shown and it can't be opened: nothing to wait for
        if (_current?.FullPath == path && (_video != null ? _videoStage is "error" or "stopped" : _view?.Error != null)) return;
        _cropWanted = path; CropIfWanted();
    }

    private void CropIfWanted()
    {
        if (_cropWanted == null || _current?.FullPath != _cropWanted) return;
        if (!(IsVideoShown ? VideoReady : Animated || CanCropPicture)) return;
        _cropWanted = null;
        Dispatcher.BeginInvoke(StartCrop);   // after what's being shown now is done (it can ask or say something)
    }

    private bool Animated => _videoAnimated || _video == null && _view is { Kind: "sharp", Frames: > 1 };

    /// <summary>Crop: the shown picture goes to fit under the rectangle. A sleeping drive's picture is viewed first.</summary>
    public void StartCrop()
    {
        if (IsPreview || IsCropping || _cropOpening || _current is not { } item) return;
        if (IsVideoShown) { StartVideoCrop(); return; }
        if (Animated) { Tell("Animated pictures can't be cropped."); return; }
        if (!CanCropPicture) return;
        // a turn still to be written goes first: the crop is of the file as it then is
        if (TurnSaver.Waiting(item.FullPath)) { _cropWanted = item.FullPath; TurnSaver.Flush(); return; }
        var view = _view!;
        var (rot, flipX, flipY) = view.Turn;
        if (view.Kind is "sharp" or "full" && !PictureDecoder.IsRaw(item.Extension))
        {
            var (w, h) = view.TrueSize;
            OpenCrop(item, view.Source!, w, h, rot, flipX, flipY, Cropper.CopyOnly(item.FullPath), even: false);
            return;
        }
        // camera RAW shows the JPEG stored in it: a crop is of the real pixels, from Windows' codec for it, where there is one
        _cropOpening = true;
        string path = item.FullPath; int side = TargetSide();
        Task.Run(() => Cropper.Preview(path, side)).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            _cropOpening = false;
            if (_current?.FullPath != path) return;
            if (t.Exception != null) Tell("FileHub can't decode this RAW file, so it can't be cropped.\n" + t.Exception.InnerException?.Message);
            else OpenCrop(item, t.Result.frame, t.Result.w, t.Result.h, rot, flipX, flipY, Cropper.CopyOnly(path), even: false);
        }), TaskScheduler.Default);
    }

    private void OpenCrop(UI.Common.FileItem item, BitmapSource frame, int w, int h, int rot, bool flipX, bool flipY, string? copyOnly, bool even)
    {
        SnapCancel();
        var crop = new CropView(frame, w, h, rot, flipX, flipY, copyOnly, AppSettings.Current.Viewer.CropSaveAsCopy, even);
        crop.CancelRequested += CancelCrop;
        crop.SaveRequested += SaveCrop;
        _crop = crop; _cropItem = item;
        StageHost.Children.Add(crop);
        Panel.SetZIndex(crop, 10);
        crop.Loaded += (_, _) => { if (!App.TestMode) crop.Focus(); };
    }

    private UI.Common.FileItem? _cropItem;

    /// <summary>Leaves crop mode without saving (a save already running finishes).</summary>
    public void CancelCrop()
    {
        _cropOpening = false;
        if (_crop is not { } crop) return;
        bool keys = crop.IsKeyboardFocusWithin;
        _crop = null; _cropItem = null;
        StageHost.Children.Remove(crop);
        CropClosed();
        if (keys) Focus();
    }

    private async void SaveCrop()
    {
        if (_crop is not { Saving: false } crop || _cropItem is not { } item) return;
        if (!crop.Forced && AppSettings.Current.Viewer.CropSaveAsCopy != crop.AsCopy)
        {
            AppSettings.Current.Viewer.CropSaveAsCopy = crop.AsCopy;
            AppSettings.Current.Save();
        }
        if (crop.IsWhole && crop.Rot == 0 && !crop.FlipX && !crop.FlipY) { CancelCrop(); return; }   // nothing to save
        if (IsVideo(item)) { SaveVideoCrop(crop, item); return; }
        string path = item.FullPath;
        crop.Busy("Saving…");
        var plan = new Cropper.Plan(path, crop.Box, crop.Rot, crop.FlipX, crop.FlipY, crop.AsCopy);
        var result = await Cropper.Start(plan, p => Dispatcher.Invoke(() => AskWithoutBin(p)));
        Remember(path, result);
        if (result.Saved is { } saved)
        {
            if (_crop == crop) { CancelCrop(); CropSaved?.Invoke(saved); }
            if (result.Message != null) Tell(result.Message);
        }
        else
        {
            if (_crop == crop) crop.Busy(null);
            Tell(result.Message ?? "The crop couldn't be saved.");
        }
    }

    /// <summary>For Alt+Z: a copy goes to the Recycle Bin; a replaced file makes way for its original from there.</summary>
    internal static void Remember(string path, CropResult r)
    {
        if (r.Saved is not { } saved) return;
        string name = Path.GetFileName(path);
        if (!saved.Equals(path, StringComparison.OrdinalIgnoreCase))
            ActionHistory.Add($"Cropped a copy of \"{name}\": {Path.GetFileName(saved)}", h => File.Exists(saved) && FileOperations.Delete(h, new[] { saved }));
        else
            ActionHistory.Add($"Cropped \"{name}\"", r.Original is not { } original ? null
                : h => File.Exists(original.DataPath) && (!File.Exists(path) || FileOperations.Delete(h, new[] { path })) && RecycleBin.Restore(new[] { original }) == 1);
    }

    private static bool _testWithoutBin;

    private bool AskWithoutBin(string path)
    {
        string text = $"\"{Path.GetFileName(path)}\" can't go to the Recycle Bin here, so replacing it can't be undone.\n\nReplace it anyway? (No keeps the original.)";
        if (App.TestMode) { Log.Info($"Test crop question (answered {_testWithoutBin}): {text}"); return _testWithoutBin; }
        return (Window.GetWindow(this) is { } w   // none once its tab is closed or behind another
            ? MessageBox.Show(w, text, "Crop", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
            : MessageBox.Show(text, "Crop", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)) == MessageBoxResult.Yes;
    }

    internal static void Tell(string message)
    {
        if (App.TestMode) { Log.Info("Test crop message: " + message); return; }
        MessageBox.Show(message, "Crop", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>A key while cropping: Enter saves and Esc cancels; the viewer's other keys (stepping, zoom, turning, play)
    /// do nothing. True when used. Tab and Space stay the bar's.</summary>
    public bool CropKey(string gesture, bool viewerHasKeys)
    {
        if (_crop is not { } crop || !(viewerHasKeys || crop.IsKeyboardFocusWithin || IsFull(_state))) return false;
        if (gesture == "Esc") { if (!crop.Saving) CancelCrop(); return true; }
        if (gesture == "Enter") { if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.ButtonBase) return false; SaveCrop(); return true; }
        return gesture is not ("Tab" or "Shift+Tab" or "Space") && FileHub.Core.Keys.ActionTable.IsMediaGesture(gesture);
    }

    /// <summary>--viewer crop start|save|cancel|copy=0|box=x,y,w,h|drag=fx0,fy0,fx1,fy1|turn=90|-90|nobin=1|encoder=name|stop.</summary>
    internal void CropTest(string what)
    {
        var (cmd, arg) = what.Split('=', 2) is [var c, var a] ? (c, a) : (what, "");
        var n = (cmd == "encoder" ? "" : arg).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
        switch (cmd)
        {
            case "start": StartCrop(); break;
            case "save": SaveCrop(); break;
            case "cancel": CancelCrop(); break;
            case "copy": _crop?.TestCopy(n[0] != 0); break;
            case "box": _crop?.SetBox(new((int)n[0], (int)n[1], (int)n[2], (int)n[3])); break;
            case "drag": _crop?.TestDrag(n[0], n[1], n[2], n[3]); break;
            case "turn": _crop?.Turn((int)n[0]); break;
            case "nobin": _testWithoutBin = n[0] != 0; break;
            case "encoder": VideoCropper.TestEncoder = arg.Length > 0 ? arg : null; break;
            case "stop": UI.Tools.CropProgressWindow.CancelFirst(); break;
        }
        Log.Info($"Test viewer crop {what}: {(IsCropping ? "cropping" : "not cropping")}");
    }
}
