using System.Text.Json;
using System.Windows;
using FileHub.UI.Common;

namespace FileHub.UI.Controls;

/// <summary>Key tips on the video player's own buttons: FileHub picks each badge (from the video area's keys) and uosc draws it.</summary>
public partial class MediaPane
{
    /// <summary>A preview card's Open with or Show in folder by its key, asked of the window as its own buttons ask.</summary>
    internal bool AskWindow(string command)
    {
        if (VideoMessage == null) return false;
        VideoMessage.Invoke(new[] { command });
        return true;
    }

    /// <summary>--menu open picture|video|pdf (test mode): the shown file's right-click menu, open.</summary>
    internal void TestOpenMenu(string which)
    {
        if (which == "video") OnVideoRightClick();
        else if (which == "pdf") _pdf?.TestOpenMenu();
        else _view?.TestOpenMenu();
    }

    /// <summary>The crop key of a picture, or of a video. A video's own key is used up while it can't be cropped yet, so it
    /// never turns the frame underneath instead.</summary>
    public bool CropByKey(bool video)
    {
        if (video ? !IsVideoShown : !CanCropPicture && !(_videoAnimated && CanCropVideo)) return false;
        if (!video || CanCropVideo) StartCrop();
        return true;
    }

    /// <summary>Null unless a video plays here: its buttons are uosc's, inside mpv's window, which no badge of FileHub's can cover.</summary>
    internal IKeyTipDrawer? VideoBadges() => IsVideoShown && _videoStage == "video" && !IsCropping && Player != null ? new UoscBadges(this) : null;

    private sealed class UoscBadges(MediaPane pane) : IKeyTipDrawer
    {
        public FrameworkElement Element => pane;

        // the names are what elements\Controls.lua calls each button (FileHub's patch there)
        public IEnumerable<(string Name, string Key, Action Press)> Buttons()
        {
            var tracks = pane.Tracks();
            (string, string, Action) Send(string name, string key) => (name, key, () => pane.VideoMessage?.Invoke(new[] { name }));
            (string, string, Action) Video(string name, string key, string command) => (name, key, () => pane.VideoCommand(command));
            (string, string, Action) Uosc(string name, string key) => (name, key, () => pane.Player?.Command("script-binding", "uosc/" + name));
            yield return Send("prev", "viewerprevfile");
            yield return Video("pause", "viewerplay", "toggle");
            yield return Send("next", "viewernextfile");
            yield return Uosc("speed", "=D");
            if (tracks.Any(t => t.type == "sub")) yield return Uosc("subtitles", "=G");
            int audio = tracks.Count(t => t.type == "audio");
            if (audio > 1) yield return Uosc("audio", "=Shift+G");
            if (pane.Player?.Number("edition-list/count") > 1) yield return Uosc("editions", KeyDispatcher.None);
            if (audio > 0) yield return Video("mute", "viewermute", "mute");
            yield return ("loop-file", KeyDispatcher.None, () => pane.Player?.Command("cycle-values", "loop-file", "inf", "no"));
            if (!pane.IsPreview)
            {
                yield return Send("crop", "viewervideocrop");
                yield return Send("showinfolder", "viewerfolder");
                yield return Send("openwith", "vieweropenwith");
            }
            // filling the window, "full" is the second Back to files button
            bool full = IsFull(pane._state);
            if (full) yield return Send("back", "viewerleave");
            yield return Send("full", full ? "viewerleave" : "viewerfull");
            yield return Send("fullscreen", "viewerfullscreen");
        }

        public void Show(Dictionary<string, string>? badges)
        {
            if (pane.Player is not { } p) return;
            p.Command("script-message-to", "uosc", "filehub-badges", JsonSerializer.Serialize(badges ?? new()));
            // the bar stays up as long as its badges do
            if (badges != null) p.Command("script-message-to", "uosc", "set-min-visibility", "1", "timeline,controls");
            else ApplyVideoHud(p);
        }
    }
}
