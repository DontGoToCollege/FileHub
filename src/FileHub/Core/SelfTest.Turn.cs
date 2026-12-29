using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileHub.Core.Shell;

namespace FileHub.Core;

/// <summary>The viewer's turn written into the file (<see cref="PictureTurn"/>): real files made in a folder of their own, turned, read back.</summary>
public static partial class SelfTest
{
    private static void TurnChecks()
    {
        // 48 x 32, every pixel its own colour: any wrong turn shows
        var raw = new byte[48 * 32 * 4];
        for (int y = 0; y < 32; y++) for (int x = 0; x < 48; x++) new byte[] { (byte)(x * 5), (byte)(y * 7), (byte)(x + y), 255 }.CopyTo(raw, (y * 48 + x) * 4);
        var picture = BitmapSource.Create(48, 32, 96, 120, PixelFormats.Bgra32, null, raw, 48 * 4);
        var rgb = new FormatConvertedBitmap(picture, PixelFormats.Bgr24, null, 0);

        static byte[] Bytes(BitmapSource b) { var p = new byte[(b.PixelWidth * b.Format.BitsPerPixel + 7) / 8 * b.PixelHeight]; b.CopyPixels(p, p.Length / b.PixelHeight, 0); return p; }
        static BitmapSource Upright(BitmapSource b, ushort o) => Cropper.Cut(b, PictureDecoder.Degrees(o) % 180 != 0 ? new(0, 0, b.PixelHeight, b.PixelWidth) : new(0, 0, b.PixelWidth, b.PixelHeight), 0, false, false, o);

        Eq("turn: all 8 EXIF orientations, each turned 4 ways, show the shown picture turned", () =>
        {
            var bad = new List<string>();
            for (ushort o = 1; o <= 8; o++)
                for (int q = 0; q < 4; q++)
                {
                    var was = Upright(picture, o);
                    var want = PictureTurn.Rotate(Bytes(was), was.PixelWidth, was.PixelHeight, 32, q);
                    if (!Bytes(Upright(picture, PictureTurn.Turned(o, q))).AsSpan().SequenceEqual(want)) bad.Add($"{o}+{q}");
                }
            return string.Join(" ", bad);
        }, "");
        Eq("turn: rows of 1 and 4 bits", () =>
        {
            // 3 x 2: 4 bit pixels 1 2 3 / 4 5 6, and 1 bit ones 1 0 0 / 0 0 1
            var four = PictureTurn.Rotate(new byte[] { 0x12, 0x30, 0x45, 0x60 }, 3, 2, 4, 1);
            var one = PictureTurn.Rotate(new byte[] { 0x80, 0x20 }, 3, 2, 1, 1);
            return $"{Convert.ToHexString(four)} {Convert.ToHexString(one)}";
        }, "415263 400080");
        Eq("turn: the orientation tag is added where there's none, and changed in place", () =>
        {
            var empty = new byte[] { (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8, 0, 0, 0, 0, 0, 0 };
            var added = PictureTurn.WithOrientation(empty, 6)!;
            var again = PictureTurn.WithOrientation(added, 3)!;
            return $"{added.Length} {added[7]} {added[^7]} {again.Length} {again[^7]} {PictureTurn.WithOrientation(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, 6) == null}";
        }, "32 14 6 32 3 True");

        string dir = Path.Combine(Path.GetTempPath(), "FileHub-turn-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            string Make(string name, BitmapEncoder encoder, BitmapSource source, BitmapMetadata? meta = null, int frames = 1)
            {
                for (int i = 0; i < frames; i++) encoder.Frames.Add(BitmapFrame.Create(source, null, meta?.Clone(), null));
                string path = Path.Combine(dir, name);
                using (var f = File.Create(path)) encoder.Save(f);
                File.SetCreationTimeUtc(path, new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc));
                return path;
            }
            static string? Turn(string path, int q) => PictureTurn.Save(path, q, _ => true).Why;
            static BitmapFrame Read(string path) => Cropper.Frame(File.ReadAllBytes(path), BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile);
            static string Tags(BitmapFrame f) { var m = (BitmapMetadata)f.Metadata; return $"{m.GetQuery("System.Photo.Orientation")} {m.CameraManufacturer}"; }
            static string Shown(string path) { var d = PictureDecoder.Decode(path, 4096, default); return $"{d.Width}x{d.Height}"; }
            static byte[] Scan(string path) { var d = File.ReadAllBytes(path); int at = d.AsSpan().LastIndexOf(new byte[] { 0xFF, 0xDA }); return d[at..]; }
            BitmapMetadata Camera(string format, ushort? orientation)
            {
                var m = new BitmapMetadata(format) { CameraManufacturer = "TurnCam" };
                if (orientation is { } o) m.SetQuery("System.Photo.Orientation", o);
                return m;
            }

            string jpg = Make("a.jpg", new JpegBitmapEncoder(), rgb, Camera("jpg", 6));
            var scan = Scan(jpg);
            Eq("turn: a JPEG already turned by its camera takes one more (composed, camera data kept, picture data untouched, created date kept)",
                () => $"{Turn(jpg, 1)}|{Tags(Read(jpg))}|{Scan(jpg).AsSpan().SequenceEqual(scan)}|{File.GetCreationTimeUtc(jpg).Year}|{Shown(jpg)}", "|3 TurnCam|True|2020|48x32");
            string plain = Make("b.jpg", new JpegBitmapEncoder(), rgb);
            var was = Scan(plain);
            Eq("turn: a JPEG without camera data gets the tag, and turning back shows it as it was",
                () => $"{Turn(plain, 1)}{Shown(plain)} {Turn(plain, 3)}{Shown(plain)} {Scan(plain).AsSpan().SequenceEqual(was)}", "32x48 48x32 True");

            // PNG, BMP: the same pixels turned, in the same format
            string Pixels(string path, BitmapSource source, int q)
            {
                var why = Turn(path, q);
                var now = Read(path);
                bool same = now.Format == source.Format && Bytes(now).AsSpan().SequenceEqual(PictureTurn.Rotate(Bytes(source), 48, 32, source.Format.BitsPerPixel, q));
                return $"{why}|{now.PixelWidth}x{now.PixelHeight}|{same}";
            }
            var text = new BitmapMetadata("png"); text.SetQuery("/tEXt/{str=Comment}", "kept");
            string png = Make("c.png", new PngBitmapEncoder(), picture, text);
            Eq("turn: a PNG (see-through, text, dots per inch)", () =>
            {
                var r = Pixels(png, picture, 1);
                var f = Read(png);
                return $"{r}|{((BitmapMetadata)f.Metadata).GetQuery("/tEXt/{str=Comment}")}|{Math.Round(f.DpiX)}x{Math.Round(f.DpiY)}";
            }, "|32x48|True|kept|120x96");
            var indexed = new FormatConvertedBitmap(picture, PixelFormats.Indexed4, BitmapPalettes.Halftone8, 0);
            var deep = new FormatConvertedBitmap(picture, PixelFormats.Gray16, null, 0);
            Eq("turn: a 16-colour PNG and a 16 bit grey one", () => $"{Pixels(Make("d.png", new PngBitmapEncoder(), indexed), indexed, 3)} {Pixels(Make("e.png", new PngBitmapEncoder(), deep), deep, 2)}", "|32x48|True |48x32|True");
            Eq("turn: a BMP", () => Pixels(Make("f.bmp", new BmpBitmapEncoder(), rgb), rgb, 1), "|32x48|True");

            string tif = Make("g.tif", new TiffBitmapEncoder { Compression = TiffCompressOption.Zip }, rgb, Camera("tiff", null));
            Eq("turn: a TIFF keeps its pixels and camera, and says how it's turned", () => $"{Turn(tif, 1)}|{Tags(Read(tif))}|{Bytes(Read(tif)).AsSpan().SequenceEqual(Bytes(rgb))}|{Shown(tif)}", "|6 TurnCam|True|32x48");

            if (Library.FFmpeg.MainPath is { } ffmpeg)
            {
                string WebP(string name, bool lossless)
                {
                    string from = Make(name + ".src.png", new PngBitmapEncoder(), rgb), to = Path.Combine(dir, name);
                    VideoCropper.Tool("ffmpeg.exe", ["-y", "-nostdin", "-v", "error", "-i", from, "-c:v", "libwebp", "-lossless", lossless ? "1" : "0", to], default);
                    return to;
                }
                string webp = WebP("h.webp", true);
                Eq("turn: a lossless WebP", () =>
                {
                    var before = new FormatConvertedBitmap(Read(webp), PixelFormats.Bgr24, null, 0);
                    var want = PictureTurn.Rotate(Bytes(before), 48, 32, 24, 1);
                    var why = Turn(webp, 1);
                    return $"{why}|{Bytes(new FormatConvertedBitmap(Read(webp), PixelFormats.Bgr24, null, 0)).AsSpan().SequenceEqual(want)}";
                }, "|True");
                string lossy = WebP("i.webp", false);
                Eq("turn: a lossy WebP is left alone", () => Alone(lossy), "kept");
            }

            static byte[] Chunk(string type, byte[] data)
            {
                var c = new byte[data.Length + 12];
                System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(c, data.Length);
                System.Text.Encoding.ASCII.GetBytes(type).CopyTo(c, 4);
                data.CopyTo(c, 8);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(c.AsSpan(data.Length + 8), CropMetadata.Crc(c.AsSpan(4, data.Length + 4)));
                return c;
            }
            byte[] plainPng = File.ReadAllBytes(Make("r.png", new PngBitmapEncoder(), rgb));
            byte[] With(byte[] chunk) => [.. plainPng[..33], .. chunk, .. plainPng[33..]];
            Eq("turn: a PNG whose XMP holds the orientation is left alone (it would turn twice)", () => Alone(File_("s.png", With(Chunk("iTXt",
                System.Text.Encoding.ASCII.GetBytes("XML:com.adobe.xmp\0\0\0\0\0<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description rdf:about=\"\" xmlns:tiff=\"http://ns.adobe.com/tiff/1.0/\" tiff:Orientation=\"6\"/></rdf:RDF></x:xmpmeta>"))))), "kept");
            // every file says "turn me" in XMP only; the crop turns the pixels, so the saved one must say it no more
            Eq("crop: a picture turned by its XMP is saved upright once (PNG, JPEG, TIFF, WebP), the rest of its XMP kept", () =>
            {
                static byte[] Xmp(string orientation) => System.Text.Encoding.UTF8.GetBytes("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">"
                    + "<rdf:Description rdf:about=\"\" xmlns:t=\"http://ns.adobe.com/tiff/1.0/\" xmlns:tiff=\"http://ns.adobe.com/tiff/1.0/\" t:Model=\"KeptCam\" " + orientation + "/></rdf:RDF></x:xmpmeta>");
                string Cropped(string path)
                {
                    var r = Cropper.Start(new(path, new(0, 0, 32, 40), 0, false, false, AsCopy: true), _ => false).Result;
                    if (r.Saved == null) return "not saved: " + r.Message;
                    var m = (BitmapMetadata?)Read(r.Saved).Metadata;
                    object? tag = null, xmp = null;
                    try { tag = m?.GetQuery("System.Photo.Orientation"); } catch { }
                    try { xmp = m?.GetQuery("/ifd/xmp/tiff:Orientation"); } catch { }   // TIFF: EXIF's tag wins, the XMP one mustn't stay behind it
                    bool kept = File.ReadAllBytes(r.Saved).AsSpan().IndexOf("KeptCam"u8) >= 0;
                    return $"{Shown(r.Saved)} {tag ?? 1} {xmp ?? "-"} {kept}";
                }
                string inPng = File_("w.png", With(Chunk("iTXt", [.. "XML:com.adobe.xmp\0\0\0\0\0"u8, .. Xmp("tiff:Orientation=\"6\"")])));
                byte[] bare = File.ReadAllBytes(Make("x.src.jpg", new JpegBitmapEncoder(), rgb)), xap = [.. "http://ns.adobe.com/xap/1.0/\0"u8, .. Xmp("t:Orientation = '6'")];
                string inJpg = File_("x.jpg", [0xFF, 0xD8, 0xFF, 0xE1, (byte)((xap.Length + 2) >> 8), (byte)(xap.Length + 2), .. xap, .. bare[2..]]);
                var tags = new BitmapMetadata("tiff");
                tags.SetQuery("/ifd/xmp/tiff:Orientation", "6");
                tags.SetQuery("/ifd/xmp/tiff:Model", "KeptCam");
                string got = $"{Cropped(inPng)} | {Cropped(inJpg)} | {Cropped(Make("y.tif", new TiffBitmapEncoder(), rgb, tags))}";
                if (Library.FFmpeg.MainPath == null) return got;
                string from = Make("z.src.png", new PngBitmapEncoder(), rgb), inWebP = Path.Combine(dir, "z.webp");
                VideoCropper.Tool("ffmpeg.exe", ["-y", "-nostdin", "-v", "error", "-i", from, "-c:v", "libwebp", "-lossless", "1", inWebP], default);
                static byte[] Riff(string type, byte[] data) => [.. System.Text.Encoding.ASCII.GetBytes(type), .. BitConverter.GetBytes(data.Length), .. data, .. new byte[data.Length & 1]];
                byte[] body = [.. "WEBP"u8, .. Riff("VP8X", [4, 0, 0, 0, 47, 0, 0, 31, 0, 0]), .. CropMetadata.RiffChunks(File.ReadAllBytes(inWebP)).Where(c => c.type == "VP8L").SelectMany(c => Riff(c.type, c.data)), .. Riff("XMP ", Xmp("tiff:Orientation=\"6\""))];
                File.WriteAllBytes(inWebP, [.. "RIFF"u8, .. BitConverter.GetBytes(body.Length), .. body]);
                // (FFmpeg's WebP keeps the camera and colour chunks only, as before: no XMP, so nothing can turn it again)
                return $"{got} | {Cropped(inWebP)}";
            }, "32x40 1 - True | 32x40 1 - True | 32x40 1 1 True" + (Library.FFmpeg.MainPath == null ? "" : " | 32x40 1 - False"));
            Eq("crop: nothing is saved when the XMP turn is in a form that can't be cleared, and compressed XMP is left as it is", () =>
            {
                const string odd = "XML:com.adobe.xmp\0\0\0\0\0<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description rdf:about=\"\" xmlns:tiff=\"http://ns.adobe.com/tiff/1.0/\"><tiff:Orientation><!---->6</tiff:Orientation></rdf:Description></rdf:RDF></x:xmpmeta>";
                string p = File_("odd.png", With(Chunk("iTXt", System.Text.Encoding.ASCII.GetBytes(odd))));
                var r = Cropper.Start(new(p, new(0, 0, 32, 32), 0, false, false, AsCopy: true), _ => false).Result;
                var packed = Chunk("iTXt", [.. "XML:com.adobe.xmp\0\u0001\0\0\0"u8, .. "tiff:Orientation=\"6\""u8]);
                return $"{r.Saved == null}|{CropMetadata.Png(With(packed), plainPng, 48, 32).AsSpan().IndexOf(packed) >= 0}";
            }, "True|True");
            Eq("turn: a PNG drops Apple's iDOT and keeps what follows its last chunk", () =>
            {
                string p = File_("t.png", [.. With(Chunk("iDOT", new byte[28])), .. "TAIL"u8]);
                var why = Turn(p, 1);
                var made = File.ReadAllBytes(p);
                return $"{why}|{CropMetadata.PngChunks(made).Any(c => c.type == "iDOT")}|{made.AsSpan().EndsWith("TAIL"u8)}";
            }, "|False|True");
            Eq("turn: a swap that fails after taking the picture away still puts the new one there", () =>
            {
                string p = File_("u.bin", [1]), t = File_("u.new", [2]);
                var why = PictureTurn.Swap(t, p, (_, gone) => { File.Delete(gone); throw new IOException("1176"); });
                return $"{why}|{(File.Exists(p) ? File.ReadAllBytes(p)[0] : 0)}|{File.Exists(t)}";
            }, "|2|False");
            Eq("turn: where even that fails, the only copy stays and is named", () =>
            {
                string p = File_("v.bin", [1]), t = File_("v.new", [2]);
                var why = PictureTurn.Swap(t, p, (_, gone) => { File.Delete(gone); Directory.CreateDirectory(gone); throw new IOException("1176"); });
                Directory.Delete(p);
                return $"{why}|{File.Exists(t)}";
            }, "The picture is now called \"v.new\".|True");

            static string Alone(string path)
            {
                var bytes = File.ReadAllBytes(path);
                var changed = File.GetLastWriteTimeUtc(path);
                var why = PictureTurn.Save(path, 1, _ => true).Why;
                return why != null && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes) && File.GetLastWriteTimeUtc(path) == changed ? "kept" : "CHANGED " + why;
            }
            string File_(string name, byte[] bytes) { string p = Path.Combine(dir, name); File.WriteAllBytes(p, bytes); return p; }
            var apng = File.ReadAllBytes(Make("j.png", new PngBitmapEncoder(), rgb)).ToList();
            apng.InsertRange(33, new byte[] { 0, 0, 0, 8, (byte)'a', (byte)'c', (byte)'T', (byte)'L', 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0 });
            Eq("turn: left alone: a GIF, a TIFF of two pages, an animated PNG, a HEIC, a RAW, a damaged JPEG", () => string.Join(" ", new[]
            {
                Alone(Make("k.gif", new GifBitmapEncoder(), rgb)), Alone(Make("l.tif", new TiffBitmapEncoder(), rgb, frames: 2)), Alone(File_("m.png", apng.ToArray())),
                Alone(File_("n.heic", [0, 0, 0, 24])), Alone(File_("o.dng", File.ReadAllBytes(tif))), Alone(File_("p.jpg", [1, 2, 3, 4, 5])),
            }), "kept kept kept kept kept kept");
            string locked = Make("q.jpg", new JpegBitmapEncoder(), rgb);
            File.SetAttributes(locked, FileAttributes.ReadOnly);
            Eq("turn: a read-only file is left alone", () => Alone(locked), "kept");
            File.SetAttributes(locked, FileAttributes.Normal);
            Eq("turn: a file in use is left alone", () => { using var held = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read); return Alone(locked); }, "kept");
            Eq("turn: a file that isn't the one the turn was for is left alone", () =>
            {
                var bytes = File.ReadAllBytes(locked);
                var why = PictureTurn.Save(locked, 1, _ => false).Why;
                return $"{why != null} {File.ReadAllBytes(locked).AsSpan().SequenceEqual(bytes)}";
            }, "True True");
            Eq("turn: no temporary files left", () => string.Join(" ", Directory.GetFiles(dir).Select(Path.GetFileName).Where(n => n!.StartsWith('~'))), "");
        }
        finally { try { foreach (var f in Directory.GetFiles(dir)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(dir, true); } catch { } }
    }
}
