using System.IO;
using FileHub.Core.Database;
using Microsoft.Data.Sqlite;

namespace FileHub.Core;

/// <summary>--selftest's checks of when the search tables merge: the choice from the structure record, and on a
/// temporary database that saves leave a big unfinished merge alone and upkeep runs it only while the PC is idle.</summary>
public static partial class SelfTest
{
    private static void Merging()
    {
        static MetaDb.FtsLevel L(int merging, int segments, long pages = 10, long deleted = 0) => new(merging, Enumerable.Repeat((pages, deleted, 100L), segments).ToList());
        Eq("merge next level", () => string.Join(" ",
            MetaDb.NextMerge([L(0, 3), L(4, 4)]),      // unfinished, fewer below: it goes on
            MetaDb.NextMerge([L(0, 4), L(4, 4)]),      // as many below: that level first
            MetaDb.NextMerge([L(0, 3), L(0, 5), L(0, 5)]),
            MetaDb.NextMerge([L(0, 3), L(0, 1, deleted: 9)]),
            MetaDb.NextMerge([L(0, 3), L(0, 1, deleted: 10)])), "1 0 1 -1 1");

        string dir = Path.Combine(Path.GetTempPath(), "FileHub-mergetest-" + Environment.ProcessId);
        try
        {
            string file = Path.Combine(dir, "meta.db");
            using var meta = new MetaDb(file);
            meta.Stats();   // made
            using var side = new SqliteConnection("Data Source=" + file);
            side.Open();
            void Sql(string sql) { using var cmd = side.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
            List<MetaDb.FtsLevel> Levels() => MetaDb.MergeLevels(side, "content_fts")!;
            (int merging, long pages) Big() => (Levels()[1].Merging, Levels()[1].InputPages);
            var random = new Random(1);
            int docs = 0;
            void Write(int n, int words) => meta.UpsertContentBatch(Enumerable.Range(0, n).Select(_ =>
                ($@"C:\nowhere\{docs++}.txt", 1L, 1L, string.Join(" ", Enumerable.Range(0, words).Select(_ => "w" + random.Next(1_000_000))))).ToList());

            // four segments on level 1 and their merge started but not finished, with 128-byte pages
            meta.BulkMode(true);
            Sql("INSERT INTO content_fts(content_fts, rank) VALUES('pgsz', 128)");
            for (int round = 0; round < 4; round++)
            {
                for (int i = 0; i < 4; i++) Write(100, 60);
                while (Levels()[0].Segments.Count > 0) Sql("INSERT INTO content_fts(content_fts, rank) VALUES('merge', 1)");
            }
            Sql("INSERT INTO content_fts(content_fts, rank) VALUES('merge', 1)");
            meta.BigMergePages = 1000;
            meta.PcIdle = () => false;
            meta.BulkMode(false);

            var start = Big();
            Eq("merge in progress", () => $"{start.merging >= 4} {start.pages > 1000} {meta.BigMerges(Levels()).Count}", "True True 1");
            // each save is well over the 64 new pages that used to pay for merging
            Eq("merge saves leave the big one alone", () => { for (int i = 0; i < 40; i++) Write(40, 60); return Big(); }, start);
            Eq("merge small segments collect", () => Levels()[0].Segments.Count >= 40, true);
            Eq("merge due when they pile up", () => meta.MergeDue(), true);
            // a step that finishes a small merge spends what is left of its 500 pages (about that many of input) on the big one, no more
            Eq("merge upkeep while in use: small only", () => { meta.Maintain(CancellationToken.None, () => true); return $"{start.pages - Big().pages <= 600} {Levels()[0].Segments.Count < 4} {meta.MergeDue()}"; }, "True True False");
            Eq("merge upkeep while idle", () =>
            {
                meta.PcIdle = () => true;
                bool due = meta.MergeDue();
                meta.Maintain(CancellationToken.None, () => true);
                Write(1, 5);
                using var cmd = side.CreateCommand(); cmd.CommandText = "SELECT v FROM content_fts_config WHERE k='automerge'";
                return $"{due} {meta.BigMerges(Levels()).Count} {cmd.ExecuteScalar()} {meta.SearchContent("w*", 5000, false).Count > 0}";
            }, "True 0 4 True");

            // one bulk batch is one segment, and writing the same paths again reuses their rows
            meta.BulkMode(true);
            int Segments(string table) => MetaDb.MergeLevels(side, table)?.Sum(l => l.Segments.Count) ?? 0;
            void Both(string word)
            {
                var paths = Enumerable.Range(0, 20).Select(i => $@"C:\nowhere\again{i}.txt").ToList();
                meta.UpsertContentBatch(paths.Select(p => (p, 1L, 1L, word)).ToList());
                meta.UpsertPropsBatch(paths.Select(p => (p, 1L, "{}", word)).ToList());
            }
            int content = Segments("content_fts"), props = Segments("props_fts");
            Eq("merge bulk batch is one segment", () => { Both("firstword"); return $"{Segments("content_fts") - content} {Segments("props_fts") - props}"; }, "1 1");
            Eq("merge upsert of an existing row keeps its rowid", () =>
            {
                Both("secondword");
                using var cmd = side.CreateCommand();
                string Count(string t, string w) => $"(SELECT count(*) FROM {t} WHERE {t} MATCH '{w}')";
                cmd.CommandText = $"SELECT {Count("content_fts", "firstword")} || ' ' || {Count("content_fts", "secondword")} || ' ' || {Count("props_fts", "firstword")} || ' ' || {Count("props_fts", "secondword")}";
                return (string)cmd.ExecuteScalar()!;
            }, "0 20 0 20");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
