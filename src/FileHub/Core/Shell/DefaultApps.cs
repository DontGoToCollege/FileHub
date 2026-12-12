using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using FileHub.Platform;
using Microsoft.Win32;

namespace FileHub.Core.Shell;

/// <summary>
/// Windows' default apps, read and set directly. A type is an extension (".mp4") or a link protocol ("https"). Windows
/// gives programs no API to set a default, so this writes the user's UserChoice the way Windows Settings does (ProgId
/// plus Windows' checksum, as GlassHouse and SetUserFTA do), after checking the checksum matches defaults Windows wrote
/// itself on this PC; anything Windows still refuses (its driver guards the browser and PDF) is reported back.
/// </summary>
public static class DefaultApps
{
    /// <summary>An app that can open some types: its name and, per type, the ProgId to make the default.</summary>
    public sealed record App(string Name, Dictionary<string, string> ProgIds, string? SettingsLink);

    private const string FileExts = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts";
    private const string UrlAssoc = @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations";
    private const string Experience = "User Choice set via Windows User Experience {D18B6DD5-6124-4341-9318-804003BAFA0B}";

    public static bool IsLink(string type) => !type.StartsWith('.');

    /// <summary>The ProgId Windows opens the type with now ("" if none).</summary>
    public static string CurrentProgId(string type) => Query(type, 20);   // ASSOCSTR_PROGID

    /// <summary>The name of the app the type opens with now ("" if none, or the app is gone).</summary>
    public static string CurrentApp(string type) => Query(type, 4);       // ASSOCSTR_FRIENDLYAPPNAME

    public static string CurrentExe(string type) => Query(type, 2);       // ASSOCSTR_EXECUTABLE

    private static string Query(string assoc, int what, bool progId = false)
    {
        int flags = 0x400 | (!progId && IsLink(assoc) ? 0x1000 : 0);   // INIT_IGNOREUNKNOWN (| IS_PROTOCOL)
        uint n = 512;
        var sb = new StringBuilder((int)n);
        return Native.AssocQueryStringW(flags, what, assoc, null, sb, ref n) == 0 ? sb.ToString() : "";
    }

    /// <summary>The apps that can open any of <paramref name="types"/>: the ones registered with Windows (Default apps'
    /// own list) and the ones a type lists under OpenWithProgids, merged by name.</summary>
    public static List<App> AppsFor(IReadOnlyList<string> types)
    {
        var apps = new Dictionary<string, App>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, string type, string progId, string? link)
        {
            if (name.Length == 0 || progId.Length == 0) return;
            if (!apps.TryGetValue(name, out var a)) apps[name] = a = new App(name, new(StringComparer.OrdinalIgnoreCase), link);
            a.ProgIds.TryAdd(type, progId);
        }

        foreach (var (hive, link) in new[] { (Registry.CurrentUser, "registeredAppUser"), (Registry.LocalMachine, "registeredAppMachine") })
            foreach (var keyPath in new[] { @"Software\RegisteredApplications", @"Software\RegisteredApplications\PackagedApps" })
            {
                using var reg = hive.OpenSubKey(keyPath);
                if (reg == null) continue;
                foreach (var valueName in reg.GetValueNames())
                {
                    if (reg.GetValue(valueName) is not string capPath) continue;
                    using var cap = hive.OpenSubKey(capPath);
                    if (cap == null) continue;
                    string name = Indirect(cap.GetValue("ApplicationName") as string) is { Length: > 0 } n ? n : valueName;
                    using var files = cap.OpenSubKey("FileAssociations");
                    using var urls = cap.OpenSubKey("URLAssociations");
                    foreach (var t in types)
                        if ((IsLink(t) ? urls : files)?.GetValue(t) is string pid && ProgIdWorks(pid))
                            Add(name, t, pid, $"ms-settings:defaultapps?{link}={Uri.EscapeDataString(valueName)}");
                }
            }

        foreach (var t in types.Where(t => !IsLink(t)))
            foreach (var pid in OpenWithProgIds(t))
                if (ProgIdWorks(pid)) Add(Query(pid, 4, progId: true), t, pid, null);

        return apps.Values.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // a ProgId Windows can open things with (an uninstalled app's leftovers aren't)
    private static bool ProgIdWorks(string progId) => Query(progId, 2, progId: true).Length > 0 || Query(progId, 4, progId: true).Length > 0;

