using FileHub.Platform;
using Microsoft.Data.Sqlite;

namespace FileHub.Core.Database;

/// <summary>When meta.db's search tables may merge, read from FTS5's structure record: everyday saves never carry a
/// big merge, and upkeep runs it only while the PC is idle.</summary>
public sealed partial class MetaDb
{
    /// <summary>One level of a search table: how many of its segments an unfinished merge is reading (0: none) and each
    /// segment's pages, deleted rows and rows.</summary>
    internal sealed record FtsLevel(int Merging, List<(long Pages, long Deleted, long Rows)> Segments)
    {
        /// <summary>What merging this level still has to read.</summary>
        public long InputPages => Segments.Take(Merging > 0 ? Merging : Segments.Count).Sum(s => s.Pages);
        public int DeletedPercent => Segments.Sum(s => s.Rows) is > 0 and var rows ? (int)(Segments.Sum(s => s.Deleted) * 100 / rows) : 0;
    }

    internal long BigMergePages = 16384;   // 64 MB; one save's share of a merge was 17 MB on the owner's 65-level index
    internal Func<bool> PcIdle = () => Native.IdleSeconds() >= 300;
    // the crisis limit while saves don't merge: upkeep steps in from 16 segments on a level, at once from 32 even for a big one
    private const int HeldCrisis = 256, Crowded = 16, Urgent = 32;
    private bool _bulk;

    /// <summary>FTS5's structure record (row 10 of a table's _data); null if unreadable.</summary>
    internal static List<FtsLevel>? ParseStructure(byte[] d)
    {
        int i = 4;
        bool v2 = d.Length > 8 && d[4] == 0xFF && d[5] == 0 && d[6] == 0 && d[7] == 1;   // contentless_delete's structure format
        if (v2) i += 4;
        long V()   // SQLite varint
        {
            ulong r = 0;
            for (int k = 0; k < 9; k++) { byte b = d[i++]; if (k == 8) return (long)((r << 8) | b); r = (r << 7) | (uint)(b & 0x7F); if (b < 0x80) break; }
            return (long)r;
        }
        try
        {
            long count = V(); V(); V();   // levels, segments, write counter
            var levels = new List<FtsLevel>();
            for (long l = 0; l < count; l++)
            {
                int merging = (int)V(); long segments = V();
                var list = new List<(long, long, long)>();
                for (long s = 0; s < segments; s++)
                {
                    V(); long first = V(), last = V(), deleted = 0, rows = 0;
                    if (v2) { V(); V(); V(); deleted = V(); rows = V(); }   // two origins, tombstone pages, deleted rows, rows
                    list.Add((last - first + 1, deleted, rows));
                }
                levels.Add(new FtsLevel(merging, list));
            }
            return levels;
        }
        catch (IndexOutOfRangeException) { return null; }
    }

    internal static List<FtsLevel>? MergeLevels(SqliteConnection c, string table)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT block FROM {table}_data WHERE id=10";
        return cmd.ExecuteScalar() is byte[] d ? ParseStructure(d) : null;
    }

    /// <summary>The levels whose merge is big: unfinished, or FTS5 would start one (4 segments, or 10% of the rows deleted).</summary>
    internal List<int> BigMerges(List<FtsLevel> levels) => Enumerable.Range(0, levels.Count)
        .Where(i => (levels[i].Merging > 0 || levels[i].Segments.Count >= 4 || levels[i].DeletedPercent >= 10) && levels[i].InputPages > BigMergePages).ToList();

    /// <summary>The level FTS5's 'merge' command works on next (fts5IndexMerge in SQLite 3.54), or -1. An unfinished merge
    /// goes on whatever the minimum is, unless a level below it has at least as many segments.</summary>
    internal static int NextMerge(List<FtsLevel> levels)
    {
        int best = -1, most = 0;
        for (int i = 0; i < levels.Count; i++)
        {
            if (levels[i].Merging > 0) { if (levels[i].Merging > most) return i; break; }
            if (levels[i].Segments.Count > most) { most = levels[i].Segments.Count; best = i; }
        }
        if (most >= 4) return best;
        // too few anywhere: the level with the most deleted rows, if any has 10%
        best = -1;
        for (int i = 0, percent = 9; i < levels.Count; i++)
        {
            if (levels[i].DeletedPercent > percent) { percent = levels[i].DeletedPercent; best = i; }
            if (levels[i].Merging > 0) break;
        }
        return best;
    }

    /// <summary>Whether upkeep's next merge step may run now: a small one always, a big one while the PC is idle (or once
    /// segments pile up behind it).</summary>
    internal bool MayMerge(List<FtsLevel> levels) => NextMerge(levels) is var next && next >= 0 &&
        (levels[next].InputPages <= BigMergePages || PcIdle() || levels.Any(l => l.Segments.Count >= Urgent));

    /// <summary>Upkeep has merging that shouldn't wait for its half hour: held segments piling up, or a big merge it may run.</summary>
    public bool MergeDue()
    {
        using var c = Open();
        return new[] { "content_fts", "props_fts" }.Any(t => MergeLevels(c, t) is { } levels && NextMerge(levels) is var next && next >= 0 &&
            (levels[next].InputPages > BigMergePages ? MayMerge(levels) : levels.Any(l => l.Segments.Count >= Crowded)));
    }

    /// <summary>"level 9: 4 segments, 8.02 GB" for each big merge, "" without one.</summary>
    private string BigLeft(SqliteConnection c, string table)
    {
        if (MergeLevels(c, table) is not { } levels) return "";
        long pageSize = Scalar(c, "PRAGMA page_size");
        return string.Join("; ", BigMerges(levels).Select(i =>
            $"level {i}: {(levels[i].Merging > 0 ? levels[i].Merging : levels[i].Segments.Count)} segments, {levels[i].InputPages * pageSize / 1e9:F2} GB"));
    }

    /// <summary>
    /// Called before a write, under the write lock. FTS5 lets every save carry on an unfinished merge, whatever
    /// 'automerge' is set to above 0 (each 64 new pages paid for 64 x levels pages of it: 17 MB, and seconds to minutes
    /// per save). So while a big merge is pending, saves don't merge at all: their small segments collect until upkeep
    /// merges them, and the crisis limit (a whole level merged inside one save) is set far off.
    /// </summary>
    private void HoldBigMerges(SqliteConnection c)
    {
        if (_bulk) return;   // a content pass has merging off already
        foreach (var t in new[] { "content_fts", "props_fts" })
        {
            if (MergeLevels(c, t) is not { } levels) continue;
            bool hold = BigMerges(levels).Count > 0;
            int automerge = hold ? 0 : 4, crisis = hold ? HeldCrisis : 16;
            if (Scalar(c, $"SELECT v FROM {t}_config WHERE k='automerge'") != automerge || Scalar(c, $"SELECT v FROM {t}_config WHERE k='crisismerge'") != crisis)
                Exec(c, $"INSERT INTO {t}({t}, rank) VALUES('automerge', {automerge}); INSERT INTO {t}({t}, rank) VALUES('crisismerge', {crisis});");
        }
    }
}
