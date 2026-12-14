using System.IO;
using System.IO.Compression;
using System.Text;
using FileHub.Platform;

namespace FileHub.Core.Indexing;

/// <summary>Binary snapshot of the index ("index.fhdb") so the app is searchable instantly on startup.</summary>
public static class IndexStore
{
    private const uint Magic = 0x46484442; // "FHDB"
    private const int Version = 1;

    // the .tmp can be briefly held by another process (virus scanner, a second FileHub): retry a few times before failing
    private static FileStream OpenForWrite(string tmp)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { return new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20); }
            catch (IOException) when (attempt < 5) { Thread.Sleep(500); }
        }
    }

    public static void Save(FileIndex index, string path)
    {
        string tmp = path + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var fs = OpenForWrite(tmp))
        using (var bw = new BinaryWriter(fs, Encoding.UTF8))
        {
            bw.Write(Magic);
            bw.Write(Version);
            index.WriteCompact(bw);
        }
        File.Move(tmp, path, true);
    }

    public static FileIndex? Load(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
            using var br = new BinaryReader(fs, Encoding.UTF8);
            if (br.ReadUInt32() != Magic) return null;
            int ver = br.ReadInt32();
            if (ver != Version) return null;
            long built = br.ReadInt64();
            int count = br.ReadInt32();
            var index = new FileIndex(count + 1024) { BuiltUtc = new DateTime(built, DateTimeKind.Utc) };
            var bytes = new byte[1024]; var chars = new char[1024];   // names go straight into the pool, no string each
            for (int i = 0; i < count; i++)
            {
                int n = br.Read7BitEncodedInt();
                if (n > bytes.Length) { bytes = new byte[n]; chars = new char[n]; }
                br.BaseStream.ReadExactly(bytes, 0, n);
                var name = chars.AsSpan(0, Encoding.UTF8.GetChars(bytes.AsSpan(0, n), chars));
                int parent = br.ReadInt32();
                long size = br.ReadInt64();
                long modified = br.ReadInt64();
                long created = br.ReadInt64();
                var attrs = (FileAttributes)br.ReadInt32();
                if (parent < 0) index.AddRoot(name.ToString());
                else
                {
                    int id = index.AppendRaw(name, parent, size, modified, created, attrs);
                    if ((attrs & FileAttributes.Directory) != 0) index.RegisterDirectory(index.PathOf(id), id);
                }
            }
            return index;
        }
        catch (Exception ex)
        {
            Log.Error("Failed to load index snapshot", ex);
            return null;
        }
    }
}
