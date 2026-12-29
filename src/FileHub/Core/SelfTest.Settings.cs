using System.IO;
using System.Text.Json.Nodes;
using FileHub.Core.Settings;

namespace FileHub.Core;

/// <summary>Self-checks for how settings.json is kept (temp files only).</summary>
public static partial class SelfTest
{
    /// <summary>"" when every case holds, else the ones that don't.</summary>
    private static string SettingsKept()
    {
        var bad = new List<string>();
        void Must(bool ok, string what) { if (!ok) bad.Add(what); }
        string dir = Path.Combine(Path.GetTempPath(), "FileHub-selftest-settings-" + Environment.ProcessId);
        try
        {
            string file = Path.Combine(dir, "settings.json");
            // load, and wait for what loading rewrites
            AppSettings Loaded() { var f = new SettingsFile(file); var v = f.Load(); f.Flush(); return v; }
            var first = new SettingsFile(file);
            var s = first.Load();
            Must(s.Version == SettingsMigrations.Latest && s.StartMenu.Style == StartMenuStyle.Classic, "new settings are current");
            s.StartMenu.Style = StartMenuStyle.List;
            Must(first.Save(s) && !first.Save(s), "saved once, then skipped as unchanged");
            first.Flush();
            Must(Loaded().StartMenu.Style == StartMenuStyle.List, "a new install's choice survives the next start");

            // one bad enum (also under a folder path), a wrong type, a null; unknown keys from a newer version
            var json = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            json["Viewer"]!["Autoplay"] = "Backwards";
            json["Viewer"]!["Volume"] = 40;
            json["Viewer"]!["NewerThing"] = 7;
            json["NewerSection"] = new JsonObject { ["A"] = 1 };
            json["Search"]!["MaxResults"] = "lots";
            json["General"]!["HubHotkey"] = null;
            json["Explorer"]!["FolderViews"] = new JsonObject
            {
                [@"C:\it's. [here]"] = new JsonObject { ["View"] = "Hologram", ["SortBy"] = "Size" },
                [@"D:\b"] = new JsonObject { ["View"] = "List", ["Newer"] = true },
            };
            File.WriteAllText(file, json.ToJsonString());
            var damagedFile = new SettingsFile(file);
            var r = damagedFile.Load();
            Must(r.Viewer.Autoplay == VideoAutoplay.ClickToPlay && r.Viewer.Volume == 40, "a bad enum costs only itself");
            Must(r.Search.MaxResults == 5000 && r.StartMenu.Style == StartMenuStyle.List && r.General.HubHotkey == "Ctrl+Alt+Space", "a wrong type and a null cost only themselves");
            Must(r.Explorer.FolderViews[@"C:\it's. [here]"] is { View: ViewMode.Details, SortBy: "Size" } && r.Explorer.FolderViews[@"D:\b"].View == ViewMode.List, "a bad value in one folder's view");
            Must(Directory.GetFiles(dir, "settings.json.bad-*").Length == 1, "the bad file is kept");
            r.Viewer.Volume = 41;
            damagedFile.Save(r);
            damagedFile.Flush();
            var kept = JsonNode.Parse(File.ReadAllText(file))!;
            Must((int?)kept["Viewer"]!["NewerThing"] == 7 && (int?)kept["NewerSection"]!["A"] == 1 && (bool?)kept["Explorer"]!["FolderViews"]![@"D:\b"]!["Newer"] == true, "unknown keys are written back");

            // truncated, garbage and zeroed files come back from the backup (made from the first save: style Classic or List)
            string backup = Directory.GetFiles(Path.Combine(dir, "backups"), "settings-*.json").Single();
            File.WriteAllText(backup, File.ReadAllText(file));
            string good = File.ReadAllText(file);
            foreach (var (name, text) in new[] { ("truncated", good[..(good.Length / 2)]), ("garbage", "not json {{"), ("zeros", new string('\0', 500)), ("empty", "") })
            {
                File.WriteAllText(file, text);
                Must(Loaded().Viewer.Volume == 41, name + " file falls back to the backup");
                Must((double?)JsonNode.Parse(File.ReadAllText(file))!["Viewer"]!["Volume"] == 41, name + " file is put right");
            }

            // only the newest ten backups stay
            for (int d = 1; d <= 14; d++) File.WriteAllText(Path.Combine(dir, "backups", $"settings-202001{d:00}.json"), "{}");
            File.Delete(backup);
            var again = new SettingsFile(file);
            var a = again.Load();
            Must(Directory.GetFiles(Path.Combine(dir, "backups")).Length == 10, "ten backups kept");

            // two threads saving while reading back: the file is always whole
            var other = a.Viewer;
            var writers = Enumerable.Range(0, 2).Select(t => Task.Run(() => { for (int i = 0; i < 40; i++) { other.Volume = t * 1000 + i; again.Save(a); } })).ToArray();
            int torn = 0;
            while (!Task.WaitAll(writers, 1))
                try { if (SettingsFile.Parse(File.ReadAllText(file)) == null) torn++; } catch (IOException) { } catch (UnauthorizedAccessException) { }
            again.Save(a);
            again.Flush();
            Must(torn == 0 && Loaded().Viewer.Volume == a.Viewer.Volume && Directory.GetFiles(dir, "*.tmp").Length == 0, $"two threads saving ({torn} torn reads)");

            // an older file is migrated once
            File.WriteAllText(file, """{"Version":1,"StartMenu":{"Style":"Tiles","SearchContent":false},"Index":{"ContentExtensions":["txt"]},"Viewer":{"DefaultVolume":40}}""");
            var m = Loaded();
            Must(m.Version == 5 && m.Viewer.Volume == 40 && m.StartMenu.Style == StartMenuStyle.Classic && !m.StartMenu.SearchContent && m.Index.ContentExtensions.SequenceEqual(new[] { "txt", "pdf", "zip", "cbz", "7z", "rar" }), "migrations from version 1");

            // moving the data folder: paths into it follow, in values and keys; look-alike neighbours and unknown keys stay
            File.WriteAllText(file, """{"StartMenu":{"Pinned":[{"Label":"a","Path":"c:\\old\\FileHub-Data\\Pins\\a & b.lnk"},{"Path":"C:\\Old\\FileHub-Data2\\x"}]},"Explorer":{"FolderViews":{"C:\\Old\\FileHub-Data":{"SortBy":"Size"}}},"Newer":7}""");
            File.WriteAllText(Path.Combine(dir, "tags.json"), """{"C:\\Old\\FileHub-Data\\signature.png":"Red"}""");
            Platform.Paths.Repoint(dir, @"C:\Old\FileHub-Data", @"D:\New\FileHub-Data");
            var moved = JsonNode.Parse(File.ReadAllText(file))!;
            Must((string?)moved["StartMenu"]!["Pinned"]![0]!["Path"] == @"D:\New\FileHub-Data\Pins\a & b.lnk" && (string?)moved["StartMenu"]!["Pinned"]![1]!["Path"] == @"C:\Old\FileHub-Data2\x"
                && moved["Explorer"]!["FolderViews"]![@"D:\New\FileHub-Data"] != null && (int?)moved["Newer"] == 7, "a moved data folder's paths in settings");
            Must(Shell.Tags.Parse(File.ReadAllText(Path.Combine(dir, "tags.json"))) is { Value: var tagged } && tagged.ContainsKey(@"D:\New\FileHub-Data\signature.png"), "a moved data folder's paths in tags");
            File.WriteAllText(file, "{ broken C:\\Old\\FileHub-Data");
            Platform.Paths.Repoint(dir, @"C:\Old\FileHub-Data", @"D:\New\FileHub-Data");
            Must(File.ReadAllText(file) == "{ broken C:\\Old\\FileHub-Data", "a damaged file is left alone by a move");

            Must(Shell.Tags.Parse("""{"C:\\a":"Red"}""") is { Value.Count: 1 } && Shell.Tags.Parse("{ broken") == null, "tags parse");
        }
        catch (Exception e) { bad.Add(e.ToString()); }
        finally { try { Directory.Delete(dir, true); } catch { } }
        return string.Join("; ", bad);
    }

