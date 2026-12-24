using System.IO;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>Converts one video or sound file with FileHub's FFmpeg: to MP4 (streams that fit are copied, the rest encoded as a crop does), or its
/// sound to MP3, FLAC, WAV or AAC. The new file is checked: right length, and its end decodes.</summary>
internal static class ConvertMedia
{
    /// <summary>Writes <paramref name="part"/>; the answer is what's good to know about it (null: nothing). Throws with the reason when it can't.</summary>
    /// <param name="done">the share that's done, 0 to 1; never goes back</param>
    public static string? Write(FileJob job, string path, string ext, string part, Action<double> done)
    {
        var ct = job.Token;
        if (VideoCropper.ProbeText(path, ct) is not { } json) { ct.ThrowIfCancellationRequested(); throw new InvalidDataException("It's damaged, or FFmpeg can't read this kind."); }
        var m = ConvertPlan.Parse(json);
        if (ext != "mp4") return Sound(job, path, ext, part, m, done);
        if (m.Video == null) throw new InvalidDataException("There's no picture in it.");
        VideoCropper.One.Wait(ct);
        try { return Mp4(job, path, part, m, done); }
        finally { VideoCropper.One.Release(); }
    }

    private static string? Sound(FileJob job, string path, string ext, string part, MediaInfo m, Action<double> done)
    {
        if (m.Sound is not { } a) throw new InvalidDataException("There's no sound in it.");
        double lasts = a.Duration > 0 ? a.Duration : m.Duration;
        var (error, wrote, log) = Run(job, ConvertPlan.SoundArgs(path, part, m, a, ext), lasts, done);
        if (error != null) throw new IOException(error);
        if (VideoCropper.ProbeText(part, job.Token) is not { } json || ConvertPlan.Parse(json) is not { Sound: not null } now) throw NotRight(job, "it can't be read");
        if (m.Guessed) lasts = wrote;
        // where only the whole video's length is known, its sound may well be shorter
        if (lasts > 0 && now.Duration > 0 && (Math.Abs(now.Duration - lasts) is var off && off > Math.Max(1.5, lasts * 0.01)) && !(a.Duration <= 0 && m.Video != null && Math.Abs(now.Duration - wrote) < 1.5))
            throw NotRight(job, $"it lasts {now.Duration:0.#} s instead of {lasts:0.#} s. The original may be damaged");
        var (code, _, says) = VideoCropper.Tool("ffmpeg.exe", ["-nostdin", "-v", "error", "-sseof", "-3", "-i", part, "-map", "0:a:0", "-f", "null", "-"], job.Token, job: job);
        if (code != 0) throw NotRight(job, "its end doesn't decode: " + says.Trim());
        int more = m.Of("audio").Count() - 1;
        return Join(log, more > 0 ? $"only one of its {more + 1} sound tracks is in it{(a.Name.Length > 0 && a.Name != "und" ? $" ({a.Name})" : "")}" : null, CutOff(path) ? "the file ends before its sound should; what's there is in the new one" : null);
    }

    /// <summary>A WAV shorter than it says it is: FFmpeg takes what's there without a word. (0 and the highest number mean "not known".)</summary>
    private static bool CutOff(string path)
    {
        using var f = File.OpenRead(path);
        var b = new byte[8];
        return f.ReadAtLeast(b, 8, false) == 8 && b.AsSpan(0, 4).SequenceEqual("RIFF"u8) && BitConverter.ToUInt32(b, 4) is not (0 or uint.MaxValue) and var size && size + 7L > f.Length;
    }

