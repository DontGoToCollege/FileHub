# One key per action (approved and built 2026-12-28; the table is now `Core\Keys\AreaKeys.cs`)

## The rules (approved)
1. One key per action per area. The plain press, the menu letter and the Alt badge all read it.
2. Areas: File Explorer, picture viewer, video/audio player, PDF viewer (with page manager), File Hub, Start menu, taskbar.
3. Where typing matters, a bare letter still jumps to a name: the key is Ctrl+letter, menu and badge show the letter.
4. Things with no action get leftover letters that never reuse an action's in that area. Action keys work while badges are up.
5. Picture crop is C, copy stays Ctrl+C, no bare D delete in viewers, the left-hand key is the one shown (old keys still work).
6. The video player's on-screen buttons get badges too.

**Reading the tables:** ⇧ = Shift, ^ = Ctrl. In Explorer, Hub and Start a shown **X** means Ctrl+X and **⇧X** means Ctrl+Shift+X. In viewers it is the bare key. "Menu only" = a letter inside the menu, no key outside it. "-" = none.

## Changes you'd notice

**Today's badges come from screen position**, not from the action (that is why Crop is Z, and R and T are the reverse of the R key). After this, a button's badge is its action's key.

Picture viewer
- **C = crop** everywhere (was menu B, badge Z, no plain key). C in the menu used to be Copy; Copy now shows ^C.
- Badges: rotate right **R** (was T), rotate left **⇧R** (was R), previous/next **Z/X** (was D/F), zoom **Q/W** (was G/Q), 100% **1** (was E).
- W is zoom in, so **Open with is ⇧T** (menu was W). Show in folder is **⇧B** (menu was ⇧A).
- Snap left/right show ^⇧Q/^⇧E (menu was Z/X, which step files).

Video and audio
- Menu letters move to the real keys: Pause **K** (was E), Mute **B** (T), Speed stays D, Snap **^⇧Q/^⇧E** (Z/X), Screenshot **S** (C), Crop **R** (B), Show in folder **⇧B** (⇧A), Open with **⇧T** (W), Properties **⇧R** (Q), Back to files **Esc** (F). Subtitles list **G** (S), Audio track list **⇧G** (A).

PDF
- Menu: Underline **V** (was R, which rotates), Strikethrough **⇧V** (T), Find **^F** (F, which is Full window), Print **^R** (⇧R), Properties **⇧Q** (Q, zoom out), Save **^S** (S), Undo/Redo **^Z/^⇧Z** (Z/⇧Z), Copy **^C**, Select all **^A**, Delete markup **Del** (D).

Explorer (clashes settled)
- **^E = Open** (it was a second search-box key; ^F stays).
- **W**: ^W closes a tab, so Open with is **⇧Q** and Open in new window is **⇧R** (same as New window).
- **R**: Rename is **R**; Refresh shows **F5**.
- **A**: ^A is Select all, so Show in Windows Explorer is **⇧A**; Sort by becomes a leftover letter.
- **T**: ^T is New tab, so Terminal is **G**; Group by and Colour tag take leftover letters.
- **Z**: ^Z is Undo, so Compress is **B**.
- **F**: ^F is the search box, so Search in Hub is **⇧G** and New folder is **⇧F**.
- **Badges on files, folders and drives become two keys starting with a right-hand letter** (H, J, K...), because every left-hand letter is an action (rule 4).

## File Explorer (list, tree, toolbar, tabs, menus)
Today's badges are the ones in a 1400x900 window; they move when the content changes.

