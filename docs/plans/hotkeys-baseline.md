# Hotkeys: behaviour baseline for the dispatcher (stage 1)

Read from code at 63092ae (0.3.252). Nothing was run. Stage 1 must keep all of this, including §4, unless the owner decides otherwise.

Short names: **K** = `UI/Explorer/ExplorerWindow.Keys.cs`; other paths are under `src/FileHub`.

A **gesture** is `ListEditorWindow.FormatGesture` (`UI/Common/ListEditorWindow.cs:466`): `Ctrl+Shift+Alt+Win+Key`, with names `0`-`9`, `Num0`-`Num9`, `Enter`, `Esc`, `Backspace`, `PageUp`. `Shortcuts.Is/Match` (`Core/Settings/Shortcuts.cs:144`) compares case-insensitively with exact modifiers; `Match` returns the first id **in the caller's list order**. Defaults are in `Shortcuts.All`.

## 1. Priority order per surface

### 1.0 Before WPF: low-level hook (`Platform/KeyboardHook.cs`)

| # | Step | Condition / result | Line |
|---|---|---|---|
|1|Injected keys|pass untouched|159|
|2|Shortcut recording|Next non-modifier key, from any program, is swallowed and recorded; lone Win tap records "Win"|167|
|3|Win key|Swallowed when Start replacement is on and "start" is a tap; tap opens Start on release. Win+other is replayed (Win+L locks)|196, 280|
|4|Start-menu capture (passive Classic menu)|Every non-modifier key with no Ctrl/Alt/Win held: swallowed (down and up), sent with its typed text|227|
|5|App keys|A FileHub WPF window (`HwndWrapper`) is in front and key+modifiers match: swallowed and posted to its focused hwnd (then handled as typed)|235-252|
|6|Global chords|hub, explorer (Win+E), start (if not a tap): swallowed, raised. Beat other programs|265|

App key list (`App.xaml.cs:497`): every non-Global shortcut **plus all sort hotkeys**. MediaViewer group and `quickpreview` only when bare F1-F24. So while FileHub is in front, Enter, Backspace, Delete, Ctrl+C/V etc. are taken from other programs' hotkeys. `RegisterHotKey` is only a fallback for the hub key when the hook isn't active (`App.xaml.cs:514`). Test copies install neither.

### 1.1 Explorer window, KeyDown (K:42-98; window tunnel, runs before every child handler)

`key` = `SystemKey` when `Key.System`. "Consumed" = `Handled=true` (which also stops the TextInput). "Esc used" = `_escUsed=true`.

