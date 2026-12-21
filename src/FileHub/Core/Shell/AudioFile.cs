using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>What the media viewer's audio player reads from an audio file besides the sound: its cover art (the picture
/// embedded in the file, through FileHub's FFmpeg, else a cover picture in its folder) and its times as text.</summary>
public static class AudioFile
{
    /// <summary>The pictures music folders keep their album cover in, best first.</summary>
    public static readonly string[] CoverNames = { "cover.jpg", "folder.jpg", "front.jpg", "albumart.jpg", "cover.png", "folder.png", "front.png" };

    /// <summary>"0:05", "12:34", "1:02:03"; anything not a time (NaN, negative) is 0:00.</summary>
    public static string FormatTime(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) seconds = 0;
        long s = (long)Math.Floor(seconds);
        return s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
    }

    /// <summary>The cover at up to <paramref name="size"/> px and where it came from ("embedded", "folder"), or null. Reads
    /// the file and its folder: never on the UI thread, never on a sleeping drive.</summary>
    public static (BitmapSource? art, string from) Cover(string path, int size)
    {
        try
        {
            if (Embedded(path, size) is { } b) return (b, "embedded");
            if (Path.GetDirectoryName(path) is { } dir)
                foreach (var name in CoverNames)
                {
                    string f = Path.Combine(dir, name);
                    if (File.Exists(f) && PictureDecoder.Decode(f, size, CancellationToken.None).Image is { } c) return (c, "folder");
                }
        }
        catch (Exception e) { Log.Warn("Audio cover for " + path + ": " + e.Message); }
        return (null, "none");
    }

    /// <summary>The file's attached picture (ID3 APIC, FLAC PICTURE, MP4 covr), decoded by FFmpeg; null without one or without FFmpeg.</summary>
    private static BitmapSource? Embedded(string path, int size)
    {
        if (Library.FFmpeg.MainPath is not { } ffmpeg) return null;
        var psi = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        // v (not V): the attached picture is a video stream marked as one
        foreach (var a in new[] { "-nostdin", "-hide_banner", "-v", "error", "-i", path, "-map", "0:v:0", "-frames:v", "1",
                     "-vf", $"scale={size}:{size}:force_original_aspect_ratio=decrease", "-f", "image2pipe", "-c:v", "png", "-" })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var ms = new MemoryStream();
        var copy = p.StandardOutput.BaseStream.CopyToAsync(ms);
        _ = p.StandardError.ReadToEndAsync();   // drained, or a chatty FFmpeg would block
        if (!p.WaitForExit(10_000)) { try { p.Kill(true); } catch { } return null; }
        copy.Wait(2000);
        if (p.ExitCode != 0 || ms.Length == 0) return null;   // no picture in it: not news
        ms.Position = 0;
        var frame = BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        frame.Freeze();
        return frame;
    }

    /// <summary>A stored thumbnail's bytes (thumbs.db) as a picture; null if they don't decode.</summary>
    public static BitmapSource? FromBytes(byte[] data)
    {
        try
        {
            var frame = BitmapFrame.Create(new MemoryStream(data), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            frame.Freeze();
            return frame;
        }
        catch { return null; }
    }
}
