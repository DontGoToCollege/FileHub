# Hotkeys: every action reachable, one dispatcher (planned 2026-12-27; built 2026-12-28, stages 1a-5, for 0.3.254)

Goal (owner): everything in FileHub has a key, mostly left-hand, fully rebindable, with no odd combinations just to
avoid clashes, and no bugs from one place's key acting in another. Today's behaviour, which stage 1 must keep, is in
`hotkeys-baseline.md`.

## Settled with the owner (2026-12-27)
- File list: typing a letter still jumps to a name. List actions use Ctrl, Shift or Alt. Menus take bare letters.
- Menu letters are familiar ones (C copy, X cut, V paste, D delete, R rename), otherwise from the item's name.
- Today's right-hand defaults stay; each gets a second left-hand key.
- Key tips: tap Alt (rebindable).
- No two-step chords (the first key would have to wait).

## Model
- **Action**: a stable id, a label, its keys, "repeats while held" (off unless said), a menu letter. A button, a menu
  entry and a key for the same thing are one action. Existing `Shortcuts` ids and `General.Shortcuts` stay, so there is
  **no settings migration**; a new second key is saved as `<id>~2`. Sort hotkeys stay in `Explorer.SortHotkeys` and
  appear as actions `sort.<field>`.
- **Place**: an id, a parent, and two flags. *Wall* (menu, dialog, crop mode, key tips): nothing outside it runs.
  *Typing* (text box, subtitle search): bare, Shift and AltGr keys are text, and the box keeps its own Ctrl+C/X/V/A/Z/Y.
- Tree: `app > explorer > list | tree | viewer > picture | video | audio | pdf > markup`; `app > hub | pdfpages |
  start`; walls hang off whatever opened them. `global` (works anywhere in Windows) stays apart, in the hook.
- The place stack comes from the focused element (an attached property `Keys.Place` on each surface). The window may
  add a place without focus, as today: a viewer that fills the window has the keys.

## Rules (each gets a self-test line)
1. Innermost place wins; the walk stops at a wall.
2. A clash is two actions on one key **in one place**. A child using a parent's key is shown, not warned.
3. An action says "not here" (the key falls on, as Ctrl+C does with no picture) or "greyed" (the key is used up, so
   Delete on a PDF mark can never reach the file).
4. A press belongs to where it started: until release it does nothing elsewhere. Repeats only for seek, volume,
   arrows, zoom, frame step; never for delete or paste. This replaces `_escUsed`.
5. Text shown beside a menu entry or in a tooltip comes from the table, never typed in.
6. The keyboard hook takes from other programs only keys that mean something in the current stack (bare letters never,
   F1-F24 as today), and hands Ctrl/Shift/Alt along with the key instead of the window reading them later.
7. Widget-own keys stay fixed: Enter/Esc/Tab/arrows inside a text box, and a dialog's default and cancel.

