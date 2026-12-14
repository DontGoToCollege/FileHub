using System.IO;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>The navigation pane's Network (computers Windows' Network folder finds, and their shared folders) and Libraries.</summary>
public static class NetworkPlaces
{
    public const string NetworkPath = "::Network";
    public const string LibraryPrefix = "::lib:";

    /// <summary>"\\NAME" for a computer (no share), else null.</summary>
    public static bool IsServer(string path) => path.StartsWith(@"\\") && path.Length > 2 && path.IndexOf('\\', 2) < 0;

    /// <summary>Computers in Windows' Network folder (\\NAME paths), found the way Explorer finds them; can take seconds.</summary>
    public static List<(string Name, string Path)> Computers()
    {
        var list = new List<(string, string)>();
        var t = new Thread(() =>
        {
            try
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
                dynamic? folder = shell.NameSpace("shell:NetworkPlacesFolder");
                if (folder == null) return;
                foreach (dynamic item in folder.Items())
                {
                    string path = item.Path, name = item.Name;
                    if (path.StartsWith(@"\\")) lock (list) list.Add((name, path.TrimEnd('\\')));
                }
            }
            catch (Exception e) { Log.Warn("Network folder: " + e.Message); }
        }) { IsBackground = true, Name = "FileHub.Network" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join(TimeSpan.FromSeconds(20));
        lock (list) return list.OrderBy(c => c.Item1, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>A computer's shared folders (admin shares like C$ left out) as \\NAME\share paths.</summary>
    public static List<string> Shares(string server)
    {
        var result = new List<string>();
        int r = NetShareEnum(server, 1, out IntPtr buf, -1, out int read, out _, IntPtr.Zero);
        try
        {
            if (r != 0 && r != 234) throw new IOException($"Can't list the shared folders of {server} (error {r}).");
            int size = Marshal.SizeOf<SHARE_INFO_1>();
            for (int i = 0; i < read; i++)
            {
                var si = Marshal.PtrToStructure<SHARE_INFO_1>(buf + i * size);
                if ((si.type & 0xFFFF) == 0 && (si.type & 0x80000000) == 0) result.Add(server.TrimEnd('\\') + "\\" + si.netname);   // disk shares, not special
            }
        }
        finally { if (buf != IntPtr.Zero) NetApiBufferFree(buf); }
        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    /// <summary>The user's libraries (Documents, Music…): name, .library-ms file, and the folders in it.</summary>
    public static List<(string Name, string File, List<string> Folders)> Libraries()
    {
        var list = new List<(string, string, List<string>)>();
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Libraries");
            foreach (var f in Directory.EnumerateFiles(dir, "*.library-ms"))
                list.Add((Path.GetFileNameWithoutExtension(f), f, LibraryFolders(f)));
        }
        catch (Exception e) { Log.Warn("Libraries: " + e.Message); }
        return list.OrderBy(l => l.Item1, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The folders a .library-ms lists (its &lt;url&gt;s: a path, or knownfolder:{GUID}).</summary>
    public static List<string> LibraryFolders(string file)
    {
        var folders = new List<string>();
        try
        {
            foreach (var url in XDocument.Load(file).Descendants().Where(e => e.Name.LocalName == "url").Select(e => e.Value.Trim()))
            {
                string? path = url.StartsWith("knownfolder:", StringComparison.OrdinalIgnoreCase) && Guid.TryParse(url[12..], out var id) ? Native.GetKnownFolder(id) : url;
                if (path != null && Directory.Exists(path) && !folders.Contains(path, StringComparer.OrdinalIgnoreCase)) folders.Add(path);
            }
        }
        catch (Exception e) { Log.Warn($"Library {file}: {e.Message}"); }
        return folders;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHARE_INFO_1 { public string netname; public uint type; public string remark; }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetShareEnum(string servername, int level, out IntPtr bufptr, int prefmaxlen, out int entriesread, out int totalentries, IntPtr resume_handle);

    [DllImport("netapi32.dll")] private static extern int NetApiBufferFree(IntPtr buffer);
}