    /// <summary>"" when the background writer keeps order, skips what piled up, and Flush waits for the disk.</summary>
    private static string BackgroundSaves()
    {
        var bad = new List<string>();
        void Must(bool ok, string what) { if (!ok) bad.Add(what); }
        var done = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        bool fail = false;
        var w = new LatestWrite("never-there.json", (_, text) =>
        {
            started.Set();
            release.Wait(2000);   // a busy disk
            if (fail) { fail = false; throw new IOException("made-up failure"); }
            done.Enqueue(text);
        });
        string Done() => string.Join(" ", done);

        w.Post("1");
        Must(done.IsEmpty && started.Wait(5000), "saving doesn't wait for the disk");
        w.Post("2"); w.Post("3");
        release.Set();
        w.Flush();
        Must(Done() == "1 3", $"in order, the newest of those that piled up ({Done()})");

        // the write under way is waited for: at exit the process would end under it
        started.Reset(); release.Reset();
        w.Post("4");
        started.Wait(5000);
        var later = Task.Delay(200).ContinueWith(_ => release.Set());
        w.Flush();
        Must(Done() == "1 3 4", $"flush waits for a write under way ({Done()})");
        later.Wait();

        fail = true;
        w.Post("5");
        w.Flush(); w.Flush();
        Must(Done() == "1 3 4 5", $"a failed write is tried again by a flush ({Done()})");

        // closed (the next copy may move the data folder): a failed write isn't tried again, and nothing new is taken
        started.Reset(); release.Reset();
        fail = true;
        w.Post("6");
        started.Wait(5000);
        LatestWrite.Closed = true;
        release.Set();
        w.Flush(); w.Post("7"); w.Flush();
        LatestWrite.Closed = false;
        Must(Done() == "1 3 4 5", $"nothing lands after the last write ({Done()})");
        return string.Join("; ", bad);
    }
}
