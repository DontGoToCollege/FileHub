# Explorer roadmap, part 2: E35-E48 (researched 2026-12-29, nothing built)

Carries on from [roadmap-explorer.md](roadmap-explorer.md), looking at Windows Explorer itself, PowerToys, Finder,
TeraCopy, sorting tools and FFmpeg. "Have" was checked by searching the source; the app was not run. "Value" is a
judgement. Keys are proposals. The same ground rules hold: sleeping drives stay asleep while browsing, under 100 ms,
fits 1024x600 DIP, one row in `ActionTable` plus a `Shortcuts.Def` per new action, test by `--selftest` plus `--test`.

**Worth it most:** E35, E36, E37, E39, then E38 and E41. The rest are wants, not gaps.

## E35. Eject a drive, and let go of it (S-M, value high)

Unplug a USB disk safely: "Eject" on the drive in FileHub, or Windows' own "Safely remove", works first time.

**Have:** no eject code and no device messages (`IndexService.PollDrives` only watches drive letters). `ChangeMonitor`
keeps a `FileSystemWatcher` on every indexed drive, and open tabs watch their folder. So Windows will **probably refuse
to eject an indexed USB drive while FileHub runs** (**Not verified**: not tried, first thing to try). The drive's
right-click menu may show Windows' own "Eject" (**Not verified** for USB hard disks).

