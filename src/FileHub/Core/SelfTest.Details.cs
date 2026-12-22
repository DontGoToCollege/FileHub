using System.IO;
using FileHub.Core.Database;
using FileHub.Core.Search;
using Microsoft.Data.Sqlite;

namespace FileHub.Core;

/// <summary>Self-checks for the file-detail search filters: how they and the stored details are read, and a temp meta.db.</summary>
public static partial class SelfTest
{
    private static void DetailChecks()
    {
        static string T(string key, string value) => DetailTerm.Parse(key, value) is not { } t ? "bad"
            : t.Match ?? (t.Near is { } n ? FormattableString.Invariant($"{n.Lat},{n.Lon},{n.Meters}") : $"{t.Min}..{(t.Max == long.MaxValue ? "max" : t.Max)}");
        static string All(string key, params string[] values) => string.Join(" ", values.Select(v => T(key, v)));
        Eq("detail number ranges", () => All("width", ">3000", ">=3000", "<10", "<=10", "1920..3840", "..5", "5..", "1080", "=7px"), "3001..max 3000..max 0..9 0..10 1920..3840 0..5 5..max 1080..1080 7..7");
        Eq("detail bad numbers", () => All("width", "", "abc", "..", ">") + " " + T("year", "24") + " " + T("has", "x"), "bad bad bad bad bad bad");
        Eq("detail durations", () => All("duration", ">1h", "3m..5m", ">90s", "90", "3m", "1h30m", "3:05", "1:02:03"), "3601..max 180..300 91..max 90..90 180..239 5400..5459 185..185 3723..3723");
        Eq("detail bad durations", () => All("duration", "x", "1:", "h", "1.2.3m"), "bad bad bad bad");
        Eq("detail bitrate", () => All("bitrate", "128", ">256k", "1.5mbps"), "128000..128999 256001..max 1500000..1500999");
        Eq("detail taken", () => T("taken", "2024"), D("2024"));
        Eq("detail near", () => All("near", "43.65,-79.38", "43.65,-79.38,5km", "-33.9,151.2,500m", "0,0,2mi", "0,0,3"), "43.65,-79.38,1000 43.65,-79.38,5000 -33.9,151.2,500 0,0,3218.688 0,0,3000");
        Eq("detail bad near", () => All("near", "43.65", "91,0", "0,181", "a,b", "0,0,far", "43,65,-79,38"), "bad bad bad bad bad bad");
        Eq("detail distance", () => Math.Round(DetailTerm.Distance(43.65, -79.38, 45.50, -73.57) / 10_000), 50.0);   // Toronto–Montreal, ~504 km
        Eq("detail text query", () => T("artist", "beat") + "|" + T("album", "a night") + "|" + T("title", "()"), "artist : \"beat\"*|album : \"a night\"|");
        Eq("stored durations", () => string.Join(" ", new[] { "3:05", "1:02:03", "900000000", "x" }.Select(s => MetaDb.Seconds(s)?.ToString() ?? "-")), "185 3723 90 -");
        Eq("stored date taken", () => MetaDb.Taken("2018/09/25:22:32:40.000"), new DateTime(2018, 9, 25, 22, 32, 40, DateTimeKind.Utc).Ticks);
        Eq("stored numbers", () => { var d = MetaDb.ReadDetails("{\"FrameWidth\":\"1 920\",\"FrameHeight\":\"1,080\",\"Bitrate\":\"\u200e320000\",\"Year\":\"1975\",\"Latitude\":\"43,65\",\"Longitude\":\"-79.38\"}")!; return FormattableString.Invariant($"{string.Join(",", d.Numbers)} {d.Lat},{d.Lon}"); }, "1920,1080,,320000,,1975 43.65,-79.38");
        Eq("stored nothing to filter on", () => MetaDb.ReadDetails("{\"ItemType\":\".jpg\",\"Latitude\":\"43\"}") == null && MetaDb.ReadDetails("{}") == null, true);
        Eq("path hash by folders is the string's", () => DetailSet.Hash("holiday 2024.jpg", DetailSet.FolderHash(Fx.Ix, Fx.Ix[Fx.Holiday].Parent)), DetailSet.Hash(@"C:\PHOTOS\Holiday 2024.JPG"));
        Eq("details: fill, filters, moves", DetailStore, "");
    }

