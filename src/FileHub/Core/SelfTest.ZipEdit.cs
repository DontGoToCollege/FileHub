using System.IO;
using System.IO.Compression;
using System.Text;
using FileHub.Core.Shell;

namespace FileHub.Core;

/// <summary>Self-checks for changing a zip from inside (temp files and a bin of their own): the rest stays byte for byte, and the old zip is never lost.</summary>
public static partial class SelfTest
{
    private static string ZipEditChecks()
    {
        string root = Path.Combine(Path.GetTempPath(), "FileHub-zipedit-" + Guid.NewGuid().ToString("N")[..8]);
        var bad = new List<string>();
        void Must(string what, bool ok) { if (!ok) bad.Add(what); }
        string At(string name) => Path.Combine(root, name);
        string Put(string name, string text) { Directory.CreateDirectory(Path.GetDirectoryName(At(name))!); File.WriteAllText(At(name), text); return At(name); }
        static byte[] B(string s) => Encoding.UTF8.GetBytes(s);
        int binned = 0; bool full = false;
        (List<(string, string)>, List<(string, string?)>) Bin(IReadOnlyList<string> paths)   // a bin of our own: nothing here goes in the owner's
        {
            if (full) return (new(), paths.Select(p => (p, (string?)"it's full")).ToList());
            var done = new List<(string, string)>(); var left = new List<(string, string?)>();
            Directory.CreateDirectory(At("bin"));
            foreach (var p in paths)
            {
                string to = At($@"bin\{++binned}");
                if (FastCopy.Rename(p, to) == 0) done.Add((p, to)); else left.Add((p, null));
            }
            return (done, left);
        }
        List<FileClash>? clashed = null; bool forGood = false, keep = false;
        FastCopyOptions Options(ClashAnswer answer, Action<string>? stage = null) => new()
        {
            Clashes = c => { clashed = c; foreach (var x in c) x.Answer = answer; return true; }, ReplaceForGood = _ => forGood, Bin = Bin, RecordDir = At("records"), Stage = (s, _) => stage?.Invoke(s),
        };
        ZipEdit.Result Edit(string zip, ZipChange change, ClashAnswer answer = ClashAnswer.Skip, Action<FileJob, string>? stage = null, Found? seen = null)
            => FileJob.Run("selftest", new[] { zip }, job => ZipEdit.Run(job, zip, seen, change, _ => keep, Options(answer, s => stage?.Invoke(job, s))));
        string? Undo(string zip, Found was, ZipEdit.Result r) => FileJob.Run("selftest", new[] { zip }, job => ZipEdit.Undo(job, zip, was, r, Options(ClashAnswer.Skip)));
        // every entry: its name, and its own bytes in the file from its data on (what an edit has to leave alone)
        static Dictionary<string, string> Raw(string zip)
        {
            using var h = File.OpenHandle(zip);
            var x = ZipIndex.Read(h); x.Locate(h);
            return x.Entries.ToDictionary(e => e.Name, e => $"{e.Method} {e.Crc} {e.Size} {ZipIndex.U32(e.Central, 12)} " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(ZipIndex.ReadAt(h, e.DataAt, e.End - e.DataAt))), StringComparer.Ordinal);
        }
        static string Text(string zip, string name) { using var z = ZipFile.OpenRead(zip); if (z.GetEntry(name) is not { } e) return "(none)"; using var r = new StreamReader(e.Open()); return r.ReadToEnd(); }
        bool Clean() => !Directory.EnumerateFiles(root, "*.fh*", SearchOption.AllDirectories).Any() && (!Directory.Exists(At("records")) || !Directory.EnumerateFiles(At("records")).Any());
        string? Refused(Action act) { try { act(); return null; } catch (Exception ex) when (ex is IOException or InvalidDataException) { return ex.Message; } }
        try
        {
            Directory.CreateDirectory(root);
            var noise = new byte[400_000]; new Random(3).NextBytes(noise);
            string zip = At("z.zip");
            // the first zip: written to a stream that can't seek, so with records behind the data; folders only in names, two files whose names differ in capitals
            using (var f = File.Create(zip))
            using (var z = new ZipArchive(new OneWay(f), ZipArchiveMode.Create))
            {
                foreach (var (name, data) in new[] { ("a.txt", B("one")), ("A.txt", B("ONE")), ("sub/b.txt", B(new string('b', 5000))), ("sub/deep/c.bin", noise), ("Ünï/ö.txt", B("ö")), ("lone/only.txt", B("only")), ("explicit/", B("")), ("nothing", B("")) })
                { var e = z.CreateEntry(name, name == "sub/deep/c.bin" ? CompressionLevel.NoCompression : CompressionLevel.Optimal); if (!name.EndsWith('/')) { using var s = e.Open(); s.Write(data); } }
                z.Comment = "a zip's own comment";
            }
            File.WriteAllText(zip + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3");
            File.SetCreationTimeUtc(zip, new DateTime(2011, 2, 3, 4, 5, 6, DateTimeKind.Utc));
            byte[] first = File.ReadAllBytes(zip);
            var before = Raw(zip);
            var was = FastCopy.Stat(zip)!.Value;
            bool Rest(Dictionary<string, string> now, params string[] but) => before.Where(b => !but.Contains(b.Key)).All(b => now.GetValueOrDefault(b.Key) == b.Value);
            bool AsBefore() => File.ReadAllBytes(zip).AsSpan().SequenceEqual(first) && FastCopy.Stat(zip)!.Value.Same(was) && Clean();

            // add: the rest byte for byte, clashes answered, the comment, date and "from the internet" mark kept, and undo brings the very same file back
            string one = Put(@"src\a.txt", "new a"), dir = At(@"src\sub"); Put(@"src\sub\b.txt", "new b"); Put(@"src\sub\new ☃.txt", "snow"); Directory.CreateDirectory(At(@"src\sub\empty"));
            foreach (var answer in new[] { ClashAnswer.Replace, ClashAnswer.Skip, ClashAnswer.KeepBoth })
            {
                var r = Edit(zip, new() { Add = ("", new[] { one, dir }, false) }, answer);
                var now = Raw(zip);
                bool ok = clashed?.Count == 2 && r.Changed && Text(zip, "sub/new ☃.txt") == "snow" && now.ContainsKey("sub/empty/") && r.Bin != null && r.Moved.Count == 0 && File.Exists(one) && Clean();
                ok &= answer switch
                {
                    ClashAnswer.Replace => Rest(now, "a.txt", "sub/b.txt") && Text(zip, "a.txt") == "new a" && Text(zip, "sub/b.txt") == "new b" && Text(zip, "A.txt") == "ONE" && now.Count == before.Count + 2,
                    ClashAnswer.Skip => Rest(now) && now.Count == before.Count + 2,
                    _ => Rest(now) && Text(zip, "a (2).txt") == "new a" && Text(zip, "sub/b (2).txt") == "new b" && now.Count == before.Count + 4,
                };
                using (var z = ZipFile.OpenRead(zip)) ok &= z.Comment == "a zip's own comment";
                ok &= File.ReadAllText(zip + ":Zone.Identifier").Contains("ZoneId=3") && File.GetCreationTimeUtc(zip).Year == 2011;
                if (Library.SevenZip.Installed) ZipFolder.SevenZip($"t -y -p- \"{zip}\"", 60_000);
                Must("add, " + answer, ok);
                Must("undo of add, " + answer, Undo(zip, was, r) == null && AsBefore());
            }

            // delete: a file, one of two that differ in capitals, a folder that's only in names; the folder it was in stays
            var d = Edit(zip, new() { Delete = new[] { "a.txt", "sub", "lone/only.txt" } });
            var left = Raw(zip);
            Must("delete", Rest(left, "a.txt", "sub/b.txt", "sub/deep/c.bin", "lone/only.txt") && left.Count == before.Count - 3 && left.ContainsKey("lone/") && left.ContainsKey("A.txt") && Undo(zip, was, d) == null && AsBefore());
            d = Edit(zip, new() { Delete = new[] { "a.txt", "A.txt", "sub", "Ünï", "lone", "explicit", "nothing" } });
            Must("delete all", Raw(zip).Count == 0 && ZipFolder.List(zip, "").Count == 0 && Undo(zip, was, d) == null && AsBefore());

            // rename: a file, a folder with all in it, to a name that's not ASCII; the data stays byte for byte
            foreach (var (from, to, old, made) in new[] { ("a.txt", "ä.txt", "a.txt", "ä.txt"), ("sub", "süb", "sub/deep/c.bin", "süb/deep/c.bin"), ("sub/deep", "Deep", "sub/deep/c.bin", "sub/Deep/c.bin"), ("Ünï", "plain", "Ünï/ö.txt", "plain/ö.txt") })
            {
                d = Edit(zip, new() { Rename = (from, to) });
                var now = Raw(zip);
                using (var z = ZipFile.OpenRead(zip)) Must($"rename {from}", now.Count == before.Count && now.GetValueOrDefault(made) == before[old] && !now.ContainsKey(old) && z.GetEntry(made) != null);
                if (Library.SevenZip.Installed) { ZipFolder.SevenZip($"t -y -p- \"{zip}\"", 60_000); Must($"7-Zip reads {made}", ZipFolder.SevenZip($"l -slt -ba -sccUTF-8 -p- \"{zip}\"", 60_000).Contains("Path = " + made.Replace('/', '\\'))); }
                Must($"undo of rename {from}", Undo(zip, was, d) == null && AsBefore());
            }
            Must("rename to a taken name", Refused(() => Edit(zip, new() { Rename = ("a.txt", "NOTHING") }))?.Contains("already") == true && Refused(() => Edit(zip, new() { Rename = ("a.txt", "x/y") })) != null && AsBefore());

            // new folder, then a second edit: undone newest first, and not in the wrong order
            d = Edit(zip, new() { NewFolderIn = "sub" });
            var mid = FastCopy.Stat(zip)!.Value;
            var d2 = Edit(zip, new() { NewFolderIn = "sub" });
            Must("new folders", d.Made == "sub/New folder" && d2.Made == "sub/New folder (2)" && Rest(Raw(zip)) && Undo(zip, was, d) != null && Undo(zip, mid, d2) == null && Undo(zip, was, d) == null && AsBefore());

            // move: the originals go once the zip is in place, all of a folder or none of it, and undo brings them back
            d = Edit(zip, new() { Add = ("lone", new[] { one, dir }, true) });
            Must("move", d.Moved.Count == 2 && !File.Exists(one) && !Directory.Exists(dir) && Text(zip, "lone/sub/b.txt") == "new b" && Undo(zip, was, d) == null && AsBefore() && File.ReadAllText(one) == "new a" && File.ReadAllText(dir + @"\b.txt") == "new b");
            d = Edit(zip, new() { Add = ("", new[] { one, dir }, true) }, ClashAnswer.Skip);
            Must("a move with a skip in it", d.Moved.Count == 0 && File.Exists(one) && File.Exists(dir + @"\b.txt") && d.Stayed.Count == 1 && Undo(zip, was, d) == null && AsBefore());
            keep = true;
            using (new FileStream(dir + @"\b.txt", FileMode.Open, FileAccess.ReadWrite, FileShare.None)) d = Edit(zip, new() { Add = ("explicit", new[] { one, dir }, true) });
            Must("a move with a file in use", d.Moved.Count == 1 && d.Left.Count == 1 && d.Stayed.Count == 1 && !File.Exists(one) && File.Exists(dir + @"\new ☃.txt") && Undo(zip, was, d) == null && AsBefore() && File.Exists(one));
            keep = false;
            d = Edit(zip, new() { Add = ("explicit", new[] { one, dir }, true) }, stage: (_, s) => { if (s == "checked") File.WriteAllText(dir + @"\late.txt", "late"); });
            Must("a file that came late", d.Moved.Count == 1 && d.Stayed.Count == 1 && File.Exists(dir + @"\late.txt") && Undo(zip, was, d) == null && AsBefore());
            File.Delete(dir + @"\late.txt");

            // cancelled at every stage: the old zip is there, or (from "replaced" on) the new one is and the old one is in the bin
            foreach (var stage in new[] { "planned", "zip recorded", "carried", "added", "written", "checked", "planned:2", "recorded", "before old binned", "old binned", "replaced", "before originals" })
            {
                int n = stage.EndsWith(":2") ? 2 : 1; bool cancelled = false; ZipEdit.Result? r = null;
                try { r = Edit(zip, new() { Add = ("explicit", new[] { one, dir }, true) }, stage: (job, s) => { if (s == stage.Split(':')[0] && --n == 0) job.Cancel(); }); } catch (OperationCanceledException) { cancelled = true; }
                Must("cancelled when " + stage, cancelled ? AsBefore() && File.Exists(one) && Directory.Exists(dir)
                    : r != null && stage is "replaced" or "before originals" && File.Exists(one) && r!.Moved.Count == 0 && r.Stayed.Count == 2 && Rest(Raw(zip)) && Undo(zip, was, r) == null && AsBefore());
            }

            // a byte that went wrong on the way to the disk, in what was carried, what was added and the list: found, and the old zip stays
            long size = 0;
            try { Edit(zip, new() { Add = ("explicit", new[] { one, dir }, true) }, stage: (job, s) => { if (s == "written") { size = new FileInfo(Directory.GetFiles(root, "*.fhpart").Single()).Length; job.Cancel(); } }); } catch (OperationCanceledException) { }
            foreach (double part in new[] { 0.0001, 0.3, 0.7, (first.Length + 20.0) / size, 0.9985, 0.9999 })
                Must($"a wrong byte at {part}", Refused(() => Edit(zip, new() { Add = ("explicit", new[] { one, dir }, true) }, stage: (_, s) =>
                {
                    if (s != "written") return;
                    using var f = new FileStream(Directory.GetFiles(root, "*.fhpart").Single(), FileMode.Open);
                    f.Position = (long)(f.Length * part); int b = f.ReadByte(); f.Position--; f.WriteByte((byte)(b ^ 0x10));
                })) != null && AsBefore() && File.Exists(one));

            // the zip changed, in use, read-only, no room, a bin that can't take it
            var add = new ZipChange { Add = ("", new[] { Put(@"src\n.txt", "n") }, false) };
            Must("changed since it was listed", Refused(() => Edit(zip, add, seen: was with { Size = was.Size + 1 }))?.Contains("since it was listed") == true && Refused(() => Edit(zip, add, seen: was with { Written = was.Written.AddSeconds(1) })) != null && AsBefore());
            using (new FileStream(zip, FileMode.Open, FileAccess.Read, FileShare.Read)) Must("in use", Refused(() => Edit(zip, add))?.Contains("in use") == true);
            using (new FileStream(zip, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete)) Must("open for writing", Refused(() => Edit(zip, add)) != null);
            FileStream? late = null;
            Must("taken into use at the end", Refused(() => Edit(zip, add, stage: (_, s) => { if (s == "before old binned") late = new FileStream(zip, FileMode.Open, FileAccess.Read, FileShare.Read); })) != null);
            late?.Dispose();
            Must("nothing changed by those", AsBefore());
            File.SetAttributes(zip, FileAttributes.ReadOnly); Must("read-only", Refused(() => Edit(zip, add))?.Contains("read-only") == true); File.SetAttributes(zip, was.Attributes);
            Must("no room", Refused(() => FileJob.Run("selftest", new[] { zip }, job => ZipEdit.Run(job, zip, null, add, _ => false, new() { Bin = Bin, RecordDir = At("records"), FreeSpace = _ => 1000 })))?.Contains("free") == true);
            foreach (var stage in new[] { "carried", "added", "written" })
                Must("the drive fills up when " + stage, Refused(() => Edit(zip, new() { Add = ("explicit", new[] { one, dir }, true) }, stage: (_, s) => { if (s == stage) throw new IOException("full", unchecked((int)0x80070070)); })) != null && AsBefore() && File.Exists(one));
            Must("into itself", Refused(() => Edit(zip, new() { Add = ("", new[] { root }, true) }))?.Contains("itself") == true && Refused(() => Edit(zip, new() { Add = ("", new[] { zip }, false) })) != null);
            full = true;
            Must("a full bin, answered no", Refused(() => Edit(zip, add))?.Contains("Recycle Bin can't take") == true && AsBefore());
            full = false;

            // what can't be read is asked about; no: nothing changes
            using (new FileStream(one, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                bool cancelled = false;
                try { Edit(zip, new() { Add = ("explicit", new[] { one, dir }, false) }); } catch (OperationCanceledException) { cancelled = true; }
                Must("a file in use, answered no", cancelled && AsBefore());
            }

            // a file that can't be read and was to replace one: the one in the zip stays, also when told to go on without what can't be read
            string taken = Put(@"in use\a.txt", "newer"), besides = Put(@"in use\more.txt", "more");
            keep = true;
            using (new FileStream(taken, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Must("a replacement that can't be read", Refused(() => Edit(zip, new() { Add = ("", new[] { taken, besides }, true) }, ClashAnswer.Replace))?.Contains("replace") == true && AsBefore() && File.Exists(besides));
            keep = false;

            // names that could be more than one thing: not deleted, renamed or replaced
            string twins = At("twins.zip");
            using (var z = ZipFile.Open(twins, ZipArchiveMode.Create))
                foreach (var name in new[] { "same.txt", "same.txt", "both", "both/in.txt", "fine.txt", "\uFFFD.txt", "\uFFFD/in.txt" }) { using var s = z.CreateEntry(name).Open(); s.Write(B(name)); }
            var twinsAre = File.ReadAllBytes(twins);
            foreach (var name in new[] { "same.txt", "both", "\uFFFD.txt", "\uFFFD/in.txt" })
                Must("which one: " + name, Refused(() => Edit(twins, new() { Delete = new[] { name } })) != null && Refused(() => Edit(twins, new() { Rename = (name, "other") })) != null);
            Must("a new folder in a garbled one", Refused(() => Edit(twins, new() { NewFolderIn = "\uFFFD" })) != null && File.ReadAllBytes(twins).AsSpan().SequenceEqual(twinsAre));
            Edit(twins, new() { Delete = new[] { "fine.txt" } });
            Must("the others in such a zip", Text(twins, "fine.txt") == "(none)" && Text(twins, "both/in.txt") == "both/in.txt");

            // what a zip can't hold keeps its original; the "from the internet" mark doesn't
            string notes = Put(@"streams\s.txt", "s"), marked = Put(@"streams\m.txt", "m");
            File.WriteAllText(notes + ":notes", "extra"); File.WriteAllText(marked + ":Zone.Identifier", "[ZoneTransfer]");
            d = Edit(twins, new() { Add = ("", new[] { notes, marked }, true) });
            Must("extra data", File.ReadAllText(notes + ":notes") == "extra" && !File.Exists(marked) && d.Stayed.Count == 1 && d.Stayed[0].Contains("notes"));

            // damaged, encrypted-looking and unknown entries are carried as they are; a zip that isn't all accounted for is refused
            string odd = At("odd.zip");
            File.WriteAllBytes(odd, Patch(first, x => { x[ZipAt(x, "a.txt", 0, true)] ^= 0xFF; }));
            var oddWas = Raw(odd);
            d = Edit(odd, new() { NewFolderIn = "" });
            Must("damage is carried and told", d.Notes.Count == 1 && d.Notes[0].Contains("a.txt") && oddWas.All(e => Raw(odd).GetValueOrDefault(e.Key) == e.Value));
            File.WriteAllBytes(odd, Patch(first, x => { foreach (bool local in new[] { true, false }) { x[Head(x, "sub/b.txt", local) + (local ? 8 : 10)] = 99; x[Head(x, "sub/b.txt", local) + (local ? 6 : 8)] |= 1; } }));
            oddWas = Raw(odd);
            d = Edit(odd, new() { Rename = ("sub/b.txt", "x.txt") });
            Must("an encrypted entry of an unknown kind", d.Notes.Count == 0 && Raw(odd).GetValueOrDefault("sub/x.txt") == oddWas["sub/b.txt"]);
            foreach (var (what, bytes) in new[]
            {
                ("something behind it", first.Concat(B("more")).ToArray()), ("something in front", B("MZ program").Concat(first).ToArray()), ("cut off", first[..^40]),
                ("a wrong place", Patch(first, x => x[Head(x, "a.txt", false) + 42]++)), ("a wrong descriptor", Patch(first, x => x[ZipAt(x, "a.txt", 0, true) + 6] ^= 1)),
            })
            {
                File.WriteAllBytes(odd, bytes);
                Must("refused: " + what, Refused(() => Edit(odd, new() { NewFolderIn = "" })) != null && File.ReadAllBytes(odd).AsSpan().SequenceEqual(bytes));
            }
            Must("only .zip", Refused(() => Edit(Put("x.7z", "7z"), new() { NewFolderIn = "" }))?.Contains(".zip") == true);

            // last: the old one goes for good, after the question
            full = forGood = true;
            d = Edit(zip, add);
            Must("a full bin, answered yes", d.Bin == null && Text(zip, "n.txt") == "n" && Rest(Raw(zip)) && Clean());
        }
        catch (Exception ex) { bad.Add("stopped by " + ex); }
        finally { try { Directory.Delete(root, true); } catch { } }
        return string.Join("; ", bad);

        static byte[] Patch(byte[] zip, Action<byte[]> change) { var x = zip.ToArray(); change(x); return x; }
        // where an entry's header is: its local one, or its record in the list
        static int Head(byte[] x, string name, bool local)
        {
            int skip = local ? 30 : 46; uint mark = local ? 0x04034b50u : 0x02014b50u; var n = Encoding.UTF8.GetBytes(name);
            for (int i = 0; ; i++) if (ZipIndex.U32(x, i) == mark && ZipIndex.U16(x, i + (local ? 26 : 28)) == n.Length && x.AsSpan(i + skip, n.Length).SequenceEqual(n)) return i;
        }
        static int ZipAt(byte[] x, string name, int more, bool local) { int h = Head(x, name, local); return h + 30 + ZipIndex.U16(x, h + 26) + ZipIndex.U16(x, h + 28) + more; }
    }

    /// <summary>A stream that can't seek: .NET then writes sizes behind each entry's data.</summary>
    private sealed class OneWay(Stream to) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => to.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => to.Write(buffer, offset, count);
    }
}
