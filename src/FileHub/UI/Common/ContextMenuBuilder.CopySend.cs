using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using FileHub.Core.Settings;
using FileHub.Core.Shell;

namespace FileHub.UI.Common;

/// <summary>The menu's Copy/Send, Colour tag and tools entries (favourite folders and programs, duplicates, checksums).</summary>
public static partial class ContextMenuBuilder
{
    /// <summary>"Copy/Send": Copy puts the items in a favourite or chosen folder; Send moves them to one (same favourites), or
    /// starts a favourite program with them, as dropping them on the program does (the program decides what to do with them).
    /// <paramref name="toAdd"/> are the folders "Add to favourites" would add (<see cref="FavouriteTargets"/>); with nothing
    /// selected only the Add entries are there.</summary>
    private static MenuItem CopySendMenu(FrameworkElement owner, List<string> paths, List<string> toAdd)
    {
        var s = AppSettings.Current.ContextMenu;
        var root = new MenuItem { Header = "Copy/Send" };
        IntPtr Hwnd() => Window.GetWindow(owner) is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero;
        void Save() => AppSettings.Current.Save();

        void Put(string dest, bool move) => Platform.DriveState.WhenAwake(paths.Append(dest).ToList(), owner.Dispatcher, () =>
        {
            // an unplugged drive or a deleted folder: say so rather than let the copy make the folder again
            if (!Directory.Exists(dest)) { MessageBox.Show($"{dest} isn't there (a drive unplugged, or the folder moved).", "FileHub"); return; }
            if (move) FileOperations.Move(Hwnd(), paths, dest); else FileOperations.Copy(Hwnd(), paths, dest);
            _ = Explorer.ExplorerTab.FilesTouched(Explorer.ExplorerTab.WithCopiesIn(dest, paths));
        });
        void CopyTo(string dest) => Put(dest, false);
        void MoveTo(string dest) => Put(dest, true);
        // full paths (two folders called "1" look alike by name), long ones shortened in the middle
        var shown = Favourites.Labels(s.FavoriteFolders.Concat(toAdd));
        string FolderName(string f) => Favourites.Header(shown.TryGetValue(f, out var l) ? l : f);

        // Choose folder… and Add this folder to favourites, for Copy and Send alike
        void FolderPicks(MenuItem m, Action<string> use, string title)
        {
            if (paths.Count > 0)
            {
                var pick = new MenuItem { Header = "Choose folder…" }.Id("fav.choose");
                pick.Click += (_, _) => { var d = new Microsoft.Win32.OpenFolderDialog { Title = title }; if (d.ShowDialog(Window.GetWindow(owner)) == true) use(d.FolderName); };
                m.Items.Add(pick);
            }
            var fresh = toAdd.Where(f => !s.FavoriteFolders.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList();
            var add = new MenuItem
            {
                Header = Favourites.AddText(toAdd, fresh, FolderName), IsEnabled = fresh.Count > 0,
                ToolTip = toAdd.Count > 0 ? string.Join("\n", toAdd) : null,
            }.Id("fav.add");
            add.Click += (_, _) => { s.FavoriteFolders.AddRange(fresh); Save(); };
            m.Items.Add(add);
        }

        void SendTo(string exe)
        {
            if (!File.Exists(exe)) { MessageBox.Show($"{exe} isn't there any more. Remove it from the favourites and add it again.", "FileHub"); return; }
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo(exe)
                {
                    UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(paths[0]) ?? "",
                    Arguments = string.Join(" ", paths.Select(p => "\"" + p + "\"")),
                };
                System.Diagnostics.Process.Start(psi);
            }
            catch (Exception ex) { Platform.Log.Warn($"Send to {exe} failed: {ex.Message}"); MessageBox.Show($"Couldn't start {Path.GetFileName(exe)}: {ex.Message}", "FileHub"); }
        }

        // the favourites, then the Add entries, then Remove
        MenuItem Section(string header, string kind, List<string> favs, Func<string, string> label, Action<string> use, Action<MenuItem> adds)   // label: a menu header ("_" already doubled)
        {
            var m = new MenuItem { Header = header }.Id(header.ToLowerInvariant() + "to");   // "copyto", "sendto": not the Copy command
            if (paths.Count > 0)
                foreach (var f in favs)
                { var mi = new MenuItem { Header = label(f), ToolTip = f }; var t = f; mi.Click += (_, _) => use(t); m.Items.Add(mi.Id("#fav").Key($"#{kind}:{t}")); }
            if (m.Items.Count > 0) m.Items.Add(new Separator());
            adds(m);
            if (favs.Count > 0)
            {
                var rm = new MenuItem { Header = "Remove from favourites" }.Id("fav.remove");
                foreach (var f in favs)
                { var mi = new MenuItem { Header = label(f), ToolTip = f }; var t = f; mi.Click += (_, _) => { favs.Remove(t); Save(); }; rm.Items.Add(mi.Id("#fav").Key("#unfav:" + t)); }
                m.Items.Add(rm);
            }
            return m;
        }

        root.Items.Add(Section("Copy", "copy", s.FavoriteFolders, FolderName, CopyTo, m => FolderPicks(m, CopyTo, "Copy to…")));

        root.Items.Add(Section("Send", "send", s.FavoritePrograms, p => Favourites.Header(ProgramName(p)), SendTo, m =>
        {
            // Send moves to a folder: the favourite folders (moved out of where they are), then Choose folder…
            if (paths.Count > 0)
                foreach (var f in s.FavoriteFolders)
                { var mi = new MenuItem { Header = FolderName(f), ToolTip = "Move to " + f }; var t = f; mi.Click += (_, _) => MoveTo(t); m.Items.Add(mi.Id("#fav").Key("#move:" + t)); }
            FolderPicks(m, MoveTo, "Move to…");
            m.Items.Add(new Separator());
            // right-clicking a program itself offers it straight away
            if (paths.Count == 1 && paths[0].EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !s.FavoritePrograms.Contains(paths[0], StringComparer.OrdinalIgnoreCase))
            {
                var exe = paths[0];
                var self = new MenuItem { Header = $"Add {Favourites.Header(ProgramName(exe))} to favourites" }.Id("fav.addself");
                self.Click += (_, _) => { s.FavoritePrograms.Add(exe); Save(); };
                m.Items.Add(self);
            }
            var add = new MenuItem { Header = "Add program…" }.Id("fav.addprogram");
            add.Click += (_, _) =>
            {
                // a picked shortcut gives its target (DereferenceLinks), so Start menu shortcuts work too
                var d = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Add a program to Send", Filter = "Programs (*.exe;*.lnk)|*.exe;*.lnk", DereferenceLinks = true,
                    InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
                };
                if (d.ShowDialog(Window.GetWindow(owner)) != true) return;
                if (!d.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) { MessageBox.Show("That shortcut doesn't lead to a program (.exe).", "FileHub"); return; }
                if (!s.FavoritePrograms.Contains(d.FileName, StringComparer.OrdinalIgnoreCase)) { s.FavoritePrograms.Add(d.FileName); Save(); }
            };
            m.Items.Add(add);
        }));
        return root;
    }

    /// <summary>The right-clicked folders (or the folder the menu was opened in, for a file or empty space), real ones only:
    /// nothing inside a zip or on a phone.</summary>
    private static List<string> FavouriteTargets(IReadOnlyList<FileItem> items, string? folder)
    {
        if (folder != null && !Platform.DriveState.IsAsleep(folder) && ZipFolder.IsInside(folder)) folder = null;
        return Favourites.Targets(items.Select(i => (i.FullPath, i.IsDirectory, !i.IsVirtual && !i.IsDevice && !i.InArchive)).ToList(), folder);
    }

    /// <summary>A program's own name ("Adobe Photoshop 2025"), else its file name.</summary>
    private static string ProgramName(string exe)
    {
        if (Platform.DriveState.IsAsleep(exe)) return Path.GetFileNameWithoutExtension(exe);   // opening a menu never wakes a drive
        try { if (System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).FileDescription is { Length: > 0 } d) return d.Trim(); } catch { }
        return Path.GetFileNameWithoutExtension(exe);
    }

    /// <summary>"Colour tag": a dot per colour, ticked when every selected item has it, and No tag.</summary>
    private static MenuItem TagMenu(IReadOnlyList<FileItem> items, List<string> paths)
    {
        var m = new MenuItem { Header = "Colour tag" };
        var current = paths.Select(Tags.Of).Distinct().ToList();
        void Set(string? tag) { Tags.Set(paths, tag); foreach (var i in items) i.RefreshTag(); }
        foreach (var (name, color) in Tags.Colors)
        {
            var dot = new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(color)! };
            var mi = new MenuItem { Header = name, Icon = dot, IsChecked = current.Count == 1 && current[0] == name }.Id("#tag");
            var n = name; mi.Click += (_, _) => Set(n); m.Items.Add(mi);
        }
        m.Items.Add(new Separator());
        var none = new MenuItem { Header = "No tag", IsEnabled = current.Any(c => c != null) }; none.Click += (_, _) => Set(null); m.Items.Add(none);
        var find = new MenuItem { Header = "Show everything with a tag" }; find.Click += (_, _) => App.ShowHub("tag:any "); m.Items.Add(find);
        return m;
    }

    /// <summary>Find duplicates / Space map for a folder, Checksums for files.</summary>
    private static void AddTools(ContextMenu menu, FrameworkElement owner, string? folder, List<string>? files)
    {
        void Add(string header, Func<Window> make)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => { var w = make(); if (!w.ShowInTaskbar) w.Owner = Window.GetWindow(owner); App.Present(w); };
            menu.Items.Add(mi);
        }
        if (folder != null)
        {
            Add("Find duplicates…", () => new UI.Tools.DuplicatesWindow(folder));
            Add("Space map", () => new UI.Tools.SpaceMapWindow(folder));
        }
        if (files is { Count: > 1 and <= 100 } && Core.Shell.Library.Pdfium.Installed && files.All(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)))
            Add("Merge PDFs…", () => UI.Tools.PdfPagesWindow.ForMerge(files));
        if (files is { Count: > 0 and <= 20 }) Add(files.Count == 2 ? "Checksums and compare…" : "Checksums…", () => new UI.Tools.ChecksumWindow(files));
    }
}
