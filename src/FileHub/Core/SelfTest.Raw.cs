using System.Buffers.Binary;
using System.IO;
using FileHub.Core.Shell;

namespace FileHub.Core;

/// <summary>Self-checks for finding the JPEG in a camera RAW: one made-up file of each shape, then broken, looping and scrambled ones (in memory).</summary>
public static partial class SelfTest
{
    private static void RawChecks()
    {
        static byte[] Jpg(int w, int h, int length = 400, byte kind = 0xC0)
        {
            var b = new byte[length];
            new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 16 }.CopyTo(b, 0);
            new byte[] { 0xFF, kind, 0, 17, 8, (byte)(h >> 8), (byte)h, (byte)(w >> 8), (byte)w, 3 }.CopyTo(b, 20);
            return b;
        }
        static byte[] Folder(bool big, uint next, params (ushort Tag, ushort Type, uint Count, uint Value)[] entries)
        {
            var b = new byte[6 + entries.Length * 12];
            void S(int at, ushort v) { if (big) BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(at), v); else BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(at), v); }
            void L(int at, uint v) { if (big) BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(at), v); else BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at), v); }
            S(0, (ushort)entries.Length);
            for (int i = 0; i < entries.Length; i++)
            {
                var (tag, type, count, value) = entries[i];
                S(2 + i * 12, tag); S(4 + i * 12, type); L(6 + i * 12, count);
                if (type == 3) S(10 + i * 12, (ushort)value); else L(10 + i * 12, value);
            }
            L(b.Length - 4, next);
            return b;
        }
        static byte[] Put(params (int At, byte[] What)[] parts)
        {
            var b = new byte[parts.Max(p => p.At + p.What.Length)];
            foreach (var (at, what) in parts) what.CopyTo(b, at);
            return b;
        }
        static byte[] Head(bool big, ushort magic = 42)
        {
            var b = new byte[8]; b[0] = b[1] = (byte)(big ? 'M' : 'I'); b[big ? 7 : 4] = 8;
            if (big) BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(2), magic); else BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(2), magic);
            return b;
        }
        static byte[] Box(string type, params byte[][] inside)
        {
            var b = new byte[8 + inside.Sum(i => i.Length)];
            BinaryPrimitives.WriteInt32BigEndian(b, b.Length);
            System.Text.Encoding.ASCII.GetBytes(type).CopyTo(b, 4);
            int at = 8;
            foreach (var i in inside) { i.CopyTo(b, at); at += i.Length; }
            return b;
        }
        static byte[] Big(params uint[] numbers) { var b = new byte[numbers.Length * 4]; for (int i = 0; i < numbers.Length; i++) BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(i * 4), numbers[i]); return b; }
        static string Of(byte[] file) => string.Join(" ", RawPreview.Find(new MemoryStream(file)).Select(j => $"{j.Width}x{j.Height}@{j.At}+{j.Length}/{j.Turn}"));

        byte[] Nef(bool big) => Put((0, Head(big)), (8, Folder(big, 0, (0x112, 3, 1, 6), (0x201, 4, 1, 1000), (0x202, 4, 1, 400), (0x14A, 4, 2, 180))), (180, Big(big ? 200u : 0xC8000000, big ? 300u : 0x2C010000)),
            (200, Folder(big, 0, (0x201, 4, 1, 2000), (0x202, 4, 1, 500))), (300, Folder(big, 0, (0x103, 3, 1, 7), (0x111, 4, 1, 3000), (0x117, 4, 1, 400))),
            (1000, Jpg(640, 480)), (2000, Jpg(6000, 4000, 500)), (3000, Jpg(6048, 4024, 400, 0xC3)));
        foreach (bool big in new[] { false, true }) Eq($"raw: the largest JPEG of a TIFF-shaped one, its lossless pixels passed over ({(big ? "MM" : "II")})", () => Of(Nef(big)), "6000x4000@2000+500/6 640x480@1000+400/6");
        Eq("raw: a strip, in the second folder (cr2)", () => Of(Put((0, Head(false)), (8, Folder(false, 100, (0x112, 3, 1, 8))), (100, Folder(false, 0, (0x103, 3, 1, 6), (0x111, 4, 1, 1000), (0x117, 4, 1, 400))), (1000, Jpg(5000, 3000)))), "5000x3000@1000+400/8");
        Eq("raw: Panasonic's (rw2)", () => Of(Put((0, Head(false, 0x55)), (8, Folder(false, 0, (0x2E, 7, 400, 1000), (0x112, 3, 1, 3))), (1000, Jpg(1920, 1440)))), "1920x1440@1000+400/3");
        Eq("raw: Olympus', in the maker's note (orf)", () => Of(Put((0, Head(false, 0x4F52)), (8, Folder(false, 0, (0x8769, 4, 1, 100))), (100, Folder(false, 0, (0x927C, 7, 900, 200))), (200, "OLYMPUS\0II\u0003\0"u8.ToArray()),
            (212, Folder(false, 0, (0x2020, 13, 1, 100))), (300, Folder(false, 0, (0x101, 4, 1, 800), (0x102, 4, 1, 400))), (1000, Jpg(3200, 2400)))), "3200x2400@1000+400/0");
        Eq("raw: Fujifilm's (raf)", () => Of(Put((0, "FUJIFILMCCD-RAW 0201"u8.ToArray()), (84, Big(1000, 400)), (1000, Jpg(6240, 4160)))), "6240x4160@1000+400/0");
        byte[] info = { 0x85, 0xC0, 0xB6, 0x87, 0x82, 0x0F, 0x11, 0xE0, 0x81, 0x11, 0xF4, 0xCE, 0x46, 0x2B, 0x6A, 0x48 }, preview = { 0xEA, 0xF4, 0x2B, 0x5E, 0x1C, 0x98, 0x4B, 0x88, 0xB9, 0xFB, 0xB7, 0xDC, 0x40, 0x6E, 0x4D, 0x16 };
        byte[] Moov(uint at) => Box("moov", Box("uuid", info, Box("CMT1", Put((0, Head(false)), (8, Folder(false, 0, (0x112, 3, 1, 6)))))),
            Box("trak", Box("mdia", Box("minf", Box("stbl", Box("stsz", Big(0, 0, 1, 500)), Box("co64", Big(0, 1, 0, at)))))));
        byte[] Cr3(uint at) => Put((0, Box("ftyp", "crx "u8.ToArray(), Big(1))), (16, Moov(at)), (16 + Moov(at).Length, Box("free", new byte[1000 - 24 - Moov(at).Length])), (1000, Box("uuid", preview, Big(0, 1), Box("PRVW", Big(0, 0x10654, 0x4380001, 400), Jpg(1620, 1080)))), (2000, Jpg(6000, 4000, 500)));
        Eq("raw: Canon's (cr3)", () => Of(Cr3(2000)), "6000x4000@2000+500/6 1620x1080@1056+400/6");
        Eq("raw: Canon's with a track that leads nowhere", () => Of(Cr3(9_000_000)), "1620x1080@1056+400/6");

        // never believed: loops, places outside the file, huge counts; then thousands of scrambled files
        Eq("raw: loops end", () => Of(Put((0, Head(false)), (8, Folder(false, 8, (0x14A, 4, 1, 8), (0x8769, 4, 1, 8))), (200, new byte[8]))), "");
        Eq("raw: outside the file", () => Of(Put((0, Head(false)), (8, Folder(false, uint.MaxValue, (0x201, 4, 1, 4_000_000_000), (0x202, 4, 1, uint.MaxValue), (0x14A, 4, uint.MaxValue, 100), (0x2E, 7, uint.MaxValue, 150))), (200, new byte[8]))), "");
        Eq("raw: nothing in it", () => Of(new byte[5]) + Of(new byte[500]) + Of(Box("ftyp", new byte[200])), "");
        Eq("raw: scrambled files", () =>
        {
            var r = new Random(11);
            foreach (var whole in new[] { Nef(false), Nef(true), Cr3(2000) })
                for (int i = 0; i < 2000; i++)
                {
                    var b = whole[..r.Next(1, whole.Length + 1)];
                    for (int k = r.Next(1, 12); k > 0; k--) b[r.Next(Math.Min(b.Length, 1100))] = r.Next(3) switch { 0 => 0xFF, 1 => 0, _ => (byte)r.Next(256) };
                    foreach (var j in RawPreview.Find(new MemoryStream(b))) if (j.At < 0 || j.At + j.Length > b.Length) return "outside the file";
                }
            return "";
        }, "");

        // Windows' TIFF codec sees a 16x16 picture in this one, and the camera's JPEG in it is 600x400
        Eq("raw: a crop is of the stored JPEG, not of the small preview", () =>
        {
            var enc = new System.Windows.Media.Imaging.JpegBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(600, 400, 96, 96, System.Windows.Media.PixelFormats.Gray8, null, new byte[600 * 400], 600)));
            using var jpg = new MemoryStream(); enc.Save(jpg);
            string file = Path.Combine(Path.GetTempPath(), "FileHub-raw-" + Guid.NewGuid().ToString("N")[..8] + ".nef");
            try
            {
                File.WriteAllBytes(file, Put((0, Head(false)), (8, Folder(false, 0, (0x100, 3, 1, 16), (0x101, 3, 1, 16), (0x102, 3, 1, 8), (0x103, 3, 1, 1), (0x106, 3, 1, 1), (0x111, 4, 1, 400), (0x112, 3, 1, 6), (0x115, 3, 1, 1), (0x116, 3, 1, 16), (0x117, 4, 1, 256), (0x14A, 4, 1, 300))),
                    (300, Folder(false, 0, (0x201, 4, 1, 1000), (0x202, 4, 1, (uint)jpg.Length))), (400, new byte[256]), (1000, jpg.ToArray())));
                var data = File.ReadAllBytes(file);
                var small = Cropper.Frame(data, System.Windows.Media.Imaging.BitmapCreateOptions.None);
                var (_, w, h) = Cropper.Preview(file, 300);
                var cut = Cropper.Pixels(file, data, "nef", new(file, new(100, 200, 300, 350), 0, false, false, true)).pixels;
                return $"{small.PixelWidth} {w}x{h} {cut.PixelWidth}x{cut.PixelHeight} {Cropper.CopyOnly(file) != null}";
            }
            finally { File.Delete(file); }
        }, "16 400x600 300x350 True");
    }
}
