using System.Windows;
using FileHub.Core.Search;
using FileHub.UI.Common;

namespace FileHub.UI.Controls;

// The media pane's audio player: an AudioView in the stage, beside (never sharing anything with) the picture view and the video host.
public partial class MediaPane
{
    private AudioView? _audio;

    /// <summary>An audio file is shown: the media keys (play/pause, seek, volume, mute) go to it.</summary>
    public bool IsAudioShown => _audio is { IsShown: true };

    /// <summary>Audio files the viewer plays (FileTypes' "audio" group; mpv plays every one of them).</summary>
    public static bool IsAudio(FileItem i) => !i.IsDirectory && !i.IsVirtual && !i.IsDevice && !i.InArchive && FileTypes.IsIn("audio", i.Extension);

    private void ShowAudio(FileItem item, IReadOnlyList<KeyValuePair<string, string>> props)
    {
        HidePicture();   // the picture view's state goes; the stage shows the audio view alone
        if (_audio == null)
        {
            _audio = new AudioView();
            _audio.ToolRequested += c => VideoMessage?.Invoke(new[] { c });   // previous/next go where the video's buttons do
            _audio.SoundStarted += TakeSound;
            _audio.Woke += () => _readInfo?.Invoke(true);
            // its buttons and sliders handle their own presses, so these are clicks on the view itself
            _audio.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) e.Handled = CloseAt(e.GetPosition(_audio), _audio.ActualWidth, _audio.ActualHeight); };
            StageHost.Children.Add(_audio);
        }
        if (_view != null) _view.Visibility = Visibility.Collapsed;
        _audio.Visibility = Visibility.Visible;
        StageHost.Visibility = Visibility.Visible;
        // Full window and the quick preview play at once; the side pane waits for Play unless previous/next was pressed while one played
        _audio.Show(item, props, play: AudioView.TakeContinue() || IsFull(_state) || IsPreview && !_quiet);
        LayoutStage();   // after Show: no picture Info button over an audio file
    }

    private void HideAudio()
    {
        if (_audio is not { IsShown: true } a) return;
        a.Hide();
        a.Visibility = Visibility.Collapsed;
        if (_view != null) _view.Visibility = Visibility.Visible;
    }

    /// <summary>Ctrl+Left/Right while a file plays: the next one plays too.</summary>
    public void MarkAudioStep() => _audio?.MarkStep();
}