    /// <summary>"" when every case holds against a temp meta.db, else the ones that don't.</summary>
    private static string DetailStore()
    {
        var bad = new List<string>();
        string dir = Path.Combine(Path.GetTempPath(), "FileHub-selftest-details-" + Environment.ProcessId), file = Path.Combine(dir, "meta.db");
        try
        {
            using var db = new MetaDb(file);
            void Sql(string sql) { using var c = new SqliteConnection("Data Source=" + file); c.Open(); using var cmd = c.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
            var engine = new SearchEngine(() => Fx.Ix, (_, _, _) => new(), db.SearchDetails);
            void Must(string query, string expected)
            {
                var r = engine.Search(query, new SearchOptions(), default);
                string got = r.Error ?? string.Join(",", r.Ids.Select(Fx.Ix.NameOf));
                if (got != expected) bad.Add($"{query}: {got}");
            }
            db.UpsertPropsBatch(new[]
            {
                (@"C:\Photos\Holiday 2024.JPG", 1L, "{\"Width\":\"4000\",\"Height\":\"3000\",\"CameraMaker\":\"Canon\",\"CameraModel\":\"Canon EOS R5\",\"DateTaken\":\"2024/06/15:12:00:00.000\",\"Latitude\":\"43.651\",\"Longitude\":\"-79.381\",\"Title\":\"Été à la plage\"}", "x"),
                (@"C:\Photos\Résumé.pdf", 1L, "{\"Author\":\"Ann Smith\",\"Title\":\"Canon law\"}", "x"),
                (@"C:\file9.txt", 1L, "{\"Artist\":\"The Beatles\",\"Album\":\"Abbey Road\",\"Genre\":\"Rock\",\"Duration\":\"4:20\",\"Year\":\"1969\"}", "x"),
                (@"C:\file10.txt", 1L, "{}", ""),
            });
            void Checks()
            {
                Must("artist:beat", "file9.txt"); Must("artist:eatles", ""); Must("artist:\"the beatles\"", "file9.txt"); Must("artist:\"beatles the\"", "");
                Must("album:road genre:ROCK", "file9.txt"); Must("title:ete", "Holiday 2024.JPG"); Must("title:beatles", ""); Must("author:smith", "Résumé.pdf");
                Must("camera:canon", "Holiday 2024.JPG"); Must("camera:\"eos r5\"", "Holiday 2024.JPG"); Must("camera:\"canon canon\"", "Holiday 2024.JPG");
                Must("width:>3000", "Holiday 2024.JPG"); Must("height:<3000", ""); Must("duration:4m..5m", "file9.txt"); Must("year:1969", "file9.txt");
                Must("taken:2024", "Holiday 2024.JPG"); Must("type:picture width:>3000 taken:2024", "Holiday 2024.JPG"); Must("near:43.65,-79.38", "Holiday 2024.JPG");
                Must("near:43.70,-79.38", ""); Must("near:43.70,-79.38,10km", "Holiday 2024.JPG"); Must("has:location", "Holiday 2024.JPG"); Must("!has:location file9", "file9.txt");
            }
            Checks();
            // as a meta.db from before the details tables: emptied, then filled from the json, stopped after one step and carried on
            Sql("DELETE FROM details; DELETE FROM details_fts; DELETE FROM kv WHERE key LIKE 'details%'");
            Must("width:>0", "");
            var stop = new CancellationTokenSource(); int steps = 0;
            db.FillDetails(stop.Token, (_, _) => { if (++steps == 2) stop.Cancel(); }, 1);
            if (db.GetValue("details_done") != null || db.GetValue("details_cursor") == null) bad.Add("a stopped fill isn't unfinished");
            db.FillDetails(default, (_, _) => { }, 1);
            if (db.GetValue("details_done") == null) bad.Add("fill not marked done");
            Checks();
            // a move replaces the row already at the target: its details go with it; then back
            db.UpsertPropsBatch(new[] { (@"D:\file9.txt", 1L, "{\"Artist\":\"Old\",\"Width\":\"9999\"}", "x") });
            db.MovePrefix(@"C:\", @"D:\");
            Must("artist:beatles", ""); Must("width:>3000", "");
            db.MovePrefix(@"D:\", @"C:\");
            Must("artist:old", ""); Must("width:9999", ""); Checks();
            db.RemovePath(@"C:\file9.txt"); Must("artist:beatles", "");
            db.RemovePrefix(@"C:\Photos"); Must("has:location", "");
            db.UpsertPropsBatch(new[] { (@"C:\file9.txt", 1L, "{\"Artist\":\"The Beatles\"}", "x") });
            db.ClearContent(); Must("artist:beatles", "");
            db.UpsertPropsBatch(new[] { (@"C:\file9.txt", 1L, "{\"Artist\":\"The Beatles\"}", "x") }); Must("artist:beatles", "file9.txt");
        }
        catch (Exception ex) { bad.Add(ex.ToString()); }
        finally { SqliteConnection.ClearAllPools(); try { Directory.Delete(dir, true); } catch { } }
        return string.Join("; ", bad);
    }
}
