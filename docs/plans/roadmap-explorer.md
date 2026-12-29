# Explorer roadmap: ideas from other file managers (E1-E34)

Research 2026-12-29 against 0.3.267. Nothing built or tried. Researched as if all were approved; the owner picks.
More, E35-E48: [roadmap-explorer-2.md](roadmap-explorer-2.md).
E1-E12 are the ones the owner named; E13 onwards came from a sweep of other file managers. Sizes: S, M, L, XL.
"Value" is a judgement, not something the owner said. Keys are proposals, free among the defaults in
`Core\Settings\Shortcuts.cs` and `SortFields.DefaultHotkeys` (the owner's own rebinds were not checked); each new
action is one row in `ActionTable` plus a `Shortcuts.Def`.

For every item: browsing never wakes a sleeping drive (`DriveState.IsAsleep`), UI answers in under 100 ms, fits
1024x600 DIP (`Sizing`, `ScreenFit`), nothing calls WPD on the UI thread. "Test" means a new `--selftest` line for the
plain logic plus a `--test` launch with `--press` / `--set-text` / `--snap`.

## E1. Folder suggestions under the address bar (M, value high)

**Have:** `ExplorerTab.cs` records `Explorer.RecentFolders`, capped at 12 (`OpenSaveText.Remember`), no counts; only
`OpenSaveStrip` offers them. `OpenSaveStrip.Search` already finds folders by name from the index
(`TypeFilter = "folder"`, `SearchEngine.RankForQuickSearch`, then `PlaceTier`).

**Approach:** a popup under `AddressBox`. Empty box: recents. Typing a name: recents that match, then index folders (move
the strip's search somewhere both use). Typing a path: that folder's subfolders from the index. No new library.

**Traps:** Enter must still run exactly what was typed (`NavigateText`, so `cmd` and `code .` keep working); a row is
used only after arrows or a click. `AddressBox_LostFocus` closes the box, so a click in the popup must not count as
leaving. A longer history needs `DriveMove.cs` to rewrite its paths too.

**Stages:** A recents (S); B folder search and path completion (M); C visit counts, "often and lately" first (S).
**Test:** ranking, and "what does Enter run" with the popup open.
**Ask:** recents first even when a name matches better? A "Clear history" button or an off switch?

## E2. Command palette (M, value medium-high)

**Have:** every action is in `ActionTable` and runs through its surface's `RunKey`; `ShortcutList` has the rows and
labels of Hub > Shortcuts; `MenuCatalog` lists menu entries and custom items; the Hub already searches its settings.

**Approach:** a box over the window: type, pick, Enter; each row shows its key. It asks the current place which actions
apply (the hotkey rules "not here" and "greyed"), so it can never do what a key couldn't. Short aliases per action
("nf" = New folder), saved in settings. Key `Ctrl+Shift+P`.

**Traps:** actions that need a selection must see the one from before the box took focus. Two-step key sequences (File
Pilot has them) are against the owner's settled rule in `hotkeys.md`; aliases give the same speed.
**Stages:** A window and viewer actions; B menu entries and custom items; C folders, drives, settings pages.
**Test:** the list per place; no row that the resolver would refuse. **Not verified:** how much `RunKey` needs to change to be called without a key.
**Ask:** should it also jump to folders (overlaps E1)?

## E3. Shelf: collect files from several folders, then act (M, value medium)

**Have:** tag places (`::tag:Red`, `Core\Shell\Tags.cs`) already list items from many folders and follow renames and
moves. A colour tag fakes a shelf today, but it is permanent and you have only seven.

**Approach:** `shelf.json` in the data folder, shown as a `::shelf` place; "Copy all here", "Move all here", zip,
delete, drag out, "Clear". Later: a slim drop strip along the window's bottom. Add with `Ctrl+Shift+V`.

**Traps:** in the shelf, Delete must mean "take off the shelf", never delete the file (the same guard as `markdelete`
for PDF marks); deleting the real files is a separate, confirmed menu entry. Moves go through `FastFileWork` with the
usual clash list and undo. Missing items are greyed from the index, not by touching the disk. Two files of one name
copied together need the clash answer. **Not verified:** whether `ShellDrag` can carry items from different folders.
**Stages:** A place and add/remove; B act on all; C drop strip. **Test:** add, rename, move, remove; Delete leaves files.
**Ask:** does the shelf survive a restart? One shelf or several named ones?

## E4. Copy queue: one job at a time per disk (M, value high)

**Have:** each job runs on its own thread (`FileJob.Run`) and two jobs on one hard disk run at once; `FilesAtOnce`
only limits inside a job. `FileJob` has pause and cancel; `FileJobWindow` lists all jobs.

**Approach:** a gate at the start of the job's own thread: wait while an earlier unfinished job uses the same slow disk.
"Same disk" by physical disk number (`IOCTL_STORAGE_GET_DEVICE_NUMBER`), not letter; "slow" by `Native.DriveKind`
(spinning, USB stick, card, network). SSD work and instant renames never wait. The window shows "Waiting", with
"Start now". Pausing a job lets the next one start.

**Traps (read `copying.md`, `deleting.md`):**
- `Run` waits in a nested message loop and removes the job from `Running` on the caller's thread. A later job's loop sits
  inside the earlier caller's, so the gate must watch `Finished`, never "is it still in `Running`": that deadlocks.
- Same nesting: the first caller's follow-up (selection, report, undo entry) runs only after the later job ends. It can
  happen today; a queue makes it normal, and Ctrl+Z order then reads backwards. Fixing that means `Run` no longer
  blocking its caller, a bigger change (L).
- A waiting job must not hold back indexing (`ComesFirst`, `StepAside`); cancel and Exit must free it.

**Stages:** A gate and "Waiting"/"Start now" (M); B reorder; C callers no longer nested (L).
**Test:** two `FileJob.Run` with made-up drive kinds; cancel while waiting; Exit while waiting. Risky class: the copy,
move and delete safety tests again.
**Ask:** queue by default, or a "Queue this" button? Should deletes to the bin ever wait? (Proposed: no.)

## E5. Named layouts (M, value medium)

**Have:** only `LastTabs` (paths), the active tab and the window place. `TileLayout` holds the tile tree privately; dual
pane and tiles are window state. Sort and view are already saved per folder (`MetaDb.Views`).

**Approach:** a saved layout = name, tabs (path, and the file a media tile shows), dual, tile tree, window place.
"Save layout…" and "Open layout" in a menu and in E2. No default key.

**Traps:** restore through `ScreenFit` so a layout saved on a big screen fits a small one. Never wake a drive to open a
layout; keep a missing folder in the layout (today's restore drops it). Videos restore paused and muted. Paths need
`DriveMove`.
**Stages:** A tab sets (S); B dual and tiles (M); C media tiles. **Test:** save and load round trip of the tree.
**Ask:** open in a new window or replace this one? One layout to open at start?

## E6. Selection tools (S, value high)

**Have:** Select all, type-to-jump, "Select what's different" in compare. No invert, no select by pattern. Ctrl+A over a
search includes subfolders.

**Approach:** Invert (`Ctrl+Shift+I`); Select by pattern (`Ctrl+Shift+J`: `*.jpg`, with add/remove); in a Select menu:
same extension, same name (RAW+JPEG pairs), files only, folders only, names from the clipboard, save and restore the
selection. Optional check boxes (XYplorer, touch screens).

**Traps:** adding thousands of items to a WPF list one by one is slow; set the selection in one go and time it on 10,000
items. Hidden or collapsed-group items: say in the status line how many are selected.
**Stages:** A invert and pattern; B the menu; C check boxes (M). **Test:** pattern matching; `--press` then count.
**Ask:** which of the extras are worth a menu line? Check boxes at all?

## E7. Git marks and branch name (M, value medium-high)

**Have:** nothing (`.git` folders are only skipped by indexing). Compare already draws per-item marks in a list.

**Approach:**
- A (S, no dependency, runs nothing): branch name in the status line, read from `.git\HEAD` (follow a `.git` file that
  points elsewhere).
- B: marks from the installed Git: `git --no-optional-locks -c core.fsmonitor=false status --porcelain=v2 --branch -z
  --ignored` ([format](https://git-scm.com/docs/git-status)), in the background, cached, cancelled on navigation.
- Instead of B: [LibGit2Sharp](https://www.nuget.org/packages/LibGit2Sharp) 0.32.0 (MIT) with
  [native binaries](https://www.nuget.org/packages/LibGit2Sharp.NativeBinaries) (9.87 MB package, all platforms; the
  win-x64 size and libgit2's licence terms: **Not verified**). Works without Git, but a dependency. Not preferred.

**Safety:** `git status` in a folder someone else made can run a program named in its `.git\config`
(`core.fsmonitor`, [overview](https://www.sonarsource.com/blog/securing-developer-tools-git-integrations)). So a
download must never run code just by being browsed: run Git only in folders the owner has trusted (ask once per
repository). That content filters are a second route is from memory (**Not verified**).
**Other traps:** never on a sleeping drive; watch `.git\index` and `HEAD`, which the folder watcher doesn't see; large
repositories must not delay the listing.
**Test:** parse a saved porcelain output; an untrusted repo starts no process. **Ask:** which folders are yours to trust?

## E8. Column (Miller) view (L-XL, value low-medium)

**Have:** one `FileList` per pane; `ExplorerTab` has the listing code. Nothing column-like.

**Approach:** a tab mode (not a per-folder `ViewMode`, since it shows several folders at once): a row of light lists,
the last one a preview using the media pane.

**Traps:** most of `ExplorerPane` (selection, menus, drag and drop, rename, keys, key tips, status) assumes one list, so
the work is wide, not deep. Narrow screens scroll sideways.
**Stages:** A browse and open (M); B select, menus, drag (L); C keys and key tips. **Test:** left/right/up/down by `--press`.
**Ask:** would you use it daily? If it's only for looking, stage A may be enough.

## E9. Remote servers: FTP, FTPS, SFTP, WebDAV (XL; SFTP browse and copy alone L; value low unless you have a server)

FTP/SFTP was skipped once before (`extras.md`).

**Libraries:** FTP/FTPS: [FluentFTP](https://www.nuget.org/packages/FluentFTP) 55.1.0, MIT, no dependencies, 1.75 MB
package. SFTP: [SSH.NET](https://www.nuget.org/packages/SSH.NET) 2026.0.1, MIT, needs
[BouncyCastle](https://www.nuget.org/packages/BouncyCastle.Cryptography) 2.7.0 (MIT, 8.33 MB package). Growth of the
single-file exe: several MB for SFTP, under 1 MB for FTP (**Not verified**, measure with one publish).
**WebDAV:** Windows' WebClient service is [deprecated and not started by default](https://learn.microsoft.com/en-us/windows/whats-new/deprecated-features).
A drive Windows maps should behave like any network drive (**Not verified**); own support later is `HttpClient` only.

**Approach:** a third virtual file system after phones and zips (`::remote:`). `IsWpd` is already checked in 24 places,
so first put listing and transfer behind one small interface instead of adding a third branch everywhere. Transfers run
as `FileJob`s. Connections are set up in the Hub.

**Traps:** passwords in Windows Credential Manager ([`CredWrite`, generic](https://learn.microsoft.com/en-us/windows/win32/api/wincred/ns-wincred-credentialw),
up to 2560 bytes), never in settings.json or logs; other programs of the same user can likely read them (**Not
verified**). Remember host keys and certificates and warn on change; never accept silently. Download to a temporary name
then rename; a move deletes the source only after checking; delete on a server is permanent, so say so. No indexing, no
thumbnails; all of it off the UI thread.
**Stages:** A SFTP browse and download; B upload, rename, delete; C FTP/FTPS; D resume. **Test:** a local test server on
a test machine, never a real one.
**Ask:** which protocol do you actually need, for which server? Would a mapped drive from an existing tool do (no code)?

## E10. Own commands, scripts and buttons (S-M, value high)

**Have:** Hub > Context menu custom items (program, arguments with `%1 %* %D %N`, extensions, files/folders/background,
run as admin), each can get a menu letter; favourite programs under Send; programs from the address bar.

**Missing:** a toolbar button, a global key outside the menu, run from E2, script files, other-pane folder as a
placeholder, start hidden, once per file, a long selection passed as a list file.

**Approach:** extend `CustomMenuItem` and `ShellUtil`'s custom run; give each item an action id so keys, palette and
toolbar all use it. A built-in scripting language (Directory Opus, XYplorer, Yazi plugins) is not proposed: `.ps1` and
AutoHotkey cover it.

**Traps:** a file name with `&` or `"` passed through `cmd` or a `.bat` can run things: prefer starting the program
directly with separate arguments. Items never run by themselves.
**Stages:** A placeholders, keys, palette; B toolbar buttons (with E11). **Test:** argument building with hostile names.
**Ask:** what would your first three commands be?

## E11. Appearance (M in pieces, value low-medium)

**Have:** System/Light/Dark (`ThemeManager` swaps `Colors.*.xaml`); Start menu themes as JSON; column choice.

| Piece | Approach | Trap | Size |
|---|---|---|---|
| Accent and own themes | a JSON file of colours laid over Light or Dark | unreadable colours; a "reset" must always be reachable | S / M |
| Text size and density | scale styles | every size needs `Sizing` math and self-tests over `TestScreens` | M |
| Toolbar choice | command bar built from action ids instead of fixed XAML | key tips and narrow widths | M |
| Folder colour or icon | a map by path like `Tags`, drawn by `ShellImaging` | don't write `desktop.ini` into the owner's folders | M |
| Background pictures | image behind the list | scrolling speed (**Not verified**) | M |

**Test:** theme file parsing (bad files ignored); `--snap` in both themes. **Ask:** which piece bothers you today, if any?

## E12. One-click folder sync (M copy-only, L with mirror; value medium-high)

**Have:** `ExplorerWindow.Compare.cs` / `FolderCompare` mark the two folders shown (with index reading for sleeping
drives and optional content check). The marks cover one level; sync needs a full plan through all subfolders.

**Approach:** "Sync…" in the compare bar: pick a direction and a mode, see the list of what will happen with counts and
sizes, then run it through `FastCopy` (replaced files to the Recycle Bin) and `RecycleBin.Send`. Modes: copy new and
newer (default, deletes nothing); update both ways; mirror (also removes extras, asked separately). Saved pairs later.
Small relative: "both panes follow" browsing (S).

**Traps:** an unplugged, unreadable or half-listed side must stop the whole run, never look like "empty"; re-check each
file at run time (an index-made plan can be stale); 2-second FAT time slack and one-hour clock shifts; links are not
followed; cloud-only files would download. Two-way deletion needs saved history: left out.
**Stages:** A plan and copy-only; B both ways; C mirror; D saved pairs. **Test:** temp folders for every mode, a missing
side, a mid-run change. Risky class.
**Ask:** which folders would you sync, and is mirroring needed at all?

# E13 onwards: from the sweep

Sources swept: [File Pilot](https://filepilot.tech/), [Yazi](https://yazi-rs.github.io/features), [Directory Opus](https://www.gpsoft.com.au/), [XYplorer](https://www.xyplorer.com/features.php), [Files](https://files.community/), [Total Commander](https://www.ghisler.com/featurel.htm), [OneCommander](https://onecommander.com/). "Missing" below means a search of the source found nothing; the app was not run.

## Already covered

| Idea seen elsewhere | What covers it in FileHub |
|---|---|
| Files and folders sorted together | "Always list folders before files" off (`Explorer.FoldersFirst`); sort by several columns |
| Pin, reorder, hide context menu entries; find one fast | "Context menu…" (`MenuLayout`), Hub > Context menu, menu letters |
| Preview pane, full-screen preview | Preview pane, quick preview on Space (`QuickPreview`) |
| Tabs, dual pane, panel layouts, reopen tabs | snap-layout tiles (`TileLayout`), `LastTabs`, Ctrl+Shift+T |
| Batch rename with preview and regex | `BatchRenameWindow` (more in E21) |
| Folder sizes, what takes the space | index folder sizes, `SpaceMapWindow` |
| Similar pictures | `DuplicatesWindow`, "Similar pictures" mode (`--similar`) |
| Duplicates, hashes, verified copy | `DuplicatesWindow`, `ChecksumWindow`, `FastCopy` and "Check every byte" |
| Archives as folders, password archives | `ZipFolder` (.7z, .rar… with 7-Zip in the library), `ZipMake`, `ZipPassword` |
| Tags | `Tags` (colour, `tag:` search) |
| Search names, contents, metadata; saved searches | index, `ContentIndexer`, query builder, saved searches |
| Undo/redo, action list | `ActionHistory` |
| Image convert and crop, PDF tools | `Converter`, `Cropper`, the PDF viewer |
| Own hotkeys, keyboard everywhere | `ActionTable`, Hub > Shortcuts, key tips |
| Open terminal or editor here | Open in Terminal, address bar programs, custom menu items |
| Phones, network shares, find as you type | `WpdService`, `NetworkPlaces`, type-to-jump |

Looked at, no item: Vim-style keys (clashes with type-to-jump), two-step chords (settled no, see E2), other languages
(skipped before), event sounds, USB edition.

## E13. Live filter box (S, value high)
Narrow only what is in this folder as you type. Today the search box asks the index and includes subfolders. Filter the
tab's items (`ExplorerTab`), Esc restores. `Alt+F`; typing in the list keeps jumping to names. Trap: items filtered out
must leave the selection, or Delete hits what you can't see. Test: filter then Delete on temp files.
Ask: should a filter stay when you change folder?

## E14. Flat view: all files under a folder (S, value medium-high)
A toggle that lists every file below, from the index (instant, sleeping drives stay asleep), with a folder column; sort,
group and filter (E13) work on it. Today an empty search shows the normal list; whether `*` already does this is **Not
verified**. Say when the result limit (`Search.MaxResults`) cut it off. `Ctrl+Shift+B`. Files only, so a folder and its
contents are never both moved. Ask: a depth limit?

## E15. Tab tools: duplicate, close others, pinned and locked tabs (S, value medium)
No tab menu found. Add one on the tab strip (`ExplorerWindow.TabDrag.cs` owns its mouse): Duplicate, Close others,
Close to the right, Pin (stays left, Ctrl+W skips it), Lock (navigating opens a new tab). Flags on `TabEntry`, saved
beside `LastTabs`. Named tab sets are E5. Ask: lock as well as pin?

## E16. Star ratings and labels (S in FileHub, M in the file; value medium)
`Tags` gives one colour per path; `PropertyReader` already reads Rating. A: ratings kept by FileHub like tags, `rating:`
search, no file touched. B: write [`System.Rating`](https://learn.microsoft.com/en-us/windows/win32/properties/props-system-rating)
(stars = 1, 25, 50, 75, 99) so other programs see it; this rewrites the file and not every type takes it (PNG: **Not
verified**). Keys `Shift+Alt+1..5`, `Shift+Alt+0` clears (some PCs use Shift+Alt to switch keyboard language).
Recommended: A. Ask: must other programs see the stars?

## E17. Edit metadata, dates and attributes (times S, tags M; value low-medium)
Dates and attributes: `File.SetLastWriteTime` and friends, batch, undoable. Title, artist, date taken:
[`SHGetPropertyStoreFromParsingName`](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-shgetpropertystorefromparsingname)
opened for writing (`GPS_READWRITE`), Windows' own handlers, no library. Safety: write a copy, read it back, original to
the Recycle Bin, then swap. Which types Windows can write: **Not verified**. Ask: which fields, which file types?

## E18. Photo culling (M, value medium; after E16)
In the viewer, a culling mode (its own key place, like crop mode): keep, reject, next; at the end "Recycle the rejects"
with a count. RAW and JPEG of one name move together (`RawPreview` already reads RAWs). Keys need choosing: X, Z and 1
are taken in the viewer. Ask: reject to the Recycle Bin, or move to a "Rejected" folder?

## E19. Find empty folders (S, value low-medium)
`empty:` matches empty files only (`EmptyNode`). Add folders with nothing in them (also "only empty folders inside") from
the index, then delete to the bin. Trap: re-check on disk before deleting; hidden files count; leave Windows and program
places out (`SearchEngine.PlaceTier`). Ask: its own menu entry, or just the search word?

## E20. Smart extract (S, value high)
Today "Extract to" (`zipextract`) always makes a folder named after the zip, so a zip with its own top folder ends up
double-nested. Smart: one top folder or file, extract here; several, into the named folder. `Unzip` never overwrites,
keep that; undo must still take back only what it made. Other formats (.7z, .rar) would need the same. The usual
`Ctrl+Shift+E` is taken. Test: both shapes, and a name already there. Ask: replace today's entry or add beside it?

## E21. Batch rename extras (S each, value medium)
Today: find/replace, regex, `{name}`, `{n}`, start value, case, extension. Add `{date}`, `{taken}`, `{artist}`… (from
the index's stored details), insert/remove by position, saved presets, "edit the names as a text list" (XYplorer).
Names are checked by the preview as now; on a sleeping drive opening the window must not wake it (fixed in 0.3.266, keep
it). Ask: which tokens?

## E22. Split and join files (S, value low)
Split into pieces of a chosen size and join again with a checksum, as a `FileJob`; originals stay. UUE/MIME encoding
(Total Commander) would be the same size of job and is very unlikely to be wanted. 7-Zip's split archives do most of it
already via E10. Ask: ever needed?

## E23. Listing and folder tools (S each, value low)
Copy or export the folder listing (text/CSV) or print it; copy a folder structure without files; flatten a folder (move
everything up: `FastFileWork`, clash list, undo). Flatten is the risky one. Ask: any of the three?

## E24. Compare two files side by side (M, value low)
`ChecksumWindow` says whether two files match; nothing shows the differences. Own line diff, or
[DiffPlex](https://github.com/mmanela/diffplex) (licence **Not verified**), or zero code: a custom item (E10) that opens
WinMerge or `code --diff`. Recommended: the last. A hex view in quick preview would be the other half (Total Commander's
Lister). Ask: text files only?

## E25. "What's using this file?" (S, value medium-high)
On "file in use", name the programs holding it, with Restart Manager (`RmStartSession`, `RmRegisterResources`,
`RmGetList`; in Windows, no library). Shown in `FileReportWindow` with "Try again"; never closes a program by itself.
Folders held open may not be reported (**Not verified**). Ask: a menu entry too, or only on errors?

## E26. Create links: shortcut, hard link, junction, symbolic link (S, value low)
`CreateHardLinkW` is already called in `CropFiles`; `Directory.CreateSymbolicLink` needs admin or Developer Mode;
junctions need a little native code. Copy and delete already treat links with care; re-test that with made links.
Ask: which kind?

## E27. Notes on files and folders (S-M, value low)
A text note per path, stored like tags (follows renames), shown in the details pane and searchable; OneCommander's to-do
list is the same store with tick boxes. Ask: ever wanted?

## E28. Hover preview (S-M, value low)
A larger thumbnail after resting on a file; off by default; from `thumbs.db` only so nothing wakes. Space already does
it on purpose. Ask: wanted at all?

## E29. Cloud status marks (S, value low)
Badge online-only and always-kept files; the indexer already reads those attributes without downloading. Ask: do you use
OneDrive or similar?

## E30. Secure delete (S, value very low; advised against)
Overwriting can't be promised on SSDs or USB sticks (general knowledge, **Not verified** here), and it has no undo. If
wanted: hard disks only, its own confirmation. Ask: is there a real need?

## E31. Extra orderings (M, value low)
Manual drag order per folder (kept with the saved view in `MetaDb.Views`), shuffle, "selected to the top". Ask: any?

## E32. Compact always-on-top window (S, value low)
A pin button: `Topmost`, small layout, for dragging files into another program. Ask: needed beside snapping?

## E33. Colour rules and age marks (S-M, value low-medium)
Colour rows by rule ("today", `ext:psd`, size), reusing the query syntax on listed items; compare's marks take priority.
Test: rule matching; time a 10,000-item list. Ask: which rules?

## E34. History of copied file lists (S, value low)
Windows' Win+V covers text, not files (**Not verified**). Keep the last few cut/copied file lists
(`AddClipboardFormatListener`, paths only) and paste an older one. A moved or deleted source is skipped and said.
Overlaps E3: build the shelf first. Ask: still wanted with a shelf?

## Dependencies between items
E16 before E18. E2 and E10 share action ids; E11's toolbar uses them. E13 helps E14. E3 before E34. E4 before E12 (a
sync is a long job). E5 covers tabsets, E15 pinned and locked tabs.