| Action | Plain key today | Menu today | Badge today | PROPOSED |
|---|---|---|---|---|
| Open | Enter, Alt+E | E | - | **E** (Enter, Alt+E) |
| Open in new tab | - | ⇧E | - | **⇧E** |
| New window / Open in new window | ^N, ^⇧R | W | - | **⇧R** (^N) |
| Open with | - | W | - | **⇧Q** |
| Open in Terminal | - | T | Y | **G** |
| Search in Hub | - | F | - | **⇧G** |
| Cut / Copy | ^X / ^C | X / C | J / K | **X / C** |
| Paste, Paste into folder | ^V | V | L | **V** |
| Rename | F2 | R | H | **R** (F2) |
| Delete (recycle) | Del, ^D | D | U | **D** (Del) |
| Delete for good | ⇧Del, ⇧Alt+D | D (bin) | - | **⇧Alt+D** (⇧Del); in the bin D |
| Select all | ^A | - | - | **A** |
| Compress to zip | - | Z | - | **B** |
| Copy as path | ^⇧C | ⇧C | - | **⇧C** |
| Show in Windows Explorer | - | A | - | **⇧A** |
| Pin / unpin Start | - | ⇧S | - | **⇧S** |
| Properties | Alt+Enter, Alt+Q | Q | - | **Q** (Alt+Enter, Alt+Q) |
| Undo / Redo | ^Z, Alt+Z / ^Y, ^⇧Z | - | - | **Z / ⇧Z** (Alt+Z, ^Y) |
| New folder | ^⇧N, ^⇧F | F (in New) | - | **⇧F** (^⇧N) |
| New tab / Close tab / Reopen | ^T / ^W / ^⇧T | - | D / S / - | **T / W / ⇧T** |
| Search box | ^F, ^E | - | 4 | **F** |
| Address bar | ^L, Alt+D | - | W | **Alt+D** (^L) |
| Back / Forward / Up | Alt+arrows, Alt+A/S/W | - | - / - / G | **Alt+A / S / W** |
| Refresh | F5 | R | Q | **F5** |
| Preview pane / Dual pane | Alt+P, Alt+V / ^⇧D | - | 8 / F | **Alt+V / ⇧D** |
| Quick preview | Space | - | - | Space |
| Tabs 1-9 | ^1-9, Alt+1-4 (6-9) | - | - | **1-9** |
| Views (icons, list, details) | ^⇧1-6, ^⇧` | 1-5, D | - | **⇧1-⇧5, ⇧`** |
| Next / previous tab | ^Tab / ^⇧Tab | - | - | unchanged |
| Collapse / expand groups | ^⇧Up/Down, ^⇧W/X | C / E | - | **⇧W / ⇧X** |
| Compare panes | ⇧F2 | B | - | **⇧F2** |
| Sort by field, order | ^Alt+1-6; ^Alt+PgUp/Dn, ^Alt+Q/A | 1-5, Q; A/D | - | Sort by menu shows **1-6, Q, A** (the ^Alt keys) |
| Menu only: Compress to 7z / with password | - | 1 / 2 | - | leftover |
| Menu only: Checksums, Context menu..., Show more options | - | ⇧Q, ⇧X, ⇧W | - | leftover |
| Menu only: Find duplicates, Space map | - | ⇧D, ⇧F | - | leftover |
| Menu only: Crop, Convert to, Extract | - | B, F, X | - | leftover |
| Menu only: Restore, Restore all, Empty bin, New text file, Import, Save to folder | - | E, ⇧E, B, T, name | - | leftover |
| Submenus: New, View, Sort by, Group by, Copy/Send, Colour tag, Set view/sort/group | - | W, E, A, G, S, G, ⇧V/⇧A/⇧G | New 5, Sort I, Group O, View P | leftover; toolbar button and submenu show the same one |
| History, Settings, Recycle Bin, Nav pane, Hub buttons | - | - | N, M, 6, 7, 9A | leftover |
| Breadcrumbs, tree, rows, column headers, index toggles, Windows and custom entries, favourites, tags | - | name, 1-5 | various | leftover |

## Picture viewer
Menu letters here are from the code (this menu can't be opened in test mode).

| Action | Plain key today | Menu today | Badge today | PROPOSED |
|---|---|---|---|---|
| Previous / Next file | Left, Z / Right, X | - | D / F | **Z / X** (arrows) |
| Zoom out / in | -, Q / +, W | - | G / Q | **Q / W** (-, +) |
| Fit / 100% | 0, ` / 1 | - | W / E | **` / 1** (0) |
| Rotate right / left | R / ⇧R | R / ⇧R | T / R | **R / ⇧R** |
| Crop | - | B | Z | **C** |
| Flip horizontally / vertically | ^;, ⇧G / ^', ⇧V | - | X / C | **⇧G / ⇧V** (^; ^') |
| Picture info (two buttons) | I, ⇧Q | - | S, V | **⇧Q** (I) |
| Copy image | ^C | C | B | **^C** |
| Open with | - | W | 1 | **⇧T** |
| Show in folder | - | ⇧A | 2 | **⇧B** |
| Slideshow | P, G | ⇧S | - | **G** (P) |
| Full window (header button) | F | - | - | **F** |
| Fullscreen | F11, ⇧F | - | 3 | **⇧F** (F11) |
| Frameless | T | - | - | **T** |
| Back to files (two buttons) | Esc; Alt+Left in full | - | A, 4 | **Esc** |
| Snap left / right | ^⇧Left, ^⇧Q / ^⇧Right, ^⇧E | Z / X | - | **^⇧Q / ^⇧E** |
| Show/hide controls | H, ⇧C | - | - | **⇧C** (H) |
| Crop mode: Save / Cancel | Enter / Esc | - | F / G | **Enter / Esc** |
| Crop mode: keep original; Time per picture; slideshow seconds | - | -, ⇧T, 1-4 | D | leftover |

