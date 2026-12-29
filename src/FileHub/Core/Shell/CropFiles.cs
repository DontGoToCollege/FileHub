using System.IO;
using System.Runtime.InteropServices;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>What a crop's save did: the file written (null: nothing was), why not or a note, and the original in the
/// Recycle Bin when it was replaced.</summary>
public sealed record CropResult(string? Saved, string? Message = null, BinItem? Original = null);

/// <summary>Putting a cropped file in place (pictures and videos): a temp file beside the original, then either a new name
/// or a swap that never loses the original without saying so.</summary>
public static class CropFiles
{
    public const string Declined = "Nothing was changed.";
    private static readonly HashSet<string> Temps = new(StringComparer.OrdinalIgnoreCase);

    public static string Temp(string path, string ext)
    {
        string t = Path.Combine(Path.GetDirectoryName(path)!, $"~{Path.GetFileNameWithoutExtension(path)}.cropping-{Guid.NewGuid().ToString("N")[..8]}{ext}");
        lock (Temps) Temps.Add(t);
        return t;
    }

    /// <summary>A temporary file with a name of its own (a conversion's .fhpart) is treated like a crop's, until <see cref="Drop"/>.</summary>
    internal static void Hide(string temp) { lock (Temps) Temps.Add(temp); }

    /// <summary>A temp file that turned out to be the only copy: never dropped, and shown in folder lists.</summary>
    internal static void Keep(string temp) { lock (Temps) Temps.Remove(temp); }

    /// <summary>A half-written crop: folder lists leave it out, or stepping back from the video would open it.</summary>
    public static bool IsTemp(string path)
    {
        lock (Temps) return Temps.Count > 0 && Temps.Contains(path);
    }

    public static void Drop(string temp)
    {
        for (int i = 0; ; i++)
        {
            try { File.Delete(temp); break; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (i >= 20) { Log.Warn($"Crop: couldn't remove {temp}: {e.Message}"); break; }
                Thread.Sleep(100);   // a killed encoder lets go a moment later
            }
        }
        lock (Temps) Temps.Remove(temp);
    }

    /// <summary>FileHub is closing: no half files stay behind.</summary>
    public static void DropAll()
    {
        string[] all;
        lock (Temps) all = Temps.ToArray();
        // never the second name of an original that's being swapped: it may be the only one left
        foreach (var t in all) if (!t.EndsWith(".original", StringComparison.Ordinal)) Drop(t);
    }

    /// <summary>Why the file can't be replaced now, or null.</summary>
    public static string? Blocked(string path)
    {
        if (!File.Exists(path)) return "The file was deleted or moved meanwhile.";
        if ((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0) return "The file is read-only.";
        for (int i = 0; ; i++)
        {
            try { using var f = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return null; }
            catch (UnauthorizedAccessException) { return "Windows doesn't allow changing this file."; }
            catch (IOException) when (i < 15) { Thread.Sleep(200); }   // a thumbnail being made, a player closing
            catch (IOException) { return "The file is in use by another program."; }
        }
    }

    /// <summary>The temp file becomes "name (cropped).ext".</summary>
    public static CropResult AsCopy(string path, string temp, string? note = null)
    {
        while (true)
        {
            string to = CropMath.CopyName(path, Path.GetExtension(temp), p => File.Exists(p) || Directory.Exists(p));
            try { File.Move(temp, to); lock (Temps) Temps.Remove(temp); return new(to, note); }
            catch (IOException) when (File.Exists(to)) { }   // taken between the look and the move: the next number
        }
    }

    /// <summary>The temp file takes the original's place and the original goes to the Recycle Bin. Where it can't
    /// (<paramref name="withoutBin"/> asks), it's only replaced on a yes. Run it on an STA thread.</summary>
    public static CropResult Replace(string path, string temp, Func<string, bool> withoutBin)
    {
        if (Blocked(path) is { } why) return new(null, why);
        // really on the disk before the original goes: a power cut right after the swap must not leave an empty file
        using (var f = new FileStream(temp, FileMode.Open, FileAccess.ReadWrite)) f.Flush(flushToDisk: true);
        var created = File.GetCreationTimeUtc(path);
        var attributes = File.GetAttributes(path);
        // a second name for the same data: if Windows deletes instead of recycling, the original is still here
        string keep = Temp(path, ".original");
        BinItem? binned = null;
        if (CreateHardLinkW(keep, path, IntPtr.Zero) || CopyOnFixedDrive(path, keep))
        {
            var since = DateTime.UtcNow.AddSeconds(-2);
            var op = new Native.SHFILEOPSTRUCT
            {
                wFunc = Native.FO_DELETE, pFrom = path + "\0\0",
                fFlags = (ushort)(Native.FOF_ALLOWUNDO | Native.FOF_NOCONFIRMATION | Native.FOF_SILENT | Native.FOF_NOERRORUI),
            };
            if (FileOperations.Run(ref op) != 0 || File.Exists(path)) return new(null, "The original couldn't be moved to the Recycle Bin." + PutBack(keep, path, created));
            binned = RecycleBin.Items(new[] { Path.GetPathRoot(path)! })
                .Where(i => i.DeletedUtc >= since && i.OriginalPath.Equals(path, StringComparison.OrdinalIgnoreCase))
                .MaxBy(i => i.DeletedUtc);
            if (binned == null && PutBack(keep, path, created) is { Length: > 0 } lost) return new(null, "The file wasn't replaced." + lost);   // it wasn't recycled: put back, then ask
        }
        try
        {
            if (binned == null)
            {
                if (!withoutBin(path)) { Drop(keep); return new(null, Declined); }
                File.Move(temp, path, overwrite: true);
            }
            else File.Move(temp, path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (binned != null) RecycleBin.Restore(new[] { binned });
            return new(null, "The file couldn't be replaced: " + e.Message + PutBack(keep, path, created));
        }
        lock (Temps) Temps.Remove(temp);
        Drop(keep);
        try { File.SetCreationTimeUtc(path, created); File.SetAttributes(path, attributes); } catch { }
        return new(path, null, binned);
    }

    /// <summary>Nothing was replaced: the guard is dropped, or takes the original's name again where that's gone. Where even
    /// that fails it stays, shown in folder lists, and the answer (else empty) says what it's called.</summary>
    private static string PutBack(string keep, string path, DateTime created)
    {
        if (File.Exists(path)) { Drop(keep); return ""; }
        try { File.Move(keep, path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $" The original is now called \"{Path.GetFileName(keep)}\"."; }
        finally { lock (Temps) Temps.Remove(keep); }
        try { File.SetCreationTimeUtc(path, created); } catch { }   // the guard can be a copy
        return "";
    }

    /// <summary>exFAT and FAT have a Recycle Bin but no second names: there a copy guards the original. Not on network
    /// drives and sticks, which have no bin anyway.</summary>
    private static bool CopyOnFixedDrive(string path, string keep)
    {
        try
        {
            if (new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed) return false;
            File.Copy(path, keep);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { Drop(keep); return false; }
    }

    /// <summary>A write failure in the owner's words.</summary>
    public static string Why(Exception e) => e switch
    {
        _ when (e.HResult & 0xFFFF) is 112 or 39 => "The disk is full.",
        UnauthorizedAccessException => "Windows doesn't allow writing in this folder.",
        FileNotFoundException or DirectoryNotFoundException => "The file was deleted or moved meanwhile.",
        _ => e.Message,
    };

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool CreateHardLinkW(string newName, string existing, IntPtr security);
}
