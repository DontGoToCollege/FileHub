using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Media.Imaging;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>A video's own frame, read by FFmpeg: the stand-in on screen until mpv shows its first one.</summary>
public static class VideoStill
{
    /// <summary>FFmpeg's arguments: the frame <paramref name="pos"/> seconds in, upright, square pixels, no larger than
    /// the box (never enlarged: WPF does that), as a BMP on stdout.</summary>
    public static string[] Args(string path, double pos, int maxW, int maxH)
    {
        var a = new List<string> { "-nostdin", "-hide_banner", "-v", "info", "-nostats" };   // info: its stream line says whether it's HDR
        if (pos > 0) a.AddRange(new[] { "-ss", pos.ToString("0.###", CultureInfo.InvariantCulture) });
        a.AddRange(new[] { "-i", path, "-map", "0:V:0", "-frames:v", "1",
            "-vf", $"scale=iw*sar:ih,scale=w='min(iw,{maxW})':h='min(ih,{maxH})':force_original_aspect_ratio=decrease,setsar=1",
            "-f", "image2pipe", "-c:v", "bmp", "-" });
        return a.ToArray();
    }

    /// <summary>FFmpeg's log shows a PQ or HLG video stream: mpv tone-maps those, a plain frame would change colour under it.</summary>
    public static bool IsHdr(string log) => log.Split('\n').Any(l => l.Contains("Video:") && (l.Contains("smpte2084") || l.Contains("arib-std-b67")));

    /// <summary>The frame, or null (a sleeping drive, HDR, no FFmpeg, a file it can't read, over 3 s). Blocks: call it off the UI thread.</summary>
    /// <param name="any">HDR too, and longer to wait: a frame to draw a crop on, not to stand in for mpv.</param>
    public static BitmapSource? Read(string path, double pos, int maxW, int maxH, bool any = false)
    {
        if (DriveState.IsAsleep(path) || Library.FFmpeg.MainPath is not { } ffmpeg) return null;   // never wakes a drive, however long it waited its turn
        try
        {
            var psi = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in Args(path, pos, maxW, maxH)) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var ms = new MemoryStream();
            var copy = p.StandardOutput.BaseStream.CopyToAsync(ms);
            var log = p.StandardError.ReadToEndAsync();
            if (!copy.Wait(any ? 20_000 : 3000) || !p.WaitForExit(1000)) { try { p.Kill(true); } catch { } return null; }
            if (p.ExitCode != 0 || ms.Length == 0 || !any && IsHdr(log.Result)) return null;
            ms.Position = 0;
            var frame = BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            frame.Freeze();
            return frame;
        }
        catch (Exception e) { Log.Warn("Video frame for " + path + ": " + e.Message); return null; }
    }
}
