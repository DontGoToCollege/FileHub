using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileHub.Core.Shell;

namespace FileHub.Core;

/// <summary>Self-checks for "Convert to": what goes to what and FFmpeg's arguments as plain logic, then a few tiny pictures and sounds (temp files only).</summary>
public static partial class SelfTest
{
    private static string ConvertPlans()
    {
        var bad = new List<string>();
        void Is(string what, string got, string want) { if (got != want) bad.Add($"{what}: {got}"); }
        string For(string exts, bool ffmpeg = true) => string.Join(" ", ConvertPlan.For(exts.Split(' '), ffmpeg).Select(f => f.Ext));
        Is("jpg", For("jpg"), "png webp gif"); Is("JPEG and png", For("JPEG png"), "jpg png webp gif"); Is("heic", For("heic"), "jpg png webp gif");
        Is("mp3", For("mp3"), "flac wav m4a"); Is("mkv", For("mkv mp4"), "mp4 mp3 flac wav m4a"); Is("mp4", For("mp4"), "mp3 flac wav m4a"); Is("mkv and mp3", For("mkv mp3"), "mp3 flac wav m4a");
        Is("mixed", For("jpg mp3") + For("jpg txt") + For("txt") + For("mid"), ""); Is("no FFmpeg", For("bmp", false) + "|" + For("heic", false) + For("mp3", false) + For("mkv", false), "jpg png|");
        Is("names", ConvertPlan.Target(@"C:\a.b\x.y.png", "jpg") + ConvertPlan.Target(@"C:\x", "jpg"), @"C:\a.b\x.y.jpgC:\x.jpg");
        Is("a long name", Path.GetFileName(ConvertPlan.Target(@"C:\" + new string('a', 249) + "🎉.png", "webp")).Length.ToString(), "254");
        Is("rates", string.Join(" ", new[] { 96000, 88200, 44100, 37800, 4000, 192000 }.Select(r => ConvertPlan.Rate(r, new[] { 8000, 32000, 44100, 48000 }))), "48000 44100 44100 32000 4000 48000");

        const string film = """
            {"streams":[{"index":0,"codec_type":"video","codec_name":"h264","pix_fmt":"yuv420p","width":640,"height":360,"avg_frame_rate":"30000/1001","field_order":"tt","disposition":{"attached_pic":0}},
            {"index":1,"codec_type":"audio","codec_name":"dts","channels":6,"sample_rate":"48000","disposition":{"default":0},"tags":{"language":"eng","DURATION":"00:01:30.500000000"}},
            {"index":2,"codec_type":"audio","codec_name":"aac","channels":2,"sample_rate":"48000","disposition":{"default":1}},
            {"index":3,"codec_type":"subtitle","codec_name":"subrip"},{"index":4,"codec_type":"subtitle","codec_name":"hdmv_pgs_subtitle","tags":{"language":"ger"}},
            {"index":5,"codec_type":"attachment","codec_name":"ttf"},{"index":6,"codec_type":"video","codec_name":"mjpeg","disposition":{"attached_pic":1}}],"format":{"format_name":"matroska,webm","duration":"90.5","bit_rate":"900000000"}}
            """;
        var m = ConvertPlan.Parse(film);
        Is("film", $"{m.Video!.Codec} {m.Fps:0.00} {m.Interlaced} {m.Sound!.Index} {m.Of("audio").First().Duration} {m.Of("video").Count()} {ConvertPlan.Copies(m.Video)} {string.Join(",", ConvertPlan.LeftOut(m))}", "h264 29.97 True 2 90.5 1 True subtitles that are pictures (ger)");
        string args = string.Join(" ", ConvertPlan.Mp4Args("in", "out", m, new(0, 0, 640, 360), null));
        Is("film args", args[args.IndexOf("-map")..], "-map 0:0 -map 0:1 -map 0:2 -map 0:3 -map 0:6 -map_metadata 0 -map_chapters 0 -c copy -c:s mov_text -c:a:0 aac -b:a:0 480000 -f mp4 out");
        Is("bits kept sane", ConvertPlan.Sane(m).BitRate.ToString(), ((long)(0.5 * 640 * 360 * 30000 / 1001)).ToString());
        MediaStream Track(string codec, int bits = 0, string samples = "") => new(0, "audio", codec, "", 2, 96000, bits, samples, 0, true, false, "");
        Is("depth", string.Join(" ", new[] { Track("aac", 0, "fltp"), Track("flac", 24, "s32"), Track("pcm_s16le", 16), Track("pcm_f32le", 32), Track("alac", 0, "s32p"), Track("pcm_s32le", 32) }.Select(ConvertPlan.Depth)), "16 24 16 0 24 32");
        args = string.Join(" ", ConvertPlan.SoundArgs("in", "out", m with { Streams = new() { Track("flac", 24) }, Format = "ogg" }, Track("flac", 24), "mp3"));
        Is("sound args", args[args.IndexOf("-map")..], "-map 0:0 -map_metadata 0 -map_metadata:g 0:s:0 -c:a:0 libmp3lame -q:a:0 0 -ar:a:0 48000 -id3v2_version 3 -f mp3 out");
        return string.Join("; ", bad);
    }

    private static string ConvertChecks()
    {
        string root = Path.Combine(Path.GetTempPath(), "FileHub-convert-" + Guid.NewGuid().ToString("N")[..8]);
        var bad = new List<string>();
        void Must(string what, bool ok) { if (!ok) bad.Add(what); }
        string At(string name) => Path.Combine(root, name);
        Converter.Result To(string ext, string[] files, Action<FileJob, string>? stage = null)
            => FileJob.Run("selftest", files.Select(At), job => Converter.Run(job, files.Select(At).ToList(), ConvertPlan.Formats.First(f => f.Ext == ext), s => stage?.Invoke(job, s), At("records")));
        bool Leftovers() => Directory.EnumerateFiles(root, "*.fhpart").Any() || Directory.EnumerateFiles(At("records")).Any();
        BitmapFrame Open(string path) => BitmapDecoder.Create(new MemoryStream(File.ReadAllBytes(path)), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        byte[] Pixel(string path, int x, int y) { var p = new byte[4]; new FormatConvertedBitmap(Open(path), PixelFormats.Bgra32, null, 0).CopyPixels(new System.Windows.Int32Rect(x, y, 1, 1), p, 4, 0); return p; }
        bool Near(byte[] p, int b, int g, int r, int a) => Math.Abs(p[0] - b) < 12 && Math.Abs(p[1] - g) < 12 && Math.Abs(p[2] - r) < 12 && p[3] == a;
        try
        {
            Directory.CreateDirectory(root);
            // left half red, right half clear; as a TIFF with camera data it lies on its side
            var px = new byte[40 * 20 * 4];
            for (int i = 0; i < px.Length; i += 4) if (i / 4 % 40 < 20) { px[i + 2] = 255; px[i + 3] = 255; }
            var b = BitmapSource.Create(40, 20, 96, 96, PixelFormats.Bgra32, null, px, 160);
            void Save(string name, BitmapEncoder enc, BitmapMetadata? m = null) { enc.Frames.Add(BitmapFrame.Create(b, null, m, null)); using var f = File.Create(At(name)); enc.Save(f); }
            Save("a.png", new PngBitmapEncoder());
            var tags = new BitmapMetadata("tiff") { DateTaken = "2019-03-04T05:06:07", CameraModel = "TestCam" };
            tags.SetQuery("/ifd/{ushort=274}", (ushort)6);
            Save("b.tiff", new TiffBitmapEncoder(), tags);
            File.WriteAllText(At("a.jpg"), "mine"); File.WriteAllText(At("junk.png"), "not a picture at all"); File.WriteAllBytes(At("cut.png"), File.ReadAllBytes(At("a.png"))[..^20]);

            var r = To("jpg", new[] { "a.png", "junk.png", "b.tiff", "cut.png" });
            Must("two made, two refused: " + string.Join("|", r.Made.Concat(r.Left)), r.Made.Select(Path.GetFileName).SequenceEqual(new[] { "a (2).jpg", "b.jpg" }) && r.Left.Count == 2 && r.Left[1].Contains("ends before"));
            Must("what had the name stays", File.ReadAllText(At("a.jpg")) == "mine" && !Leftovers());
            if (r.Made.Count == 2)
            {
                Must("clear on white", Near(Pixel(r.Made[0], 30, 10), 255, 255, 255, 255) && Near(Pixel(r.Made[0], 5, 10), 0, 0, 255, 255));
                var f = Open(r.Made[1]); var m = (BitmapMetadata)f.Metadata;
                Must($"upright: {f.PixelWidth}x{f.PixelHeight}", f.PixelWidth == 20 && f.PixelHeight == 40 && Near(Pixel(r.Made[1], 10, 5), 0, 0, 255, 255) && m.GetQuery("System.Photo.Orientation") is null or (ushort)1);
                Must($"camera data: {m.CameraModel} {m.DateTaken}", m.CameraModel == "TestCam" && m.DateTaken?.Contains("2019") == true);
            }
            // the source changes while it's read
            r = To("jpg", new[] { "b.tiff" }, (_, s) => { if (s == "written") File.SetLastWriteTimeUtc(At("b.tiff"), new DateTime(2001, 1, 1)); });
            Must("a changed source isn't kept", r.Made.Count == 0 && r.Left.Count == 1 && r.Left[0].Contains("changed") && !Leftovers());
            foreach (var at in new[] { "planned", "recorded", "written" })
            {
                r = To("jpg", new[] { "a.png", "b.tiff" }, (job, s) => { if (s == at) job.Cancel(); });
                Must("cancelled at " + at, r.Cancelled && r.Made.Count == 0 && r.Left.Count == 2 && !Leftovers());
            }

            if (Library.FFmpeg.MainPath is { } ffmpeg)
            {
                r = To("webp", new[] { "a.png" }); Must("WebP keeps what's clear", r.Made.Count == 1 && Pixel(r.Made[0], 30, 10)[3] == 0 && Near(Pixel(r.Made[0], 5, 10), 0, 0, 255, 255));
                r = To("gif", new[] { "a.png" }); Must("GIF keeps what's clear", r.Made.Count == 1 && Pixel(r.Made[0], 30, 10)[3] == 0 && Near(Pixel(r.Made[0], 5, 10), 0, 0, 255, 255));
                using (var p = Process.Start(new ProcessStartInfo(ffmpeg, $"-y -nostdin -v error -f lavfi -i sine=440:d=2:r=96000 -metadata title=Tone \"{At("s.wav")}\"") { CreateNoWindow = true })!) p.WaitForExit();
                foreach (var (ext, codec, rate) in new[] { ("mp3", "mp3", 48000), ("flac", "flac", 96000), ("m4a", "aac", 96000) })
                {
                    r = To(ext, new[] { "s.wav" });
                    var made = r.Made.Count == 1 && VideoCropper.ProbeText(r.Made[0], default) is { } json ? ConvertPlan.Parse(json) : null;
                    Must($"sound to {ext}: {made?.Sound}", made?.Sound?.Codec == codec && made.Sound.Rate == rate && Math.Abs(made.Duration - 2) < 0.2);
                }
                r = To("mp3", new[] { "s.wav" }, (job, s) => { if (s == "working") job.Cancel(); });
                Must("sound cancelled", r.Cancelled && r.Made.Count == 0 && !Leftovers());
            }
        }
        finally { try { Directory.Delete(root, true); } catch (DirectoryNotFoundException) { } }
        return string.Join("; ", bad);
    }
}
