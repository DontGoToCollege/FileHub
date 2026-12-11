using System.IO;
using FileHub.Core.Settings;

namespace FileHub.Core.Shell;

/// <summary>One file action FileHub did, with how to take it back (null: it can't be, like a permanent delete).</summary>
public sealed class HistoryEntry
{
    public required string Text { get; init; }
    public DateTime When { get; } = DateTime.Now;
    public Func<IntPtr, bool>? Undo { get; init; }
    public bool Undone { get; set; }
    public bool CanUndo => Undo != null && !Undone;
}

/// <summary>
/// The last file actions (delete, move, copy, rename, new) for the History menu and Alt+Z / Ctrl+Z, newest first, as many
/// as Explorer → History → Keep says. Windows keeps Undo only for its own File Explorer, so FileHub keeps its own.
/// </summary>
public static class ActionHistory
{
    private static readonly List<HistoryEntry> _entries = new();
    private static bool _undoing;
    public static event Action? Changed;

    public static IReadOnlyList<HistoryEntry> Entries => _entries;
    public static HistoryEntry? NextUndo => _entries.FirstOrDefault(e => e.CanUndo);

    public static void Add(string text, Func<IntPtr, bool>? undo)
    {
        if (_undoing) return;   // an undo's own file work isn't a new action
        _entries.Insert(0, new HistoryEntry { Text = text, Undo = undo });
        int keep = Math.Clamp(AppSettings.Current.Explorer.HistoryLength, 1, 100);
        if (_entries.Count > keep) _entries.RemoveRange(keep, _entries.Count - keep);
        Changed?.Invoke();
    }

    public static void Trim()
    {
        int keep = Math.Clamp(AppSettings.Current.Explorer.HistoryLength, 1, 100);
        if (_entries.Count > keep) { _entries.RemoveRange(keep, _entries.Count - keep); Changed?.Invoke(); }
    }

    /// <summary>Takes back the newest action that can be; false when there's none or it failed.</summary>
    public static bool UndoLatest(IntPtr hwnd) => NextUndo is { } e && Undo(e, hwnd);

    public static bool Undo(HistoryEntry e, IntPtr hwnd)
    {
        if (!e.CanUndo) return false;
        _undoing = true;
        bool ok;
        try { ok = e.Undo!(hwnd); }
        finally { _undoing = false; }
        if (ok) { e.Undone = true; Changed?.Invoke(); }
        return ok;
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
