using System.IO;
using System.Security.Cryptography;
using FileHub.Platform;

namespace FileHub.Core.Pdf;

/// <summary>Every file being filled in, by path, and saving one: with its viewer or after it has moved on.</summary>
public static class PdfDocs
{
    private static readonly Dictionary<string, PdfDoc> Docs = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<Thread> Working = new();

    /// <summary>A document became unsaved, or stopped being so. Raised on whichever thread did it.</summary>
    public static event Action? Changed;
    public static void NotifyChanged() => Changed?.Invoke();

    public static PdfDoc? Find(string path) { lock (Docs) return Docs.GetValueOrDefault(path); }
    public static void Add(PdfDoc doc) { lock (Docs) Docs[doc.Path] = doc; }

    public static bool IsDirty(string path) { lock (Docs) return Docs.TryGetValue(path, out var d) && d.Dirty; }
    public static bool AnyDirty { get { lock (Docs) return Docs.Values.Any(d => d.Dirty); } }

    /// <summary>A viewer let go of it: a saved one is forgotten, an unsaved one waits (with its history).</summary>
    public static void Release(PdfDoc doc, object owner)
    {
        lock (Docs)
        {
            if (!ReferenceEquals(doc.Owner, owner)) return;
            doc.Owner = null;
            if (!doc.Dirty && Docs.GetValueOrDefault(doc.Path) == doc) Docs.Remove(doc.Path);
        }
        NotifyChanged();
    }

    /// <summary>Drops the unsaved changes and the draft.</summary>
    public static void Discard(string path)
    {
        var doc = Find(path);
        if (doc != null) lock (doc) doc.Discard();
        PdfDrafts.Delete(path);
        lock (Docs) if (doc is { Owner: null }) Docs.Remove(path);
        NotifyChanged();
    }

    /// <summary>
    /// Writes the current version to <paramref name="target"/> (the file itself, or another: then the changes live there and
    /// the file goes back to what it was). Blocks: call it off the UI thread. <paramref name="overwrite"/>: the user chose
    /// to replace a file that changed on disk. <paramref name="step"/> is --selftest's.
    /// </summary>
    public static (PdfSaveResult Result, string Message) Save(PdfDoc doc, string target, bool overwrite = false, Action<string>? step = null)
    {
        (PdfSaveResult Result, string Message) done;
        lock (doc)
        {
            bool same = string.Equals(Path.GetFullPath(target), Path.GetFullPath(doc.Path), StringComparison.OrdinalIgnoreCase);
            var state = doc.Current;
            byte[] bytes = doc.Bytes(state);
            // a signature covers the original bytes: they have to stay where they are
            if (same && doc.Signatures > 0 && state.Data != null && state.Whole && !bytes.AsSpan().StartsWith(doc.Original))
                return (PdfSaveResult.Failed, "Saving over this signed file would break its signature; use Save as");
            done = PdfSave.Write(target, bytes, same && !overwrite ? doc.DiskHash : null,
                temp => Verify(temp, doc.Password, state.Expected),
                now => PdfDrafts.Backup(target, now, overwrite || !same), step);
            if (done.Result == PdfSaveResult.Saved)
            {
                if (same) doc.MarkSaved(state, SHA256.HashData(bytes));
                else doc.Discard();
                try { PdfDrafts.Save(doc); }
                catch (Exception e) { Log.Warn("PDF draft after saving: " + e.Message); }
            }
            else Log.Info($"PDF not saved to {target}: {done.Result} {done.Message}");
        }
        NotifyChanged();
        return done;
    }

    private static string? Verify(string temp, string password, string expected)
    {
        try
        {
            string got = PdfClient.Check(temp, password, expected);
            if (got == expected) return null;
            Log.Warn($"PDF save check: wrote {got}, wanted {expected}");
            return "The written copy didn't read back the same, so the file was left as it was";
        }
        catch (Exception e) { return "The written copy couldn't be checked (" + e.Message + "), so the file was left as it was"; }
    }

    // ------------------------------------------------------------------ finishing at exit

    internal static void Busy(Thread t) { lock (Working) { if (!Working.Contains(t)) Working.Add(t); } }
    internal static void Idle(Thread t) { lock (Working) Working.Remove(t); }

    /// <summary>A change is on its way to a document, which says nothing about it yet (<see cref="AnyDirty"/>).</summary>
    public static bool Applying { get { lock (Working) return Working.Any(t => t.IsAlive); } }

    /// <summary>Waits for changes still being applied, so their drafts are on disk before FileHub ends.</summary>
    public static void Drain(int ms)
    {
        var until = Environment.TickCount64 + ms;
        Thread[] threads;
        lock (Working) threads = Working.ToArray();
        foreach (var t in threads) t.Join((int)Math.Max(0, until - Environment.TickCount64));
    }
}
