using System.Globalization;
using System.IO;
using System.Text.Json;
using FileHub.Core.Search;

namespace FileHub.Core.Shell;

/// <summary>What ffprobe says about a video or sound file, as far as converting it goes.</summary>
internal sealed record MediaInfo(VideoInfo? Video, List<MediaStream> Streams, double Duration, string Format, double Fps, bool Interlaced, bool Phone)
{
    /// <summary>The covers count as pictures of their own, not here.</summary>
    public IEnumerable<MediaStream> Of(string type) => Streams.Where(s => s.Type == type && !s.Cover);
    /// <summary>The sound track that plays by itself.</summary>
    public MediaStream? Sound => Of("audio").FirstOrDefault(s => s.Default) ?? Of("audio").FirstOrDefault();
    /// <summary>These don't say how long they are: ffprobe guesses, or times start again in the middle.</summary>
    public bool Guessed => Format is "mp3" or "aac" or "mpeg" or "mpegts" or "mpegvideo";
}

internal sealed record MediaStream(int Index, string Type, string Codec, string Tag, int Channels, int Rate, int Bits, string Samples, double Duration, bool Default, bool Cover, string Name);

/// <summary>The plain logic of "Convert to" (self-tested): which formats a file can go to, what is copied as it is, and FFmpeg's arguments.</summary>
internal static class ConvertPlan
{
    public sealed record Format(string Ext, string Name, string Kind, string[] Same);

    /// <summary>In menu order. Same: the endings that are this format already.</summary>
    public static readonly Format[] Formats =
    {
        new("jpg", "JPEG", "picture", ["jpg", "jpeg", "jpe", "jfif"]), new("png", "PNG", "picture", ["png", "apng"]), new("webp", "WebP", "picture", ["webp"]), new("gif", "GIF", "picture", ["gif"]),
        new("mp4", "MP4", "video", ["mp4", "m4v"]),
        new("mp3", "MP3", "audio", ["mp3"]), new("flac", "FLAC", "audio", ["flac"]), new("wav", "WAV", "audio", ["wav"]), new("m4a", "AAC (.m4a)", "audio", ["m4a"]),
    };

    /// <summary>"picture", "video", "audio", or null for what can't be converted. By the ending alone.</summary>
    public static string? KindOf(string ext) => PictureDecoder.Handles(ext) ? "picture" : FileTypes.IsIn("video", ext) ? "video"
        : FileTypes.IsIn("audio", ext) && !(ext.ToLowerInvariant() is "mid" or "midi") ? "audio" : null;   // notes, not sound

    public static bool Is(string ext, Format f) => f.Same.Contains(ext, StringComparer.OrdinalIgnoreCase);

    /// <summary>What all of these can become, without what all of them already are.</summary>
    public static List<Format> For(IReadOnlyCollection<string> exts, bool ffmpeg)
    {
        exts = exts.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        bool Can(string ext, Format f) => KindOf(ext) is { } kind && (kind == f.Kind || kind == "video" && f.Kind == "audio")
            && (ffmpeg || f.Ext is "jpg" or "png" && !PictureDecoder.ViaFfmpeg(ext));
        return exts.Count == 0 ? new() : Formats.Where(f => exts.All(e => Can(e, f)) && !exts.All(e => Is(e, f))).ToList();
    }

