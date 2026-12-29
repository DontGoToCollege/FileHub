using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FileHub.Core.Settings;
using FileHub.Core.Shell;

namespace FileHub.Platform;

/// <summary>Move: the data goes elsewhere. Copy: a second copy, nothing switches. Use: another data folder where it is.
/// Bring: another data folder copied next to FileHub.exe and used.</summary>
public enum DataOp { Move, Copy, Use, Bring }

/// <summary>
/// Changing FileHub's own data folder. Asked for while FileHub runs, carried out at the next start before anything opens the
/// data (<see cref="Paths.PrepareDataDir"/>), so no database is being written and every setting is on the disk. A copy goes
/// into a new ".filehub-partial" folder, is read back from the disk and compared byte for byte, and only then gets its name;
/// the location file is the single switch. A moved folder goes to the Recycle Bin, never further.
/// </summary>
public static class DataFolder
{
    public const string Name = "FileHub-Data";
    private const string MarkerName = "filehub-data.json";   // which FileHub used this folder last, and at what path
    private const string Partial = ".filehub-partial";
    private static readonly string[] Databases = { "meta.db", "thumbs.db", "ocr.db", "index.fhdb" };

    /// <summary>What the start has to say about a change it carried out (or couldn't).</summary>
    internal static (string Title, List<string> Lines)? Report { get; private set; }

    // ------------------------------------------------------------------ decisions

