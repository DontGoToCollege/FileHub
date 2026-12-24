using System.Windows;
using FileHub.Core.Search;
using FileHub.UI.Common;

namespace FileHub.UI.Controls;

/// <summary>The media pane inside a quick preview card: no header, no details under what's shown, plays at once, and nothing in it edits the file.</summary>
public partial class MediaPane
{
    public bool IsPreview { get; private set; }
    private bool _quiet;    // the second of two side by side: its video starts muted, its sound waits for Play
    private bool _plain;    // the next Show is the details, whatever the file is

    /// <summary>The picture or video turned out not to be one that can be shown: the card shows its details instead of an error page.</summary>
    public event Action? CantShow;

    public void AsPreview(bool quiet)
    {
        IsPreview = true; _quiet = quiet;
        NameText.Visibility = TypeText.Visibility = Visibility.Collapsed;   // the card's own header says them
        Body.MaxWidth = 560;
        SetState(ViewerState.Split);
    }

    /// <summary>The details alone (the file is gone, or can't be shown).</summary>
    public void ShowDetails(FileItem item)
    {
        _plain = true; _current = null;
        Show(item);
    }

    /// <summary>A quick preview opens over this pane: its player goes (its window would be drawn over the card), leaving the
    /// frame it was at and Play.</summary>
    internal void GiveUpPlayer()
    {
        if (_videoStage == "waking") { _videoStage = "asleep"; _current = null; return; }   // doesn't start over the card once the drive is up; Play is back after it
        if (_host is not { } h || h.User != this || _video == null) return;
        if (_videoAnimated) _current = null;   // shown again, moving, when the preview has closed
        LostVideo(h);
        h.User = null;
        h.Player.Showing = false; h.Player.Stop();
        h.Visibility = Visibility.Hidden;
    }

    /// <summary>What the name index knows about a folder; nothing is read from the disk. Null: it isn't in the index.</summary>
    private static Dictionary<string, string>? IndexedContents(string path)
    {
        var index = App.Index.Index;
        int id = index.FindDirectory(path);
        if (id < 0) return null;
        var (bytes, files, folders) = index.SubtreeTotals(new[] { id });
        return new() { ["Size"] = $"{SizeRange.Format(bytes)} ({bytes:N0} bytes)", ["Contains"] = $"{files:N0} file{(files == 1 ? "" : "s")}, {folders:N0} folder{(folders == 1 ? "" : "s")}" };
    }
}
