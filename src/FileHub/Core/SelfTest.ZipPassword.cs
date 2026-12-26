using System.IO;
using System.IO.Compression;
using System.Text;
using FileHub.Core.Shell;

namespace FileHub.Core;

/// <summary>Self-checks for archives with passwords (temp files only): made, opened with a wrong and the right password, cancelled, damaged, and old zips' names. Needs 7-Zip in the library, but for the plain logic.</summary>
public static partial class SelfTest
{
    private static string ZipPasswordChecks()
    {
        string root = Path.Combine(Path.GetTempPath(), "FileHub-zippassword-" + Guid.NewGuid().ToString("N")[..8]);
        var bad = new List<string>();
        void Must(string what, bool ok) { if (!ok) bad.Add(what); }
        string At(string name) => Path.Combine(root, name);

        Must("refused", ZipPassword.Refused("", "", ".7z") != null && ZipPassword.Refused("a", "A", ".7z") != null && ZipPassword.Refused("é", "é", ".zip") != null && ZipPassword.Refused(new string('a', 100), new string('a', 100), ".zip") != null
            && ZipPassword.Refused("é ☃", "é ☃", ".7z") == null && ZipPassword.Refused("a \"b\" '~", "a \"b\" '~", ".zip") == null);
        Must("patterns", ZipPassword.Pattern("a/b\"\uFFFD.txt") == @"a\b??.txt" && ZipPassword.Pattern(" a ") == "?a?" && ZipPassword.Fits("b?.t", "bé.t") && !ZipPassword.Fits("b?.t", "bé.T") && !ZipPassword.Fits("b?", "b"));
        if (!Library.SevenZip.Installed) return string.Join("; ", bad);
        try
        {
            Directory.CreateDirectory(At(@"T\sub é\deep"));
            var noise = new byte[3_000_000]; new Random(3).NextBytes(noise);
            for (int i = 0; i < 40; i++) File.WriteAllText(At($@"T\sub é\n {i}.txt"), string.Concat(Enumerable.Repeat("line " + i + "\n", i * 20)));   // n 0 is empty
            File.WriteAllBytes(At(@"T\big.bin"), noise); File.WriteAllText(At(@"T\@at.txt"), "at"); File.WriteAllText(At(@"T\日本.txt"), "snow");
            const string secret = "p \"a\" 'w%TEMP%^& $1";
            Dictionary<string, string> Read(string dir) => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).ToDictionary(f => f[(dir.Length + 1)..], f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))));
            var want = Read(At("T"));
            bool Same(Dictionary<string, string> have) => have.Count == want.Count && want.All(w => have.GetValueOrDefault(w.Key) == w.Value);
            bool NoParts() => !Directory.EnumerateFiles(root, "*.fhpart*", SearchOption.AllDirectories).Any();
            ZipMake.Result Make(string target, string? password, string item = "T") => FileJob.Run("selftest", new[] { root }, job => ZipMake.Run(job, new[] { At(item) }, At(target), _ => false, null, At("records"), password));
            int asked = 0;
            Func<bool, string?> Say(params string?[] answers) { asked = 0; return wrong => { if (wrong != asked > 0) bad.Add("wrong isn't told"); return answers[asked++]; }; }
            Unzip.Result To(string zip, string dest, Func<bool, string?>? ask) => Unzip.Run(At(zip), "T", null, At(dest), _ => Unzip.Clash.Cancel, ask);

            foreach (var (ext, password) in new[] { (".zip", secret), (".7z", secret + " é☃") })
            {
                File.WriteAllText(At("made" + ext), "old");
                var r = Make("made" + ext, password);
                Must("made " + ext, r.Path == At("made (2)" + ext) && r.Left.Count == 0 && r.Files == want.Count && File.ReadAllText(At("made" + ext)) == "old" && ZipPassword.Of(r.Path) == null && NoParts());
                File.Move(r.Path!, At("locked" + ext));
            }
            bool empty = false;
            try { Make("empty.zip", ""); } catch (ArgumentException) { empty = true; }
            Must("no empty password", empty && !File.Exists(At("empty.zip")));
            using (var z = ZipFile.OpenRead(At("locked.zip"))) Must("all of it is locked", z.Entries.Where(e => e.Length > 0).All(e => e.IsEncrypted));

            // .zip: cancelled, wrong and right, then remembered
            bool cancelled = false;
            try { To("locked.zip", "no", Say("wrong", null)); } catch (OperationCanceledException) { cancelled = true; }
            Must("cancelled", cancelled && asked == 2 && !Directory.Exists(At("no")));
            var silent = To("locked.zip", "no", null);
            Must("background never asks", silent.Files == 0 && silent.Problems.Count == want.Count && !Directory.Exists(At("no")));
            var u = To("locked.zip", "yes", Say("wrong", secret));
            Must("wrong, then right: " + string.Join(", ", u.Problems.Take(3)), asked == 2 && u.Problems.Count == 0 && Same(Read(At("yes"))));
            Must("remembered", To("locked.zip", "again", Say()).Problems.Count == 0 && Same(Read(At("again"))));
            var one = ZipFolder.Extract(new[] { At(@"locked.zip\T\sub é"), At(@"locked.zip\T\big.bin") }, (_, _) => null)!;
            Must("copied out", one.Length == 2 && Read(one[0]).Count == 40 && File.ReadAllBytes(one[1]).AsSpan().SequenceEqual(noise));
            Directory.Delete(Path.GetDirectoryName(one[0])!, true);
            string? edit = null;
            try { ZipPassword.RefuseEdit(At("locked.zip")); } catch (InvalidDataException ex) { edit = ex.Message; }
            Must("no change from inside", edit != null);

            // .7z: its names are hidden too
            bool refused = false;
            try { ZipFolder.Entries(At("locked.7z")); } catch (ZipPasswordException) { refused = true; }
            Must(".7z hides its names", refused);
            asked = 0;
            Must(".7z opened", ZipPassword.With(At("locked.7z"), Say("p", secret + " é☃"), p => ZipFolder.Entries(At("locked.7z"), p)).Count(e => !e.IsFolder) == want.Count && asked == 2);
            one = ZipFolder.Extract(new[] { At(@"locked.7z\T") })!;
            Must(".7z copied out", Same(Read(one[0])));
            Directory.Delete(Path.GetDirectoryName(Path.GetDirectoryName(one[0]))!, true);

            // an old zip: ZipCrypto, names in the old code page, and one file without a password among them
            using (var p = ZipPassword.Start($"a -tzip -mem=ZipCrypto -p -y -sccUTF-8 -bso0 \"{At("old.zip")}\" \"{At("T")}\"", "old one")) p.WaitForExit();
            File.WriteAllText(At("open.txt"), "open");
            ZipFolder.SevenZip($"a -tzip -y \"{At("old.zip")}\" \"{At("open.txt")}\"", 60_000);
            u = Unzip.Run(At("old.zip"), "", null, At("old"), _ => Unzip.Clash.Cancel, Say("nope", "old one"));
            var got = Read(At("old"));
            Must("an old zip: " + string.Join(", ", u.Problems.Take(3)), u.Problems.Count == 0 && got.Count == want.Count + 1 && got.Values.Order().SequenceEqual(want.Values.Append(Read(root)["open.txt"]).Order()));

            // one damaged file among the others: only that one is missing
            var bytes = File.ReadAllBytes(At("locked.zip"));
            using (var z = File.OpenHandle(At("locked.zip")))
            {
                var x = ZipIndex.Read(z); x.Locate(z);
                bytes[x.Entries.First(e => e.Name == "T/sub é/n 20.txt").DataAt + 30] ^= 1;
            }
            File.WriteAllBytes(At("damaged.zip"), bytes);
            u = To("damaged.zip", "damaged", Say(secret));
            got = Read(At("damaged"));
            Must("a damaged file: " + string.Join(", ", u.Problems.Take(3)), u.Problems is [var why] && why.Contains("n 20.txt") && got.Count == want.Count - 1 && got.All(g => want[g.Key] == g.Value));
            Must("nothing half left", NoParts());
        }
        catch (Exception ex) { bad.Add("stopped by " + ex); }
        finally { try { Directory.Delete(root, true); } catch { } }
        return string.Join("; ", bad);
    }
}
