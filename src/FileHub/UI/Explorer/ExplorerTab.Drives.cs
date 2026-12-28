using System.IO;
using FileHub.Core.Search;
using FileHub.Platform;
using FileHub.UI.Common;

namespace FileHub.UI.Explorer;

/// <summary>A tab's drive rows (This PC and Home): read side by side with a time limit, last known space kept per drive.</summary>
public sealed partial class ExplorerTab
{
    /// <summary>A drive to list: present (a sleeping disk counts, asked without waking it) or ready.</summary>
    public static bool DriveReady(DriveInfo d) => DriveState.IsAsleep(d.Name) || d.IsReady;

    private static readonly Dictionary<string, (string Label, DriveSpace? Space)> DriveCache = new(StringComparer.OrdinalIgnoreCase);

    private sealed record DriveFacts(bool Ready, bool Asleep, string Label, DriveSpace? Space);
    private static readonly Dictionary<string, Task<DriveFacts>> DriveReads = new(StringComparer.OrdinalIgnoreCase);

    private static (string Label, DriveSpace? Space) Cached(string root)
    {
        lock (DriveCache) return DriveCache.TryGetValue(root, out var c) ? c : ("", null);
    }

    /// <summary>One read per drive at a time, on its own thread: a network drive that hangs holds only itself.</summary>
    private static Task<DriveFacts> ReadDrive(DriveInfo d)
    {
        string root = d.Name;
        lock (DriveReads)
        {
            if (DriveReads.TryGetValue(root, out var t) && !t.IsCompleted) return t;
            return DriveReads[root] = Task.Factory.StartNew(() =>
            {
                try
                {
                    if (DriveState.IsAsleep(root)) return new DriveFacts(true, true, DriveLabel(root), Cached(root).Space);
                    if (!d.IsReady) return new DriveFacts(false, false, "", null);
                    DriveSpace? space = null;
                    try { space = new DriveSpace(d.AvailableFreeSpace, d.TotalSize); } catch { }
                    string label = DriveLabel(root);
                    lock (DriveCache) DriveCache[root] = (label, space);
                    return new DriveFacts(true, false, label, space);
                }
                catch (Exception e) { Log.Warn($"Drive {root}: {e.Message}"); return new DriveFacts(false, false, "", null); }
            }, TaskCreationOptions.LongRunning);
        }
    }

    private static void Apply(FileItem item, DriveFacts f)
    {
        string space = f.Space is { Total: > 0 } s ? $"{SizeRange.Format(s.Free)} free of {SizeRange.Format(s.Total)}" : "";
        item.SetDrive(f.Label, f.Space, !f.Asleep ? space : space.Length > 0 ? "Asleep · " + space : "Asleep");
    }

    /// <param name="kinds">This PC: Type says what kind of drive (the space has its own column).</param>
    internal static void AddDrives(List<FileItem> list, bool kinds)
    {
        var drives = DriveInfo.GetDrives();
        var reads = drives.Select(ReadDrive).ToArray();
        Task.WaitAll(reads, 400);   // a slower one is listed anyway and filled in when it answers
        for (int i = 0; i < drives.Length; i++)
        {
            var read = reads[i];
            if (read.IsCompleted && !read.Result.Ready) continue;
            string root = drives[i].Name;
            string? kind = !kinds ? null : drives[i].DriveType switch
            {
                DriveType.Fixed => "Local Disk", DriveType.Removable => "Removable drive", DriveType.Network => "Network drive",
                DriveType.CDRom => "CD drive", _ => "Drive",
            };
            var item = FileItem.DriveVirtual($"Drive ({root.TrimEnd('\\')})", root, kind);
            if (read.IsCompleted) Apply(item, read.Result);
            else
            {
                var (label, space) = Cached(root);
                Apply(item, new DriveFacts(true, false, label.Length > 0 ? label : item.Name, space));
                read.ContinueWith(t => { if (t.Result.Ready) Apply(item, t.Result); }, TaskScheduler.Default);
            }
            list.Add(item);
        }
    }
}
