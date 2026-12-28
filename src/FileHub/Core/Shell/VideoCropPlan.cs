using System.Globalization;
using System.IO;
using System.Text.Json;

namespace FileHub.Core.Shell;

/// <summary>What ffprobe says about a video, as far as cropping it goes.</summary>
public sealed record VideoInfo(int Index, int Width, int Height, double Sar, int Turn, string Codec, string PixelFormat,
    string Primaries, string Transfer, string Space, string Range, long BitRate, double Duration, int DolbyVisionProfile, int[] Covers)
{
    /// <summary>More than 8 bits or an HDR curve: stays 10-bit HEVC or isn't done.</summary>
    public bool Deep => PixelFormat.Contains("p10") || PixelFormat.Contains("p12") || PixelFormat.Contains("p010") || Transfer is "smpte2084" or "arib-std-b67";
    /// <summary>The frame as shown: turned upright, its pixels made square by widening.</summary>
    public double UprightSar => Turn % 180 == 0 ? Sar : 1 / Sar;
    public (int w, int h) Stored => Turn % 180 == 0 ? (Width, Height) : (Height, Width);
}

/// <summary>The plain logic of a video's crop (self-tested): reading ffprobe, which containers and encoders, how many bits,
/// and FFmpeg's arguments.</summary>
public static class VideoCropPlan
{
    private static readonly string[] Writable = { ".mp4", ".m4v", ".mov", ".mkv" };

    public static string? CopyOnly(string path) => Writable.Contains(Path.GetExtension(path).ToLowerInvariant()) ? null
        : $"FileHub can't write {Path.GetExtension(path).ToLowerInvariant()} files, so the crop is saved as an .mkv copy.";

    public static string OutExt(string path) => CopyOnly(path) == null ? Path.GetExtension(path) : ".mkv";

    internal static string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString()! : v.ToString() : "";
    internal static double D(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;

    public static VideoInfo? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        JsonElement? video = null;
        var covers = new List<int>();
        long others = 0; bool audio = false;
        foreach (var s in root.GetProperty("streams").EnumerateArray())
        {
            string type = S(s, "codec_type");
            bool cover = s.TryGetProperty("disposition", out var d) && S(d, "attached_pic") == "1";
            if (type == "video" && cover) covers.Add((int)D(S(s, "index")));
            else if (type == "video") video ??= s;
            else if (type == "audio") { audio = true; others += (long)D(S(s, "bit_rate")); }
        }
        if (video is not { } v) return null;
        var format = root.GetProperty("format");
        double duration = D(S(format, "duration"));
        double sar = S(v, "sample_aspect_ratio").Split(':') is [var a, var b] && D(a) > 0 && D(b) > 0 ? D(a) / D(b) : 1;
        int turn = 0, dovi = 0;
        if (v.TryGetProperty("side_data_list", out var sides))
            foreach (var side in sides.EnumerateArray())
            {
                if (side.TryGetProperty("rotation", out var r)) turn = ((int)Math.Round(r.GetDouble() / 90) * 90 % 360 + 360) % 360;
                if (side.TryGetProperty("dv_profile", out var p)) dovi = p.GetInt32();
            }
        long rate = (long)D(S(v, "bit_rate"));
        if (rate <= 0)
        {
            double whole = D(S(format, "bit_rate"));
            if (whole <= 0 && duration > 0) whole = D(S(format, "size")) * 8 / duration;
            rate = (long)Math.Max(whole * 0.5, whole - (others > 0 ? others : audio ? 128_000 : 0));
        }
        return new((int)D(S(v, "index")), (int)D(S(v, "width")), (int)D(S(v, "height")), sar, turn, S(v, "codec_name"), S(v, "pix_fmt"),
            S(v, "color_primaries"), S(v, "color_transfer"), S(v, "color_space"), S(v, "color_range"), rate, duration, dovi, covers.ToArray());
    }

    /// <summary>The box drawn on the shown frame (square pixels) in the upright stored pixels FFmpeg crops, even.</summary>
    public static CropBox StoredBox(CropBox shown, VideoInfo v)
    {
        var (w, h) = v.Stored;
        double sar = v.UprightSar;
        return CropMath.Even(new((int)Math.Round(shown.X / sar), shown.Y, (int)Math.Round(shown.W / sar), shown.H), w, h);
    }

    /// <summary>The cut rectangle's size once turned (only W and H mean anything).</summary>
    public static CropBox Made(CropBox box, int turn) => turn % 180 == 0 ? box : box with { W = box.H, H = box.W };

    /// <summary>The filters that turn the picture, each ending in a comma. FFmpeg has already turned a flagged video
    /// upright, so this is only the turn asked for, and the new file carries no flag.</summary>
    private static string Turning(int turn) => turn switch { 90 => "transpose=clock,", 180 => "hflip,vflip,", 270 => "transpose=cclock,", _ => "" };

