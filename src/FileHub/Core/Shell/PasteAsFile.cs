using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>Pasting text or a picture into a folder: what the clipboard holds, and the new file made of it ("Pasted text.txt", "Pasted picture.png").</summary>
public static class PasteAsFile
{
    /// <summary>--test-clipboard: a .txt or picture file that stands in for the clipboard, so a test never touches the owner's.</summary>
    public static string? TestClipboard { get; set; }

    /// <summary>What a paste makes a file of: text, or a picture when there's no plain text. Files on the clipboard are an ordinary paste.</summary>
    internal static char Choose(bool files, bool text, bool picture) => files ? 'f' : text ? 't' : picture ? 'p' : '-';

    private static char On(IDataObject data) => Choose(data.GetDataPresent(DataFormats.FileDrop), data.GetDataPresent(DataFormats.UnicodeText), data.GetDataPresent(DataFormats.Bitmap) || data.GetDataPresent("PNG"));

    /// <summary>The clipboard holds something a paste would make a file of.</summary>
    public static bool Available
    {
        get
        {
            if (TestClipboard != null) return true;
            try { return Clipboard.GetDataObject() is { } data && On(data) is 't' or 'p'; } catch { return false; }
        }
    }

    /// <summary>The text (string), the picture as it is (byte[], PNG) or decoded (BitmapSource, for any thread), or null when there's
    /// neither. On the window's thread, as the clipboard wants.</summary>
    public static object? Read()
    {
        try
        {
            if (TestClipboard is { } file)
                return file.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? File.ReadAllText(file) : Loose(BitmapFrame.Create(new Uri(file), BitmapCreateOptions.None, BitmapCacheOption.OnLoad));
            if (Clipboard.GetDataObject() is not { } data) return null;
            switch (On(data))
            {
                case 't': return data.GetData(DataFormats.UnicodeText) is string { Length: > 0 } text ? text : null;
                case 'p':
                    // browsers and editors put the PNG itself there too: exact, see-through parts kept, nothing to encode
                    if (data.GetDataPresent("PNG") && data.GetData("PNG") is MemoryStream png && png.ToArray() is [0x89, (byte)'P', (byte)'N', (byte)'G', ..] bytes) return bytes;
                    return Clipboard.GetImage() is { } picture ? Loose(picture) : null;
                default: return null;
            }
        }
        catch (Exception ex) { Log.Warn("Reading the clipboard failed: " + ex.Message); return null; }
    }

    private static BitmapSource Loose(BitmapSource b) { b.Freeze(); return b; }

    /// <summary>The file a paste makes. Off the window's thread: a big picture takes a moment to encode.</summary>
    public static (string Name, string Ext, byte[] Data) FileOf(object content) => content switch
    {
        string text => ("Pasted text", ".txt", Encoding.UTF8.GetBytes(text)),
        BitmapSource picture => ("Pasted picture", ".png", Png(picture)),
        _ => ("Pasted picture", ".png", (byte[])content),
    };

    private static byte[] Png(BitmapSource picture)
    {
        // Windows' plain bitmaps leave the see-through byte at 0: kept, most programs' pictures would come out invisible
        var solid = new FormatConvertedBitmap(picture, PixelFormats.Bgr24, null, 0);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(solid));
        using var ms = new MemoryStream();
        png.Save(ms);
        return ms.ToArray();
    }

    /// <summary>Writes a new file under the first free name ("name (2).txt"). CreateNew: a file that turns up meanwhile isn't replaced either.
    /// Gives back its path; throws when the folder can't take it.</summary>
    public static string Write(string folder, (string Name, string Ext, byte[] Data) file)
    {
        var (stem, ext, data) = file;
        for (int n = 1; ; n++)
        {
            string path = Path.Combine(folder, n == 1 ? stem + ext : $"{stem} ({n}){ext}");
            if (Path.Exists(path)) continue;
            FileStream f;
            try { f = new FileStream(path, FileMode.CreateNew, FileAccess.Write); }
            catch (IOException) when (Path.Exists(path)) { continue; }
            try { using (f) f.Write(data); }
            catch { try { File.Delete(path); } catch { } throw; }   // a full drive: no half file left behind
            return path;
        }
    }
}
