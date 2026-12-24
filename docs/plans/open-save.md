# Other programs' Open and Save windows (researched 2026-12-23; way B built in 0.3.244)

**Built as way B (2026-12-24).** The owner chose: a strip on every Open and Save window, never jumping by itself, one switch in the Hub and a list of programs to leave alone. How it works: `docs/notes/windows-integration.md`. The rest of this page is the research as it was.

**Recommendation: build way B.** Windows' own window stays, and FileHub helps from beside it. You get FileHub's folders, search and previews when opening or saving in most programs, and FileHub never runs inside other programs. Way A (what RustyFiles does) looks nicer but breaks programs.

To carry on from any computer: open FileHub's folder, `git pull`, and tell Claude which way you want: "build way B of docs/plans/open-save.md".

## Way A: replace the window (RustyFiles)
RustyFiles registers its own DLL as Windows' Open and Save window. Every program that asks for one then loads that DLL into itself. The DLL asks RustyFiles to show its picker and passes the answer back. If that fails, or the program added its own controls, Windows' window is shown instead.

It is well made and still causes trouble, because its code runs inside other programs. Reported by its users:

| What happened | Where |
|---|---|
| Word and Excel crashed (a company's security program was hooked into the same place) | [#625](https://github.com/gelenmedya/rustyfiles/issues/625) |
| Windows Terminal crashed with all its tabs | [#1162](https://github.com/gelenmedya/rustyfiles/issues/1162) |
| Downloads in Chrome, Edge and Brave failed without a word | [#727](https://github.com/gelenmedya/rustyfiles/issues/727) |
| Firefox: "The Windows file dialog could not be opened" (still open) | [#2809](https://github.com/gelenmedya/rustyfiles/issues/2809) |
| The DLL went missing: After Effects crashed, and Open and Save windows failed in every program | [#82](https://github.com/gelenmedya/rustyfiles/issues/82) |

Its source also has a list of programs that always get Windows' window, because the replacement broke them: SolidWorks, REAPER, Dia, Windows Terminal, and Windows' own shell, where Explorer crashed again and again on one PC.

More against it for FileHub:
- It breaks the rule that a crashed or broken FileHub must never hold Windows hostage: the registration stays when FileHub is gone, and the DLL stays loaded in programs that used it.
- With UAC off, Windows most likely ignores a registration made for one user, so it would have to be made for the whole PC. That reaches further and is harder to undo. (Not tested. FileHub's default apps work ran into a similar rule.)
- 32-bit programs need a second DLL. Programs that added their own controls get Windows' window anyway.
- A DLL that loads into other programs is the kind of thing virus scanners distrust.

## Way B: help from beside it (recommended)
Windows' window opens as always. FileHub notices it and puts a slim bar under it:
1. **Folders open in FileHub**, one click each: the window jumps there. Favourites and recent folders too.
2. **Search:** type a few letters, FileHub's index answers at once, Enter takes the window to that folder.
3. **Pick in FileHub:** opens that folder in a FileHub window, with thumbnails, quick preview and sorting. Choosing a file fills in its name in the program's window. You press Open there yourself.

[Listary](https://help.listary.com/quick-switch) works like this, and there is an [AutoHotkey version](https://github.com/gepruts/QuickSwitch). A RustyFiles user asked for it as well ([#4398](https://github.com/gelenmedya/rustyfiles/issues/4398)).

**Tried on the test PC** (one small test program, both windows, one run each):

| | Result |
|---|---|
| Folder typed in the name box, button pressed: Open window | jumped in 56 ms |
| The same in the Save window | **saved the file in the old folder.** Never do this |
| Through the address bar | jumped in 77 ms (Open) and 212 ms (Save), typed name kept, window still open, and the program then saved in the new folder |

**Rules for building it**
- FileHub never presses Open or Save, and never types a folder in the name box. Folders go through the address bar only, where Enter changes the folder and doesn't save.
- No DLL, no hook inside other programs, no registry entry. With FileHub closed or crashed, everything is plain Windows.
- The bar never takes the keys until it's clicked. Every message to another program has a time limit and is sent off FileHub's UI thread.
- The bar's lists come from memory and the index, so it never wakes a sleeping drive. Jumping to a folder on one does.
- One switch in the Hub, and a list of programs to leave alone.

**What it can't do:** programs that draw their own window, very old windows without an address bar, and programs running as administrator while FileHub isn't. There the bar doesn't show.

**Size:** one big feature, about 50 minutes of an agent's work going by FileHub's past ones, plus review and tests. The code that copies, moves and deletes files isn't touched, so no power cut tests. Still to try before release: Notepad, Paint, a browser, Office, a folder picker.

## To decide
1. Way B, way A, or neither?
2. Should the window jump to FileHub's last used folder by itself? Suggested: no, one click. A program often opens in the right folder already.
3. The bar on every Open and Save window, or only after a key is pressed? Suggested: every one, with the switch in the Hub.

## For whoever builds it
- Notice the window: `SetWinEventHook` out of context (`EVENT_OBJECT_SHOW`), top-level class `#32770` with a `DUIViewWndClassName` child. No polling.
- Jump: post a click to the right end of the breadcrumb (the `ToolbarWindow32` whose text has the path), wait for the `Edit` under control 41477, `WM_SETTEXT` the folder, post Enter to it. Read the breadcrumb again to know it worked. Name box: `Edit` 1001 (Save), 1148 (Open).
- Working example: `tools\tests\dialog-steer.ps1`.
- RustyFiles' side: `crates/rf-dialog/src/lib.rs` (the DLL, its list of exceptions and why), `crates/rf-win/src/dialog_reg.rs` (the registration).
