using System.IO;
using System.Security.Cryptography;
using System.Text;
using FileHub.Platform;

namespace FileHub.Core.Pdf;

/// <summary>Drafts and backups of filled PDFs on disk. An unsaved version found on disk: the file it began as, the version itself and what the file on disk was then.</summary>
public sealed record PdfDraft(byte[] Original, byte[] DiskHash, PdfState State)
{
    public byte[] Bytes => State.Whole ? State.Data! : Original.Concat(State.Data!).ToArray();
}

/// <summary>
/// The safety nets on disk, both under FileHub-Data: pdf-drafts holds every file's unsaved version (written after each
/// change, so a crash or restart loses at most the last one), pdf-backups a copy of each file as it was before FileHub
/// first wrote over it (30 days, 1 GB at most).
/// </summary>
public static class PdfDrafts
{
    public static string? TestRoot;   // --selftest points these at its temp folder
    private static string Root => TestRoot ?? Paths.DataDir;
    public static string DraftFolder => Path.Combine(Root, "pdf-drafts");
    public static string BackupFolder => Path.Combine(Root, "pdf-backups");
    public const long BackupBytes = 1L << 30;
    public const int BackupDays = 30;

    private static string Key(string path) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())))[..16];
    private static string DraftFile(string path) => Path.Combine(DraftFolder, Key(path) + ".draft");
    // named by what's in it: written once, and never mistaken for another version's
    private static string OriginalFile(string path, byte[] hash) => Path.Combine(DraftFolder, $"{Key(path)}-{Convert.ToHexString(hash)[..16]}.orig");

    private static void WriteWhole(string file, Action<Stream> write)
    {
        string temp = file + ".tmp";
        using (var s = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            write(s);
            s.Flush(true);
        }
        File.Move(temp, file, true);
    }

    /// <summary>Writes the unsaved version, or removes the draft when there's nothing unsaved.</summary>
    public static void Save(PdfDoc doc)
    {
        if (!doc.Dirty) { Delete(doc.Path); return; }
        Directory.CreateDirectory(DraftFolder);
        var originalHash = SHA256.HashData(doc.Original);
        string original = OriginalFile(doc.Path, originalHash);
        var state = doc.Current;
        // undone back to the original while the disk holds something else: the draft is then the whole original
        byte[] data = state.Data ?? doc.Original;
        bool whole = state.Data == null || state.Whole;
        if (!File.Exists(original) || new FileInfo(original).Length != doc.Original.Length) WriteWhole(original, s => s.Write(doc.Original));
        WriteWhole(DraftFile(doc.Path), s =>
        {
            var w = new BinaryWriter(s, Encoding.UTF8);
            w.Write("FHPD1"); w.Write(doc.Path); w.Write(doc.DiskHash); w.Write(originalHash); w.Write(whole); w.Write(state.Expected);
            w.Write(data.Length); w.Write(data);
            w.Flush();
        });
    }

    public static bool Exists(string path) => File.Exists(DraftFile(path));

    /// <summary>Null when there's none, or it can't be read whole (it's then left where it is).</summary>
    public static PdfDraft? Load(string path)
    {
        try
        {
            string draft = DraftFile(path);
            if (!File.Exists(draft)) return null;
            using var r = new BinaryReader(File.OpenRead(draft), Encoding.UTF8);
            if (r.ReadString() != "FHPD1" || !r.ReadString().Equals(path, StringComparison.OrdinalIgnoreCase)) return null;
            byte[] disk = r.ReadBytes(32), originalHash = r.ReadBytes(32);
            bool whole = r.ReadBoolean();
            string expected = r.ReadString();
            int length = r.ReadInt32();
            byte[] data = r.ReadBytes(length), bytes = File.ReadAllBytes(OriginalFile(path, originalHash));
            if (data.Length != length || !SHA256.HashData(bytes).AsSpan().SequenceEqual(originalHash)) return null;
            return new(bytes, disk, new(data, whole, expected));
        }
        catch (Exception e) { Log.Warn($"PDF draft of {path} unreadable: {e.Message}"); return null; }
    }

    public static void Delete(string path)
    {
        try
        {
            File.Delete(DraftFile(path));
            if (Directory.Exists(DraftFolder)) foreach (var f in Directory.GetFiles(DraftFolder, Key(path) + "-*.orig")) File.Delete(f);
        }
        catch (Exception e) { Log.Warn($"PDF draft of {path} not removed: {e.Message}"); }
    }

    /// <summary>Keeps a copy of the file as it is now, unless the newest copy of it is where it began (our own saves only add
    /// to the end). <paramref name="replacing"/>: the user chose to write over something else, so only an identical copy will
    /// do. Throws when it can't, and then nothing may be written over the file.</summary>
    public static void Backup(string path, byte[] now, bool replacing = false)
    {
        Directory.CreateDirectory(BackupFolder);
        string key = Key(path)[..8], name = Path.GetFileNameWithoutExtension(path);
        if (name.Length > 80) name = name[..80];
        var mine = new DirectoryInfo(BackupFolder).GetFiles($"*({key})*.pdf").OrderByDescending(f => f.LastWriteTimeUtc).ToList();
        if (mine.Count > 0 && mine[0].LastWriteTimeUtc > DateTime.UtcNow.AddDays(-BackupDays) && (replacing ? mine[0].Length == now.Length : mine[0].Length <= now.Length))
        {
            var kept = File.ReadAllBytes(mine[0].FullName);
            if (now.AsSpan(0, kept.Length).SequenceEqual(kept)) return;
        }
        string file = Path.Combine(BackupFolder, $"{name} ({key}) {DateTime.Now:yyyy-MM-dd HHmmss.fff}.pdf");
        WriteWhole(file, s => s.Write(now));
        Prune(file);
    }

    /// <summary>Old copies go, then the oldest until they fit; never the one just written.</summary>
    private static void Prune(string keep)
    {
        try
        {
            long total = 0;
            foreach (var f in new DirectoryInfo(BackupFolder).GetFiles("*.pdf").OrderByDescending(f => f.FullName.Equals(keep, StringComparison.OrdinalIgnoreCase)).ThenByDescending(f => f.LastWriteTimeUtc))
            {
                total += f.Length;
                if (!f.FullName.Equals(keep, StringComparison.OrdinalIgnoreCase) && (total > BackupBytes || f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-BackupDays))) f.Delete();
            }
        }
        catch (Exception e) { Log.Warn("PDF backups not tidied: " + e.Message); }
    }
}