    /// <summary>Whether <paramref name="op"/> with the picked folder can be done, what would be read and where it would end up.
    /// <paramref name="exact"/>: the folder of a move or copy is the target itself (what was recorded for the start).</summary>
    internal static (string? Error, string Source, string Target) Check(DataOp op, string folder, string current, string portable, bool exact = false)
    {
        static (string?, string, string) No(string why) => (why, "", "");
        try
        {
            string picked = folder.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(picked)) return No("Pick a folder by its full path.");
            picked = Path.TrimEndingDirectorySeparator(Path.GetFullPath(picked));
            current = Path.TrimEndingDirectorySeparator(current); portable = Path.TrimEndingDirectorySeparator(portable);
            string source, target;
            if (op is DataOp.Move or DataOp.Copy)
            {
                source = current;
                target = exact || Path.GetFileName(picked).Equals(Name, StringComparison.OrdinalIgnoreCase) ? picked : Path.Combine(picked, Name);
                if (Same(target, current)) return No("FileHub's data is already in that folder.");
                if (Inside(target, current) || Inside(current, target)) return No("Pick a folder outside the current data folder.");
                if (Taken(target)) return No($"{target} already has files in it. Pick another folder.");
            }
            else
            {
                source = picked;
                if (!File.Exists(Path.Combine(source, "settings.json")) && Directory.Exists(Path.Combine(source, Name))) source = Path.Combine(source, Name);
                if (Same(source, current)) return No("FileHub is using that folder already.");
                if (Inside(source, current) || Inside(current, source)) return No("Pick a folder outside the current data folder.");
                if (Inspect(source) is { } why) return No(why);
                target = source;
                if (op == DataOp.Bring)
                {
                    if (Same(source, portable)) return No("That folder is next to FileHub.exe already: use it where it is.");
                    target = portable;
                    for (int n = 2; Taken(target); n++) target = $"{portable} ({n})";   // what's there now stays
                    if (Inside(target, source)) return No("That folder holds FileHub itself: use it where it is.");
                }
            }
            if (op != DataOp.Use)
            {
                long bytes = 0;
                foreach (var e in Entries(source, strict: true))
                {
                    // a copy would leave out what a link leads to
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) return No($"The data folder holds a link ({e.FullName}). Remove it first.");
                    if (e is FileInfo f) bytes += f.Length;
                }
                if (FastCopy.FreeSpaceAt(target) is { } free && bytes + (16 << 20) > free)
                    return No($"There isn't enough room on {Path.GetPathRoot(target)?.TrimEnd('\\')}: the data is {Core.Search.SizeRange.Format(bytes)} and {Core.Search.SizeRange.Format(free)} is free.");
            }
            return (null, source, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return No("That folder can't be used: " + ex.Message); }
    }

    /// <summary>Null when the folder holds FileHub data that this version can use, else why not.</summary>
    internal static string? Inspect(string dir)
    {
        const string newer = "That data was last used by a newer FileHub. Update FileHub first.";
        string file = Path.Combine(dir, "settings.json");
        if (!File.Exists(file)) return "That folder doesn't hold FileHub's data (it has no settings.json).";
        JsonObject? s;
        try { s = JsonNode.Parse(File.ReadAllText(file)) as JsonObject; } catch (JsonException) { s = null; }
        if (s?["General"] is not JsonObject || s["Index"] is not JsonObject) return "The settings.json there isn't FileHub's, or is damaged.";
        if (s["Version"] is JsonValue v && v.TryGetValue(out int made) && made > SettingsMigrations.Latest) return newer;
        if (ReadMarker(dir).Version is { } by && by > System.Version.Parse(App.Version)) return newer;
        if (InUse(dir)) return "Those databases are open in another program (a running FileHub?). Close it first.";
        foreach (var name in Databases.Where(n => n.EndsWith(".db")))
        {
            var db = new FileInfo(Path.Combine(dir, name));
            if (!db.Exists || db.Length == 0) continue;
            var head = new byte[100];
            using (var f = db.OpenRead()) if (f.ReadAtLeast(head, 100, false) < 100 || !head.AsSpan(0, 16).SequenceEqual("SQLite format 3\0"u8)) return $"The {name} there is damaged.";
            // meta.db's schema number (MetaDb sets 2)
            if (name == "meta.db" && System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(60)) > 2) return newer;
        }
        return null;
    }

    /// <summary>Someone holds one of the databases open for writing.</summary>
    private static bool InUse(string dir)
    {
        foreach (var file in Databases.Select(n => Path.Combine(dir, n)).Where(File.Exists))
            try { new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read).Dispose(); }
            catch (IOException) { return true; }
        return false;
    }

    /// <summary>A moved folder is binned only when it's plainly FileHub's own: "Use an existing folder" can point at one that holds other things too.</summary>
    internal static bool MayBin(string folder, string legacy) => Path.GetFileName(folder).StartsWith(Name, StringComparison.OrdinalIgnoreCase) || Same(folder, legacy);

    /// <summary>Folders the paths stored in <paramref name="dir"/> may point into: where it was last used, and for data from
    /// before that was written down, the FileHub-Data folder its Start menu pins point into.</summary>
    internal static List<string> OldFolders(string dir)
    {
        if (ReadMarker(dir).Folder is { } was) return [was];
        try
        {
            return Regex.Matches(File.ReadAllText(Path.Combine(dir, "settings.json")), """"(?<p>(?:[^"\\]|\\.)*?\\\\(?:FileHub-Data(?: \(\d+\))?|AppData\\\\Local\\\\FileHub))\\\\Pins\\\\"""", RegexOptions.IgnoreCase)
                .Select(m => JsonSerializer.Deserialize<string>($"\"{m.Groups["p"].Value}\"")!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    private static (Version? Version, string? Folder) ReadMarker(string dir)
    {
        try
        {
            var m = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, MarkerName)));
            return (System.Version.TryParse((string?)m?["Version"], out var v) ? v : null, (string?)m?["Folder"]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return default; }
    }

    internal static void WriteMarker(string dir, string folder)
    {
        try
        {
            string file = Path.Combine(dir, MarkerName), text = new JsonObject { ["Version"] = App.Version, ["Folder"] = folder }.ToJsonString();
            if (!File.Exists(file) || File.ReadAllText(file) != text) File.WriteAllText(file, text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"{MarkerName}: {ex.Message}"); }
    }

    // ------------------------------------------------------------------ sizes

    internal static readonly string[] PartNames = { "Settings", "File index", "Content database", "Thumbnails", "Logs", "Other" };

    /// <summary>Which of <see cref="PartNames"/> a path inside the data folder counts as.</summary>
    internal static int PartOf(string relative)
    {
        string top = relative.Split('\\')[0].ToLowerInvariant();
        if (top == "logs") return 4;
        if (top.StartsWith("meta.db") || top.StartsWith("ocr.db")) return 2;
        if (top.StartsWith("thumbs.db")) return 3;
        if (top.StartsWith("index.fhdb") || top is "usn.json" or "drives.json" or "drives") return 1;
        if (top.StartsWith("settings.json") || top.StartsWith("tags.json") || top is "backups" or "themes" or "pins" or "signature.png" or MarkerName) return 0;
        return 5;
    }

    internal static long[] Sizes(string dir)
    {
        var sum = new long[PartNames.Length];
        try { foreach (var f in Entries(dir, strict: false).OfType<FileInfo>()) sum[PartOf(Path.GetRelativePath(dir, f.FullName))] += f.Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("Data folder sizes: " + ex.Message); }
        return sum;
    }

    // ------------------------------------------------------------------ carrying it out

    /// <summary>At start, on the window's thread, before anything opens the data. <paramref name="switchTo"/> records the new
    /// data folder next to the exe; <paramref name="running"/> is the note that survives a crash (<see cref="Recover"/>).</summary>
    internal static void Run(DataOp op, string folder, string current, string portable, string legacy, string running, Action<string> switchTo)
    {
        string verb = op switch { DataOp.Move => "Moving", DataOp.Copy => "Copying", DataOp.Use => "Switching", _ => "Copying over" };
        void Failed(string why)
        {
            Log.Error($"{verb} FileHub's data ({folder}) didn't happen: {why}");
            Report = ($"{verb} FileHub's data didn't happen", [why, "", $"FileHub is still using {current}, unchanged."]);
        }
        var (error, source, target) = Check(op, folder, current, portable, exact: true);
        if (error == null && op is DataOp.Move or DataOp.Copy && InUse(source)) error = "Another program has FileHub's databases open.";
        if (error != null) { Failed(error); return; }
        string staging = $"{target}.{Guid.NewGuid().ToString("N")[..8]}{Partial}";
        try
        {
            File.WriteAllLines(running, [op.ToString(), folder, staging, source, target]);
            string at = op == DataOp.Use ? source : staging;
            if (op != DataOp.Use && CopyProven(op, source, staging, target) is { } wrong) { Failed(wrong); return; }
            // paths stored into the data folder (Start menu pins into Pins\, tags) follow it
            foreach (var old in OldFolders(at).Append(source).Distinct(StringComparer.OrdinalIgnoreCase).Where(o => !Same(o, target))) Paths.Repoint(at, old, target);
            WriteMarker(at, target);
            if (op != DataOp.Use)
            {
                if (Directory.Exists(target)) Directory.Delete(target);   // empty (checked), or this throws
                Directory.Move(staging, target);
            }
            if (op != DataOp.Copy) switchTo(target);
        }
        catch (Exception ex) { Failed(ex.Message); return; }
        finally
        {
            DropPartial(staging);
            try { File.Delete(running); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        Log.Info($"Data {op}: {source} -> {target}");
        var lines = new List<string>();
        if (op == DataOp.Copy) lines.AddRange([$"A copy of FileHub's data is in {target}. Every byte was checked.", $"FileHub keeps using {current}."]);
        else if (op == DataOp.Use) lines.AddRange([$"FileHub now uses the data in {target}.", $"The data it used before is still in {current}."]);
        else if (op == DataOp.Bring) lines.AddRange([$"Copied {source} to {target}, every byte checked. FileHub now uses the copy.", $"The data it used before is still in {current}."]);
        else
        {
            lines.Add($"FileHub's data is now in {target}. Every byte was checked.");
            string? why = "it isn't a FileHub-Data folder, so it may hold other things";
            if (MayBin(source, legacy))
            {
                Log.Flush();   // no line still on its way to the old folder
                var left = RecycleBin.ByWindows([source]).Left;
                why = left.Count == 0 ? null : left[0].Why ?? "something in it is in use";
            }
            lines.Add(why == null ? "The old folder is in the Recycle Bin." : $"The old folder was kept, because {why}: {source}");
        }
        foreach (var line in lines) Log.Info(line);
        Report = ("FileHub's data", lines);
    }

    /// <summary>Copies everything in <paramref name="source"/> into the new folder <paramref name="staging"/> and proves it:
    /// null, or why not.</summary>
    private static string? CopyProven(DataOp op, string source, string staging, string target)
    {
        var entries = Directory.GetFileSystemEntries(source).Where(e => !Path.GetFileName(e).Equals("logs", StringComparison.OrdinalIgnoreCase)).ToList();
        string record = Path.Combine(staging, ".record");
        // FileHub's own engine: flushed, read back from the disk, every byte compared, with progress and Cancel
        var r = FileJob.Run($"{(op == DataOp.Move ? "Moving" : "Copying")} FileHub's data to {target}", [source, target], job =>
            FastCopy.Run(job, false, FastFileWork.Into(entries, staging), new FastCopyOptions { CheckCopies = true, RecordDir = record, Stage = TestStage(job, source, staging) }));
        if (r.Cancelled) return "Cancelled.";
        if (!r.Ok) return r.Stopped ?? $"{r.NotDone[0].Path}: {r.NotDone[0].Why}";
        if (Directory.Exists(record)) Directory.Delete(record, true);
        // logs may still grow (this start writes to them), so what was there when read is what's compared
        string logs = Path.Combine(source, "logs");
        if (Directory.Exists(logs))
            foreach (var from in Directory.GetFiles(logs, "*", SearchOption.AllDirectories))
            {
                string to = staging + from[source.Length..];
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                var bytes = new MemoryStream();
                using (var f = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) f.CopyTo(bytes);
                using (var f = File.Create(to)) { f.Write(bytes.GetBuffer(), 0, (int)bytes.Length); f.Flush(true); }
                if (!File.ReadAllBytes(to).AsSpan().SequenceEqual(bytes.GetBuffer().AsSpan(0, (int)bytes.Length))) return "The copy of a log didn't match.";
            }
        // nothing that's in the original may be missing from the copy
        foreach (var f in Entries(source, strict: true).OfType<FileInfo>())
        {
            string rel = Path.GetRelativePath(source, f.FullName);
            var copy = new FileInfo(Path.Combine(staging, rel));
            if (PartOf(rel) == 4 ? !copy.Exists : !copy.Exists || copy.Length != f.Length) return $"The copy is missing {rel}.";
        }
        // one full flush empties the drive's own cache for every file written above
        if (Directory.EnumerateFiles(staging).FirstOrDefault() is { } any && DiskFlush.Out(any, full: true) is var e and not 0) return $"The copy couldn't be flushed to the disk (error {e}).";
        return null;
    }

    /// <summary>--test only: a file "FileHub-Data.test" next to the exe makes the copy go wrong after its first file: corrupt, cancel or hold.</summary>
    private static Action<string, string>? TestStage(FileJob job, string source, string staging)
    {
        string file = Path.Combine(AppContext.BaseDirectory, "FileHub-Data.test");
        if (!App.TestMode || !File.Exists(file)) return null;
        string how = File.ReadAllText(file).Trim();
        int done = 0;
        return (stage, path) =>
        {
            if (stage != "flushed" || Interlocked.Exchange(ref done, 1) != 0) return;
            if (how == "corrupt")
            {
                string copy = staging + path[source.Length..];
                using var f = new FileStream(Directory.GetFiles(Path.GetDirectoryName(copy)!, Path.GetFileName(copy) + ".*.fhpart")[0], FileMode.Open);
                int b = f.ReadByte(); f.Position = 0; f.WriteByte((byte)~b);
            }
            Log.Info("Test data: " + how);
            if (how == "cancel") job.Cancel();
            if (how == "hold") Thread.Sleep(Timeout.Infinite);
        };
    }

    /// <summary>A change that was cut off (crash, power cut): the unfinished copy goes, and what's where is said.</summary>
    internal static void Recover(string running, string current)
    {
        if (!File.Exists(running)) return;
        try
        {
            var l = File.ReadAllLines(running);
            var lines = new List<string> { $"A change of FileHub's data folder was cut off. FileHub is using {current}." };
            if (l.Length >= 5)
            {
                DropPartial(l[2]);
                bool switched = Same(current, l[4]);
                if (switched && l[0] == nameof(DataOp.Move) && Directory.Exists(l[3])) lines.Add($"The new folder is complete. The old one is still there: {l[3]}");
                else if (!switched && l[0] != nameof(DataOp.Use) && !Directory.Exists(l[2]) && File.Exists(Path.Combine(l[4], MarkerName))) lines.Add($"A finished copy is in {l[4]}; it isn't in use.");
                else if (!switched) lines.Add("Nothing was changed: ask for it again on the Migration page.");
            }
            foreach (var line in lines) Log.Warn(line);
            Report = ("FileHub's data", lines);
            File.Delete(running);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("Couldn't tidy up a cut-off data folder change", ex); }
    }

    /// <summary>Only ever a folder this class made: a copy whose originals are untouched.</summary>
    private static void DropPartial(string staging)
    {
        if (!staging.EndsWith(Partial, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(staging)) return;
        try { Remove(new DirectoryInfo(staging)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"An unfinished copy is left in {staging}: {ex.Message}"); }
    }

    /// <summary>Deletes a folder, never through a link: a link goes by itself, and what it points at is left as it is.</summary>
    private static void Remove(DirectoryInfo dir)
    {
        if (dir.LinkTarget == null)
            foreach (var e in dir.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
            {
                if (e is DirectoryInfo sub) { Remove(sub); continue; }
                if (e.LinkTarget == null && e is FileInfo { IsReadOnly: true } f) f.IsReadOnly = false;
                e.Delete();
            }
        dir.Delete();
    }

    private static IEnumerable<FileSystemInfo> Entries(string dir, bool strict) =>
        new DirectoryInfo(dir).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = !strict });

    private static bool Same(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);
    private static bool Inside(string path, string folder) => path.StartsWith(Path.TrimEndingDirectorySeparator(folder).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    private static bool Taken(string path) => File.Exists(path) || Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any();
}
