using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using FileHub.Core.Shell;

namespace FileHub.Core;

/// <summary>Self-checks for unzipping straight to a folder (temp files only).</summary>
public static partial class SelfTest
{
    /// <summary>"" when every case holds, else the ones that don't.</summary>
    private static string UnzipChecks()
    {
        string root = Path.Combine(Path.GetTempPath(), "FileHub-unzip-" + Guid.NewGuid().ToString("N")[..8]);
        var bad = new List<string>();
        void Must(string what, bool ok) { if (!ok) bad.Add(what); }
        string Dir(string name) => Path.Combine(root, name);
        string Text(string path) => File.Exists(path) ? File.ReadAllText(path) : "(none)";
        string[] Tree(string dir) => Directory.Exists(dir) ? Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories).Select(p => p[(dir.Length + 1)..]).Order(StringComparer.Ordinal).ToArray() : Array.Empty<string>();
        Unzip.Result To(string zip, string dest, Unzip.Clash answer = Unzip.Clash.KeepBoth, string folder = "", params string[] names)
            => Unzip.Run(zip, folder, names.Length == 0 ? null : names.ToHashSet(StringComparer.OrdinalIgnoreCase), dest, _ => answer);
        var when = new DateTime(2019, 3, 4, 5, 6, 8);
        string Zip(string name, params (string Name, byte[] Data)[] entries)
        {
            string path = Dir(name);
            using var z = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var (n, data) in entries)
            {
                var e = z.CreateEntry(n, data.Length > 100 ? CompressionLevel.Fastest : CompressionLevel.NoCompression);
                e.LastWriteTime = when;
                using var s = e.Open();
                s.Write(data);
            }
            return path;
        }
        static byte[] B(string s) => Encoding.UTF8.GetBytes(s);
        try
        {
            Directory.CreateDirectory(root);
            var big = new byte[3_000_000]; new Random(1).NextBytes(big); Array.Clear(big, 1_000_000, 500_000);

            // a whole tree: contents, dates, empty folders and files
            var tree = Enumerable.Range(0, 300).Select(i => ($"files/{i % 7}/n{i}.txt", B("text " + i))).Append(("big.bin", big)).Append(("Ünïcode ☃.txt", B("snow"))).Append(("empty/", B(""))).Append(("zero.dat", B(""))).ToArray();
            var whole = Zip("tree.zip", tree);
            var r = To(whole, Dir("tree"));
            Must("whole tree", r.Files == 303 && r.Problems.Count == 0 && r.Made.SequenceEqual(new[] { Dir("tree") }) && Directory.Exists(Dir(@"tree\empty"))
                && tree.Where(e => !e.Item1.EndsWith('/')).All(e => File.ReadAllBytes(Path.Combine(Dir("tree"), e.Item1)).AsSpan().SequenceEqual(e.Item2)));
            Must("dates", File.GetLastWriteTime(Dir(@"tree\big.bin")) == when && File.GetLastWriteTime(Dir(@"tree\files\0\n0.txt")) == when);
            r = To(whole, Dir("part"), Unzip.Clash.KeepBoth, "files", "3");   // one folder picked, inside a folder
            Must("a picked folder", r.Files == 43 && Directory.GetFileSystemEntries(Dir("part")).Single() == Dir(@"part\3"));

            // names that lead outside, or that Windows keeps
            string[] evil = { "../evil.txt", "..\\evil.txt", "/evil.txt", "\\\\server\\share\\evil.txt", "C:/evil.txt", "C:evil.txt", "sub/../../evil.txt", "ok.txt:evil", "con.txt", "sub/NUL", "Com1 .log", "..." };
            Directory.CreateDirectory(Dir("jail"));
            r = To(Zip("evil.zip", evil.Select(n => (n, B("evil"))).Append(("ok.txt", B("ok"))).ToArray()), Dir(@"jail\out"));
            Must("evil names", string.Join("|", Tree(Dir("jail"))) == @"out|out\ok.txt" && Text(Dir(@"jail\out\ok.txt")) == "ok" && r.Problems.Count == evil.Length && !File.Exists(Dir("evil.txt")));
            r = To(Zip("onlyevil.zip", ("../evil.txt", B("evil"))), Dir("none"));
            Must("only evil names", r.Problems.Count == 1 && !Directory.Exists(Dir("none")));

            // names made safe; the same name twice, also by case or once made safe; a file named like a folder
            To(Zip("names.zip", ("a.txt", B("1")), ("A.TXT", B("2")), ("a (2).txt", B("3")), ("a.txt", B("4")), ("wh?t.txt", B("5")), ("wh_t.txt", B("6")), ("dot./x. ", B("7")), ("both", B("8")), ("both/in.txt", B("9")), ("./here//.hid", B("10"))), Dir("names"));
            Must("same names", string.Join("|", Tree(Dir("names")).Where(n => !Directory.Exists(Path.Combine(Dir("names"), n))).Select(n => n + "=" + Text(Path.Combine(Dir("names"), n))))
                == @"A (3).TXT=2|a (2).txt=3|a (4).txt=4|a.txt=1|both (2)=8|both\in.txt=9|dot\x=7|here\.hid=10|wh_t (2).txt=6|wh_t.txt=5");

            // files already there are never replaced, whatever the answer
            var two = Zip("two.zip", ("a.txt", B("new")), ("sub/b.txt", B("new")), ("c.txt", B("new")));
            foreach (var answer in new[] { Unzip.Clash.KeepBoth, Unzip.Clash.Skip, Unzip.Clash.Cancel })
            {
                string d = Dir("there" + answer);
                Directory.CreateDirectory(d + @"\sub"); File.WriteAllText(d + @"\a.txt", "old"); File.WriteAllText(d + @"\sub\b.txt", "old");
                bool cancelled = false;
                try { r = To(two, d, answer); } catch (OperationCanceledException) { cancelled = true; }
                string want = answer switch { Unzip.Clash.KeepBoth => @"a (2).txt|a.txt|c.txt|sub|sub\b (2).txt|sub\b.txt", Unzip.Clash.Skip => @"a.txt|c.txt|sub|sub\b.txt", _ => @"a.txt|sub|sub\b.txt" };
                Must("files already there: " + answer, string.Join("|", Tree(d)) == want && Text(d + @"\a.txt") == "old" && Text(d + @"\sub\b.txt") == "old" && cancelled == (answer == Unzip.Clash.Cancel)
                    && (cancelled || string.Join("|", r.Made.Select(m => m[(d.Length + 1)..]).Order(StringComparer.Ordinal)) == (answer == Unzip.Clash.Skip ? "c.txt" : @"a (2).txt|c.txt|sub\b (2).txt")));
            }

            // damaged, protected and lying entries are named, the rest comes out
            var broken = Zip("broken.zip", ("good1.txt", B("good")), ("damaged.txt", B("DAMAGE ME")), ("secret.txt", B("secret")), ("liar.txt", new byte[5000]), ("good2.txt", B("good")));
            Patch(broken, (zip, at, name) =>
            {
                int local = BitConverter.ToInt32(zip, at + 42);
                if (name == "damaged.txt") zip[local + 30 + name.Length + BitConverter.ToInt16(zip, local + 28)] ^= 1;
                if (name == "secret.txt") { zip[at + 8] |= 1; zip[local + 6] |= 1; }
                if (name == "liar.txt") BitConverter.TryWriteBytes(zip.AsSpan(at + 24), 100);
            });
            r = To(broken, Dir("broken"));
            Must("bad entries", string.Join("|", Tree(Dir("broken"))) == "good1.txt|good2.txt" && r.Files == 2 && r.Problems.Count == 3 && new[] { "damaged.txt: it's damaged", "secret.txt: it's protected", "liar.txt: " }.All(p => r.Problems.Any(q => q.StartsWith(p))));

            // no room: nothing is made
            GC.KeepAlive(r);
            int giants = (int)Math.Min(20_000, new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace / 4_000_000_000 + 2);
            var huge = Zip("huge.zip", Enumerable.Range(0, giants).Select(i => ($"h{i}", B("x"))).ToArray());
            Patch(huge, (zip, at, _) => BitConverter.TryWriteBytes(zip.AsSpan(at + 24), 4_000_000_000));
            try { To(huge, Dir("huge")); Must("no room", false); } catch (IOException e) { Must("no room: " + e.Message, e.Message.Contains("is free") && !Directory.Exists(Dir("huge"))); }

            // a link inside the folder isn't followed out of it
            Directory.CreateDirectory(Dir("elsewhere")); Directory.CreateDirectory(Dir("linked"));
            using (var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Dir(@"linked\sub")}\" \"{Dir("elsewhere")}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!) p.WaitForExit();
            r = To(two, Dir("linked"));
            Must("a link in the folder", Directory.Exists(Dir(@"linked\sub")) && Tree(Dir("elsewhere")).Length == 0 && r.Files == 2);

            // cancelled halfway: what was made goes, what wasn't stays (also a file the owner changed meanwhile)
            var many = Zip("many.zip", Enumerable.Range(0, 2000).Select(i => ($"m{i % 9}/{i}.bin", big[..3000])).ToArray());
            Directory.CreateDirectory(Dir(@"stop\m1")); File.WriteAllText(Dir(@"stop\m1\mine.txt"), "mine");
            int done = -1; bool stopped = false, over = false; string changed = "";
            var hand = new Thread(() =>
            {
                for (; !Volatile.Read(ref over); Thread.Yield())
                    if (FileJob.Active.FirstOrDefault(j => j.Title == "Extracting many.zip") is { DoneItems: > 50 } job)
                    {
                        job.Pause(true); Thread.Sleep(60);   // files being written stop at their next step
                        if (Directory.EnumerateFiles(Dir(@"stop\m0"), "*.bin").FirstOrDefault() is { } one) { File.WriteAllText(one, "changed"); changed = Path.GetFileName(one); }   // whichever is finished
                        done = job.DoneItems; job.Cancel(); return;
                    }
            });
            hand.Start();
            try { To(many, Dir("stop")); } catch (OperationCanceledException) { stopped = true; } finally { Volatile.Write(ref over, true); }
            hand.Join();
            Must($"cancel ({done} done, stopped {stopped}): {string.Join("|", Tree(Dir("stop")).Take(5))}", stopped && done is > 50 and < 2000 && string.Join("|", Tree(Dir("stop"))) == $@"m0|m0\{changed}|m1|m1\mine.txt" && Text(Dir(@"stop\m1\mine.txt")) == "mine");
            Must("no half files", !Directory.EnumerateFiles(root, "*" + Unzip.PartExt, SearchOption.AllDirectories).Any());
            string aside = StepsAside(root);
            Must("indexing steps aside: " + aside, aside == "1 0 | held, waiting for file work to finish | paused 0 | old 0 | let go | exit");
            Must("crc", CropMetadata.Crc(B("123456789")) == 0xCBF43926 && CropMetadata.Crc(big.AsSpan(1001), CropMetadata.Crc(big.AsSpan(0, 1001))) == CropMetadata.Crc(big));
        }
        catch (Exception e) { bad.Add(e.ToString()); }
        finally
        {
            try { Directory.Delete(Dir(@"linked\sub")); } catch { }   // the link itself, before anything walks into it
            try { Directory.Delete(root, true); } catch { }
        }
        return string.Join("; ", bad);

        // background reading waits for a job on its drive, not for a paused or an old one, and goes on once it's over
        static string StepsAside(string dir)
        {
            var aside = new Indexing.StepAside();
            using var exit = new CancellationTokenSource();
            Task? reader = null;
            string during = FileJob.Run("test", new[] { dir }, job =>
            {
                string s = $"{(FileJob.BusyOn(dir) ? 1 : 0)} {(FileJob.BusyOn(@"\\none\share\x") ? 1 : 0)}";
                reader = Task.Run(() => aside.For(dir, exit.Token));
                SpinWait.SpinUntil(() => aside.Note.Length > 0, Stuck);
                s += (reader.IsCompleted ? " | went on" : " | held") + aside.Note;
                job.Pause(true); s += $" | paused {(FileJob.BusyOn(dir) ? 1 : 0)}"; job.Pause(false);
                long at = job.Started; job.Started -= 301_000; s += $" | old {(FileJob.BusyOn(dir) ? 1 : 0)}"; job.Started = at;
                return s;
            });
            during += reader!.Wait(Stuck) && aside.Note == "" ? " | let go" : " | stuck";
            exit.Cancel();
            return during + FileJob.Run("test", new[] { dir }, _ => Task.Run(() => aside.For(dir, exit.Token)).Wait(Stuck) ? " | exit" : " | stuck at exit");
        }

        // changes a zip's bytes: at = where each entry's record in the list at the end starts
        static void Patch(string path, Action<byte[], int, string> change)
        {
            var zip = File.ReadAllBytes(path);
            int end = zip.AsSpan().LastIndexOf("PK\u0005\u0006"u8);
            for (int at = BitConverter.ToInt32(zip, end + 16), n = BitConverter.ToUInt16(zip, end + 10); n > 0; n--)
            {
                int len = BitConverter.ToUInt16(zip, at + 28);
                change(zip, at, Encoding.UTF8.GetString(zip, at + 46, len));
                at += 46 + len + BitConverter.ToUInt16(zip, at + 30) + BitConverter.ToUInt16(zip, at + 32);
            }
            File.WriteAllBytes(path, zip);
        }
    }
}
