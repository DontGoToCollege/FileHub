# FileHub: notes for Claude

FileHub lives at `%USERPROFILE%\Music\Claude\Projects\FileHub` (solution root; project `src\FileHub`, ~50k lines). This file holds only what every chat needs. **Before working on an area, read its note in `docs\notes\` (table below), and find files with `docs\MAP.md`** (one line per source file; regenerate with `.\tools\map.ps1` after adding, renaming or describing a file). Don't read CHANGELOG.md: append to it only.

## Build, data, release
- Target `net10.0-windows`, WPF + WinForms (tray icon only; WinForms/Drawing implicit usings are removed in the csproj to avoid type ambiguity).
- Publish with `.\publish.ps1` → `dist\FileHub.exe` (self-contained single file, ~181 MB uncompressed, ReadyToRun). Machine has SDK 10 with the 10.0 runtime pack cached.
- Data in `FileHub-Data\` next to the exe (since 0.3.8; here the project root, git-ignored): settings.json, index.fhdb snapshot, meta.db SQLite with FTS5, logs\. Older versions used `%LocalAppData%\FileHub`, moved over on first start. Since 0.3.9 Settings can move it anywhere (`FileHub-Data.location` next to the exe records it; the move runs at the next start via `FileHub-Data.move`; `--move-data <folder>` does the same). Claude's tools see a stale sandboxed copy of `%LocalAppData%` (Claude package `LocalCache\Local`), not the real folder. Run a debug build against real data with env `FILEHUB_DATA=<dir>` (else it makes `bin\...\FileHub-Data`).
- On the owner's main PC the data was moved to `G:\FileHub-Data` on 2026-12-28 (`FileHub-Data.location` next to the exe), so logs are in `G:\FileHub-Data\logs`.
- Default hub hotkey Ctrl+Alt+Space fails to register on this machine (taken by another app); user can change it in Settings.
- Versioning now follows the global CLAUDE.md setup (since 2026-10-27): bump `<Version>` in the csproj (+ app.manifest where present) and add a CHANGELOG entry, then `.\publish.ps1`, which refuses an already-archived version and keeps `<Exe>.exe` at the project root plus `Versions\Archive\<Exe>-<version>.exe`; commit, push, and `gh release create v<version> <Exe>.exe`.
- **Quality gate (since 0.3.211):** the build has zero warnings, and null warnings are errors. `FileHub.exe --test --selftest` runs every built-in self-check headless and exits non-zero on a failure; `publish.ps1` runs it and refuses to publish on a warning or a failure. When fixing a bug in plain logic (parsing, sizes, sorting, paths), add a line to the self-test that would have caught it.
- **Checked rules:** house-rules stops a release that breaks a rule in `.claude\checks.json`, or that has a source file over 800 lines. When a rule below gets broken and a pattern could have caught it, add it there.
- **File size:** when a file nears 800 lines, split it (a `partial class` file per job, e.g. `ExplorerPane.Drag.cs`), in its own commit, building between steps, with no behaviour change. Never split a file another chat has uncommitted edits in.

## Owner's rules (don't break these)
- User wants minimal, targeted changes per iteration; preserve existing design/behavior.
- **Speed is the point of FileHub.** Searches, sorting, filter tabs, thumbnails and content searches must feel instant: aim for well under 100 ms, and treat anything over ~300 ms as a bug to fix, not a number to report.
- **Keep timing tests and other checks short (owner's rule, 2026-11-23).** Use a small sample (a handful of queries, a copy of one table or a few thousand rows, never the whole 5 GB `meta.db`), and keep each command to well under a minute. Stop as soon as one sample answers the question. Never sit on a long wait (a full rebuild, a migration, a big copy or experiment) in the foreground: run it in the background and keep working or reporting, or ask first. On 2026-11-23 an 18-minute stretch with no visible progress (a 5-minute FTS experiment on a full DB copy plus a 5-minute migration wait) is what prompted this.
- **Indexing status is the same on every screen (owner's rule, 2026-11-23).** Every background pass (name index, file contents, thumbnails, and any added later) must show on Explorer's status line, the Hub's side panel and Hub → Index & database, all through `UI\Common\IndexingStatus.cs` (checked). The Start menu shows none. A new pass gets its line in `IndexingStatus.Passes` and its event in `Subscribe`/`Unsubscribe`, and its status texts name the pass ("Thumbnails idle", not "Idle").
- **Several chats share this folder (2026-12-14).** Before `--exit`, `publish.ps1` or a test launch, run `git status` and ListAgents: uncommitted files you didn't edit, or another busy FileHub chat, mean someone else is mid-work. `--exit` closes whichever copy is running (theirs too), a publish compiles their unfinished changes into your version, and a second launch talks to their copy. Ask the owner which chat releases, then let that one ship both. The Classic Start menu's `Programs.IconFor` now uses `TypeIcon` on a sleeping drive (it read each search result's file and woke E:).
- **How much indexing is left (owner, 2026-12-22):** read `FileHub-Data\logs\progress.txt` (rewritten every minute while a pass works; per pass and drive). Don't count database rows, and never hold work or a release for a pass to finish: it carries on after a restart.
- **Never add periodic whole-index work** (it hitched the whole PC): full passes run once per start and on IndexChanged. See `indexing.md`.
- **Sleeping drives:** browsing one must look and feel like an awake one, and it wakes only for a real action (open, rename, move, paste, delete, new, undo) or when its turn comes to be indexed (owner, 2026-12-22): every indexing pass reads it, never skips it. Anything new that touches a path while browsing checks `DriveState.IsAsleep` first. See `sleeping-drives.md`.
- **A crashed or broken FileHub must never hold Explorer hostage:** the folder verb exists only while FileHub runs. A window closed before FileHub exits never comes back at the next start.
- **Never call WPD (phones) or mpv's window on the UI thread.**
- **Never open the live `meta.db` read-write from a script.** Slow or stuck reports: read the logs, then dotnet-stack, before reading code (`diagnostics.md`).
- Never send real input or take focus on this PC (a test machine is allowed): test in the background (`testing.md`).
- **Any screen and scaling (owner, 2026-12-27):** FileHub must fit from about 1024x600 DIP of room up. No new fixed size without the math in `UI\Common\Sizing.*.cs` and a self-test over `Sizing.TestScreens`; a new sized window calls `ScreenFit.Attach`; bitmaps are requested in physical pixels.
- **Owner's settled choices (from the chats cleared 2026-12-15; don't undo them).** Explorer: the setting is "Open folders in a new tab", off by default (folders open in their own window; the Start menu opening Downloads as a tab was the bug); no Libraries anywhere, no toggle; date sorts start descending, names ascending, and "Set sort for this folder and subfolders" (right below Sort by in the menu) follows the same rule; Ctrl+click and Shift+click select within groups (not Alt); no click-again (slow second click) rename (owner, 2026-12-28): a click only selects; rename by double-clicking the name in icon views, F2 or the context menu; a folder window's title is just the folder's name (AutoHotkey matches it) and a viewer's is "FileHub Video Player - <file>" and the like (0.3.234), the caption reads "FileHub x - <name>" (and the Hub "File Hub x": the version rule of 2026-12-26); long names end in "…" rather than squeezing, and tiles fit 6 Extra large across like Explorer. Default apps: no "(1 of X)" counter. Taskbar: good sizes out of the box without per-bar tweaking (a side bar no fatter than the bottom one), never shrinkable to where icons squish, Windows' own Start icon, pinned/open order kept across restarts, the tray stays open while its icons' menus are used, and from FileHub the taskbar settings open inside the Hub (a separate window only from the bar's own right-click). Thumbnails: the retry for just-written files is not limited to on-screen items (judged not worth the code); no GPU decode.

## Area notes (`docs\notes\`)
| Note | Read before touching |
|---|---|
| `testing.md` | any test launch: background test mode, `--click`/`--set-text`/`--snap`, what takes the foreground |
| `indexing.md` | name pool, search speed and SearchBench, content index, change monitor, CPU spikes |
| `thumbnails.md` | thumbnails, FFmpeg/PDFium library, WebP compaction |
| `explorer.md` | right-click tools, Group by, tab drag, drag and drop, 7-Zip, reopened tabs, window opening speed |
| `copying.md` | copy, move, replace, their undo, `--filework` |
| `deleting.md` | deleting, the Recycle Bin, `--filedelete` |
| `windows-integration.md` | folder verb and Explorer replacement, AutoHotkey, PATH, default apps, logon task, Shell Windows |
| `sleeping-drives.md` | anything that touches a path or drive |
| `start-menu.md` | Classic Start menu, Springboard, auto-hide taskbar |
| `taskbar.md` | FileHub's own taskbar and tray |
| `devices.md` | iPhone / WPD browsing, import, drag-out, search |
| `media-viewer.md` | picture viewer, mpv video player, uosc patch |
| `pdf.md` | PDF viewer, its `--pdf-host` helper, PDFium calls |
| `memory.md` | FileHub using too much memory; anything that keeps an index or its ids, or replaces the index |
| `diagnostics.md` | logs, freeze records, dotnet-stack, job object |
| `settings.md` | adding a setting or a migration, how settings are saved and backed up |
| `updating.md` | updates, the swap, the `--update-*` switches |
| `history.md` | loose ends and open questions |
| `..\plans\hotkeys.md` | anything that handles a key, or adds a button or menu entry (hotkey system, planned) |
| `..\plans\roadmap.md` | a large new development (researched, not approved to build) |
| `..\FEATURES.md` | the owner describes something on screen (what it is called, which file runs it); add a line there when adding a screen, panel or menu |

New notes go in the area's file (one entry per feature, newest last), not here. Add a rule here only if every chat must know it.