    /// <summary>The same name with the new ending, cut where that would pass Windows' 255 characters.</summary>
    public static string Target(string path, string ext)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        int room = 254 - ext.Length;
        if (stem.Length > room) stem = stem[..(char.IsHighSurrogate(stem[room - 1]) ? room - 1 : room)];
        return Path.GetDirectoryName(path)!.TrimEnd('\\') + "\\" + stem + "." + ext;
    }

    // ------------------------------------------------------------------ sound and video

    public static MediaInfo Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        static string S(JsonElement e, string n) => VideoCropPlan.S(e, n);
        static int I(JsonElement e, string n) => (int)VideoCropPlan.D(VideoCropPlan.S(e, n));
        static JsonElement Tags(JsonElement e) => e.TryGetProperty("tags", out var t) ? t : e;
        var streams = new List<MediaStream>();
        double fps = 0; bool interlaced = false;
        foreach (var s in doc.RootElement.GetProperty("streams").EnumerateArray())
        {
            s.TryGetProperty("disposition", out var d);
            bool Flag(string n) => d.ValueKind == JsonValueKind.Object && S(d, n) == "1";
            var tags = Tags(s);
            double lasts = VideoCropPlan.D(S(s, "duration"));
            if (lasts <= 0 && S(tags, "DURATION") is { Length: > 8 } t && TimeSpan.TryParse(t[..Math.Min(t.Length, 16)], CultureInfo.InvariantCulture, out var time)) lasts = time.TotalSeconds;   // Matroska's own, in nanoseconds
            string type = S(s, "codec_type");
            streams.Add(new(I(s, "index"), type, S(s, "codec_name"), S(s, "codec_tag_string"), I(s, "channels"), I(s, "sample_rate"),
                I(s, "bits_per_raw_sample") is > 0 and var raw ? raw : I(s, "bits_per_sample"), S(s, "sample_fmt"), lasts, Flag("default"), Flag("attached_pic"),
                S(tags, "title") is { Length: > 0 } title ? title : S(tags, "filename") is { Length: > 0 } file ? file : S(tags, "language")));
            if (type != "video" || fps > 0 || Flag("attached_pic")) continue;
            if (S(s, "avg_frame_rate").Split('/') is [var a, var b] && VideoCropPlan.D(b) > 0) fps = VideoCropPlan.D(a) / VideoCropPlan.D(b);
            interlaced = S(s, "field_order") is "tt" or "bb" or "tb" or "bt";
        }
        var format = doc.RootElement.GetProperty("format");
        return new(VideoCropPlan.Parse(json), streams, VideoCropPlan.D(S(format, "duration")), S(format, "format_name"), fps, interlaced,
            format.TryGetProperty("tags", out var all) && all.EnumerateObject().Any(p => p.Name.StartsWith("com.apple.quicktime.", StringComparison.Ordinal)));
    }

    private static readonly HashSet<string> Lossless = new() { "flac", "alac", "ape", "wavpack", "tta", "truehd", "mlp", "wmalossless", "tak", "shorten" };

    /// <summary>The samples' real depth: 16 for sound from a lossy format (it has none), 32 for whole numbers that size, 0 for fractions.</summary>
    internal static int Depth(MediaStream a) => a.Codec.StartsWith("pcm_f", StringComparison.Ordinal) ? 0
        : !a.Codec.StartsWith("pcm_", StringComparison.Ordinal) && !Lossless.Contains(a.Codec) ? 16
        : a.Bits > 0 ? a.Bits : a.Samples.StartsWith("s32", StringComparison.Ordinal) ? 24 : 16;

    /// <summary>The highest rate the format takes that isn't above the source's (never upsampled), in its own family where there is one: 88.2 kHz → 44.1, not 48.</summary>
    internal static int Rate(int from, int[] takes)
    {
        var fit = takes.Where(r => r <= from).ToList();
        return from <= 0 || fit.Count == 0 || fit.Contains(from) ? from : fit.Where(r => from % r == 0).DefaultIfEmpty(fit.Max()).Max();
    }

    private static readonly int[] Mp3Rates = { 8000, 11025, 12000, 16000, 22050, 24000, 32000, 44100, 48000 };
    private static readonly int[] AacRates = { 7350, 8000, 11025, 12000, 16000, 22050, 24000, 32000, 44100, 48000, 64000, 88200, 96000 };

    private static string N(long n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>The encoder for one sound track; <paramref name="k"/> says which of the output's tracks it is.</summary>
    private static List<string> Encoder(MediaStream a, string ext, int k)
    {
        var o = new List<string>();
        void Set(string name, string value) { o.Add($"-{name}:a:{k}"); o.Add(value); }
        int depth = Depth(a), rate = ext switch { "mp3" => Rate(a.Rate, Mp3Rates), "m4a" => Rate(a.Rate, AacRates), _ => a.Rate }, most = ext == "mp3" ? 2 : ext == "wav" ? int.MaxValue : 8;
        switch (ext)
        {
            case "mp3": Set("c", "libmp3lame"); Set("q", "0"); break;
            case "m4a": Set("c", "aac"); Set("b", N(1000 * Math.Max(256, 80 * Math.Min(a.Channels, most)))); break;   // 256k, and as much a channel for surround
            case "flac": Set("c", "flac"); Set("sample_fmt", depth is > 0 and <= 16 ? "s16" : "s32"); break;   // (s32 is written as 24 bits, the most FLAC players take)
            default: Set("c", depth switch { 0 => "pcm_f32le", <= 16 => "pcm_s16le", <= 24 => "pcm_s24le", _ => "pcm_s32le" }); break;
        }
        if (rate != a.Rate) Set("ar", N(rate));
        if (a.Channels > most) Set("ac", N(most));
        return o;
    }

    /// <summary>The track is this format already, so it's copied.</summary>
    internal static bool Copies(MediaStream a, string ext) => ext switch
    {
        "mp3" => a.Codec == "mp3", "flac" => a.Codec == "flac", "m4a" => a.Codec == "aac",
        _ => a.Codec is "pcm_s16le" or "pcm_s24le" or "pcm_s32le" or "pcm_f32le" or "pcm_f64le" or "pcm_u8",
    };

    private static List<string> Start(string input) => new() { "-y", "-nostdin", "-hide_banner", "-v", "error", "-nostats", "-progress", "pipe:1", "-i", input };

    public static List<string> SoundArgs(string input, string output, MediaInfo m, MediaStream a, string ext)
    {
        var o = Start(input);
        o.AddRange(["-map", $"0:{a.Index}"]);
        if (ext != "wav")
        {
            int k = 0;
            foreach (var c in m.Streams.Where(s => s.Cover)) o.AddRange(["-map", $"0:{c.Index}", $"-c:v:{k}", c.Codec is "mjpeg" or "png" ? "copy" : "mjpeg", $"-disposition:v:{k++}", "attached_pic"]);
        }
        o.AddRange(["-map_metadata", "0"]);
        if (m.Format == "ogg") o.AddRange(["-map_metadata:g", $"0:s:{a.Index}"]);   // Ogg and Opus keep their tags with the sound
        o.AddRange(Copies(a, ext) ? ["-c:a", "copy"] : Encoder(a, ext, 0));
        o.AddRange(ext switch { "mp3" => ["-id3v2_version", "3", "-f", "mp3"], "m4a" => ["-f", "ipod"], "wav" => ["-rf64", "auto", "-f", "wav"], _ => new[] { "-f", ext } });   // (Windows reads ID3 2.3, not 2.4)
        o.Add(output);
        return o;
    }

    /// <summary>Whether an MP4 can take the picture as it is and players show it.</summary>
    internal static bool Copies(VideoInfo v) => v.Codec is "av1" || v.Codec is "h264" && v.PixelFormat is "yuv420p" or "yuvj420p" || v.Codec is "hevc" && v.PixelFormat is "yuv420p" or "yuvj420p" or "yuv420p10le";
    /// <summary>MP4 can hold it, though few players show it: better than refusing.</summary>
    internal static bool Holds(VideoInfo v) => v.Codec is "h264" or "hevc" or "av1";

    private static bool IsText(MediaStream s) => s.Codec is "subrip" or "srt" or "ass" or "ssa" or "webvtt" or "mov_text" or "text";

    /// <summary>The bit rate to encode from: never more than half a bit a pixel, or raw and editing formats would come out as big as they were.</summary>
    internal static VideoInfo Sane(MediaInfo m) => m.Video! with { BitRate = Math.Min(m.Video.BitRate, (long)Math.Max(2_000_000, 0.5 * m.Video.Width * m.Video.Height * (m.Fps is > 0 and < 250 ? m.Fps : 30))) };

    /// <param name="encoder">null: the picture is copied</param>
    public static List<string> Mp4Args(string input, string output, MediaInfo m, CropBox box, string? encoder)
    {
        var v = Sane(m);
        var o = Start(input);
        o.AddRange(["-map", $"0:{v.Index}"]);
        var sounds = m.Of("audio").ToList();
        foreach (var s in sounds.Concat(m.Of("subtitle").Where(IsText)).Concat(m.Streams.Where(s => s.Cover && s.Codec is "mjpeg" or "png"))) o.AddRange(["-map", $"0:{s.Index}"]);
        o.AddRange(["-map_metadata", "0", "-map_chapters", "0", "-c", "copy", "-c:s", "mov_text"]);
        if (encoder != null) o.AddRange(VideoCropPlan.Picture(v, box, encoder, mp4: true, m.Interlaced ? "bwdif=mode=send_frame:deint=interlaced," : ""));
        else if (v.Codec == "hevc") o.AddRange(["-tag:v:0", "hvc1"]);   // Apple's players want that name
        for (int k = 0; k < sounds.Count; k++) if (sounds[k].Codec is not ("aac" or "mp3" or "ac3" or "eac3" or "alac")) o.AddRange(Encoder(sounds[k], "m4a", k));
        if (m.Phone) o.AddRange(["-movflags", "+use_metadata_tags"]);   // a phone's place and camera
        o.AddRange(["-f", "mp4", output]);
        return o;
    }

    /// <summary>What an MP4 can't hold, in the owner's words.</summary>
    public static List<string> LeftOut(MediaInfo m)
    {
        var o = new List<string>();
        void Say(string one, string many, IEnumerable<MediaStream> of)
        {
            var all = of.ToList();
            if (all.Count > 0) o.Add((all.Count == 1 ? one : $"{all.Count} {many}") + (string.Join(", ", all.Select(s => s.Name).Where(n => n.Length > 0 && n != "und").Distinct()) is { Length: > 0 } names ? $" ({names})" : ""));
        }
        Say("subtitles that are pictures", "subtitles that are pictures", m.Of("subtitle").Where(s => !IsText(s)));
        Say("a second picture track", "more picture tracks", m.Of("video").Skip(1));
        Say("an attached file", "attached files", m.Of("attachment").Where(s => s.Codec is not ("ttf" or "otf")));   // fonts only serve subtitles, which become plain text
        Say("a data track", "data tracks", m.Of("data").Where(s => s.Tag is not ("tmcd" or "mebx")));   // time codes and phones' notes to themselves: nobody would miss them
        if (m.Video?.DolbyVisionProfile > 0) o.Add("Dolby Vision's extra layer (it plays as normal HDR)");
        return o;
    }
}