## Code shape
- `Core\Keys\`: `ActionTable`, `Places`, `Resolver`. Pure, no WPF: `Resolve(stack, key, mods, repeat)` gives the action
  or nothing, so every place x key is tested headless.
- `UI\Common\KeyDispatcher.cs`: the only WPF glue. Class handlers on `Window` and `ContextMenu`; builds the stack,
  calls the resolver, runs the action, owns the held key. Logs `key -> place -> action` when diagnostics are on.
- Afterwards, a `.claude\checks.json` rule rejects a new `KeyDown` handler outside the dispatcher and the list in rule 7.

## Stages (each built, tested, reviewed and released on its own)
All are risky by the owner's sizes (runs on every key press): builder, reviewer, then a separate releaser.

| Stage | What | Done when |
|---|---|---|
| 1a | Table, places, resolver, dispatcher; move Explorer window, file list, viewer and video keys; per-place clashes in Hub > Shortcuts (fixes six false ones); menu and tooltip key text from the table; hook rule 6 | Baseline cases pass; nothing else behaves differently |
| 1b | Move PDF, quick preview, Hub, Start menus, PDF page manager, taskbar flyouts, Open/Save strip | Same; no key list left in a handler |
| 2 | Menu letters and second left-hand keys; the action's own shortcut also works inside its menu | Every menu entry has an id; no letter twice in one menu level |
| 3 | Key tips: tap Alt, badge every visible control in the current place; new controls are found automatically | Every clickable thing on each surface gets a badge |
| 4 | Surfaces that never take the keyboard (taskbar, thumbnails, Open/Save strip): a global "focus this" action; tray menu; tool windows and dialogs | Each reachable without the mouse |
| 5 | New Shortcuts page: by place, search, "press a key to see what it does", reset per action or place | |

Split a file first, in its own commit, if a stage would push it past 800 lines: `ContextMenuBuilder.cs` (696) before
stage 2, `App.xaml.cs` (698) before 1a, `TaskbarWindow.xaml.cs` (768) before stage 4. New self-tests go in
`Core\SelfTest.Keys.cs` (`SelfTest.cs` is at 715).

## Stage 1a in detail
In this order, so the test is proven on the old code before the code changes:
1. A test-only seam (own commit): handlers read the modifiers and repeat flag through one property instead of
   `Keyboard.Modifiers`, and `--press <chord> [--repeat]` (test mode, `App.TestHooks.cs`) sends a key through the real
   handlers with no real input.
2. `tools\tests\keys-app.ps1` drives the baseline's parity cases through `--press` and passes on today's build, then
   goes into `tools\tests\checks.json` (pass `KEYS: 0 bad`; covers `*/Core/Keys/*`, `*/UI/Common/KeyDispatcher*`,
   `*/UI/Explorer/*Keys*`, `*/Core/Settings/Shortcuts*`, `*/Platform/KeyboardHook*`).
3. Build the dispatcher. The existing `--viewer key` and `--viewer press` hooks go through it too: `--viewer key` runs
   its own copy of the priority order today, so it proves little.
- The self-test "shortcut defaults unique" becomes "unique within a place".
- The test-PC check "Real mouse and keyboard" covers these files too and proves the hook, which `--press` cannot (add:
  Ctrl+C while the window is busy must not arrive as C).
- A test copy must never start shortcut recording: it installs the real hook (`App.RecordShortcut`).
- Read first: `hotkeys-baseline.md`, `docs\notes\explorer.md`, `media-viewer.md`, `testing.md`.

## Deliberate changes from the baseline (name them in the changelog)
- Today a window shortcut beats a viewer key on the same keys; now the innermost place wins. With default keys the
  result is the same (PDF undo, redo and find become viewer actions). Check the owner's own rebinds for overlaps.
- Fixed by the new model: B1 and B14 (held keys, rule 4), B2 (hook list stale after a rebind, rule 6), B6, B11.
- Fixed while moving the code: B3 (AltGr in the Hub), B5 (Space while cropping), B7 (file undo from a text box),
  B12 (focused quick preview), B8 (numpad digits), B4 (Checksums Close button; not a key matter).
- Kept as today unless the owner asks: B9 (type-ahead repeated letter), B10 (passive Classic menu and AltGr), B13
  (check it in 1b; fix if the first letter really is lost).

## Menu letters (proposal; stage 2; the owner may change any)
Left hand only: `1-5 QWERT ASDFG ZXCVB`, plus Shift+letter. One action keeps one letter in every menu.

| Action | Letter | Action | Letter |
|---|---|---|---|
| Open | E | Delete | D |
| Open in new tab | Shift+E | Rename, Rename all | R |
| Open in new window, Open with | W | Refresh (background) | R |
| Cut | X | Copy/Send | S |
| Copy | C | Pin to / unpin from Start | Shift+S |
| Copy as path, Copy folder path | Shift+C | Open in Terminal | T |
| Paste, Paste into folder | V | Search in Hub | F |
| Properties | Q | Convert to (files) | F |
| Crop | B | Compare panes (background) | B |
| Compress to (first; others 1, 2) | Z | Colour tag | G |
| Show in Windows Explorer | A | Group by | G |
| View (background) | E | Set view for this folder and subfolders | Shift+E |
| Sort by (background) | A | Set sort for this folder... | Shift+A |
| New (background) > Folder F, Text T | W | Set group for this folder... | Shift+G |

- A submenu is its own level with its own letters.
- Lists that vary (favourite folders and programs, custom items, drives, tags, tracks) take 1-5, then free letters.
- Third-party Windows entries: a fixed entry keeps a letter assigned by its verb, or its label when it has none; the
  owner can rebind it. Others take free letters in order. FileHub's own letters are handed out first.
- Past the keys available, an entry has none; arrows still reach it.

## Open
- Whether FileHub's takeover can really read Ctrl+S as S when busy (from message ordering; not reproduced).
- WPF menu and popup focus was read from code, not run: stage 1a confirms it with `--press` before relying on it.
- Left-hand keys are saved by letter, so on AZERTY or Dvorak they move; positional binding is not planned.
- Windows' own dialogs, message boxes and the Start button's right-click menu cannot take these keys.

## Run log: baseline (set 2026-12-28 01:00, clock time)
| Stage | Goal | Actual |
|---|---|---|
| 1a | 3h30 (app code 1h15, key tests 45m, running tests 50m, review 30m, release 10m) | 01:10-02:06 (56m), built and tested |
| 1b | 2h30 | 02:09-02:38 (29m) |
| 2 | 2h30 | 02:16-02:51 (35m) |
| 3 | 2h30 | 02:54-03:19 (25m) |
| 4 | 2h | 02:54-03:16 (22m) |
| 5 | 1h30 | 02:09-02:26, merge 02:53-03:00 (24m) |
| All | 14h30 one stage after another | 01:08-04:56 (3h48), released as 0.3.254 |
| Join and review | (inside the stages) | all six joined 03:23; joint review 6m, finishing 31m, done 03:52 |
| Test on the finished build | (inside the stages) | 03:53-04:51 (58m): two new checks proven 34m, full list 15m, the tiled check 9m |
| Release | 10m a stage | 04:51-04:56 (5m) |

The goals assumed one stage at a time with a release each. The owner then chose an unattended overnight run
(2026-12-28 01:08): stages in parallel lanes where the files allow, one grouped release, no approval stops.

The goals foresaw the building and its tests; they didn't foresee how much parallel lanes and one release would save, nor that the
longest stretch left would be the new checks themselves: every failure in the final run was a fault in a test, not in the app.
