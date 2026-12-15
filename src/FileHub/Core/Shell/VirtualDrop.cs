using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>
/// Drops that carry no file on disk: an image or file dragged out of a browser, a mail attachment, a file from inside
/// a zip. They come as "virtual files" (FileGroupDescriptorW names them, FileContents holds each one's bytes), which
/// are written into the folder; a plain link (UniformResourceLocatorW) is downloaded instead.
/// </summary>
public static class VirtualDrop
{
    private const string Descriptor = "FileGroupDescriptorW", Contents = "FileContents", Url = "UniformResourceLocatorW";

    public static bool Has(System.Windows.IDataObject d) => d.GetDataPresent(Descriptor) || d.GetDataPresent(Url);

    /// <summary>Writes the dropped virtual files (or downloads the link) into <paramref name="folder"/>. Must run while the
    /// drop is in progress (the data goes away after). Returns how many files it wrote or started downloading.</summary>
    public static int Save(System.Windows.IDataObject d, string folder)
    {
        try
        {
            if (d.GetData(Descriptor) is MemoryStream desc && d is IDataObject com) return SaveVirtual(desc.ToArray(), com, folder);
            if (d.GetData(Url) is MemoryStream url) { Download(Encoding.Unicode.GetString(url.ToArray()).TrimEnd('\0'), folder); return 1; }
        }
        catch (Exception e) { Log.Warn("Drop: couldn't save the dropped item: " + e.Message); }
        return 0;
    }

    private static int SaveVirtual(byte[] desc, IDataObject com, string folder)
    {
        const int size = 592, nameAt = 72;   // FILEDESCRIPTORW: cFileName starts 72 bytes in, 260 WCHARs
        int count = BitConverter.ToInt32(desc, 0), saved = 0;
        short cf = (short)RegisterClipboardFormatW(Contents);
        var later = new List<(IStream s, string path, DateTime? when)>();   // FileHub's own (a phone drag): copied in the background
        for (int i = 0; i < count && 4 + (i + 1) * size <= desc.Length; i++)
        {
            int at = 4 + i * size;
            string name = Encoding.Unicode.GetString(desc, at + nameAt, 520).Split('\0')[0];
            uint flags = BitConverter.ToUInt32(desc, at), attrs = BitConverter.ToUInt32(desc, at + 36);
            DateTime? when = (flags & 0x20) != 0 && BitConverter.ToInt64(desc, at + 56) is > 0 and var ft ? DateTime.FromFileTimeUtc(ft) : null;   // FD_WRITESTIME
            if (name.Length == 0) continue;
            string path = Unique(Path.Combine(folder, Safe(name)));
            if ((attrs & 0x10) != 0) { Directory.CreateDirectory(path); continue; }   // a folder inside the drop
            var fmt = new FORMATETC { cfFormat = cf, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = i, tymed = TYMED.TYMED_ISTREAM | TYMED.TYMED_HGLOBAL };
            com.GetData(ref fmt, out var medium);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (medium.tymed == TYMED.TYMED_ISTREAM && Marshal.GetObjectForIUnknown(medium.unionmember) is IStream own && !Marshal.IsComObject(own))
                {
                    // our own stream (FileHub's phone drag): reading it copies off the phone, seconds a video, so not on the
                    // window's thread; it stays valid after the drop
                    File.Create(path).Dispose();   // claims the name now, so a second drop gets "(2)"
                    later.Add((own, path, when));
                    saved++;
                    continue;
                }
                using (var file = File.Create(path))
                {
                    if (medium.tymed == TYMED.TYMED_ISTREAM) CopyStream((IStream)Marshal.GetObjectForIUnknown(medium.unionmember), file);
                    else if (medium.tymed == TYMED.TYMED_HGLOBAL)
                    {
                        IntPtr p = GlobalLock(medium.unionmember);
                        try { var buf = new byte[(int)GlobalSize(medium.unionmember)]; Marshal.Copy(p, buf, 0, buf.Length); file.Write(buf); }
                        finally { GlobalUnlock(medium.unionmember); }
                    }
                }
                if (when is { } w) File.SetLastWriteTimeUtc(path, w);
                saved++;
            }
            finally { ReleaseStgMedium(ref medium); }
        }
        if (later.Count > 0)
            _ = Task.Run(() =>
            {
                int ok = 0;
                foreach (var (s, path, when) in later)
                {
                    try
                    {
                        using (var file = File.Create(path)) CopyStream(s, file);
                        if (when is { } w) File.SetLastWriteTimeUtc(path, w);
                        ok++;
                    }
                    catch (Exception e) { Log.Warn($"Drop: couldn't save {Path.GetFileName(path)}: {e.Message}"); try { File.Delete(path); } catch { } }
                }
                Log.Info($"Drop: saved {ok:N0} of {later.Count:N0} into {folder}");
            });
        return saved;
    }

    private static void CopyStream(IStream s, Stream to)
    {
        var buf = new byte[81920];
        IntPtr read = Marshal.AllocHGlobal(4);
        try
        {
            while (true)
            {
                s.Read(buf, buf.Length, read);
                int n = Marshal.ReadInt32(read);
                if (n <= 0) break;
                to.Write(buf, 0, n);
            }
        }
        finally { Marshal.FreeHGlobal(read); if (Marshal.IsComObject(s)) Marshal.ReleaseComObject(s); }   // FileHub's own stream is a plain .NET object
    }

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(2) };

    /// <summary>A dropped link: fetched in the background, named after the link (or the server's name for it).</summary>
    private static void Download(string url, string folder)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
        _ = Task.Run(async () =>
        {
            try
            {
                using var r = await Http.GetAsync(uri);
                r.EnsureSuccessStatusCode();
                string name = r.Content.Headers.ContentDisposition?.FileNameStar ?? r.Content.Headers.ContentDisposition?.FileName?.Trim('"')
                              ?? Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
                if (string.IsNullOrWhiteSpace(name)) name = "download";
                if (!Path.HasExtension(name) && r.Content.Headers.ContentType?.MediaType is { } type && type.StartsWith("image/")) name += "." + type[6..].Replace("jpeg", "jpg").Split('+')[0];
                string path = Unique(Path.Combine(folder, Safe(name)));
                await using var f = File.Create(path);
                await r.Content.CopyToAsync(f);
            }
            catch (Exception e) { Log.Warn($"Drop: couldn't download {url}: {e.Message}"); }
        });
    }

    private static string Safe(string name)
    {
        // keep sub-folders a zip drop names ("a\b.txt"), but nothing that climbs out of the target folder
        var parts = name.Split('\\', '/').Where(p => p.Length > 0 && p != "." && p != "..")
            .Select(p => string.Concat(p.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)));
        string safe = string.Join("\\", parts);
        return safe.Length > 0 ? safe : "dropped";
    }

    /// <summary>"photo.jpg", or "photo (2).jpg" if that's taken.</summary>
    private static string Unique(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path)!, stem = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
        for (int n = 2; ; n++)
        {
            string p = Path.Combine(dir, $"{stem} ({n}){ext}");
            if (!File.Exists(p) && !Directory.Exists(p)) return p;
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormatW(string name);
    [DllImport("ole32.dll")] private static extern void ReleaseStgMedium(ref STGMEDIUM medium);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr h);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr h);
    [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr h);
}