**Approach:** A: [`RegisterDeviceNotification`](https://learn.microsoft.com/en-us/windows/win32/devio/processing-a-request-to-remove-a-device)
with a handle per USB or removable drive; on `DBT_DEVICEQUERYREMOVE` drop watchers, viewers, thumbnail and index work
for that drive; reopen on `...FAILED`. B: an Eject entry and a button on This PC rows, with
[`CM_Request_Device_Eject`](https://learn.microsoft.com/en-us/windows/win32/api/cfgmgr32/nf-cfgmgr32-cm_request_device_ejectw)
(no library; a veto says what is holding it). C (S): "Map network drive…" (`WNetConnectionDialog`), which This PC and
Network lack; "Disconnect" may already be in the drive's Windows menu (**Not verified**).

**Traps:** a running copy on the drive must block eject, not be cut off. `FileHubHook`, mpv and the PDF helper can hold
files too. Whether ejecting a sleeping disk spins it up: **Not verified**. The index keeps the unplugged drive.
**Test:** which handles are released, as plain logic; the real eject needs a USB stick on a test machine.
**Ask:** does "Safely remove" fail for you today?

## E36. Keep the "from the internet" mark when extracting (S, value high: safety)

A downloaded zip's programs should still make Windows warn after extracting, as with Explorer.

**Have:** copy and move keep the mark (`SelfTest.FastCopy`), but nothing in `Unzip.cs`, `ZipFolder.cs` or
`ZipPasswordUnzip.cs` puts the archive's `Zone.Identifier` on what comes out: Extract to, drag out and open from inside.

**Approach:** read the archive's `:Zone.Identifier` once and write it to each `.fhpart` before it is renamed; for 7-Zip
add [`-snz`](https://isc.sans.edu/diary/28810) (7-Zip 22 and later). Microsoft's `IAttachmentExecute::Save` is the
[recommended alternative](https://textslashplain.com/2022/12/02/mark-of-the-web-additional-guidance).

**Traps:** write it before any read-only attribute (that order was
[a Windows bug](https://0patch.com/blog/free-micropatches-for-bypassing-mark-of)); FAT and exFAT have no streams, skip
quietly. **Test:** temp zip with a made mark, extract each way, read the stream back.

## E37. Columns for length, dimensions, date taken and the rest (S-M, value high)

In Details view, see each video's length and each photo's size in pixels, not only sort by them.

**Have:** Sort by offers every indexed detail (`SortFields`, `prop:`), but `FileListControl.AllColumns` has only Name,
dates, Type, Size, Extension, Location, Attributes and Space. So you can sort by length without seeing it.

**Approach:** add the `prop:` fields to the Columns menu; fill them with the same batch read the sort uses
(`MetaDb.GetPropValues`, `GetDatesTaken` in `ExplorerTab.Sort.cs`), off the UI thread, rows shown first. Saved per
folder like other columns. Header click sorts as now.

**Traps:** not yet read files show blank; index only, so sleeping drives stay asleep; time 10,000 rows. Hub results
could follow. **Test:** formatting (length, "3840 x 2160"); `--snap`. **Ask:** which columns first? On by itself for
video and picture folders?

## E38. Long jobs behave as in Explorer (S, value medium-high)

A big move shows progress on its taskbar button, keeps the PC awake, and says when it's done.

**Have:** `FileJobWindow` with progress. No taskbar progress anywhere; only the slideshow keeps the PC awake
(`MediaPane.Slideshow.cs`), so an idle PC can sleep in the middle of a copy or conversion.

**Approach:** WPF's `TaskbarItemInfo` on `FileJobWindow`
([`ITaskbarList3`](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-itaskbarlist3));
[`SetThreadExecutionState`](https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-setthreadexecutionstate)
with `ES_SYSTEM_REQUIRED` while jobs run (screen may still turn off); a tray notice for jobs over a minute when FileHub
isn't in front. Optional per job, as TeraCopy has: "Sleep when done".

**Traps:** the state is per thread, so one owner sets and clears it; paused and waiting jobs release it. FileHub's own
taskbar would not show the progress without drawing it itself (**Not verified** that it can). Never sleep after a job
with errors. **Test:** the flags on start, pause, cancel. **Ask:** is "Sleep when done" wanted?

## E39. Explorer habits that are missing (S each, value high for the first three)

| Habit | Have | Do |
|---|---|---|
| Tab while renaming goes on to the next file (Shift+Tab back) | `FileListControl.Rename.cs` handles only Enter and Esc | commit, select next, rename; no wrap |
| Middle-click a folder (list, tree, address bar part) opens a tab | middle-click only closes tabs (`Tab_MiddleClick`) | call `OpenTab` |
| "Open file location" on a search result or tagged file in Explorer | Hub has it (Ctrl+Enter); Explorer only from the viewer and quick preview | menu entry, same action and key |
| Warning when a rename changes the extension | none found | ask once, default No; not in Rename all's preview |
| Back button's list of earlier folders | click only (`Back_Click`) | right-click or hold: the tab's history |
| Arrow in the address bar lists sibling folders | the arrow is plain text | make it a button, list from the index |
| Drag with the right button: Copy here / Move here | left button only | small menu on drop; shortcuts with E26 |
| Dragging over a folder or tree node opens it after a moment | tabs do this (`Tab_DragOver`) | same timer |

**Traps:** Tab rename on a sorted list: pick the next file before the renamed one moves. Right-drag is in `ShellDrag`'s
ground (**Not verified** how much work). **Test:** `--press` for Tab rename and the extension question.
**Ask:** which of these do your hands still try?

## E40. A better "name is taken" window (S-M, value medium-high)

Importing photos twice: see both pictures, and skip the ones already there with one click.

**Have:** `FileClashWindow` shows name, size, date and "newer/older"; Replace, Skip, Keep both, each or all. No
pictures, no "identical", no rule by age.

**Approach:** two small thumbnails per row (saved ones only for a sleeping drive); "Skip those with the same size and
date", "Replace only older ones"; an optional "Compare contents" reusing the compare code. **Traps:** same size and date
is not proof, so it only ever skips, never deletes a source; off-screen rows load no pictures. **Test:** each rule on
made clash lists.

## E41. Trim a video without re-encoding (M, value high)

Cut the first 40 seconds off a phone video in seconds, with no quality loss.

**Have:** crop and rotate (`VideoCropper`, re-encodes); "Convert to". No trim or cut found. FFmpeg is already in
FileHub's library; mpv knows the position.

**Approach:** in the player, "Trim": mark start and end, Save as copy (default) or replace with the original to the
Recycle Bin, as `CropFiles` does. `ffmpeg -ss <start> -i in -t <length> -map 0 -c copy`. Join clips later.

**Traps:** with stream copy the cut starts at the
[seek point before](https://ffmpeg.org/ffmpeg.html) the mark, so show where it will really start. Some streams (iPhone
data tracks) may not survive `-map 0` (**Not verified**). Keep date taken and file dates; check the new length before
touching the original. **Test:** a tiny made video, check length and streams. **Ask:** is keyframe accuracy (often a
second or a few off) good enough?

## E42. New folder with the selected items (S, value medium-high)

Select 30 photos, press `Ctrl+Shift+M`, type "Holiday": they're in it. Finder has this; Explorer doesn't.

**Have:** `newfolder` makes an empty one; nothing moves a selection into it. **Approach:** New folder, then
`FastFileWork` move, then the rename box on the folder; one undo takes back both. **Traps:** sleeping drive wakes once;
items from search results or tags may come from several drives, so allow it only in a real folder. **Test:** temp files,
undo. **Ask:** wanted on the menu too?

## E43. New from your own templates (S-M, value medium-high)

"New > Python project" makes a folder with your starting files. Like PowerToys
[New+](https://learn.microsoft.com/en-us/windows/powertoys/newplus).

**Have:** the toolbar New has Folder and Text Document; right-clicking empty space shows Windows' own New (file types,
not your folders). **Approach:** a `Templates` folder in FileHub-Data: each file or folder in it is one entry, copied
with `FastCopy` (never replacing), rename box open; "Open templates". No library. **Traps:** the folder moves with the
data folder; large templates run as a job. **Test:** copy a folder template twice. **Ask:** what would be in it?

## E44. Preview Office files and other types through Windows' preview handlers (M, value medium)

Space on a `.docx` or `.xlsx` shows the pages, as Explorer's preview pane does when Office or PowerToys is installed.

**Have:** `QuickPreview` and the preview pane show pictures, video, sound, PDF, text and archive lists; else a details
card. **Approach:** find the handler registered for the extension and host it
([preview handlers](https://learn.microsoft.com/en-us/windows/win32/shell/preview-handlers), they run in `prevhost.exe`,
so a crash stays outside FileHub), in a child window like `VideoHost`.

**Traps:** nothing of WPF can draw over it; it can take the keys, so Space and Esc must still reach FileHub; it can hold
the file open (unload before rename, move, delete); a slow one must not block, so details card first. Sleeping drive:
card and View button. Which handlers this PC has: **Not verified**. **Test:** the lookup; a made `.rtf`.
**Ask:** which file types do you wish you could preview?

## E45. Recent and pinned files on Home (S-M, value medium)

Reopen yesterday's file from Home, as in Explorer.

**Have:** Home lists user folders, quick access folders, drives and devices (`ExplorerTab.Enumerate`), no files. The
Start menu already reads Windows' Recent folder (`StartMenuWindow`). **Approach:** reuse that; a "Recent" group and
pinned files; "Clear" and an off switch. **Traps:** resolving a shortcut must not wake a drive; hide missing ones from
the index. **Test:** `--snap` of Home with made shortcuts. **Ask:** do you want file names on Home at all (privacy)?

## E46. Clear build folders across your coding projects (M, value medium-high)

"These `bin`, `obj` and `node_modules` folders hold 14 GB; send the ones from projects untouched since June to the bin."
(Not roadmap idea 13, "not wanted at this time", which was about indexing.)

**Have:** index folder sizes and `SpaceMapWindow`; nothing knows what can be rebuilt. **Approach:** from the index, find
such folders only beside their marker (`*.csproj` for `bin`/`obj`, `package.json` for `node_modules`, `Cargo.toml` for
`target`), list with size and last change, tick, then `RecycleBin.Send`. [kondo](https://github.com/tbillington/kondo)
(MIT) does the same from a command line, so an E10 command is the no-code answer.

**Traps:** a `bin` can hold hand-made files: show contents, nothing pre-ticked, skip links, skip folders in use; space
is freed only when the bin is emptied. **Test:** temp projects with and without markers. **Ask:** enough with kondo?

## E47. Sort photos and videos into date folders; later, rules (S, then L; value medium)

"Move into folders by month" for a camera card dump or a messy Downloads.

**Have:** `ImportDeviceWindow` sorts a phone's imports by month; nothing does it for files already on disk.
**Approach:** A: pick the pattern, preview, move with `FastFileWork` (clash list, undo), using the indexed date taken.
B (L, value low-medium): [Hazel](https://www.noodlesoft.com/manual/hazel/work-with-folders-rules/manage-folders) or
File Juggler style rules on a watched folder (match with the search syntax, then move or rename).
**Traps:** half-downloaded files; rules never delete or replace, preview before first run, one log with undo, never wake
a drive on a timer. **Test:** the plan from made names and dates. **Ask:** is A enough?

## E48. Search from the command line (S, value medium)

`FileHub.exe --search "ext:cs content:TODO" out.txt` for scripts and AutoHotkey, like Everything's `es.exe`.

**Have:** `--selected` answers scripts before WPF loads (`Program.cs`, `SingleInstance.Query`); `--hub` only opens the
window. **Approach:** the same pipe: run the query in the running copy, print paths, with a result limit.
**Traps:** not running: exit code 2, don't start an index; UTF-8. **Test:** argument parsing; one query in test mode.
**Ask:** would you call it from scripts?

## Also checked, already covered or not worth an item

| Seen elsewhere | What covers it |
|---|---|
| Explorer's New file types | Windows' New, in the empty-space right-click menu |
| Unblock a downloaded file | Windows' Properties window |
| Mount an ISO, Format, drive Properties | Windows' right-click entries (**Not verified** one by one) |
| PowerRename, Peek, File Locksmith | `BatchRenameWindow`, `QuickPreview`, E25 |
| Listary's jump in Open/Save windows | the strip (`OpenSaveStrip`) |
| Screenshot of a video frame; rotate a video | the player's Screenshot; Crop's Rotate |
| Side mouse buttons, Ctrl+wheel view size, long paths, spring-open tabs | `ExplorerWindow.Keys.cs`, `FileListControl`, `app.manifest`, `Tab_DragOver` |
| Dolphin's built-in terminal panel | Open in Terminal; an embedded one would be large for little |
