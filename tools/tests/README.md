# Test scripts, kept for reuse

**`checks.json` is the test list: which script proves which part of the code, and what it has to say.** house-rules' `Run-Tests.ps1` runs everything on it that the changes since the last release call for, in one go, and no release goes out before it has passed. A new script that can tell good from bad gets a line there; one that only prints what it saw is for reading.

**New test of the running app? Start from `lib.ps1`** (how is at its top) and put helpers that others could use in there, not in your script.

They only make throwaway files and clean up after themselves or are cleaned up after. Read one before running it: some still hold the folder names of the test they were written for.

| Scripts | What they do | Where |
|---|---|---|
| `lib.ps1` | the shared helpers: start, drive, wait for and stop a test copy on a hidden desktop, count checks, clean up; two copies at a time on this PC | used by the scripts marked *lib* |
| `nametip-app.ps1` *lib* | the file name at the top left of the bare viewer, every kind of file, a tile, and none elsewhere | this PC, background test mode |
| `asleep-open-app.ps1` *lib* | a picture, video, sound file and PDF opened on a pretend-sleeping drive come up in the viewer and load by themselves, and each open is logged | this PC |
| `spacemap-app.ps1` *lib* | the space map: side list, blocks coloured by type, Ctrl+L, Back, Up | this PC |
| `on-testpc.ps1` | copies FileHub and the named scripts into the borrowed test PC and runs them there | this PC, drives the test PC |
| `guest.ps1` | helpers for the ones below (make files, hash them, find what's lost) | inside the test PC, in `C:\Test` |
| `stages.ps1`, `odd.ps1`, `full.ps1`, `held.ps1` | copy, move and replace: killed or cancelled at every stage, odd cases, a drive filling up, files in use | inside the test PC |
| `power.ps1`, `power-bin.ps1` (use `launch.ps1`) | switch the test PC off in the middle of a move or a delete | this PC, drives the test PC |
| `host.ps1`, `ui.ps1`, `gui-setup.ps1` | hands-on checks: read the test PC's screen as text and click what it names | `host.ps1` here, the others inside |
| `timing.ps1` | FileHub's engine against Windows' own | anywhere |
| `zip-kill.py`, `zip-*.sh`, `zip-t.ps1` | zip editing: killed or cancelled at every stage; `zip-env.sh` sets up the shell | this PC, a debug build |
| `zip-guest.ps1` (helpers), `zip-safety.ps1` | moving files into a zip: killed and cancelled at every stage, full drives, FAT32, files in use, undo | inside the test PC |
| `zip-power.ps1` | switch the test PC off at each stage of a zip edit | this PC, drives the test PC |
| `convert.py` | "Convert to", headless: every kind of file into every format, compared by FFmpeg; names, cancels, kills | this PC, a debug build |
| `convert-app.ps1` | "Convert to" in the running app: menu, selection, undo and redo, Cancel, Pause, closing | this PC, background test mode, *lib* |
| `convert-full.ps1` | converting on a drive that fills up | inside the test PC |
| `zip-password-app.ps1` | archives with passwords in the running app: made, wrong and right password, Cancel, refused edits; the password searched for on command lines, in the log and in the data | this PC, background test mode, *lib* |
| `zip-password-full.ps1` | making and opening protected archives on a drive that fills up | inside the test PC |
| `joined-app.ps1` | zips, paste as a file and Redo together, every step undone and redone twice | this PC, background test mode, *lib* |
| `redo-app.ps1` | undo and redo in the running app, contents compared | this PC, background test mode, *lib* |
| `redo-self.ps1` | only the self-test, timed; exit code 1 when a check in it failed | this PC |
| `settings-exit.ps1` | a setting changed right before Exit is on disk; `-Locked` makes it fail on purpose | this PC, background test mode, *lib* |
| `screen-map.ps1` (`screen-map-read.ps1` on the hidden desktop) | pictures and box positions for the local page `screen-map\index.html` (not in git) | this PC, background test mode, *lib* |
| `preview-run.ps1` (`preview-lib.ps1` helpers, `preview-files.py` its files) | the quick preview: every kind of file, two and three selected, side pane, closing, a sleeping drive | this PC, background test mode, *lib* |
| `compare-*.ps1` | paste as file, address bar programs, comparing folders | this PC, background test mode, *lib* |
| `preview-convert-hands.ps1` | quick preview and Convert with real keys and mouse, then a drive that fills up | this PC, drives the test PC |
| `dialog-steer.ps1` | takes Windows' own Save and Open windows to another folder from outside | inside the test PC, on its desktop |
| `opensave-sandbox.ps1` (runs `opensave-guest.ps1`) | the strip under Open and Save windows: save, open and folder windows, Paint, Edge, pick mode, the switch, FileHub killed | this PC, in Windows Sandbox |
| `opensave-word-timing.ps1` | how long each click and keypress on the strip takes under Word's Save As window | this PC, real input, owner away |
| `crop-app.ps1` | cropping pictures (camera data, see-through, CMYK, icon) and a video, and turning videos while cropping | this PC, background test mode, *lib* |
| `tiles-app.ps1` | the tiled layout: a picture dragged to each side, folder tiles dragged by their toolbar (move, swap, top strip), the drop shape, new tab, closing, Snap key, dual pane | this PC, background test mode, *lib* |
| `slideshow-app.ps1` | the picture viewer's slideshow: order, a video skipped, wrap, pause, steps, menu, Esc, close | this PC, background test mode, *lib* |
| `keys-app.ps1` | the keys of the Explorer window, list, viewer and video, sent with `--press` against the baseline cases (`docs\plans\hotkeys-baseline.md`); `-Bad` rebinds a few keys, to show it notices. Case 29 (PDF thumbnails focused) fails: `--focus PdfThumbs` doesn't reach them | this PC, background test mode, *lib* |
| `menu-letters-app.ps1` | menu letters and second keys: the real right-click menus dumped (no letter twice, every id, usual letters), then letters, own shortcuts and second keys pressed. Keys go to the open menu directly (a hidden desktop gives a menu no focus). One check still fails (2026-12-28): `F` in Windows' New makes no folder, cause not yet known | this PC, background test mode, *lib* |
| `keys-app.ps1` | the keys of the Explorer window, list, viewer and video, sent with `--press` against the baseline cases (`docs\plans\hotkeys-baseline.md`); `-Bad` rebinds a few keys, to show it notices. | this PC, background test mode, *lib* |
| `keys-surfaces-app.ps1` | the keys of the Hub, both Start menus, the PDF page manager, a flyout, the Open/Save strip and a clicked quick preview, with `--press`; `-Bad` rebinds keys to show it notices | this PC, background test mode, *lib* |
| `keytips-app.ps1` | key tips: a tap of Alt (`--press Alt`, `AltDown`, `AltUp`, `AltGr`) badges every clickable thing in the Explorer window, viewer, PDF, Hub and both Start menus; badges typed to press them; the wall, what isn't a tap, a rebound key. `-Look` keeps a picture. No file is opened and no Start tile pressed | this PC, background test mode, *lib* |
| `keys-global-app.ps1` | the surfaces that never take the keyboard: the global "focus" action (`--global`) on the taskbar, its preview, calendar and ^ pop-up, the Open/Save strip, the tray menu and the space map, then `--press`. Real foreground changes and the real chord need a test PC | this PC, background test mode, *lib* |
| `shortcuts-page-app.ps1` | Hub > Shortcuts: listed by place, search, what a pressed key does, rebinding, reset per action and place; `-Snap` keeps a picture. Recording through the keyboard hook (Win keys) isn't covered | this PC, background test mode, *lib* |
| `video-hud-app.ps1` | the video controls still hear the mouse after 36 videos in a row | this PC, background test mode, *lib* |
| `subtitles-app.ps1` | Search online with a stand-in helper and made-up answers: typing, keys kept out while the list has them, a hostile file name, a file never replaced, a failed download, Esc | this PC, background test mode, *lib* |
| `raw-app.ps1` | camera RAW in the viewer: made-up files of each shape, turned, broken and looping; a slideshow over them; crop and convert leave them alone | this PC, background test mode, *lib* |
| `scale-testpc.ps1` | 100, 150 and 175% scaling (200% only looked at): Extra large 6 across (5 at 175%), folder window and Hub inside the work area, no buttons on top of each other in the narrowest window; a picture per scaling | this PC, drives the test PC, `-Exe <FileHub.exe>` |
| `update-build.ps1` | this source as a FileHub.exe of any version number, kept in `dist\update-test` until the source changes | used by `update-lib.ps1` and `update-signin.ps1` |
| `update-lib.ps1` | helpers for the ones below, on top of `lib.ps1`: two small builds, a pretend GitHub, the program folder in any state of an update | used by `update-*.ps1` |
| `update-app.ps1` | FileHub updates itself: good and bad releases from a pretend GitHub on this PC, killed at every stage of the swap | this PC, background test mode, *lib* |
| `update-busy.ps1` | an update waits for a copy, a conversion, a video crop and an unsaved PDF form | this PC, background test mode, *lib* |
| `update-first.ps1` | the first start of a new version: closed before it is ready, opened several times, a data folder that has to move; `-Only closed`, `launches` or `move` | this PC, background test mode, *lib* |
| `update-left.ps1` | a version that can't be kept after its download goes altogether; text still being typed in a PDF form survives closing at once; no stored thumbnail of a picture out of an archive | this PC, background test mode, *lib* |
| `update-signin.ps1` (`update-signin-guest.ps1` inside) | an update installed by the real logon task at a real sign-in; one that can't start; a drive that fills up around the download | this PC, drives the test PC |
| `hands.ps1` (`hands-guest.ps1`, `hands-keys-guest.ps1` inside) | real mouse and keyboard: the taskbars at start and end, Start menu and window right after the start, slideshow, screen kept awake, P in the list, a drag out of a protected zip; the keys (the hook beside another program's hotkeys, Win+Alt+Q, the Alt tap and AltGr, a busy window's Ctrl+C, a right-click letter, a text box's own Ctrl keys, Delete twice) | this PC, drives the test PC |
| `cold-start.ps1` | how long a start takes with the program read from the disk, and whether it holds the window's thread | this PC, background test mode |
| `cost-app.ps1` | what a content pass and a zip cost another program on four nearly full processors, in numbers (no pass or fail) | this PC, background test mode |
| `boot-trace.ps1` | what FileHub waited for at the last sign-in, from Windows' own boot trace; for reading | this PC, elevated, only reads |
| `flood-app.ps1` | no freeze while thousands of files change, and the open folder keeps up | this PC, background test mode, *lib* |
| `reread-app.ps1` | files that keep changing are read again only now and then, and still found; deleted ones leave content search | this PC, background test mode, *lib* |
| `memory-app.ps1` | memory and dead places in the index after a flood of files, a big tree moved about and 60 re-listings | this PC, background test mode, *lib* |
| `start-check.ps1 -Exe <FileHub.exe>` | does this build start and open a window? `-Names`: does the version stand by the name in its windows? Exit code 0 or 1, a few seconds; swarms run it after joining | this PC, a test copy of its own |
| `sandbox.ps1` (`sandbox-agent.ps1` inside) | only for what can't safely run on this PC and has no test PC to go to: starts a Windows Sandbox on a desktop of its own that runs any script dropped into `<Work>\cmd`; `-Stop` closes it | this PC |
| `move-data.ps1` | the data folder moved, copied, used and brought over by a throwaway copy of the build: stored paths into it follow; a bad copy, Cancel and a kill leave it as it was | this PC, test mode, `-Exe <FileHub.exe>` |
| `sandbox-lib.ps1` | helpers for the scripts below; copy it beside them (`<Work>`, with FileHub in `<Work>\after` and an older one in `\before`) | inside the Sandbox |
| `sandbox-emptybin.ps1`, `sandbox-emptybin-cut.ps1` | Empty Recycle Bin: the question, timings, another user's bin, link targets, files in use; killed and cancelled at every stage | inside the Sandbox, never on this PC |
| `sandbox-bins.ps1` | Empty Recycle Bin with a bin of an odd owner (this build and `\before`) and with a bin folder that is, or becomes, a link; every window is written down and answered | inside the Sandbox, never on this PC |
| `sandbox-fulldrive.ps1` | C: nearly full, then filling up, while a folder with a link is copied | inside the Sandbox |
| `emptybin-testpc.ps1` (`emptybin-guest.ps1` on its desktop) | Empty Recycle Bin: the test PC switched off while emptying a pretend bin; C:'s bin folder a link with items on D:; D: on FAT32 (Windows' per-drive call) | this PC, drives the borrowed test PC, `-Exe <FileHub.exe>` |
| `sandbox-links.ps1`, `sandbox-paste.ps1` | folders with links copied by Windows' engine and by FileHub, compared; paste timings and cancel | inside the Sandbox |

Test files go in the scratchpad or `<drive>:\Claude-Tests\<task>` and are deleted when the test is done; the scripts stay.
