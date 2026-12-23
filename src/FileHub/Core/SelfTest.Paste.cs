using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using FileHub.Core.Shell;

namespace FileHub.Core;

/// <summary>Self-checks for pasting text or a picture as a file (temp files only, never the clipboard).</summary>
public static partial class SelfTest
{
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);

    /// <summary>"" when every case holds, else the ones that don't.</summary>
    private static string PasteChecks()
    {
        var bad = new List<string>();
        void Must(bool ok, string what) { if (!ok) bad.Add(what); }
        string dir = Path.Combine(Path.GetTempPath(), "FileHub-selftest-paste-" + Environment.ProcessId);
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "Pasted text (2).txt"));   // a folder's name counts as taken too
            File.WriteAllText(Path.Combine(dir, "Pasted Text.txt"), "old");
            string text = PasteAsFile.Write(dir, PasteAsFile.FileOf("é漢 one\r\ntwo"));
            Must(Path.GetFileName(text) == "Pasted text (3).txt", "next free name: " + text);
            Must(File.ReadAllBytes(text) is [0xC3, 0xA9, 0xE6, ..], "UTF-8 without a mark");
            Must(File.ReadAllText(Path.Combine(dir, "Pasted Text.txt")) == "old", "nothing replaced");

            // a bitmap as Windows' clipboard gives it (no see-through byte), saved on another thread
            BitmapSource picture;
            using (var b = new System.Drawing.Bitmap(3, 2))
            {
                using (var g = System.Drawing.Graphics.FromImage(b)) g.Clear(System.Drawing.Color.FromArgb(10, 200, 30));
                IntPtr h = b.GetHbitmap();
                try { picture = Imaging.CreateBitmapSourceFromHBitmap(h, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); picture.Freeze(); }
                finally { DeleteObject(h); }
            }
            string png = Task.Run(() => PasteAsFile.Write(dir, PasteAsFile.FileOf(picture))).Result;
            using (var back = new System.Drawing.Bitmap(png))
                Must(Path.GetFileName(png) == "Pasted picture.png" && back.Width == 3 && back.Height == 2 && back.GetPixel(2, 1) == System.Drawing.Color.FromArgb(255, 10, 200, 30), "the picture, solid");
            Must(File.ReadAllBytes(PasteAsFile.Write(dir, PasteAsFile.FileOf(new byte[] { 1, 2, 3 }))).Length == 3 && File.Exists(Path.Combine(dir, "Pasted picture (2).png")), "a ready PNG as it is");
            bool threw = false;
            try { PasteAsFile.Write(Path.Combine(dir, "none"), PasteAsFile.FileOf("x")); } catch (DirectoryNotFoundException) { threw = true; }
            Must(threw, "a folder that's gone says so");
        }
        catch (Exception ex) { bad.Add(ex.ToString()); }
        finally { try { Directory.Delete(dir, true); } catch { } }
        return string.Join("; ", bad);
    }
}
