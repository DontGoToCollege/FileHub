using System.Collections.Specialized;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>Copy / move / delete / rename through the Windows shell (progress UI, undo, recycle bin) plus clipboard helpers.</summary>
public static partial class FileOperations
{
    private static string Join(IEnumerable<string> paths) => string.Join("\0", paths) + "\0\0";

    /// <summary>The folder the paths are in, or null when they're in more than one.</summary>
    private static string? CommonDir(IReadOnlyList<string> paths)
    {
        var d = paths.Select(p => Path.GetDirectoryName(p.TrimEnd('\\'))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return d.Count == 1 ? d[0] : null;
    }

    private static string In(IReadOnlyList<string> paths) => CommonDir(paths) is { } d ? ActionHistory.Where(d) : "several folders";
    private static bool Exists(string p) => File.Exists(p) || Directory.Exists(p);

    /// <summary>Redo: the same work again with the items that are where they were; the others are listed, never looked for elsewhere.</summary>
    /// <param name="back">the ones Undo put back exactly there, where it can also give them another name</param>
    private static Action<IntPtr> Again(IReadOnlyList<string> items, Action<IntPtr, List<string>> work, HashSet<string>? back = null) => h =>
    {
        List<string> there;   // looked at as a job: a sleeping drive takes seconds to answer
        try { there = FileJob.Run("Redo", items, _ => items.Where(p => back?.Contains(p.TrimEnd('\\')) != false && FastDelete.Exists(p)).ToList()); } catch (OperationCanceledException) { return; }
        FastFileWork.Report("Redo", items.Except(there).Select(p => p + ": it isn't where it was any more, so it was left out.").ToList());
        if (there.Count > 0) work(h, there);
    };

    /// <summary>For test mode: Windows' progress and error windows take the focus, off-screen or not. (Its questions still come: a yes nobody gave could replace a file.)</summary>
    internal const ushort NoWindows = Native.FOF_SILENT | Native.FOF_NOERRORUI;

    /// <summary>
    /// Runs a shell file operation on its own thread while this window keeps pumping messages, so a long delete,
    /// copy or move doesn't freeze it; callers still get the result back in order, on their own thread.
    /// </summary>
    internal static int Run(ref Native.SHFILEOPSTRUCT op)
    {
        if (App.TestMode) op.fFlags |= NoWindows;
        if (System.Windows.Threading.Dispatcher.FromThread(Thread.CurrentThread) == null) return Native.SHFileOperationW(ref op);
        var copy = op; int r = 0;
        var frame = new System.Windows.Threading.DispatcherFrame();
        var t = new Thread(() => { try { r = Native.SHFileOperationW(ref copy); } finally { frame.Continue = false; } }) { IsBackground = true, Name = "Shell file operation" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        ActionHistory.Aside(() => System.Windows.Threading.Dispatcher.PushFrame(frame));
        op = copy;
        return r;
    }

    public static bool Delete(IntPtr hwnd, IReadOnlyList<string> paths, bool permanent = false)
    {
        if (paths.Count == 0) return false;
        return FileHub.Core.Settings.AppSettings.Current.Explorer.FastFileWork && !paths.Any(FastDelete.Guard())
            ? DeleteFast(hwnd, FastDelete.Outermost(paths), permanent) : DeleteByWindows(hwnd, paths, permanent);
    }

    /// <summary>Windows' own engine, with its own questions and warnings.</summary>
    private static bool DeleteByWindows(IntPtr hwnd, IReadOnlyList<string> paths, bool permanent)
    {
        var list = paths.ToList();
        string what = ActionHistory.Count(list), names = ActionHistory.Names(list), where = In(list);
        var start = DateTime.UtcNow;
        var op = new Native.SHFILEOPSTRUCT
        {
            hwnd = hwnd, wFunc = Native.FO_DELETE, pFrom = Join(paths),
            fFlags = (ushort)(permanent ? 0 : Native.FOF_ALLOWUNDO | Native.FOF_WANTNUKEWARNING),   // says so when the bin can't take it
        };
        int r = Run(ref op);
        bool ok = r == 0 && !op.fAnyOperationsAborted;
        var back = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (ok)
            ActionHistory.Add(permanent ? $"Permanently deleted {what} in {where}: {names}" : $"Deleted {what} in {where}: {names}",
                              permanent ? null : _ => RecycleBin.RestoreDeleted(list, start, back) > 0,
                              permanent ? null : Again(list, (h, there) => Delete(h, there), back));
        return ok;
    }

    private static HashSet<string> NamesIn(string folder)
    {
        try { return new HashSet<string>(Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName)!, StringComparer.OrdinalIgnoreCase); }
        catch { return new HashSet<string>(StringComparer.OrdinalIgnoreCase); }
    }

    public static bool Copy(IntPtr hwnd, IReadOnlyList<string> sources, string destinationFolder)
    {
        if (sources.Count == 0) return false;
        var list = sources.ToList();
        string what = ActionHistory.Count(list), names = ActionHistory.Names(list);
        var redo = Again(list, (h, there) => Copy(h, there, destinationFolder));
        if (FastFileWork.Takes(sources, destinationFolder))
        {
            // a copy of something beside itself ("- Copy") is Windows' engine's; the rest of a mixed selection isn't
            var here = sources.Where(s => AlreadyThere(new[] { s.TrimEnd('\\') }, destinationFolder)).ToList();
            // (with every byte checked it does those too: Windows' engine checks nothing)
            if (here.Count == 0 || FileHub.Core.Settings.AppSettings.Current.Explorer.CheckCopies)
                return FastFileWork.Run(hwnd, false, FastFileWork.Into(sources, destinationFolder).Select(i => string.Equals(i.From, i.To, StringComparison.OrdinalIgnoreCase) ? (i.From, FastFileWork.Beside(i.To)) : i).ToList(),
                    $"Copying {what} to {ActionHistory.Where(destinationFolder)}", $"Copied {what} to {ActionHistory.Where(destinationFolder)}: {names}", redo);
            if (here.Count < sources.Count) return Copy(hwnd, sources.Except(here).ToList(), destinationFolder) & Copy(hwnd, here, destinationFolder);
        }
        var before = NamesIn(destinationFolder);   // what's new afterwards is what the copy made, whatever names it got
        var op = new Native.SHFILEOPSTRUCT
        {
            hwnd = hwnd, wFunc = Native.FO_COPY, pFrom = Join(sources), pTo = destinationFolder + "\0\0",
            fFlags = (ushort)(Native.FOF_ALLOWUNDO | Native.FOF_NOCONFIRMMKDIR),
        };
        // copying into the same folder: let the shell auto-rename ("file - Copy")
        if (sources.All(s => string.Equals(Path.GetDirectoryName(s), destinationFolder, StringComparison.OrdinalIgnoreCase)))
            op.fFlags |= Native.FOF_RENAMEONCOLLISION;
        int r = Run(ref op);
        bool ok = r == 0 && !op.fAnyOperationsAborted;
        if (ok)
        {
            var made = NamesIn(destinationFolder).Where(n => !before.Contains(n)).Select(n => Path.Combine(destinationFolder, n)).ToList();
            ActionHistory.Add($"Copied {what} to {ActionHistory.Where(destinationFolder)}: {names}",
                              made.Count == 0 ? null : h => { var left = made.Where(Exists).ToList(); return left.Count > 0 && Delete(h, left); }, redo);
        }
        return ok;
    }

    public static bool Move(IntPtr hwnd, IReadOnlyList<string> sources, string destinationFolder)
    {
        if (sources.Count == 0) return false;
        // moving a file into the folder it's already in is a no-op (like Explorer), not a shell error
        sources = sources.Where(s => !string.Equals(Path.GetDirectoryName(s.TrimEnd('\\')), destinationFolder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)).ToList();
        if (sources.Count == 0) return true;
        string what = ActionHistory.Count(sources), names = ActionHistory.Names(sources), from = In(sources);
        var redo = Again(sources, (h, there) => Move(h, there, destinationFolder));
        if (FastFileWork.Takes(sources, destinationFolder))
            return FastFileWork.Run(hwnd, true, FastFileWork.Into(sources, destinationFolder), $"Moving {what} to {ActionHistory.Where(destinationFolder)}", $"Moved {what} from {from} to {ActionHistory.Where(destinationFolder)}: {names}", redo);
        var moved = sources.Select(s => (From: s.TrimEnd('\\'), To: Path.Combine(destinationFolder, Path.GetFileName(s.TrimEnd('\\'))))).ToList();
        var op = new Native.SHFILEOPSTRUCT
        {
            hwnd = hwnd, wFunc = Native.FO_MOVE, pFrom = Join(sources), pTo = destinationFolder + "\0\0",
            fFlags = (ushort)(Native.FOF_ALLOWUNDO | Native.FOF_NOCONFIRMMKDIR),
        };
        int r = Run(ref op);
        bool ok = r == 0 && !op.fAnyOperationsAborted;
        if (ok) { ActionHistory.Add($"Moved {what} from {from} to {ActionHistory.Where(destinationFolder)}: {names}", PutBack(moved), redo); Tags.Moved(moved); }
        return ok;
    }

    /// <summary>Undo for a move or rename: each item that's still where it went goes back.</summary>
    private static Func<IntPtr, bool> PutBack(List<(string From, string To)> done) => h =>
    {
        var back = done.Where(d => Exists(d.To) && !Exists(d.From)).Select(d => (d.To, d.From)).ToList();
        return back.Count > 0 && RenameMany(h, back, remember: false);
    };

    public static bool Rename(IntPtr hwnd, string path, string newName)
    {
        string? dir = Path.GetDirectoryName(path);
        if (dir == null || newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        string dest = Path.Combine(dir, newName);
        if (string.Equals(dest, path, StringComparison.Ordinal)) return true;
        var op = new Native.SHFILEOPSTRUCT
        {
            hwnd = hwnd, wFunc = Native.FO_RENAME, pFrom = path + "\0\0", pTo = dest + "\0\0", fFlags = Native.FOF_ALLOWUNDO,
        };
        int r = Run(ref op);
        bool ok = r == 0 && !op.fAnyOperationsAborted;
        if (ok) ActionHistory.Add($"Renamed \"{ActionHistory.Names(new[] { path }, 60)}\" to \"{ActionHistory.Names(new[] { dest }, 60)}\" in {ActionHistory.Where(dir)}", PutBack(new() { (path, dest) }),
                                  Again(new[] { path }, (h, _) => Rename(h, path, newName)));
        if (ok) Tags.Moved(new[] { (path, dest) });
        return ok;
    }

    /// <summary>Many renames (or moves to named targets) as one shell operation: one progress window, one history entry.</summary>
    public static bool RenameMany(IntPtr hwnd, IReadOnlyList<(string From, string To)> renames, bool remember = true)
    {
        if (renames.Count == 0) return true;
        var list = renames.ToList();
        var redo = Again(list.Select(r => r.From).ToList(), (h, there) => { var still = there.ToHashSet(); RenameMany(h, list.Where(r => still.Contains(r.From)).ToList()); });
        if (FastFileWork.TakesRenames(renames))
            return FastFileWork.Run(hwnd, true, renames, $"Renaming {renames.Count} items",
                remember ? $"Renamed {renames.Count} items in {In(renames.Select(x => x.From).ToList())}: {ActionHistory.Names(renames.Select(x => x.To))}" : null, redo);
        var op = new Native.SHFILEOPSTRUCT
        {
            hwnd = hwnd, wFunc = Native.FO_MOVE, pFrom = Join(renames.Select(r => r.From)), pTo = Join(renames.Select(r => r.To)),
            fFlags = (ushort)(Native.FOF_ALLOWUNDO | Native.FOF_MULTIDESTFILES),
        };
        int r = Run(ref op);
        bool ok = r == 0 && !op.fAnyOperationsAborted;
        if (ok) Tags.Moved(renames);
        if (ok && remember)
            ActionHistory.Add($"Renamed {renames.Count} items in {In(renames.Select(x => x.From).ToList())}: {ActionHistory.Names(renames.Select(x => x.To))}", PutBack(list), redo);
        return ok;
    }

    public static string? NewFolder(string parent, string baseName = "New folder")
    {
        string name = baseName; int n = 2;
        string path = Path.Combine(parent, name);
        while (Directory.Exists(path) || File.Exists(path)) { name = $"{baseName} ({n++})"; path = Path.Combine(parent, name); }
        try { Directory.CreateDirectory(path); }
        catch (Exception ex) { Log.Warn("NewFolder failed: " + ex.Message); return null; }
        ActionHistory.Add($"Created folder \"{name}\" in {ActionHistory.Where(parent)}", h => Directory.Exists(path) && Delete(h, new[] { path }),
                          Again(new[] { parent }, (_, _) => NewFolder(parent, baseName)));
        return path;
    }

    public static string? NewFile(string parent, string baseName = "New Text Document.txt")
    {
        string stem = Path.GetFileNameWithoutExtension(baseName), ext = Path.GetExtension(baseName);
        string path = Path.Combine(parent, baseName); int n = 2;
        while (File.Exists(path) || Directory.Exists(path)) path = Path.Combine(parent, $"{stem} ({n++}){ext}");
        try { File.WriteAllBytes(path, Array.Empty<byte>()); }
        catch (Exception ex) { Log.Warn("NewFile failed: " + ex.Message); return null; }
        ActionHistory.Add($"Created file \"{Path.GetFileName(path)}\" in {ActionHistory.Where(parent)}", h => File.Exists(path) && Delete(h, new[] { path }),
                          Again(new[] { parent }, (_, _) => NewFile(parent, baseName)));
        return path;
    }

    // ------------------------------------------------------------------ clipboard

    public static void CopyToClipboard(IReadOnlyList<string> paths, bool cut)
    {
        var data = new DataObject();
        var coll = new StringCollection();
        foreach (var p in paths) coll.Add(p);
        data.SetFileDropList(coll);
        var effect = new MemoryStream(BitConverter.GetBytes(cut ? (int)DragDropEffects.Move : (int)(DragDropEffects.Copy | DragDropEffects.Link)));
        data.SetData("Preferred DropEffect", effect);
        try { Clipboard.SetDataObject(data, true); } catch (Exception ex) { Log.Warn("Clipboard set failed: " + ex.Message); }
    }

    public static void CopyText(string text)
    {
        try { Clipboard.SetDataObject(text, true); } catch (Exception ex) { Log.Warn("Clipboard text failed: " + ex.Message); }
    }

    public static bool ClipboardHasFiles()
    {
        try { return Clipboard.ContainsFileDropList(); } catch { return false; }
    }

    /// <summary>Pastes files from the clipboard into the folder (moves when the source was "cut").</summary>
    public static bool Paste(IntPtr hwnd, string destinationFolder)
    {
        try
        {
            if (!Clipboard.ContainsFileDropList()) return false;
            var list = Clipboard.GetFileDropList().Cast<string>().ToList();
            bool move = false;
            var data = Clipboard.GetDataObject();
            if (data?.GetData("Preferred DropEffect") is MemoryStream ms)
            {
                var b = new byte[4]; ms.Position = 0; if (ms.Read(b, 0, 4) == 4) move = (BitConverter.ToInt32(b, 0) & (int)DragDropEffects.Move) != 0;
            }
            bool ok = move ? Move(hwnd, list, destinationFolder) : Copy(hwnd, list, destinationFolder);
            if (move && ok) Clipboard.Clear();
            return ok;
        }
        catch (Exception ex) { Log.Warn("Paste failed: " + ex.Message); return false; }
    }

    public static bool SameVolume(string a, string b)
        => string.Equals(Path.GetPathRoot(a), Path.GetPathRoot(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether dropping these files on target moves them, like Windows: Ctrl copies, Shift moves, otherwise the same
    /// drive moves and another drive copies (unless Explorer's "Copy files when moved to another drive" is off). A drag that only offers a copy (out of a zip, some programs) never moves.</summary>
    public static bool DropMoves(IReadOnlyList<string> files, string target, DragEventArgs e) => e.AllowedEffects.HasFlag(DragDropEffects.Move) && DropMoves(files, target, e.KeyStates);

    private static bool DropMoves(IReadOnlyList<string> files, string target, DragDropKeyStates keys)
    {
        if (keys.HasFlag(DragDropKeyStates.ControlKey)) return false;
        if (keys.HasFlag(DragDropKeyStates.ShiftKey)) return true;
        return files.Count == 0 || SameVolume(files[0], target) || !FileHub.Core.Settings.AppSettings.Current.Explorer.CopyAcrossDrives;
    }

    public static DragDropEffects DropEffect(IReadOnlyList<string> files, string target, DragEventArgs e)
        => DropMoves(files, target, e) ? DragDropEffects.Move : DragDropEffects.Copy;

    /// <summary>True when every dragged item is in the target folder already: a drop there has nothing to do (but copy, with Ctrl).</summary>
    public static bool AlreadyThere(IReadOnlyList<string> files, string target)
        => files.All(f => string.Equals(Path.GetDirectoryName(f)?.TrimEnd('\\'), target.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));

    /// <summary>True when the drop target is one of the dragged folders or inside one (Windows would refuse: "destination is a subfolder of the source").</summary>
    public static bool TargetInsideSource(IEnumerable<string> sources, string target)
    {
        string t = target.TrimEnd('\\') + "\\";
        return sources.Any(s => t.StartsWith(s.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
    }
}
