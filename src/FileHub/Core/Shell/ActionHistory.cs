using System.IO;
using FileHub.Core.Settings;

namespace FileHub.Core.Shell;

/// <summary>One file action FileHub did, with how to take it back (null: it can't be, like a permanent delete) and how to do it again after that.</summary>
public sealed class HistoryEntry
{
    public required string Text { get; init; }
    public DateTime When { get; } = DateTime.Now;
    public Func<IntPtr, bool>? Undo { get; init; }
    public Action<IntPtr>? Redo { get; init; }
    public bool Undone { get; set; }
    public bool CanUndo => Undo != null && !Undone;
}

/// <summary>
/// The last file actions (delete, move, copy, rename, new) for the History menu and Alt+Z / Ctrl+Z, newest first, as many
/// as Explorer → History → Keep says. Windows keeps Undo only for its own File Explorer, so FileHub keeps its own.
/// Redo (Ctrl+Y) runs the action's own function again, which adds itself here as it did the first time.
/// </summary>
public static class ActionHistory
{
    private static readonly List<HistoryEntry> _entries = new();
    private static readonly List<HistoryEntry> _undone = new();   // what Redo does again, the last undone at the end
    private static bool _undoing;
    private static HistoryEntry? _redoing;
    public static event Action? Changed;

    public static IReadOnlyList<HistoryEntry> Entries => _entries;
    public static HistoryEntry? NextUndo => _entries.FirstOrDefault(e => e.CanUndo);
    public static HistoryEntry? NextRedo => _undone.LastOrDefault();

    /// <param name="redo">calls the function that did it again, with the same arguments; that one adds the new entry (with its own undo) by itself.
    /// Null: it can't be redone.</param>
    public static void Add(string text, Func<IntPtr, bool>? undo, Action<IntPtr>? redo = null)
    {
        if (_undoing && _aside == 0) return;   // an undo's own file work isn't a new action
        if (_redoing is { } again && _aside == 0) { _entries.Remove(again); _undone.Remove(again); }   // done again: it's the newest action now
        else _undone.Clear();
        _entries.Insert(0, new HistoryEntry { Text = text, Undo = undo, Redo = redo });
        Trim();
        Changed?.Invoke();
    }

    private static int _aside;
    /// <summary>File work waits here while the windows stay in use: what's added meanwhile is the user's next action, not the undo's or redo's own.</summary>
    internal static void Aside(Action wait) { _aside++; try { wait(); } finally { _aside--; } }

    public static void Trim()
    {
        int keep = Math.Clamp(AppSettings.Current.Explorer.HistoryLength, 1, 100);
        if (_entries.Count <= keep) return;
        _entries.RemoveRange(keep, _entries.Count - keep);
        _undone.RemoveAll(e => !_entries.Contains(e));
        Changed?.Invoke();
    }

    /// <summary>Takes back the newest action that can be; false when there's none or it failed.</summary>
    public static bool UndoLatest(IntPtr hwnd) => NextUndo is { } e && Undo(e, hwnd);

    public static bool Undo(HistoryEntry e, IntPtr hwnd)
    {
        if (!e.CanUndo || _undoing || _redoing != null) return false;   // (a window keeps taking keys while a long one runs)
        _undoing = true;
        bool ok;
        try { ok = e.Undo!(hwnd); }
        finally { _undoing = false; }
        if (!ok) return false;
        e.Undone = true;
        if (e.Redo != null) _undone.Add(e); else _undone.Clear();   // what came after something that can't be redone can't be either
        Changed?.Invoke();
        return true;
    }

    /// <summary>Does the last undone action again; false when there's none or nothing came of it (then it can still be redone).</summary>
    public static bool RedoLatest(IntPtr hwnd)
    {
        if (NextRedo is not { } e || _undoing || _redoing != null) return false;
        _redoing = e;
        try { e.Redo!(hwnd); }
        finally { _redoing = null; }
        return NextRedo != e;
    }

    // ------------------------------------------------------------------ wording

    /// <summary>"3 files", "a folder", "2 items" (files and folders mixed). Call before the paths are gone.</summary>
    public static string Count(IReadOnlyList<string> paths)
    {
        int dirs = paths.Count(Directory.Exists), files = paths.Count - dirs;
        if (dirs == 0) return files == 1 ? "a file" : $"{files} files";
        if (files == 0) return dirs == 1 ? "a folder" : $"{dirs} folders";
        return $"{paths.Count} items";
    }

    /// <summary>The names, comma separated, cut off with "…" so a long list never spills over.</summary>
    public static string Names(IEnumerable<string> paths, int max = 90)
    {
        var names = paths.Select(p => Path.GetFileName(p.TrimEnd('\\'))).Select(n => n.Length > 0 ? n : "?").ToList();
        string all = string.Join(", ", names);
        return all.Length <= max ? all : all[..max].TrimEnd(',', ' ') + "…";
    }

    /// <summary>A folder as the history says it: its name, or a drive's label.</summary>
    public static string Where(string? folder)
    {
        if (string.IsNullOrEmpty(folder)) return "?";
        folder = folder.TrimEnd('\\');
        string name = Path.GetFileName(folder);
        return name.Length > 0 ? name : folder + "\\";
    }
}