    private static string? Mp4(FileJob job, string path, string part, MediaInfo m, Action<double> done)
    {
        var ct = job.Token;
        var v = ConvertPlan.Sane(m);
        if (v.DolbyVisionProfile == 5) throw new InvalidDataException("This is a Dolby Vision video that only Dolby Vision players show in the right colours, so it can't be converted.");
        string? why = null, log = null;

        bool Try(string? encoder)
        {
            // copied: as it's stored; encoded: upright, even
            var box = encoder == null ? new CropBox(0, 0, v.Width, v.Height) : CropMath.Even(new(0, 0, v.Stored.w, v.Stored.h), v.Stored.w, v.Stored.h);
            (why, double wrote, log) = Run(job, ConvertPlan.Mp4Args(path, part, m, box, encoder), v.Duration, done);
            if (why != null) return false;
            if (VideoCropper.Check(part, m.Guessed ? v with { Duration = wrote } : v, box, ct) is { } bad) { why = NotRight(job, bad).Message; return false; }
            if (VideoCropper.ProbeText(part, ct) is not { } json || ConvertPlan.Parse(json).Of("audio").Count() != m.Of("audio").Count()) { why = NotRight(job, "a sound track is missing").Message; return false; }
            Log.Info($"Convert: {Path.GetFileName(path)} to MP4, picture {(encoder == null ? "copied" : $"with {encoder} at {VideoCropPlan.Bits(v, box, encoder) / 1000} kb/s")}");
            return true;
        }
        Exception Failed() { ct.ThrowIfCancellationRequested(); return new IOException(why); }

        string? Note() => Join(log, ConvertPlan.LeftOut(m) is { Count: > 0 } left ? "an MP4 can't hold " + string.Join(", ", left) : null);
        if (ConvertPlan.Copies(v))
        {
            if (Try(null)) return Note();
            ct.ThrowIfCancellationRequested();
            if (why == CropFiles.Why(Full)) throw Failed();
            Log.Info($"Convert: {path} can't be copied into an MP4, so it's encoded: {why}");
        }
        var even = CropMath.Even(new(0, 0, v.Stored.w, v.Stored.h), v.Stored.w, v.Stored.h);
        string? chosen = (VideoCropper.TestEncoder is { } only ? new[] { only } : VideoCropPlan.Encoders(v)).FirstOrDefault(e => VideoCropper.Works(e, v, even, ct));
        if (chosen == null)
        {
            if (!ConvertPlan.Copies(v) && ConvertPlan.Holds(v) && Try(null)) return Note();
            ct.ThrowIfCancellationRequested();
            throw new IOException(why ?? (v.Deep ? "This is an HDR or 10-bit video, and this PC has no encoder that keeps it that way. Converting it would wash out its colours, so it wasn't done."
                : "No video encoder works on this PC for this size."));
        }
        return Try(chosen) ? Note() : throw Failed();
    }

    private static readonly IOException Full = new("", unchecked((int)0x80070070));

    /// <summary>One FFmpeg run: why it failed (null: it didn't), how many seconds it wrote, and what it met on the way.</summary>
    private static (string? error, double wrote, string? log) Run(FileJob job, List<string> args, double lasts, Action<double> done)
    {
        double wrote = 0;
        var (code, _, says) = VideoCropper.Tool("ffmpeg.exe", args, job.Token, line =>
        {
            if (!line.StartsWith("out_time_us=", StringComparison.Ordinal) || !long.TryParse(line[12..], out long us)) return;
            wrote = us / 1e6;
            if (lasts > 0) done(Math.Clamp(wrote / lasts, 0, 1));
        }, job);
        job.Token.ThrowIfCancellationRequested();
        if (code != 0) return (Why(says, code), wrote, null);
        return (null, wrote, says.Contains("Error submitting packet to decoder", StringComparison.Ordinal) ? "parts of it are damaged; what could be read is in the new file" : null);
    }

    /// <summary>FFmpeg's complaint, short.</summary>
    internal static string Why(string says, int code) => says.Contains("No space left on device", StringComparison.Ordinal) ? CropFiles.Why(Full)
        : says.Contains("Permission denied", StringComparison.Ordinal) ? "Windows refused access." : "FFmpeg couldn't convert it: " + (says.Trim().Split('\n').LastOrDefault()?.Trim() is { Length: > 0 } last ? last : $"exit code {code}");

    private static InvalidDataException NotRight(FileJob job, string what) { job.Token.ThrowIfCancellationRequested(); return new($"The new file didn't pass the check, so it wasn't kept: {what.TrimEnd('.')}."); }

    private static string? Join(params string?[] notes) => string.Join("; ", notes.Where(n => n != null)) is { Length: > 0 } all ? all : null;
}
