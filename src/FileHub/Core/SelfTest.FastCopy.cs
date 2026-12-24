using System.IO;
using System.Text;
using FileHub.Core.Shell;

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

    /// <summary>"" when every case holds, else the ones that don't. Temp files only; its Recycle Bin is a folder of its own.</summary>
    private static string FastCopyChecks()
    {
        var bad = new List<string>();
        string root = Path.Combine(Path.GetTempPath(), "FileHub-copy-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            foreach (var (name, check) in new (string, Action<CopyBox>)[]
            {
                ("plan", PlanChecks), ("copy", CopyKeeps), ("checked copy", CopyChecked), ("move", MoveProves), ("doubt", MoveDoubts), ("no bin", WithoutBin), ("in use", HeldOriginals), ("replace", ReplaceChecks),
                ("cancel", CancelChecks), ("merge", MergeChecks), ("undo", UndoChecks), ("record", RecordChecks), ("links", LinkChecks),
            })
            {
                var box = new CopyBox(Path.Combine(root, name));
                try { check(box); } catch (Exception ex) { box.Must(false, ex.ToString()); }
                bad.AddRange(box.Bad.Select(b => name + ": " + b));
            }
        }
        finally { CopyBox.Clear(root); }
        return string.Join("; ", bad);
    }

    /// <summary>A folder to try copies in, with a pretend Recycle Bin.</summary>
    private sealed class CopyBox
    {
        public readonly List<string> Bad = new();
        public readonly string Root, From, To, Bin, Records;
        public bool BinWorks = true, CheckCopies;
        public Func<string, bool> Held = _ => false;   // wouldn't go, though the bin could take it
        public Func<List<FileClash>, bool>? Clashes;
        public FileJob? Job;
        private int _binned;

        public CopyBox(string root)
        {
            Root = root; From = root + "\\from"; To = root + "\\to"; Bin = root + "\\bin"; Records = root + "\\records";
            foreach (var d in new[] { From, To, Bin }) Directory.CreateDirectory(d);
        }

        public void Must(bool ok, string what) { if (!ok) Bad.Add(what); }
        public string Put(string path, string text = "x") { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); return path; }

        private (List<(string, string)>, List<(string, string?)>) Send(IReadOnlyList<string> paths)
        {
            var done = new List<(string, string)>(); var left = new List<(string, string?)>();
            foreach (var p in paths)
            {
                string r = $"{Bin}\\$R{Interlocked.Increment(ref _binned):000000}{Path.GetExtension(p)}";
                if (!BinWorks) left.Add((p, "it's off"));
                else if (Held(p)) left.Add((p, null));
                else { if (Directory.Exists(p)) Directory.Move(p, r); else File.Move(p, r); done.Add((p, r)); }
            }
            return (done, left);
        }

        public FastCopyOptions Options(Action<string, string>? stage = null, bool other = true, long? free = null, bool forGood = false) => new()
        {
            Clashes = Clashes, AsOtherDrive = other, RecordDir = Records, Bin = Send, Stage = stage, ReplaceForGood = _ => forGood,
            CheckCopies = CheckCopies, FreeSpace = free == null ? FastCopy.FreeSpaceAt : _ => free,
        };

        public FastResult Run(bool move, IEnumerable<string> sources, Action<string, string>? stage = null, bool other = true, long? free = null, bool forGood = false)
            => FileJob.Run("check", new[] { From, To }, job => { Job = job; return FastCopy.Run(job, move, FastFileWork.Into(sources, To), Options(stage, other, free, forGood)); });

        /// <summary>Everything under a folder: path, contents, or "/" for a folder.</summary>
        public static string All(string dir) => string.Join(" ", new DirectoryInfo(FastCopy.Long(dir)).EnumerateFileSystemInfos("*", SearchOption.AllDirectories)
            .Select(i => (Name: i.FullName[(FastCopy.Long(dir).Length + 1)..], i)).OrderBy(x => x.Name, StringComparer.Ordinal)
            .Select(x => x.Name + "=" + (x.i is FileInfo f ? f.Length > 100 ? f.Length.ToString() : File.ReadAllText(f.FullName) : "/")));

        public static void Clear(string root)
        {
            if (!Directory.Exists(root)) return;
            foreach (var i in new DirectoryInfo(FastCopy.Long(root)).EnumerateFileSystemInfos("*", SearchOption.AllDirectories)) if ((i.Attributes & FileAttributes.ReadOnly) != 0) i.Attributes &= ~FileAttributes.ReadOnly;
            Directory.Delete(FastCopy.Long(root), true);
        }
    }

    private static Func<List<FileClash>, bool> Answer(ClashAnswer a) => c => { foreach (var x in c) x.Answer = a; return true; };

    private static void PlanChecks(CopyBox b)
    {
        b.Must(FastCopy.FreeName("a.b.txt", false, s => s == "a.b (2).txt") == "a.b (3).txt" && FastCopy.FreeName("a.b", true, _ => false) == "a.b (2)", "free names");
        b.Must(new[] { @"C:\a", @"C:\a b\c.txt", @"\\srv\share\x", @"C:\...x" }.All(FastCopy.IsPlain)
               && !new[] { @"C:\", "C:", @"\\srv\share", "::RecycleBin", @"\\?\C:\a", @"C:\a\..\b", @"C:\a\\b", "C:/a", @"C:\a:s", "a\\b" }.Any(FastCopy.IsPlain), "plain paths");
        // no room: nothing is touched
        string f = b.Put(b.From + "\\big.txt", new string('x', 5000));
        var r = b.Run(false, new[] { f }, free: 4000);
        b.Must(r.Stopped != null && !r.Ok && CopyBox.All(b.To) == "", "no room");
        // two items of one name, and a clash kept twice whose next name is taken by a neighbour
        string one = b.Put(b.From + "\\1\\same.txt", "one"), two = b.Put(b.From + "\\2\\same.txt", "two");
        r = b.Run(false, new[] { one, two });
        b.Must(r.Ok && CopyBox.All(b.To) == "same (2).txt=two same.txt=one", "two of one name: " + CopyBox.All(b.To));
        b.Put(b.From + "\\d\\a.txt", "new"); b.Put(b.From + "\\d\\a (2).txt", "neighbour"); b.Put(b.To + "\\d\\a.txt", "old");
        b.Clashes = Answer(ClashAnswer.KeepBoth);
        r = b.Run(false, new[] { b.From + "\\d" });
        b.Must(r.Ok && CopyBox.All(b.To + "\\d") == "a (2).txt=neighbour a (3).txt=new a.txt=old", "keep both: " + CopyBox.All(b.To + "\\d"));
        // a file against a folder of its name: never replaced
        b.Put(b.From + "\\e", "file"); b.Put(b.To + "\\e\\in.txt", "in"); bool can = true;
        b.Clashes = c => { can = c[0].CanReplace; c[0].Answer = ClashAnswer.Replace; return true; };
        r = b.Run(false, new[] { b.From + "\\e" });
        b.Must(!can && r.Skipped == 1 && CopyBox.All(b.To + "\\e") == "in.txt=in", "file against folder");
        // a folder against a file: kept beside it, with what's in it
        b.Put(b.From + "\\g\\in.txt", "in"); b.Put(b.To + "\\g", "file"); b.Clashes = Answer(ClashAnswer.KeepBoth);
        r = b.Run(false, new[] { b.From + "\\g" });
        b.Must(r.Ok && File.ReadAllText(b.To + "\\g (2)\\in.txt") == "in" && File.ReadAllText(b.To + "\\g") == "file", "folder against file");
        // the question cancelled: nothing is touched
        b.Clashes = _ => false; string before = CopyBox.All(b.Root);
        b.Must(b.Run(true, new[] { b.From + "\\g" }).Cancelled && CopyBox.All(b.Root) == before, "cancelled question");
        // big ones first, small ones a folder in turn
        var seen = new List<string>();
        foreach (var n in new[] { "p\\1", "p\\2", "q\\1", "q\\2" }) b.Put(b.From + "\\o\\" + n, n);
        using (var big = File.Create(b.From + "\\o\\q\\big")) big.SetLength(FastCopy.Big + 1);
        FastCopy.OrderSeen = seen;
        try { b.Run(false, new[] { b.From + "\\o" }); } finally { FastCopy.OrderSeen = null; }
        b.Must(string.Join(" ", seen.Select(s => s[(b.From.Length + 3)..])) is @"q\big p\1 q\1 p\2 q\2", "order " + string.Join(" ", seen));
        // the target inside the moved folder, reached by a path that doesn't show it
        b.Must(FastCopy.Inside(@"C:\A\b", @"c:\a") && !FastCopy.Inside(@"C:\ab", @"C:\a"), "inside");
    }

    /// <summary>A tree with everything a copy must keep; returns its top folder.</summary>
    private static string Rich(CopyBox b)
    {
        string t = b.From + "\\tree", deep = t + "\\" + string.Join("\\", Enumerable.Repeat(new string('d', 60), 5));
        Directory.CreateDirectory(t + "\\empty");
        b.Put(t + "\\zero", ""); b.Put(t + "\\plain.txt", "plain"); b.Put(t + "\\ro.txt", "read only"); b.Put(t + "\\stream.txt", "s");
        File.WriteAllText(t + "\\stream.txt:extra", "more"); File.WriteAllText(t + "\\stream.txt:Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3");
        Directory.CreateDirectory(FastCopy.Long(deep)); File.WriteAllText(FastCopy.Long(deep + "\\long.txt"), "deep");
        var rnd = new byte[3_000_001]; new Random(5).NextBytes(rnd); File.WriteAllBytes(t + "\\data.bin", rnd);
        var when = new DateTime(2019, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        foreach (var f in Directory.GetFiles(t)) { File.SetCreationTimeUtc(f, when.AddYears(-1)); File.SetLastWriteTimeUtc(f, when); }
        File.SetAttributes(t + "\\ro.txt", FileAttributes.ReadOnly | FileAttributes.Hidden);
        Directory.SetLastWriteTimeUtc(t + "\\empty", when); Directory.SetLastWriteTimeUtc(t, when);
        return t;
    }

    private static void SameTree(CopyBox b, string all, bool created)
    {
        string t = b.To + "\\tree"; var when = new DateTime(2019, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        b.Must(CopyBox.All(t) == all, "contents");
        b.Must(File.ReadAllText(t + "\\stream.txt:extra") == "more" && File.ReadAllText(t + "\\stream.txt:Zone.Identifier").Contains("ZoneId=3"), "streams");
        b.Must(Directory.GetFiles(t).All(f => File.GetLastWriteTimeUtc(f) == when) && Directory.GetLastWriteTimeUtc(t) == when && Directory.GetLastWriteTimeUtc(t + "\\empty") == when, "dates");
        b.Must(!created || Directory.GetFiles(t).All(f => File.GetCreationTimeUtc(f) == when.AddYears(-1)), "creation dates");
        b.Must((File.GetAttributes(t + "\\ro.txt") & (FileAttributes.ReadOnly | FileAttributes.Hidden)) == (FileAttributes.ReadOnly | FileAttributes.Hidden), "attributes");
        var rnd = new byte[3_000_001]; new Random(5).NextBytes(rnd);
        b.Must(File.ReadAllBytes(t + "\\data.bin").AsSpan().SequenceEqual(rnd), "bytes");
    }

    /// <summary>"Check every byte of copies too": it keeps what a plain copy keeps, and a copy that went wrong is taken away and listed.</summary>
    private static void CopyChecked(CopyBox b)
    {
        b.CheckCopies = true;
        string t = Rich(b), all = CopyBox.All(t);
        int verified = 0;
        var r = b.Run(false, new[] { t }, (s, _) => { if (s == "verified") Interlocked.Increment(ref verified); });
        b.Must(r.Ok && r.Notes.Count == 0 && verified == r.Made.Count && verified > 5 && CopyBox.All(t) == all, $"every file checked ({verified} of {r.Made.Count}) " + string.Join("|", FastFileWork.Lines(r, false)));
        SameTree(b, all, false);
        foreach (var stream in new[] { "", ":extra" })
        {
            CopyBox.Clear(b.To); Directory.CreateDirectory(b.To);
            string f = b.Put(b.From + "\\bad\\a.txt", "right"), g = b.Put(b.From + "\\bad\\b.txt", "fine");
            File.WriteAllText(f + ":extra", "right");
            // the copy goes bad on the disk, its size and date still right
            r = b.Run(false, new[] { b.From + "\\bad" }, (s, p) =>
            {
                if (s != "flushed" || p != f) return;
                string part = Directory.GetFiles(b.To + "\\bad", "a.txt.*.fhpart").Single(); var when = File.GetLastWriteTimeUtc(part);
                File.WriteAllText(part + stream, "wrong"); File.SetLastWriteTimeUtc(part, when);
            });
            b.Must(!r.Ok && r.NotDone.Count == 1 && r.NotDone[0].Path == f && r.NotDone[0].Why.Contains("didn't match") && FastFileWork.Lines(r, false).Contains("Not copied:")
                   && CopyBox.All(b.To) == "bad=/ bad\\b.txt=fine" && File.ReadAllText(f) == "right" && File.ReadAllText(f + ":extra") == "right", $"a bad copy is caught ({stream}): {CopyBox.All(b.To)}");
        }
        // off: written straight to its name and not read back
        b.CheckCopies = false; verified = 0;
        r = b.Run(false, new[] { b.Put(b.From + "\\plain.txt", "p") }, (s, p) => { if (s is "flushed" or "verified") verified++; if (s == "copied") b.Must(File.Exists(b.To + "\\plain.txt"), "straight to its name"); });
        b.Must(r.Ok && verified == 0, "off: not read back");
        string c = b.Put(b.From + "\\c.txt");
        b.Must(FastFileWork.Beside(c) == b.From + "\\c - Copy.txt" && FastFileWork.Beside(b.Put(FastFileWork.Beside(c))) == b.From + "\\c - Copy - Copy.txt" && FastFileWork.Beside(c) == b.From + "\\c - Copy (2).txt" && FastFileWork.Beside(b.From) == b.Root + "\\from - Copy", "names beside");
    }

    /// <summary>Links inside a copied folder come out as Windows' engine makes them; what isn't a plain copy of a good link is left to it.</summary>
    private static void LinkChecks(CopyBox b)
    {
        static void Cmd(string line) { using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c " + line) { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!; p.WaitForExit(5000); }
        string target = b.Root + "\\target", d = b.From + "\\d", j = d + "\\sub\\j", f = d + "\\f.txt";
        b.Put(target + "\\kept.txt", "kept"); b.Put(d + "\\sub\\a.txt", "a");
        var when = new DateTime(2019, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        Cmd($"mklink /J \"{j}\" \"{target}\""); Cmd($"attrib +H \"{j}\" /L");
        Directory.SetLastWriteTimeUtc(target, when);
        Cmd($"mklink \"{f}\" \"..\\..\\target\\kept.txt\"");   // needs administrator or developer mode: checked where it could be made
        bool fileLink = File.Exists(f);
        var r = b.Run(false, new[] { d });
        string made = b.To + "\\d\\sub\\j";
        b.Must(r.Ok && File.GetAttributes(made) == (FileAttributes.Directory | FileAttributes.Hidden) && Directory.GetFileSystemEntries(made).Length == 0 && Directory.GetLastWriteTimeUtc(made) == when,
               "a folder link: an empty folder, " + string.Join("|", FastFileWork.Lines(r, false)));
        b.Must(!fileLink || File.ReadAllText(b.To + "\\d\\f.txt") == "kept" && (File.GetAttributes(b.To + "\\d\\f.txt") & FileAttributes.ReparsePoint) == 0, "a file link: its target's contents");
        // onto a folder that's there: Windows' engine's (none here, so listed)
        r = b.Run(false, new[] { d });
        b.Must(!r.Ok && r.Made.Count == 0 && r.MadeFolders.Count == 0, "onto something: not ours");
        // a link to nowhere: the whole item is Windows'
        b.Put(b.From + "\\broken\\a.txt"); Cmd($"mklink /J \"{b.From}\\broken\\j\" \"{b.Root}\\nothing\"");
        r = b.Run(false, new[] { b.From + "\\broken" });
        b.Must(!r.Ok && !Directory.Exists(b.To + "\\broken"), "a link to nowhere");
        // a link to the folder it's in isn't followed
        b.Put(b.From + "\\loop\\a.txt"); Cmd($"mklink /J \"{b.From}\\loop\\j\" \"{b.From}\\loop\"");
        r = b.Run(false, new[] { b.From + "\\loop" });
        b.Must(r.Ok && Directory.GetFileSystemEntries(b.To + "\\loop\\j").Length == 0, "a loop");
        b.Must(File.ReadAllText(target + "\\kept.txt") == "kept", "the target stays");
        foreach (var link in new[] { j, f, b.From + "\\broken\\j", b.From + "\\loop\\j" }) if (Directory.Exists(link) || link.EndsWith("broken\\j")) Directory.Delete(link); else File.Delete(link);
    }

    /// <summary>The order undo and redo take, with actions that only write their letter down: "+a" done, "-a" undone.</summary>
    private static string HistoryChecks()
    {
        var log = new List<string>(); var bad = new List<string>();
        bool works = true;
        void Do(string a, bool again = true) { if (!works) return; log.Add("+" + a); ActionHistory.Add(a, _ => { log.Add("-" + a); ActionHistory.Add("inner", null); return works; }, again ? _ => Do(a) : null); }
        bool U() => ActionHistory.UndoLatest(IntPtr.Zero); bool R() => ActionHistory.RedoLatest(IntPtr.Zero);
        void Must(string what, string steps, string list)
        {
            string got = string.Join(" ", log) + " | " + string.Join(" ", ActionHistory.Entries.Take(list.Split(' ').Length).Select(e => (e.Undone ? "~" : "") + e.Text));
            if (got != steps + " | " + list) bad.Add($"{what}: {got}");
            log.Clear();
        }
        Do("a"); Do("b"); Do("c"); U(); U(); R(); R();
        Must("undo undo redo redo", "+a +b +c -c -b +b +c", "c b a");
        if (R()) bad.Add("nothing left to redo");
        U(); R(); U(); R(); U();
        Must("in turns", "-c +c -c +c -c", "~c b a");
        U(); Do("d");
        if (R() || ActionHistory.NextRedo != null) bad.Add("a new action empties redo");
        U(); U();
        Must("a new action", "-b +d -d -a", "~d ~c ~b ~a");
        R(); R();
        Must("oldest first", "+a +d", "d a ~c ~b");
        // picked in the menu, not the newest: done again, it's the newest
        ActionHistory.Undo(ActionHistory.Entries[1], IntPtr.Zero); R();
        Must("out of turn", "-a +a", "a d ~c ~b");
        // a redo that comes to nothing can be tried again; one with no way to redo empties what came after it
        U(); works = false; bool did = R(); works = true;
        if (did || ActionHistory.NextRedo?.Text != "a") bad.Add("a redo that did nothing stays");
        R(); Do("x", again: false); Do("y"); U(); U();
        if (ActionHistory.NextRedo != null || R()) bad.Add("redo past what can't be redone");
        // not while another one runs
        bool nested = false;
        ActionHistory.Add("n", _ => { nested |= U() || R(); return true; }, _ => { nested |= U() || R(); ActionHistory.Add("n", null); });
        U(); R();
        if (nested || ActionHistory.Entries[0] is not { Text: "n", Undone: false } || ActionHistory.NextRedo != null) bad.Add("one at a time");
        ActionHistory.Add("long", _ => true, _ => { ActionHistory.Aside(() => ActionHistory.Add("meanwhile", null)); ActionHistory.Add("long", null); });
        U(); R();
        if (ActionHistory.Entries[0].Text != "long" || ActionHistory.Entries[1].Text != "meanwhile") bad.Add("an action during a redo is its own");
        ActionHistory.Add("gone for good", null);
        if (ActionHistory.Entries[0].CanUndo || ActionHistory.NextRedo != null) bad.Add("a permanent delete");
        return string.Join("; ", bad);
    }

    private static void CopyKeeps(CopyBox b)
    {
        // writing out a read-only file and a folder changes nothing about them
        string w = b.Put(b.Root + "\\flush\\ro.txt", "flushed"); var at = new DateTime(2018, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(w, at); File.SetAttributes(w, FileAttributes.ReadOnly);
        b.Must(new[] { false, true }.All(full => DiskFlush.Out(w, full) == 0 && DiskFlush.Out(b.Root + "\\flush", full) == 0) && DiskFlush.Out(w + "x", false) == 2, "flushing");
        b.Must(File.ReadAllText(w) == "flushed" && File.GetLastWriteTimeUtc(w) == at && File.GetAttributes(w) == FileAttributes.ReadOnly, "flushing changes nothing");
        b.Must(!DiskFlush.Batches(@"\\?\UNC\localhost\none") && !DiskFlush.Batches(@"\\localhost\none"), "a share never batches");
        string t = Rich(b), all = CopyBox.All(t);
        var r = b.Run(false, new[] { t });
        b.Must(r.Ok && r.Notes.Count == 0 && CopyBox.All(t) == all, "result " + string.Join("|", FastFileWork.Lines(r, false)));
        SameTree(b, all, false);
        var j = b.Job!;
        b.Must(Directory.GetFiles(b.Records).Length == 0 && j.DoneItems == j.TotalItems && j.DoneBytes == j.TotalBytes, $"record gone, progress {j.DoneBytes}/{j.TotalBytes}");
    }

    private static void MoveProves(CopyBox b)
    {
        string t = Rich(b), all = CopyBox.All(t);
        var r = b.Run(true, new[] { t });
        b.Must(r.Ok && !Directory.Exists(t) && r.Moved.Count == 1 && r.ForGood.Count == 0, "result " + string.Join("|", FastFileWork.Lines(r, true)));
        SameTree(b, all, true);
        b.Must(CopyBox.All(Directory.GetDirectories(b.Bin).Single()) == all, "the original in the bin");
        // same drive: a rename, and only the capitals of a name
        string f = b.Put(b.From + "\\x.txt", "x");
        r = b.Run(true, new[] { f }, other: false);
        b.Must(r.Ok && r.Renamed.Count == 1 && !File.Exists(f) && File.Exists(b.To + "\\x.txt"), "rename");
        r = FileJob.Run("check", new[] { b.To }, job => FastCopy.Run(job, true, new[] { (b.To + "\\x.txt", b.To + "\\X.txt") }, b.Options()));
        b.Must(r.Ok && Directory.GetFiles(b.To).Select(Path.GetFileName).Contains("X.txt"), "capitals");
    }

    /// <summary>Whatever goes wrong on the way, the original stays, whole.</summary>
    private static void MoveDoubts(CopyBox b)
    {
        void Stays(string what, Action<string, string> stage, string stageAt)
        {
            string d = b.From + "\\" + what;
            b.Put(d + "\\a.txt", "aaaa"); b.Put(d + "\\b.txt", "bbbb");
            int once = 0;
            var r = b.Run(true, new[] { d }, (s, p) => { if (s == stageAt && Interlocked.Increment(ref once) == 1) stage(d, p); });
            b.Must(!r.Ok && File.Exists(d + "\\a.txt") && File.Exists(d + "\\b.txt") && r.NotDone.Any(n => n.Path == d) && Directory.GetFileSystemEntries(b.Bin).Length == 0, what + ": the original stays");
            b.Must(Directory.GetFiles(b.To, "*.fhpart", SearchOption.AllDirectories).Length == 0, what + ": no temporary file left");
        }
        Stays("damaged", (_, p) =>
        {
            string part = Directory.GetFiles(b.To + "\\damaged", Path.GetFileName(p) + ".*.fhpart").Single();
            var date = File.GetLastWriteTimeUtc(part); File.WriteAllText(part, "aaXa"); File.SetLastWriteTimeUtc(part, date);
        }, "copied");
        b.Must(!File.Exists(b.To + "\\damaged\\a.txt") || !File.Exists(b.To + "\\damaged\\b.txt"), "a damaged copy never gets its name");
        Stays("changed", (_, p) => File.WriteAllText(p, "changed since"), "flushed");
        Stays("new file", (d, _) => b.Put(d + "\\c.txt", "just came"), "placed");
        Stays("copy gone", (_, p) => File.Delete(b.To + "\\copy gone\\" + Path.GetFileName(p)), "placed");
        Stays("name taken", (_, p) => b.Put(b.To + "\\name taken\\" + Path.GetFileName(p), "someone else's"), "verified");
        b.Must(Directory.GetFiles(b.To + "\\name taken").Any(f => File.ReadAllText(f) == "someone else's"), "a file that took the name stays");
        // in use: nothing hands it to Windows here, so it's listed
        string used = b.Put(b.From + "\\used\\u.txt", "in use");
        using (new FileStream(used, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { var r = b.Run(true, new[] { b.From + "\\used" }); b.Must(!r.Ok && r.NotDone.Any(n => n.Path == used), "in use"); }
        b.Must(File.ReadAllText(used) == "in use", "in use stays");
        // a junction inside: left to Windows' engine whole, so without it nothing happens
        b.Put(b.From + "\\linked\\a.txt"); System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{b.From}\\linked\\j\" \"{b.Bin}\"") { CreateNoWindow = true, UseShellExecute = false })!.WaitForExit();
        var l = b.Run(true, new[] { b.From + "\\linked" });
        b.Must(!l.Ok && File.Exists(b.From + "\\linked\\a.txt") && !Directory.Exists(b.To + "\\linked"), "a junction inside");
        Directory.Delete(b.From + "\\linked\\j");
    }

    /// <summary>What the bin could take but is in use is never deleted for good (0.3.241's review found that it was).</summary>
    private static void HeldOriginals(CopyBox b)
    {
        string d = b.From + "\\held"; b.Put(d + "\\sub\\a.txt", "aaa"); b.Put(d + "\\sub\\b.txt", "bbb"); string all = CopyBox.All(d);
        b.Held = p => p == d || p == d + "\\sub";
        var r = b.Run(true, new[] { d });
        b.Must(r.Ok && !Directory.Exists(d) && r.ForGood.Count == 0 && r.Moved.Count(m => m.Bin != null) == 2 && CopyBox.All(b.To + "\\held") == all, "a folder in use goes to the bin piece by piece");
        FileJob.Run("check", new[] { b.From }, job => FastCopy.Undo(job, r, true, b.Options()));
        b.Must(Directory.Exists(d) && CopyBox.All(d) == all, "and comes back");
        d = b.From + "\\held2"; b.Put(d + "\\a.txt", "aaa"); b.Put(d + "\\b.txt", "bbb");
        b.Held = p => p == d || p.EndsWith("a.txt");
        r = b.Run(true, new[] { d });
        b.Must(!r.Ok && CopyBox.All(d) == "a.txt=aaa" && r.ForGood.Count == 0 && r.Moved.Count == 1, "a file in use stays");
        string f = b.Put(b.From + "\\r.txt", "new"), old = b.Put(b.To + "\\r.txt", "old");
        b.Held = p => p == old; b.Clashes = Answer(ClashAnswer.Replace);
        r = b.Run(false, new[] { f }, forGood: true);
        b.Must(!r.Ok && File.ReadAllText(old) == "old" && r.ForGood.Count == 0, "an old file in use isn't replaced for good");
        b.Must(FastCopy.Long("E:") == @"\\?\E:\" && FastCopy.Long(@"E:\x") == @"\\?\E:\x", "a drive's own folder");
    }

    private static void WithoutBin(CopyBox b)
    {
        b.BinWorks = false;
        string t = Rich(b), all = CopyBox.All(t);
        var r = b.Run(true, new[] { t });
        b.Must(r.Ok && !Directory.Exists(t) && r.ForGood.SequenceEqual(new[] { t }) && FastFileWork.Lines(r, true).Count > 0, "proven, gone for good and said so");
        SameTree(b, all, true);
        // changed between the proof and the deleting: that file stays, and so does its folder
        string d = b.From + "\\late"; b.Put(d + "\\a.txt", "aaaa"); b.Put(d + "\\b.txt", "bbbb");
        r = b.Run(true, new[] { d }, (s, _) => { if (s == "source binned") File.WriteAllText(d + "\\b.txt", "cccc!"); });
        b.Must(!r.Ok && File.ReadAllText(d + "\\b.txt") == "cccc!" && File.ReadAllText(b.To + "\\late\\b.txt") == "bbbb", "changed at the last moment");
        // a replaced file the bin can't take: only with a yes
        string f = b.Put(b.From + "\\r.txt", "new"); b.Put(b.To + "\\r.txt", "old"); b.Clashes = Answer(ClashAnswer.Replace);
        r = b.Run(false, new[] { f });
        b.Must(!r.Ok && File.ReadAllText(b.To + "\\r.txt") == "old", "not replaced without a yes");
        r = b.Run(false, new[] { f }, forGood: true);
        b.Must(r.Ok && r.ForGood.Count == 1 && File.ReadAllText(b.To + "\\r.txt") == "new" && Directory.GetFiles(b.To, "r.txt*").Length == 1, "replaced for good");
    }

    private static void ReplaceChecks(CopyBox b)
    {
        b.Clashes = Answer(ClashAnswer.Replace);
        foreach (var (move, other) in new[] { (false, true), (true, true), (true, false) })
        {
            string f = b.Put(b.From + "\\r.txt", "new"), old = b.Put(b.To + "\\r.txt", "old"); File.SetAttributes(old, FileAttributes.ReadOnly);
            // the last rename fails (another program holds the new file): the old one comes back
            FileStream? hold = null;
            var r = b.Run(move, new[] { f }, (s, _) =>
            {
                if (s == "old binned") hold = new FileStream(Directory.GetFiles(b.To, "*.fhpart").FirstOrDefault() ?? f, FileMode.Open, FileAccess.Read, FileShare.Read);
            }, other);
            hold?.Dispose();
            foreach (var part in Directory.GetFiles(b.To, "*.fhpart")) File.Delete(part);   // (held above, so it couldn't be taken away)
            b.Must(!r.Ok && File.ReadAllText(old) == "old" && (File.GetAttributes(old) & FileAttributes.ReadOnly) != 0 && File.ReadAllText(f) == "new", $"a failed replace puts the old file back ({move}, {other}) {r.NotDone.FirstOrDefault().Why}");
            r = b.Run(move, new[] { f }, null, other);
            b.Must(r.Ok && File.ReadAllText(old) == "new" && File.Exists(f) != move && r.Replaced.Count == 1 && File.ReadAllText(r.Replaced[0].Bin!) == "old", $"replaced, the old one in the bin ({move}, {other})");
            CopyBox.Clear(b.Bin); Directory.CreateDirectory(b.Bin);
        }
    }

    /// <summary>Cancel at every stage: no original is gone that hasn't its new place, and an old file is still there or replaced whole.</summary>
    private static void CancelChecks(CopyBox b)
    {
        b.Clashes = Answer(ClashAnswer.Replace);
        foreach (var other in new[] { true, false })
            foreach (var stage in other ? new[] { "planned", "recorded", "folders", "copied", "flushed", "verified", "placed", "before old binned", "old binned", "before source binned" } : new[] { "planned", "recorded", "before old binned", "old binned" })
            {
                CopyBox.Clear(b.From); CopyBox.Clear(b.To); CopyBox.Clear(b.Bin); foreach (var d in new[] { b.From, b.To, b.Bin }) Directory.CreateDirectory(d);
                b.Put(b.From + "\\f\\r.txt", "new"); b.Put(b.From + "\\f\\s.txt", "more"); b.Put(b.To + "\\f\\r.txt", "old");
                var r = b.Run(true, new[] { b.From + "\\f" }, (s, _) => { if (s == stage) b.Job!.Cancel(); }, other);
                string now = File.Exists(b.To + "\\f\\r.txt") ? File.ReadAllText(b.To + "\\f\\r.txt") : "nothing";
                bool sources = File.Exists(b.From + "\\f\\r.txt") && (File.Exists(b.From + "\\f\\s.txt") || !other && File.Exists(b.To + "\\f\\s.txt"));
                b.Must(r.Cancelled && sources && now == (stage == "before source binned" ? "new" : "old") && Directory.GetFiles(b.To, "*.fh*", SearchOption.AllDirectories).Length == 0 && Directory.GetFiles(b.Records).Length == 0,
                    $"{(other ? "" : "same drive, ")}{stage}: {(r.Cancelled ? "" : "not cancelled ")}{now} {CopyBox.All(b.Root)}");
            }
    }

    private static void MergeChecks(CopyBox b)
    {
        foreach (var other in new[] { true, false })
        {
            CopyBox.Clear(b.From); CopyBox.Clear(b.To); foreach (var d in new[] { b.From, b.To }) Directory.CreateDirectory(d);
            b.Put(b.From + "\\m\\new.txt", "n"); b.Put(b.From + "\\m\\sub\\same.txt", "mine"); b.Put(b.From + "\\m\\sub\\other.txt", "o"); b.Put(b.From + "\\m\\whole\\w.txt", "w"); Directory.CreateDirectory(b.From + "\\m\\empty");
            b.Put(b.To + "\\m\\sub\\same.txt", "theirs"); b.Put(b.To + "\\m\\keep.txt", "k");
            b.Clashes = Answer(ClashAnswer.Skip);
            var r = b.Run(true, new[] { b.From + "\\m" }, null, other);
            b.Must(r.Ok && r.Skipped == 1 && CopyBox.All(b.To) == @"m=/ m\empty=/ m\keep.txt=k m\new.txt=n m\sub=/ m\sub\other.txt=o m\sub\same.txt=theirs m\whole=/ m\whole\w.txt=w", $"merged ({other}): {CopyBox.All(b.To)}");
            b.Must(CopyBox.All(b.From) == @"m=/ m\sub=/ m\sub\same.txt=mine", $"only the skipped one stays ({other}): {CopyBox.All(b.From)}");
        }
    }

    private static void UndoChecks(CopyBox b)
    {
        (List<(string, string)> Back, List<string> Left, List<(string, string)> NotDone, bool Any) Undo(FastResult r, bool move, bool other) => FileJob.Run("check", new[] { b.From }, job => FastCopy.Undo(job, r, move, b.Options(other: other)));
        b.Clashes = Answer(ClashAnswer.Replace);
        foreach (var (move, other, bin) in new[] { (false, true, true), (true, true, true), (true, false, true), (true, true, false) })
        {
            CopyBox.Clear(b.From); CopyBox.Clear(b.To); foreach (var d in new[] { b.From, b.To }) Directory.CreateDirectory(d);
            b.BinWorks = true;
            b.Put(b.From + "\\u\\r.txt", "new"); b.Put(b.From + "\\u\\s\\t.txt", "t"); b.Put(b.From + "\\one.txt", "1");
            if (bin) b.Put(b.To + "\\u\\r.txt", "old");
            b.Put(b.To + "\\u\\k.txt", "k");
            string from = CopyBox.All(b.From), to = CopyBox.All(b.To);
            b.BinWorks = bin;
            var r = b.Run(move, new[] { b.From + "\\u", b.From + "\\one.txt" }, null, other);
            b.Must(r.Ok && File.ReadAllText(b.To + "\\u\\r.txt") == "new", $"done ({move}, {other}, {bin})");
            b.BinWorks = true;
            var u = Undo(r, move, other);
            b.Must(u.Any && u.Left.Count == 0 && CopyBox.All(b.From) == from && CopyBox.All(b.To) == to, $"undone ({move}, {other}, {bin}): {CopyBox.All(b.From)} / {CopyBox.All(b.To)}");
        }
        // someone put a file of their own in the copied folder: it stays
        b.Put(b.From + "\\v\\a.txt", "a");
        var c = b.Run(false, new[] { b.From + "\\v" }); b.Put(b.To + "\\v\\mine.txt", "mine");
        Undo(c, false, true);
        b.Must(CopyBox.All(b.To + "\\v") == "mine.txt=mine", "undo leaves what the copy didn't make");
    }

    private static void RecordChecks(CopyBox b)
    {
        // as a crash leaves it: the record copied away in the middle of the job
        string f = b.Put(b.From + "\\r.txt", "new"), g = b.Put(b.From + "\\s.txt", "s"); b.Put(b.To + "\\r.txt", "old"); b.Clashes = Answer(ClashAnswer.Replace);
        string kept = b.Root + "\\kept"; Directory.CreateDirectory(kept);
        b.Run(true, new[] { f, g }, (s, _) =>
        {
            if (s != "old binned") return;
            b.Must(FileRecord.Leftovers(b.Records).Count == 0, "a running job isn't a leftover");
            string now = Directory.GetFiles(b.Records).Single();
            using var from = new FileStream(now, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); using var to = File.Create(kept + "\\" + Path.GetFileName(now)); from.CopyTo(to);
            to.Write(Encoding.UTF8.GetBytes("[\"done\","));   // cut off in the middle of a line
        });
        var told = string.Join("\n", FileRecord.Leftovers(kept));
        b.Must(told.Contains("1 of 2 files were finished") && told.Contains("Not finished: r.txt") && told.Contains("in the Recycle Bin (it was " + b.To + "\\r.txt)"), "leftovers: " + told);
        b.Must(FileRecord.Leftovers(kept).Count == 0, "told once");
    }
}