| # | Takes the key | When | Otherwise | Line |
|---|---|---|---|---|
|1|Snap drag|Any key except Ctrl/Shift/Alt ends the drag. **Only Esc is consumed**|other keys continue|K:48|
|2|uosc subtitle search|Open (side pane or preview viewer), not in a text box, and it has focus or the pane is Full/fullscreen (K:33). Keys in `SubtitleKey`'s table (`MediaPane.Video.cs:305`) consumed|Unlisted key with no mods, Shift, or Ctrl+Alt, not F1-F24 / BrowserBack..LaunchApplication2: **return unhandled** (no later step), arrives as TextInput. Others (Ctrl+T, Alt+x, F5) continue|K:51-57|
|3|Crop, then slideshow|Not in a text box. Crop: cropping and (crop UI focused or Full), see §2. Slideshow: running (no focus condition): Space, viewerleave, viewernext, viewerprev|false: continue|K:58|
|4|Quick preview|Preview open, focus not in a writable TextBox or PasswordBox (`ExplorerPane.QuickPreview.cs:87`), see below|closed / returns false: continue|K:61|
|5|(compute `bound`)|Window-group ids only. `typing` (§2) gives none; in a text box Ctrl+Z/Ctrl+Y give none|no action here|K:64-72|
|6|PDF markup|Not in text box; side-pane viewer focused or Full/fullscreen; `PdfView.MarkKey` (`PdfView.Markup.cs:271`)|false: continue|K:75|
|7|Rewrite|Full/fullscreen: `back`/`back2` becomes `viewerleave`||K:77|
|8|PDF form undo/redo|bound undo/undo2/redo, not in text box, viewer focused or Full; `UndoKey` true (`PdfView.Save.cs:39`: redaction boxes, or a fillable form / editable doc / markup open, even with nothing to undo)|file undo/redo (#14)|K:79|
|9|PDF find|bound `search`, viewer focused or Full, PDF laid out. Also from a text box|focus search box (#14)|K:81|
|10|Held Esc|Non-repeat resets `_escUsed`. Repeat of a "leave" key (bound viewerleave, or unbound and = viewerleave) outside a text box, when tiled or Esc used: swallowed||K:85-86|
|11|Tiles|Tiled, not in text box, no divider mid-drag. Leave key: `TileEsc` (viewer → PdfScroll("Esc") else leave viewer; folder tile → close). viewerfullscreen key on a non-viewer tile (bound null): tiles fullscreen|continue|K:87-91|
|12|Media keys|Not in text box. bound=viewerleave → `RunMediaShortcut`; bound=null → `MediaKey` (below). **Any other window binding skips media**|false: continue|K:92|
|13|Sort hotkeys|Has pane; text-box rule §2; raw key|continue|K:94|
|14|Window binding|`bound` != null → `RunShortcut` (K:232); consumed even if it does nothing||K:95|
|15|File-pick window|Esc, `Picking`, not in text box: close||K:96|
|16|Focused control|child PreviewKeyDown (list, PDF field editor) → KeyDown (boxes) → WPF built-ins and IsDefault/IsCancel → TextInput|||

`bound` match order: reopentab, newtab, closetab, nexttab, prevtab, undo, redo, dual, newfolder, newwindow, address, search, preview, copypath, refresh, back, forward, up, tab1-9, view1-6, address2, search2, undo2, back2, forward2, help, collapsegroups, expandgroups, compare. Tiled: nexttab/prevtab/tabN go round the tiles.

**MediaKey (K:108-121)**, gesture with numpad digits mapped to top row:
1. `CropKey` (now with real viewer focus), then `SlideKey`.
2. If Full/fullscreen or viewer focused: PDF sidebar focused and key is an arrow/PageUp/Down, Home or End/Space/Enter → **false** (sidebar gets it). Else PDF `ScrollKey` (`PdfView.cs:376`: Ctrl+A; Esc = markup, then properties, then find bar; F3/Shift+F3 while finding; Up/Down/PageUp/Down/Space/Shift+Space, Home or End). Else the first of `MediaIds` (`ExplorerWindow.xaml.cs:284`) that matches **and returns true**: play, play2, seekfwd, seekback, jumpfwd, jumpback, nextfile, prevfile, volup, voldown, frame, frameback, faster, slower, mute, subs, nextsub, nextaudio, shot, snapleft, snapright, full, fullscreen, frameless, leave, next, prev, fit, fitpage, 100, rotate, rotateleft, info, copy, print, hud, zoomin, zoomin2, zoomout, zoomout2, fliph, flipv, save, saveas, redo, markup, slideshow. `viewerdelete` is not in it.
3. Else: only `Space` = viewerplay, in Split, list focused, not typing ahead, video/audio shown → toggle.

**Quick preview keys** (open): `Esc` or quickpreview key (not while typing ahead): close, repeats swallowed. `open`: close, activate (not on repeat). delete/permanentdelete with >2 selected: close only. `rename`: close and **fall through** so the list renames. Left/Right and Up/Down: step (consumed even at the ends). Anything else: `QuickPreview.Scroll` (`QuickPreview.cs:93`: PageUp/Down, Home or End, only with a PDF card focused), else falls through.

**OnPreviewTextInput** (K:36): while the subtitle search has the keys, text goes to mpv and is consumed.

### 1.2 File list (`UI/Controls/FileListControl.xaml.cs`; Explorer: only what 1.1 left)

| Step | Rule | Line |
|---|---|---|
|Rename popup open|list handler returns at once|472|
|Match order|quickpreview, properties, open, permanentdelete, delete, rename, refresh, uplist, copy, cut, paste, selectall, newfolder, up, back, forward. No match: ListView's own navigation|475|
|quickpreview|Opens the preview. Not consumed when typing ahead, tile, Full, nothing selected, or in the Hub (the Space then types ahead). Repeat: consumed whenever a preview provider exists and not typing ahead|478|
|open|consumed; activates `SelectedItem` if any|481|
|rename|≤1 selected: inline rename; several: `CommandRequested` (batch rename)|482|
|others|consumed → `CommandRequested` (`uplist` → `up`)|480-484|
|TextInput type-ahead|Skips renaming/control chars. Buffer resets after 900 ms. One char searches from after the selection, more from the top; wraps; skips hidden|500-518|

Mouse, not keys, but beside this: XButton1/2 = back/forward (K:261); Ctrl+wheel = zoom view.

### 1.3 Text boxes (bubble KeyDown; the window tunnel in 1.1 or 1.4 goes first)

| Box | Keys | Where |
|---|---|---|
|Rename|Enter commit, Esc cancel; losing focus commits|`FileListControl.Rename.cs:55`|
|Address|Enter navigate, Esc leave, focus list|`ExplorerPane.Toolbar.cs:73`|
|Explorer search|Esc clear + list; Enter search now + list; Down list|`…Toolbar.cs:144`|
|PDF page number|Enter go, Esc; both give keys back|`PdfView.Parts.cs:78`|
|PDF password|Enter unlock; Esc clear, keys back|`PdfView.Panels.cs:37`|
|PDF find|Enter search / next (Shift: previous); F3 same; Esc close|`PdfView.Search.cs:61`|
|PDF outline tree|Enter go|`PdfSidebar.cs:118`|
|PDF form field (PreviewKeyDown)|Tab/Shift+Tab next field; Esc drop (open combo: passes); Enter commit (not multiline box, not open combo); Ctrl+Z/Y form undo only when the box has none or it isn't a text box; Ctrl(+Shift)+S save (as)|`PdfView.Forms.cs:301`|
|PDF note/added text|Esc drop; Enter or Tab (any mods) commit, Shift+Enter is not commit; Ctrl(+Shift)+S; Ctrl+Z/Y only when the box has none|`PdfView.MarkEdit.cs:280`|

A "text box" (K:29) = `TextBoxBase`, `PasswordBox`, or anything inside a PDF field (tag `PdfField`, so also tick boxes, combos, lists).

Divider focused (`TilePanel.cs:120`): Left/Right or Up/Down move 10; Esc while dragging cancels.

### 1.4 Other surfaces

| Surface | Order and keys | Where |
|---|---|---|
|Hub window (tunnel, first)|**Hard-coded**: Ctrl+F or Ctrl+E → search page; F1 → help; Esc on search page with text → clear (else passes)|`HubWindow.xaml.cs:237`|
|Hub search page (next; skipped if window consumed)|`openfolder` (Ctrl+Enter) when a result is selected, from anywhere on the page|`SearchPage.xaml.cs:504`|
|Hub search box|Enter run + focus results; Alt+Down history; Down results|`SearchPage.xaml.cs:67`|
|Hub results|File list 1.2. up/back/forward do nothing; no quick preview|`SearchPage.xaml.cs:269-289`|
|Hub settings search|Box: Esc clear, Enter first hit, Down to list. List: Enter open, Esc clear + box|`HubWindow.xaml.cs:136,153`|
|Shortcuts page recording|Hook records (1.0 #2). Without hook: button PreviewKeyDown, consumes all, ignores modifiers. Bare Esc cancels; Global group needs Ctrl/Alt/Win or F-key; "Win" only for start; losing focus stops|`ShortcutsPage.cs:92,101`|
|Start menu (Springboard)|Window: Esc hide. Box: Enter open selected (else first; no hits: "see all"); Down into list. List: Enter open; Up on first → box; A-Z, 0-9 (top row), Back, Space → focus box (unhandled)|`StartMenuWindow.xaml.cs:299,317,394`|
|Classic Start|Window: Esc clears search, else hide + restore focus. Text typed elsewhere goes to the box. Box: Enter launches (results: selected or first; pinned: only with selection); Down/Up move the list selection, focus stays. Lists/tree: Enter|`ClassicStartMenu.xaml.cs:85,91,497,582,595`|
|Classic passive (auto-hide Windows taskbar)|Hook key → `OnCapturedKey`: raise PreviewKeyDown on focused element (or box), then KeyDown; if unhandled, edit the box by hand: text, Back, Delete, Left, Right, Home, End. No Tab. Right-click/click in box → active|`ClassicStartMenu.xaml.cs:222`|
|Open/Save strip|Down/Up pick, Enter click the pick, Esc clear + keys back to dialog. Keys only after clicking the box|`OpenSaveStrip.cs:217`|
|Taskbar flyouts|Esc hides|`Flyouts.cs:37`|
|Taskbar settings boxes|Enter commits|`TaskbarSettingsWindow.cs:240,253`|
|PDF page manager|base first. Esc: end drag, else close (also from a box). Not in TextBox: viewerdelete/Delete/Shift+Delete delete; undo/undo2; viewerredo; selectall; rotate; rotateleft|`PdfPagesWindow.cs:573`|
|List editor (menu, sort options)|Esc ends a row drag. With list focused: Alt+Up/Down move; Ctrl+A; (Shift+)Up/Down; Space tick (not on a button); Delete separators. Enter = OK, Esc = Cancel|`ListEditorWindow.cs:433`|
|List editor hotkey box|Takes every key except Tab, Esc (Enter too); bare Back/Delete clears|`ListEditorWindow.cs:198`|
|Advanced sort, Query builder|explicit PreviewKeyDown Esc closes (non-modal); Advanced sort Enter = OK|`AdvancedSortWindow.cs:61`, `QueryBuilderWindow.cs:300`|

IsDefault (Enter) / IsCancel (Esc) dialogs: TextPrompt, BatchRename, ZipPassword, FileClash, Print (Esc stops a running job, else closes), PdfCopy, Signature, Properties (both close), AskSave (Cancel = the null choice; default = first button, or last when it has a title), FileReport (Esc = its Close/OK; no default), Duplicates (Enter = Find), Checksums (§4). IsCancel closes by itself only under `ShowDialog`; non-modal windows need their Click handler.

## 2. Special rules that must survive

- **Typing, window bindings (K:66):** in a text box, no-mod or Shift keys (except F1-F24, BrowserBack/Forward) and anything with Ctrl+Alt (AltGr, F keys included) are typing. Ctrl-only Z/Y are the box's (K:72); Alt+Z is not.
- **Typing, sort hotkeys (K:20):** in a text box, no mods, Shift alone, or any Ctrl+Alt combination is ignored (no F-key exception).
- **Subtitle search:** characters (AltGr's too) must stay unhandled on KeyDown so TextInput fires.
- **Numpad:** digits act as top row only for `g` (K:82): viewerleave/fullscreen tests and MediaKey. Window bindings, list, crop, slideshow, preview, markup and sort see `Num1`.
- **Held Esc:** `_escUsed` is set by steps 1-4, 6 and 11 only; see B1. Tiled: a repeat leave key outside a text box never acts.
- **IsRepeat** is otherwise read only by the quick preview (close/open once) and the list's Space. Everything else repeats (Delete, Ctrl+W, F11, stepping).
- **Same id, different meaning:** viewerfull: Split → Full; Full/fullscreen → toggle fullscreen. back/back2/Esc in Full: leave viewer (fullscreen → Full → before; tile → closed). viewerfullscreen: from Split/Closed → fullscreen; in a tile, whole window. viewernext/prev: step only in Full (false in Split). next/prevfile and video keys need video/audio; print/save/saveas/redo/markup need a PDF; picture commands return false otherwise, so the key keeps its meaning (Ctrl+C copies the file). Right/Left seek a video, else step.
- **Delete and marks:** with a mark or box selected, any viewerdelete key, `*Delete` or Backspace is the mark's; while the redact tool/boxes exist they never delete the file. Esc drops drag, then tool, then selection.
- **Crop:** Enter saves (not when a button is focused), Esc cancels (swallowed while saving); every `MediaIds` gesture except Tab, Shift+Tab, Space is swallowed (so Ctrl+C, Ctrl+Y, F, F11 do nothing).
- **Media vs window keys:** a gesture that is also a window binding never reaches media (K:92), e.g. Ctrl+Y (redo goes via PdfUndo). Media beats sort hotkeys; sort beats window bindings; window beats list.
- **Order:** window `OnPreviewKeyDown` > child PreviewKeyDown > child KeyDown. The early `return`s call `base`; handled events don't reach child handlers. Keys in the rename popup also pass the window handler first (WPF popup routing; inferred, not run).
- **e.Key vs SystemKey:** the small box/Start/Flyout/Hub handlers test `e.Key`, so Alt combinations don't match them.

## 3. Parity cases (default bindings)

"Split/list" = side pane, list focused. "Full" includes fullscreen unless said.

1. Explorer, snap drag, Esc → drag cancelled only. Same, F5 → drag cancelled and refresh.
2. Subtitle search (Full), letter / AltGr char → goes to mpv search; no type-ahead or shortcut.
3. Subtitle search, Backspace / Enter / Ctrl+V → sent to mpv.
4. Subtitle search, Ctrl+T → new tab. F11 → fullscreen toggles.
5. Subtitle search open beside the list, list focused (Split), Enter → opens the file.
6. Cropping (viewer focused), Right → nothing. Enter → saves. Enter on Cancel button → presses it. Esc → cancels.
7. Cropping, Ctrl+C → nothing (no file copy).
8. Slideshow, Space → pause; Left/Right → step; Esc → ends.
9. Slideshow, Num0 (Full) → fit (not a slideshow key).
10. Split/list, image, Space → quick preview opens; Space/Esc → closes.
11. Quick preview, hold Space → opens once, stays. Hold Esc → closes, viewer state untouched.
12. Quick preview, Right/Down → next file (icons: Down by row). Two selected, Right → nothing.
13. Quick preview, 3 selected, Delete → closes, nothing deleted. 1 selected, Delete → file recycled (list).
14. Quick preview, F2 → closes and rename box opens. Enter → closes, file opens.
15. Quick preview, Ctrl+T → new tab.
16. Split/list, typing "my f" within 900 ms → Space is part of the name.
17. Split/list, video playing, Space → pause/play, no preview. Typing ahead → types.
18. Split/list, video, K / Right / M → not media keys (type-ahead; Right is list navigation).
19. Split, viewer focused, video, Right → +5 s; Left → -5 s; Ctrl+Right → next file; F → Full.
20. Split, viewer focused, image, Left/Right → not consumed; Esc → not consumed by viewer.
21. Full, image, Right/Left → step. 0 or Num0 → fit; 1 or Num1 → 100%; Add/Subtract → zoom.
22. Full, F → fullscreen; F again → Full. F11 same.
23. Full (not fullscreen), T → frameless toggles (saved). Split, T → not consumed.
24. Full, Alt+Left or BrowserBack → leave viewer, folder unchanged. Split, Alt+Left → back a folder.
25. Fullscreen, Esc tapped twice → Full, then Split.
26. Full, Ctrl+Num1 → nothing (not tab 1). Ctrl+1 → tab 1.
27. Full, image, Ctrl+C → copies image. No picture/text selection → list/file copy path as today.
28. Full, PDF, Up/Down/PageUp/Space, Home or End → scroll; Ctrl+A → select page text.
29. PDF, sidebar focused, Down/Space/Enter → sidebar's, not scroll or play.
30. PDF, find open, viewer focused, F3 / Shift+F3 → next/previous; Esc → closes find, stays Full.
31. PDF, viewer focused (Split), Ctrl+F → PDF find. List focused → Explorer search box.
32. PDF find box, Ctrl+F (Full) → refocus find. F5 → refresh folder.
33. PDF with mark selected, Delete / Shift+Delete / Backspace → mark deleted, file kept.
34. Redact tool on, nothing selected, Delete → note only.
35. PDF mark tool + selection, Esc, Esc → tool drops, then selection.
36. Fillable form, viewer focused, Ctrl+Z / Alt+Z with nothing to undo → consumed, no file undo. List focused → file undo.
37. Form text field, typed, Ctrl+Z → box undo; fresh field, Ctrl+Z → form undo.
38. Form field, Delete / letters / F11 → the field's (F11 does nothing). Ctrl+S → save.
39. Form tick box, Space → toggles it.
40. PDF note box, Enter → commit; Esc → drop; Shift+Enter → not commit.
41. PDF password box, Esc → clears, keys back; window doesn't leave the viewer (Split).
42. Rename box, Delete/letters/Ctrl+C/Ctrl+Z → box only. Enter/Esc → commit/cancel.
43. Rename box, Alt+Enter → not list properties. F5 → refresh.
44. Search box, AltGr+E (Ctrl+Alt+E) → types, no shortcut. Ctrl+E → refocus search. Alt+D → address.
45. Search box, Ctrl+Alt+<sort hotkey> → nothing. List focused → sorts.
46. Address box, Esc → leaves edit, list focused; a file-pick window stays open.
47. File-pick window, list focused, Esc → closes; Full → first Esc leaves viewer.
48. Tiled, viewer tile, Esc → back to folder; folder tile, Esc → tile closes. Hold Esc → one step only.
49. Tiled, viewer tile with PDF find open, Esc → closes find only.
50. Tiled, folder tile, F11 → window fullscreen.
51. Tiled, Ctrl+Tab / Ctrl+2 → cycle / pick tiles. Space in list → no quick preview.
52. Full window, Ctrl+Shift+Left → snap; in a text box → word select.
53. List, Backspace → up; Enter → open; Alt+Enter → properties; Ctrl+Shift+N → new folder.
54. List, F2 with 1 selected → inline; with 3 → batch rename.
55. Hub, Ctrl+F / Ctrl+E / F1 → search / search / help, even from another page's box.
56. Hub results, Ctrl+Enter → open containing folder. Space → type-ahead. Esc with search text → cleared.
57. Hub search box, Enter → results focused; Alt+Down → history.
58. Springboard, Esc → hides (even with text). Results list, letter → focus returns to box.
59. Classic, Esc with text → clears; again → closes.
60. Classic passive, letters/Back/Down/Enter → same as active; Ctrl+C → goes to the taskbar, not the menu.
61. Shortcuts page recording, Ctrl+W → recorded, no tab closes. Esc → cancel.
62. Sort options hotkey box, Enter → becomes the hotkey (dialog stays).
63. PDF page manager, Delete/Ctrl+Z/R → delete/undo/rotate; Esc mid-drag → drag ends, window stays.
64. FileHub in front, another program registers Ctrl+T/F5 globally → FileHub gets it. Bare F11 too. A bare letter or Space → not taken.
65. Win+E / hub chord → FileHub's action, not Windows' or another program's. Held: raised again on every autorepeat (B14).

## 4. Looks like a bug or unclear (from reading; not decided, not reproduced)

- **B1** Held Esc outside tiles: media/PdfScroll handling doesn't set `_escUsed`, so autorepeat keeps going (fullscreen → Full → Split, or closes find then leaves). Markup Esc (step 6) runs before the repeat check, so it also steps through drag/tool/selection.
- **B2** Rebinding a non-Global shortcut (`ShortcutsPage.Saved`) or sort hotkeys (`ExplorerPane.Toolbar.cs:211`) doesn't call `ApplySettings`, so the hook's app-key list is stale until something else does.
- **B3** Hub Ctrl+F/Ctrl+E don't exclude Alt: AltGr+E (€) or AltGr+F in a Hub text box jumps to search. These and F1 ignore Hub → Shortcuts.
- **B4** Checksums window: Close is `IsCancel` with no Click handler and is shown non-modal, so Close/Esc look like they do nothing (`ChecksumWindow.cs:67`).
- **B5** Video crop: Space isn't swallowed by crop, so MediaKey can use it as play/pause instead of the focused crop-bar button.
- **B6** Tiled, viewer tile: Esc while dragging a divider is taken by the media step (K:92), so the drag isn't cancelled. A focused divider's arrows likewise lose to viewer stepping.
- **B7** Text boxes: Alt+Z undoes a **file** operation (only Ctrl undo is excluded); Ctrl+Shift+Up/Down collapse groups; F2/F5 etc. act during rename.
- **B8** Numpad digits don't work for Ctrl+1-9 or in crop/slideshow/preview.
- **B9** Type-ahead: repeating a letter searches "aa" instead of cycling; a second char restarts from the top.
- **B10** Passive Classic menu: AltGr characters aren't captured (Ctrl+Alt held), no dead keys.
- **B11** Full window, text box focused, Alt+Left: becomes `viewerleave`, skips media, runs as an unknown pane command: swallowed, nothing happens.
- **B12** Quick preview focused (clicked): Delete/F2 have no list in the route; markup/undo/find steps look at the side pane's viewer, not the preview's.
- **B13** Springboard list, letter → focus moves on KeyDown; whether that first letter lands in the box is unverified. Numpad and punctuation don't move focus.
- **B14** Hook chords have no repeat guard (the `RegisterHotKey` fallback has `MOD_NOREPEAT`): a held Win+E, hub or start chord raises its action again on every autorepeat.

## 5. Test hooks (need `--test`; `App.TestHooks.cs`, `docs/notes/testing.md`)

| Hook | Drives | Misses |
|---|---|---|
|`--viewer key <g> [viewer\|list]` (:110)|QuickPreviewKey → snap Esc → tile Esc → MarkupKey → MediaKey → list quick preview|a **copy** of the order: no subtitle step, typing rules, bound window keys, back→leave, PdfUndo/Find, held Esc, sort, pick. A dispatcher must keep this hook on the real path|
|`--viewer press <Key>` (:120)|real PreviewKeyDown from the media pane through the window handler|no modifiers (reads the real keyboard: a held key pollutes it), no IsRepeat, no focus, list handler not on route, no KeyDown/TextInput|
|`--viewer type <text>` (:124)|PreviewTextInput (subtitle search)||
|`--viewer listtype <text>` (:132)|list type-ahead||
|`--window-command <id>`, `--pane-command <cmd>`|`RunShortcut` / `Execute`|bypass key matching|
|`--click`, `--set-text`, `--address`, `--viewer crop/slideshow/pdf …`, `--viewer-state`, `--snap`|commands and state|Click ≠ Enter/Esc; no box key handlers|
|`--selftest` (`Core/SelfTest.cs:213-215,420`)|shortcut ids/defaults unique|no routing checks|

Unreachable without real input (test PC): the hook, global hotkeys, app-key takeover, Start capture (not installed in test copies); modifiers and AltGr; IsRepeat; text-box/focus-dependent rules; Hub, Start, strip, flyout and dialog key handlers; IsDefault/IsCancel. A pure "gesture + state → action" function in the dispatcher could be covered by `--selftest`.

**Don't start shortcut recording in a test copy:** `App.RecordShortcut` (`App.xaml.cs:288`) installs the hook even in test mode.