    /// <summary>The encoders worth a try, best first: the graphics card's, Windows', then software.</summary>
    public static string[] Encoders(VideoInfo v)
    {
        if (v.Deep) return new[] { "hevc_nvenc", "hevc_qsv", "hevc_amf" };
        string[] h264 = { "h264_nvenc", "h264_qsv", "h264_amf", "h264_mf", "libopenh264" };
        return v.Codec == "hevc" ? new[] { "hevc_nvenc", "hevc_qsv", "hevc_amf", "hevc_mf" }.Concat(h264).ToArray() : h264;
    }

    /// <summary>A little above the original's share of the pixels; more where an older codec replaces a thriftier one.</summary>
    public static long Bits(VideoInfo v, CropBox box, string encoder)
    {
        double share = (double)box.W * box.H / ((double)v.Width * v.Height);
        bool toH264 = !encoder.StartsWith("hevc", StringComparison.Ordinal);
        double codec = toH264 && v.Codec is "hevc" or "vp9" or "av1" ? 1.6 : 1;
        return (long)Math.Max(150_000, v.BitRate * share * 1.15 * codec);
    }

    public static string PixelFormat(VideoInfo v, string encoder) => v.Deep ? "p010le"
        : encoder.EndsWith("_qsv", StringComparison.Ordinal) || encoder.EndsWith("_mf", StringComparison.Ordinal) ? "nv12" : "yuv420p";

    public static string[] EncoderArgs(string encoder, long bits, bool deep)
    {
        var a = new List<string> { "-c:v:0", encoder, "-b:v:0", bits.ToString(CultureInfo.InvariantCulture) };
        string max = (bits * 2).ToString(CultureInfo.InvariantCulture), buf = (bits * 4).ToString(CultureInfo.InvariantCulture);
        switch (encoder[(encoder.IndexOf('_') + 1)..])
        {
            case "nvenc": a.AddRange(new[] { "-preset", "p6", "-tune", "hq", "-rc", "vbr", "-spatial-aq", "1", "-maxrate:v:0", max, "-bufsize:v:0", buf }); break;
            case "qsv": a.AddRange(new[] { "-preset", "slower", "-maxrate:v:0", max, "-bufsize:v:0", buf }); break;
            case "amf": a.AddRange(new[] { "-quality", "quality", "-rc", "vbr_peak", "-maxrate:v:0", max, "-bufsize:v:0", buf }); break;
            case "mf": a.AddRange(new[] { "-rate_control", "u_vbr", "-quality", "100" }); break;
        }
        if (encoder.StartsWith("hevc", StringComparison.Ordinal)) { if (deep) a.AddRange(new[] { "-profile:v:0", "main10" }); }
        else a.AddRange(new[] { "-profile:v:0", "high" });
        return a.ToArray();
    }

    /// <summary>The whole FFmpeg run: the picture stream re-encoded, everything else copied.</summary>
    public static string[] Args(string input, string output, VideoInfo v, CropBox box, string encoder, int turn = 0)
    {
        string ext = Path.GetExtension(output).ToLowerInvariant();
        bool mp4 = ext is ".mp4" or ".m4v" or ".mov";
        var a = new List<string> { "-y", "-nostdin", "-hide_banner", "-v", "error", "-nostats", "-progress", "pipe:1", "-i", input,
            "-map", $"0:{v.Index}", "-map", "0:a?", "-map", "0:s?" };
        if (ext == ".mkv") a.AddRange(new[] { "-map", "0:t?" });
        if (mp4) foreach (var c in v.Covers) a.AddRange(new[] { "-map", $"0:{c}" });
        a.AddRange(new[] { "-map_metadata", "0", "-map_chapters", "0", "-c", "copy" });
        a.AddRange(Picture(v, box, encoder, mp4, turn: turn));
        if (ext == ".mov") a.AddRange(new[] { "-movflags", "+use_metadata_tags" });   // a phone's place and camera tags
        a.Add(output);
        return a.ToArray();
    }

    /// <summary>How the picture stream is cut and encoded again: filter, encoder, colours.</summary>
    /// <param name="first">a filter that comes before the cut ("" or ending in a comma)</param>
    internal static List<string> Picture(VideoInfo v, CropBox box, string encoder, bool mp4, string first = "", int turn = 0)
    {
        var a = new List<string> { "-filter:v:0", $"{first}crop={box.W}:{box.H}:{box.X}:{box.Y}:exact=1,{Turning(turn)}format={PixelFormat(v, encoder)}", "-fps_mode:v:0", "passthrough" };
        a.AddRange(EncoderArgs(encoder, Bits(v, box, encoder), v.Deep));
        foreach (var (flag, value) in new[] { ("-color_primaries:v:0", v.Primaries), ("-color_trc:v:0", v.Transfer), ("-colorspace:v:0", v.Space), ("-color_range:v:0", v.Range) })
            if (value.Length > 0 && value != "unknown" && value != "reserved") a.AddRange(new[] { flag, value });
        if (mp4 && encoder.StartsWith("hevc", StringComparison.Ordinal)) a.AddRange(new[] { "-tag:v:0", "hvc1" });
        return a;
    }
}
