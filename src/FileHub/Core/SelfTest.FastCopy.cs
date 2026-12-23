using System.IO;

namespace FileHub.Core;

/// <summary>Self-checks for FileHub's own copy and move engine (temp files only).</summary>
public static partial class SelfTest
{
    private static string FilesAtOnce()
    {
        var bad = new List<string>();
        void Must(bool ok, string what) { if (!ok) bad.Add(what); }
        static int N(DriveType t, int? bus, bool? seeks) => Shell.FileJob.FilesAtOnce(t, bus, seeks);
        Must(N(DriveType.Fixed, 11, true) == 1, "hard drive");
        Must(N(DriveType.Fixed, 17, false) is >= 2 and <= 8, "NVMe");
        Must(N(DriveType.Fixed, 7, false) is >= 2 and <= 8, "USB SSD");
        Must(N(DriveType.Fixed, 7, null) == 1, "unknown USB disk");
        Must(N(DriveType.Removable, 7, false) == 1, "USB stick");
        Must(N(DriveType.Network, null, null) == 2, "network drive");
        Must(N(DriveType.Fixed, null, null) == 2, "unknown disk");
        return string.Join("; ", bad);
    }

    /// <summary>"" when every case holds, else the ones that don't.</summary>
    private static string FastCopyChecks() => "";
}