    private static IEnumerable<string> OpenWithProgIds(string ext)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hive, path) in new[] { (Registry.CurrentUser, $@"Software\Classes\{ext}\OpenWithProgids"), (Registry.LocalMachine, $@"Software\Classes\{ext}\OpenWithProgids"), (Registry.CurrentUser, $@"{FileExts}\{ext}\OpenWithProgids") })
        {
            using var k = hive.OpenSubKey(path);
            if (k != null) foreach (var v in k.GetValueNames()) if (v.Length > 0 && seen.Add(v)) yield return v;
        }
    }

    /// <summary>Makes each type's ProgId its default; returns the types Windows doesn't open with it afterwards (refused).</summary>
    public static List<string> Set(IEnumerable<KeyValuePair<string, string>> choices)
    {
        var list = choices.ToList();
        foreach (var (t, pid) in list) if (!CurrentProgId(t).Equals(pid, StringComparison.OrdinalIgnoreCase)) Write(t, pid);
        Changed();   // also clears Windows' lookup cache, so the check below sees the new defaults
        return list.Where(c => !CurrentProgId(c.Key).Equals(c.Value, StringComparison.OrdinalIgnoreCase)).Select(c => c.Key).ToList();
    }

    private static void Write(string type, string progId)
    {
        string? sid = WindowsIdentity.GetCurrent().User?.Value;
        if (sid == null) return;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(IsLink(type) ? $@"{UrlAssoc}\{type}" : $@"{FileExts}\{type}", writable: true);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var at = DateTime.UtcNow;
                key.DeleteSubKey("UserChoice", throwOnMissingSubKey: false);   // UserChoice denies the user SetValue; deleting it through the parent is allowed
                using (var choice = key.CreateSubKey("UserChoice", writable: true))
                {
                    choice.SetValue("ProgId", progId);
                    choice.SetValue("Hash", Hash(type, sid, progId, at));
                }
                if (Minute(DateTime.UtcNow) == Minute(at)) break;   // the checksum covers the minute: redo one that straddled it
            }
        }
        catch (Exception e) { Log.Warn($"Default apps: {type} → {progId} refused: {e.Message}"); }
    }

    /// <summary>Tells Explorer and the desktop that defaults changed (icons and type names refresh).</summary>
    public static void Changed() => SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);   // SHCNE_ASSOCCHANGED

    /// <summary>Whether the checksum matches defaults Windows itself wrote here (true when there are none to compare):
    /// if Windows ever changes how it signs them, nothing is written.</summary>
    public static bool ChecksumMatchesWindows()
    {
        string? sid = WindowsIdentity.GetCurrent().User?.Value;
        if (sid == null) return false;
        using var exts = Registry.CurrentUser.OpenSubKey(FileExts);
        if (exts == null) return true;
        int compared = 0;
        foreach (var ext in exts.GetSubKeyNames())
        {
            using var choice = exts.OpenSubKey($@"{ext}\UserChoice");
            if (choice?.GetValue("ProgId") is not string pid || choice.GetValue("Hash") is not string hash || LastWrite(choice) is not { } written) continue;
            if (Hash(ext, sid, pid, written) != hash) return false;
            if (++compared == 5) break;
        }
        return true;
    }

    private static DateTime? LastWrite(RegistryKey key)
    {
        if (RegQueryInfoKeyW(key.Handle.DangerousGetHandle(), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out long ft) != 0) return null;
        return DateTime.FromFileTimeUtc(ft);
    }

    private static DateTime Minute(DateTime utc) => new(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, 0, DateTimeKind.Utc);

    /// <summary>Windows' UserChoice checksum: MD5 of type, SID, ProgId, the minute and a fixed phrase (lower case),
    /// folded by two multiply-shift passes. The same code as GlassHouse's Win32UserChoiceApi, checked there against 141
    /// defaults Windows wrote.</summary>
    internal static string Hash(string type, string sid, string progId, DateTime writtenUtc)
    {
        long fileTime = Minute(writtenUtc).ToFileTimeUtc();
        string stamp = ((uint)(fileTime >> 32)).ToString("x8") + ((uint)fileTime).ToString("x8");
        string info = (type + sid + progId + stamp + Experience).ToLowerInvariant();
        var data = new byte[info.Length * 2 + 2];
        Encoding.Unicode.GetBytes(info, 0, info.Length, data, 0);
        var md5 = MD5.HashData(data);
        int length = ((data.Length & 4) <= 1 ? 1 : 0) + (data.Length >> 2) - 1;
        if (length <= 1) return "";
        uint rounds = ((uint)(length - 2) >> 1) + 1;
        uint m0 = BitConverter.ToUInt32(md5, 0) | 1, m1 = BitConverter.ToUInt32(md5, 4) | 1;
        uint cache, out1, out2;
        int p;
        unchecked
        {
            cache = 0; out1 = 0; out2 = 0; p = 0;
            uint a = m0 + 0x69FB0000u, b = m1 + 0x13DB0000u;
            for (uint n = rounds; n > 0; n--)
            {
                uint r0 = BitConverter.ToUInt32(data, p) + out1, r1 = BitConverter.ToUInt32(data, p + 4);
                p += 8;
                uint r2 = r0 * a - 0x10FA9605u * (r0 >> 16);
                uint r2b = 0x79F8A395u * r2 + 0x689B6B9Fu * (r2 >> 16);
                uint r3 = 0xEA970001u * r2b - 0x3C101569u * (r2b >> 16);
                uint r4 = r3 + r1, r5 = cache + r3;
                uint r6 = r4 * b - 0x3CE8EC25u * (r4 >> 16);
                uint r6b = 0x59C3AF2Du * r6 - 0x2232E0F1u * (r6 >> 16);
                out1 = 0x1EC90001u * r6b + 0x35BD1EC9u * (r6b >> 16);
                out2 = r5 + out1;
                cache = out2;
            }
            uint h0 = out1, h1 = out2;
            cache = 0; out1 = 0; out2 = 0; p = 0;
            for (uint n = rounds; n > 0; n--)
            {
                uint r0 = BitConverter.ToUInt32(data, p) + out1;
                p += 8;
                uint r1 = r0 * m0;
                uint r1b = 0xB1110000u * r1 - 0x30674EEFu * (r1 >> 16);
                uint r2 = 0x5B9F0000u * r1b - 0x78F7A461u * (r1b >> 16);
                uint r2b = 0x12CEB96Du * (r2 >> 16) - 0x46930000u * r2;
                uint r3 = 0x1D830000u * r2b + 0x257E1D83u * (r2b >> 16);
                uint r4 = m1 * (r3 + BitConverter.ToUInt32(data, p - 4));
                uint r4b = 0x16F50000u * r4 - 0x5D8BE90Bu * (r4 >> 16);
                uint r5 = 0x96FF0000u * r4b - 0x2C7C6901u * (r4b >> 16);
                uint r5b = 0x2B890000u * r5 + 0x7C932B89u * (r5 >> 16);
                out1 = 0x9F690000u * r5b - 0x405B6097u * (r5b >> 16);
                out2 = out1 + cache + r3;
                cache = out2;
            }
            var result = new byte[8];
            BitConverter.GetBytes(out1 ^ h0).CopyTo(result, 0);
            BitConverter.GetBytes(out2 ^ h1).CopyTo(result, 4);
            return Convert.ToBase64String(result);
        }
    }

    private static string Indirect(string? s)
    {
        if (string.IsNullOrEmpty(s) || s[0] != '@') return s ?? "";
        var sb = new StringBuilder(512);
        return SHLoadIndirectString(s, sb, sb.Capacity, IntPtr.Zero) == 0 ? sb.ToString() : "";
    }

    [DllImport("shell32.dll")] private static extern void SHChangeNotify(int eventId, int flags, IntPtr a, IntPtr b);
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] private static extern int SHLoadIndirectString(string src, StringBuilder buf, int size, IntPtr reserved);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegQueryInfoKeyW(IntPtr key, IntPtr cls, IntPtr clsLen, IntPtr reserved, IntPtr subKeys, IntPtr maxSubKeyLen, IntPtr maxClassLen, IntPtr values, IntPtr maxValueNameLen, IntPtr maxValueLen, IntPtr securityDescriptor, out long lastWrite);
}
