using System.IO;
using System.Windows;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.UI.Common;

namespace FileHub.UI.Controls;

// Cropping a video: WPF can't draw over mpv's window, so the video pauses and its current frame stands in under the
// CropView; the save is a job of its own (VideoCropper) with its progress in CropProgressWindow.
public partial class MediaPane
{
    private bool _cropResume;   // it was playing when Crop was chosen

    private bool VideoReady => IsVideoShown && _videoStage is "video" or "play";
    private bool CanCropVideo => !IsPreview && VideoReady && Library.FFmpeg.Installed;

    private void StartVideoCrop()
    {
        if (VideoReady && !Library.FFmpeg.Installed) { Tell("Cropping a video needs FFmpeg: Hub → Dependencies."); return; }
        if (!CanCropVideo || _video is not { } item) return;
        var p = _videoStage == "video" ? Player : null;
        double pos = p?.Number("time-pos") ?? (_resume?.path == item.FullPath ? _resume.Value.pos : 0);
        _cropResume = p != null && p.Flag("pause") == false;
        p?.SetProperty("pause", true);
        _cropOpening = true;
        string path = item.FullPath;
        Task.Run(() => VideoStill.Read(path, pos, int.MaxValue, int.MaxValue, any: true) ?? VideoStill.Read(path, Math.Max(0, pos - 1), int.MaxValue, int.MaxValue, any: true))
            .ContinueWith(t => Dispatcher.BeginInvoke(() =>
            {
                if (!_cropOpening || _video?.FullPath != path || IsCropping) return;
                _cropOpening = false;
                if (t.Result is not { } frame) { Tell("FFmpeg can't read a frame of this video, so it can't be cropped."); return; }
                OpenCrop(item, frame, frame.PixelWidth, frame.PixelHeight, 0, false, false, VideoCropPlan.CopyOnly(path), even: true);
                if (_host is { } h && h.User == this) h.Visibility = Visibility.Hidden;
                if (_view != null) _view.Visibility = Visibility.Visible;
            }), TaskScheduler.Default);
    }

    /// <summary>Crop mode left: the player is back where it was.</summary>
    private void CropClosed()
    {
        if (_videoStage != "video" || _host is not { } h || h.User != this) return;
        h.Visibility = Visibility.Visible;
        if (_view != null) _view.Visibility = Visibility.Collapsed;
        if (_cropResume) Player?.SetProperty("pause", false);
    }

    private async void SaveVideoCrop(CropView crop, FileItem item)
    {
        var job = new VideoCropJob { Path = item.FullPath, Box = crop.UnturnedBox, Turn = crop.Rot, AsCopy = crop.AsCopy };
        var dispatcher = Dispatcher;
        CancelCrop();
        UI.Tools.CropProgressWindow.Add(job);
        var result = await VideoCropper.Start(job, p => dispatcher.Invoke(() => AskWithoutBin(p)), p => LetGoEverywhere(p, dispatcher));
        UI.Tools.CropProgressWindow.Remove(job);
        Remember(job.Path, result);
        // only where the pane still shows that file: a crop finishing later never pulls the list elsewhere
        if (result.Saved is { } saved && _current?.FullPath == job.Path) CropSaved?.Invoke(saved);
        if (result.Message != null) Tell(result.Message);
    }

    /// <summary>Every player showing the file closes it (from the job's thread); the answer reopens them where they were.</summary>
    private static Action LetGoEverywhere(string path, System.Windows.Threading.Dispatcher dispatcher)
    {
        var back = dispatcher.Invoke(() => Application.Current.Windows.OfType<Explorer.ExplorerWindow>()
            .SelectMany(w => w.Tabs).SelectMany(t => t.Pane.Viewers).Select(m => m.LetGo(path)).OfType<Action>().ToList());
        return () => dispatcher.Invoke(() => { foreach (var a in back) a(); });
    }

    private Action? LetGo(string path)
    {
        if (_video is not { } item || !item.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase)) return null;
        CancelCrop();
        var resume = VideoResume();
        HideVideo();
        _view?.ShowPlaceholder(App.Imaging.Stored(path, false, 256, item.ModifiedUtc.Ticks), null, asleep: false);
        return () =>
        {
            // still on that file: it opens again (the new one, or the old one if nothing changed) at the same place
            if (_video != null || _current is not { } now || !now.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase)) return;
            _current = null; _resume = resume;
            Show(now);
        };
    }
}