## Video and audio player
On-screen video buttons have no badges today. Audio has WPF buttons.

| Action | Plain key today | Menu today | Badge today (audio) | PROPOSED |
|---|---|---|---|---|
| Play / pause | Space, K | E | F | **K** (Space) |
| Mute | M, B | T | Q | **B** (M) |
| Back / forward 5 s | Left, Z / Right, X | - | - | **Z / X** |
| Back / forward 10 s | J, ⇧Z / L, ⇧X | - | - | **⇧Z / ⇧X** |
| Previous / next file | ^Left, ⇧A / ^Right, ⇧D | - | D / G | **⇧A / ⇧D** |
| Volume up / down (slider) | Up, W / Down, Q | - | W | **W / Q** |
| Frame forward / back | ., E / ,, ⇧E | - | - | **E / ⇧E** |
| Faster / slower | ], ⇧W / [, ⇧S | - | - | **⇧W / ⇧S** |
| Subtitles on/off | C | - | - | **C** |
| Next subtitle / audio track | V / A | - | - | **V / A** |
| Screenshot | S | C | - | **S** |
| Crop | - | B | - | **R** |
| Open with / Show in folder | - | W / ⇧A | - | **⇧T / ⇧B** |
| Properties (Windows) | - (only in the list) | Q | - | **⇧R** |
| Info panel | I, ⇧Q | - | - | **⇧Q** |
| Full window / Fullscreen / Frameless | F / F11, ⇧F / T | F (as Back to files), ⇧F | - | **F / ⇧F / T** |
| Back to files | Esc | F | A | **Esc** |
| Snap left / right | ^⇧Q / ^⇧E (and arrows) | Z / X | - | **^⇧Q / ^⇧E** |
| Show/hide controls | H, ⇧C | - | - | **⇧C** |
| Submenus: Subtitles, Audio track, Speed (their lists take 1-5) | - | S, A, D | - | menu only **G, ⇧G, D** |
| Loop, video tracks, editions, seek slider | - | - | E (loop), S (seek) | leftover |

## PDF viewer and page manager
Menu letters are from the code (not opened live).

| Action | Plain key today | Menu today | Badge today | PROPOSED |
|---|---|---|---|---|
| Previous / next file | Left, Z / Right, X | - | - | **Z / X** |
| Zoom out / in / 100% | -, Q / +, W / 1 | - | Q / E / W | **Q / W / 1** |
| Fit width / page | 0, ` / 9, ⇧` | - | R / T | **` / ⇧`** |
| Rotate right / left | R / ⇧R | - | X / Z | **R / ⇧R** |
| Find; next / previous / close | ^F; F3 / ⇧F3 / Esc | F | C; K / J / L | **^F; F3 / ⇧F3 / Esc** |
| Markup tools | E | E | V | **E** |
| Highlight / Underline / Strikethrough | - | G / R / T | 5 / J / K | **G / V / ⇧V** |
| Edit note text | - | ⇧E | - | **⇧E** |
| Delete markup (button and entry) | Del, ^D | D | - | **Del** (^D) |
| Copy text / Select all / Copy link | ^C / ^A / - | C / A / ⇧C | - | **^C / ^A / ⇧C** |
| Save / Save as | ^S / ^⇧S | S / - | - / 3 | **^S / ^⇧S** |
| Undo / Redo | ^Z, Alt+Z / ^Y, ^⇧Z | Z / ⇧Z | - | **^Z / ^⇧Z** |
| Print | ^P, ^R | ⇧R | 1 | **^R** (^P) |
| Properties (two buttons) | I, ⇧Q | Q | 2, (header) | **⇧Q** (I) |
| Full window / Fullscreen / Frameless / Back | F / ⇧F, F11 / T / Esc | - | - / - / - / A | **F / ⇧F / T / Esc** |
| Sidebar, page box, Pages, Flatten, Reduce, Comments, New signature, other markup tools and colours, save-bar buttons | - | name | F, G, B, 4, 8, 7, others | leftover |
| Page manager: rotate / left | R / ⇧R | - | - | **R / ⇧R** |
| Page manager: delete, select all, undo, redo, close | Del, ^D; ^A; ^Z; ^Y; Esc | - | G (Cancel) | **Del; ^A; ^Z; ^⇧Z; Esc** |
| Page manager: Save as | - | - | F | **^⇧S** |
| Page manager: Insert, Picture, Blank, Split, pages | - | - | A, S, D, W, E... | leftover |

## File Hub
| Action | Plain key today | Menu today | Badge today | PROPOSED |
|---|---|---|---|---|
| Search box | ^F, ^E | - | 2 | **F** |
| Search help | F1 | - | - | **F1** |
| Clear search | Esc | - | 3 | **Esc** |
| Open the result's folder | ^Enter, ^⇧E | F (from its name) | - | **⇧E** (^Enter) |
| Results: open, cut, copy, paste, rename, delete, properties, copy path | as Explorer today | as Explorer | - | **as Explorer above** |
| Result menu's other entries, Tools and History menus, pages, filter chips, view and sort toggles, column headers, rows | - | name | 1-9, A-Z, 0A... | leftover |
| Settings search results: open / back | Enter / Esc | - | - | Enter / Esc |

## Start menu (Springboard and Classic)
Menu letters are from the code (not opened live).

| Action | Plain key today | Menu today | Badge today | PROPOSED |
|---|---|---|---|---|
| Open | Enter | E | - | **E** (Enter) |
| Open file location | - | ⇧A | - | **⇧A** |
| Pin / unpin | - | ⇧S | - | **⇧S** |
| Copy / Copy path / Terminal | - | C / ⇧C / T | - | **C / ⇧C / G** |
| Close, move in the list | Esc, Up | - | - | unchanged |
| Run as administrator, Remove, Move, Power entries, settings, All apps, folder buttons, Settings, Power, tiles | - | name | A, S, D... by position | leftover |

## Taskbar (only while it has the keys; bare letters)
Menu letters are from the code (not opened live).

| Action | Plain key today | Menu today | Badge today | PROPOSED |
|---|---|---|---|---|
| Restore / Minimize / Maximize | - | E / Z / A | - | **E / Z / A** |
| Close window | Del | C | - | **C** (Del) |
| Close all windows | - | C | - | **⇧C** |
| Pin / unpin taskbar | - | T / F | - | **⇧S** |
| Task Manager / Show the desktop / Taskbar settings | - | name | - | **T / D / S** |
| Move, first, last, press, menus, leave | arrows, Home, End, Enter/Space, Apps, ⇧Apps, Esc | - | - | unchanged |
| Jump list entries, bar settings, pins and window buttons | - | name | position | leftover |

## What can't follow rule 1
- **Esc, Enter, Space, arrows, Tab** belong to the menu or badges while they're up (Esc closes, Enter presses the focused entry). Buttons show the key's name; Back to files takes Esc twice from badges.
- **Explorer menu entries marked "menu only":** no sensible free Ctrl key. Explorer's **Crop** entry can't be C (that is Copy there).
- **Lists** (tracks, favourites, tags, saved searches, jump lists) and **third-party Windows entries** have no action.
- **Win, Win+E and other global keys, Windows' own dialogs** are outside FileHub's areas.

## Buttons and entries with no action id today (the check needs one each)
- **Explorer:** New, Sort, Group, View, History, Settings, Terminal, Recycle Bin, Nav pane, Hub, quick preview Close, index toggles; menu entries Open in new tab/window, Open with, Terminal, Search in Hub, Copy/Send, Compress (3), Show in Windows Explorer, Pin, Colour tag, Checksums, Find duplicates, Space map, Context menu, Show more options, Crop, Convert, Extract, Restore, Restore all, Empty bin, New text file, Import, Save to folder, Set view/sort/group, View options entries. (Menus name these, but no key action does.)
- **Picture:** Crop, Open with, Show in folder, Back to files, crop bar (Save, Cancel, keep original, turn), Time per picture.
- **Video/audio:** every on-screen video button, audio Previous/Play/Next/Mute/Loop/sliders, Properties, Show in folder, Open with, Crop, the three submenus.
- **PDF:** sidebar, page box, Pages, Flatten, Reduce, Comments, every markup tool and colour, New signature, Edit text, Copy link, save-bar buttons, find bar buttons, every page manager button.
- **Hub, Start, taskbar:** "Open containing folder" (its menu entry isn't tied to the Ctrl+Enter action), every button and menu entry in the "leftover" rows, and Restore, Minimize, Maximize, Close all, pin, Task Manager, Show desktop, Taskbar settings.

## Build notes
**Single source:** `Core\Keys\ActionTable`, one row per action per area: id, label, keys (rebindable through `Shortcuts`), with one function `Shown(area, id)` (the left-hand key). Readers:
- `Resolver` (plain press), as now.
- `MenuKeys`: an entry's letter is `Shown` with Ctrl dropped in typing areas. `MenuLetters.Usual` goes; its name-based picking stays for leftovers only, skipping the area's action letters. `General.MenuLetters` has no UI; drop it.
- `KeyTips`: every control names its action (`KeyDispatcher.TipKey`, already on some buttons); its badge is `Shown`. Others get leftover codes. Badges must also show and accept ^, ⇧, F-keys and `. Two buttons of one action share a badge.
- Tooltips and `Mpv.UoscConf` (its "Fullscreen (key)" text). uosc needs a small addition to draw badges FileHub sends it; FileHub keeps taking the keys.

**Watch:** an owner's rebind must win over any new default, first keys too (today only second keys step back). Audit `SetAppKeys` for the new Ctrl keys. Explorer's Ctrl keys must not act from text boxes (already the rule).

**Release check** (app test `tools\tests\one-key-app.ps1` in `checks.json`, plus self-test):
- Self-test: per area no two actions share a key; every shown key can be typed as a badge or is on the exceptions list.
- App test, per area: tap Alt and log each badge with its action id (`Z=Button Crop [viewercrop]`); dump each menu (`--menu open` needs picture, PDF, Hub, Start and taskbar variants); `--press` each key and read `Keys: k -> place -> id`. Fail when button, menu and key differ, or a button or entry has no id and isn't on the leftover list.
- `.claude\checks.json`: a toolbar `Button` without `TipKey`, or a `MenuItem` without `.Id`.

## Changed by the owner (0.3.263)
- Lists that vary, and "Choose folder" in Copy and Send, are numbered in menus even where a digit is an action's key outside them.
- Any menu entry can have its own key (`General.MenuKeys`, by `MenuCatalog.KeyFor`): it wins over rule 1 inside menus only.
- The `ActionTable`'s "=" keys can be moved (`General.FixedKeys`): the surface is still told the default key. Not `ActionTable.Unchangeable`.

## Built differently from the table above
- **PDF, ⇧C** copies the link under the pointer and does nothing else; only **H** shows or hides the controls there.
- **Video, seek and the next file:** the video area has no Z/X "previous/next file" (Z/X seek there, ⇧A/⇧D step files).
- **Menu letters of entries with no action** are not the plan's examples (New 5, Sort I...): they come from the name,
  from letters no action of the area uses, right-hand ones too. New opens with the letter it shows; in it, Folder is ⇧F.
- **Start menu:** Open with (⇧Q) and Properties (Q) are actions there too, since its results have those entries.
- **Ctrl+N** still opens the folder shown; **Ctrl+Shift+R** opens the folder picked in the list, as its menu entry does.
- **A grouped taskbar button** is several windows, so Restore, Minimize, Maximize and Close do nothing on it (pick one in
  the preview, or ⇧C for all). C closes the outlined window also where its menu only offers Close all.
- **Badges:** while the viewer has the keys (or fills the window) the Explorer's own buttons get leftover letters, and
  the other pane's buttons too. uosc's speed slider and timeline have no badge (they aren't buttons).
- **Pictures' Crop** is also C for an animated picture (it crops as a video does).
- **Explorer badge D is Delete** (it was New tab before): recycled, undone with Ctrl+Z.
- **A clicked preview card** takes Copy, Open with (⇧T) and Show in folder (⇧B) from the keyboard; its other viewer keys do nothing, as they would act on the side pane behind it.
- **Badges up:** a letter badge is pressed by the bare letter only; Shift+W is not W.

## Time it took (2026-12-28)
Goal 3h30 from 10:06. Build 10:07-10:50; joint review 5 min; fixes to 11:33; second fix round to 11:52; release chat
from 11:53, held at 13:36 with 18 of 19 checks passed (about 1h30 running tests, 15 min fixing test scripts); last test
fixed and 19 of 19 passed by 13:50, then held for the cross-chat review.
