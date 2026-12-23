using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using FileHub.Core.Shell;

namespace FileHub.Core;

/// <summary>Self-checks for making zips (temp files only): .NET and 7-Zip read what FileHub wrote.</summary>
public static partial class SelfTest
{
    private static string ZipMakeChecks()
    {
        string root = Path.Combine(Path.GetTempPath(), "FileHub-zipmake-" + Guid.NewGuid().ToString("N")[..8]);
        var bad = new List<string>();
        void Must(string what, bool ok) { if (!ok) bad.Add(what); }
        string At(string name) => Path.Combine(root, name);
        void Put(string name, byte[] data) { Directory.CreateDirectory(Path.GetDirectoryName(At(name))!); File.WriteAllBytes(At(name), data); }
        ZipMake.Result Make(string target, Func<List<string>, bool>? keep, Action<FileJob, string>? stage, params string[] items)
            => FileJob.Run("selftest", items.Select(At), job => ZipMake.Run(job, items.Select(At).ToList(), At(target), keep ?? (_ => throw new InvalidOperationException("asked")), s => stage?.Invoke(job, s), At("records")));
        bool Leftovers() => Directory.EnumerateFiles(root, "*.fhpart*").Any() || Directory.Exists(At("records")) && Directory.EnumerateFiles(At("records")).Any();
        try
        {
            // joined CRCs of two stretches are the CRC of both
            var noise = new byte[5_300_000]; new Random(5).NextBytes(noise);
            Array.Fill(noise, (byte)'a', 1_500_000, 2_200_000);   // blocks that shrink and blocks that don't
            Must("joined CRC", new[] { 0, 1, 7, 4096, 5_299_999 }.All(k => ZipWriter.Join(CropMetadata.Crc(noise.AsSpan(0, k)), CropMetadata.Crc(noise.AsSpan(k)), noise.Length - k) == CropMetadata.Crc(noise)));

            for (int i = 0; i < 200; i++) Put($@"Tree\d{i % 5}\n{i}.txt", Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("text " + i + " ", i))));
            Put(@"Tree\big.bin", noise); Put(@"Tree\big.mp4", noise); Put(@"Tree\one block.bin", noise[..ZipWriter.Block]); Put(@"Tree\one more.bin", noise[..(ZipWriter.Block + 1)]);
            Put(@"Tree\Ünïcode ☃ 日本.txt", Encoding.UTF8.GetBytes("snow")); Put(@"Tree\zero.dat", Array.Empty<byte>()); Put(@"Tree\.dots", new byte[] { 1 });
            Directory.CreateDirectory(At(@"Tree\empty\inner"));
            var when = new DateTime(2019, 3, 4, 5, 6, 7, 123, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(At(@"Tree\big.bin"), when); Directory.SetLastWriteTimeUtc(At(@"Tree\empty"), when); File.SetLastWriteTimeUtc(At(@"Tree\zero.dat"), new DateTime(1975, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetAttributes(At(@"Tree\zero.dat"), FileAttributes.ReadOnly | FileAttributes.Hidden);
            using (var mk = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{At(@"Tree\link")}\" \"{Path.GetTempPath().TrimEnd('\\')}\"") { CreateNoWindow = true })!) mk.WaitForExit();

            var want = Directory.EnumerateFileSystemEntries(At("Tree"), "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Append(At("Tree"))
                .ToDictionary(p => p[(root.Length + 1)..].Replace('\\', '/') + (Directory.Exists(p) ? "/" : ""), p => p, StringComparer.Ordinal);
            var r = Make("Tree.zip", null, null, "Tree");
            Must("made", r.Path == At("Tree.zip") && r.Files == 207 && r.Left.Count == 0 && r.Links.SequenceEqual(new[] { At(@"Tree\link") }));
            using (var z = ZipFile.OpenRead(r.Path!))
            {
                Must(".NET sees the same list", z.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal).SequenceEqual(want.Keys.Order(StringComparer.Ordinal)));
                foreach (var e in z.Entries.Where(e => !e.FullName.EndsWith('/')))
                {
                    using var s = e.Open(); var m = new MemoryStream(); s.CopyTo(m);
                    if (!want.TryGetValue(e.FullName, out var from) || !m.GetBuffer().AsSpan(0, (int)m.Length).SequenceEqual(File.ReadAllBytes(from))) Must("bytes of " + e.FullName, false);
                }
                Must("the date .NET reads", (when.ToLocalTime() - z.GetEntry("Tree/big.bin")!.LastWriteTime.DateTime).TotalSeconds is >= 0 and < 2 && z.GetEntry("Tree/zero.dat")!.LastWriteTime.Year == 1980);
                Must("packed things are stored", z.GetEntry("Tree/big.mp4")!.CompressedLength == noise.Length && z.GetEntry("Tree/big.bin")!.CompressedLength < noise.Length - 2_000_000);
            }
            var back = Unzip.Run(r.Path!, "", null, At("back"), _ => Unzip.Clash.Cancel);
            Must("FileHub unzips it", back.Files == 207 && back.Problems.Count == 0 && Directory.Exists(At(@"back\Tree\empty\inner")));

            bool seven = Library.SevenZip.Installed;
            if (seven)
            {
                ZipFolder.SevenZip($"t -y -p- \"{r.Path}\"", 60_000);
                ZipFolder.SevenZip($"x -y -p- -o\"{At("seven")}\" \"{r.Path}\"", 60_000);
                Must("7-Zip unpacks the same", want.All(w => w.Key.EndsWith('/') ? Directory.Exists(At("seven/" + w.Key)) : File.ReadAllBytes(At("seven/" + w.Key)).AsSpan().SequenceEqual(File.ReadAllBytes(w.Value))));
                Must("7-Zip has the exact dates", File.GetLastWriteTimeUtc(At(@"seven\Tree\big.bin")) == when && Directory.GetLastWriteTimeUtc(At(@"seven\Tree\empty")) == when
                    && File.GetAttributes(At(@"seven\Tree\zero.dat")).HasFlag(FileAttributes.ReadOnly | FileAttributes.Hidden));
                r = Make("Tree.7z", null, null, "Tree");
                Must(".7z", r.Path == At("Tree.7z") && r.Files == 207 && r.Left.Count == 0 && r.Links.Count == 1
                    && ZipFolder.Entries(r.Path).Select(e => e.Name.TrimEnd('/') + (e.IsFolder ? "/" : "")).Order(StringComparer.Ordinal).SequenceEqual(want.Keys.Order(StringComparer.Ordinal)));
            }

            // names: taken ones get a number, two alike are both kept, and nothing is replaced
            Must("names", ZipMake.NameFor(new[] { @"C:\a\b.tar.gz" }, false) == "b.tar" && ZipMake.NameFor(new[] { @"C:\a\v1.5\" }, true) == "v1.5" && ZipMake.NameFor(new[] { @"C:\a\.git" }, false) == ".git"
                && ZipMake.NameFor(new[] { @"C:\a\x", @"C:\a\y" }, true) == "a" && ZipMake.NameFor(new[] { @"C:\x", @"C:\y" }, true) == "Archive");
            Put(@"a\same.txt", new byte[] { 1 }); Put(@"b\same.txt", new byte[] { 2 });
            File.WriteAllText(At("two.zip"), "old");
            r = Make("two.zip", null, null, @"a\same.txt", @"b\same.txt");
            using (var z = ZipFile.OpenRead(r.Path!))
                Must("taken names", r.Path == At("two (2).zip") && File.ReadAllText(At("two.zip")) == "old" && string.Join("|", z.Entries.Select(e => e.FullName)) == "same.txt|same (2).txt");

            // a file in use: asked about, and never left out silently
            foreach (var ext in seven ? new[] { ".zip", ".7z" } : new[] { ".zip" })
                using (new FileStream(At(@"Tree\one more.bin"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    foreach (bool yes in new[] { false, true })
                    {
                        List<string>? asked = null;
                        r = Make("part" + ext, l => { asked = l; return yes; }, null, "Tree");
                        Must($"a file in use, {ext}, keep {yes}", asked is [var one] && one.StartsWith(At(@"Tree\one more.bin")) && one.Contains("in use") && (r.Path != null) == yes && File.Exists(At("part" + ext)) == yes
                            && (!yes || ZipFolder.Entries(r.Path!).Count == want.Count - 1) && !Leftovers());
                    }

            // cancelled at every stage: nothing is left behind
            foreach (var stage in new[] { "planned", "recorded", "added", "written", "checked" })
            {
                bool cancelled = false;
                try { Make("cancelled.zip", null, (job, s) => { if (s == stage) job.Cancel(); }, "Tree"); } catch (OperationCanceledException) { cancelled = true; }
                Must("cancelled when " + stage, cancelled && !File.Exists(At("cancelled.zip")) && !Leftovers());
            }

            // numbers past 65,535 entries; sizes past 4 GB are too slow for here: --zip make
            using (var w = FileJob.Run("selftest", new[] { root }, job =>
                   {
                       var many = new ZipWriter(job, At("many.zip"), proven: true);
                       for (int i = 0; i < 70_000; i++) many.AddFolder("d" + i, FastCopy.Stat(root)!.Value);
                       many.Finish(); many.Check();
                       return many;
                   }))
            using (var z = ZipFile.OpenRead(w.Path)) Must("70,000 entries", z.Entries.Count == 70_000);
        }
        catch (Exception ex) { bad.Add("stopped by " + ex); }
        finally
        {
            try { Directory.Delete(At(@"Tree\link")); } catch { }
            try { foreach (var f in Directory.EnumerateFiles(root, "zero.dat", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(root, true); } catch { }
        }
        return string.Join("; ", bad);
    }
}
