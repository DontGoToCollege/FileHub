# Plan: snapping pictures and videos side by side ("snap layout")

Written 2026-12-21 against 0.3.216 (6d47b49). Research only; the spike code was throwaway and is not in the repo.
"Checked" = read in the code or measured. "Expected" = my judgement, to be proven in the phase that says so.

## 1. What you get (plain language)

- In the expanded viewer, hold left click in the middle of a picture or video and drag left or right. A see-through shape shows where it will land. Let go: it snaps there, and the folder it came from opens on the other side.
- Open something in that folder and you have two. Drag either one again for a third, a fourth, and so on. FileHub rearranges and resizes everything each time.
- Every tile is its own thing: own folder, own place in the folder, own zoom, own video, own volume.
- **Esc** on a tile: back to its folder. **Esc again**: that tile closes and the others grow into the space. The ✕ and Ctrl+W close it at once. The other tiles never react.
- Drag the line between two tiles to resize them. With the frame on you see the lines and a slim bar per tile; frameless (T), pictures and videos touch, with nothing between them.

```
2 tiles           3 tiles           4 tiles           6 tiles
┌─────┬─────┐     ┌─────┬─────┐     ┌─────┬─────┐     ┌───┬───┬───┐
│     │     │     │     │  2  │     │  1  │  3  │     │ 1 │ 3 │ 5 │
│  1  │  2  │     │  1  ├─────┤     ├─────┼─────┤     ├───┼───┼───┤
│     │     │     │     │  3  │     │  2  │  4  │     │ 2 │ 4 │ 6 │
└─────┴─────┘     └─────┴─────┘     └─────┴─────┘     └───┴───┴───┘
```
5 = 1 | 2 over 3 | 4 over 5. 9 = 3×3. On an upright monitor the same picture turned a quarter.

## 2. Recommendation

**One tile = one FileHub tab, shown by the `ExplorerPane` we already have, in a flat panel that never moves a pane to another parent.** One mpv per tile that plays a video.

| | Reuse `ExplorerPane` per tile (**chosen**) | New light "tile" control |
|---|---|---|
| Navigation, selection, sort, groups, rename, right-click, sleeping drives, search | already there | rebuilt, or `FileListControl` + a second copy of ~1,000 lines of `ExplorerPane` logic |
| Viewer ⇄ list, next/previous order, prefetch, the media keys | already there (`SetViewerState`, `StepMedia`, `MediaNeighbor`) | rewired |
| Shell Windows, test hooks, window title | follow `ActivePane` today, keep working | new paths |
| "Closes the tab", Ctrl+Shift+T brings it back | free (`CloseTab`, `_closed`) | new |
| What it drags in | nav tree, command bar, status bar (hidden, but built), a 5 s drive-sleep timer, 5 static event subscriptions (dropped on Unloaded: checked) | nothing |
| Cost | same as opening a tab (not measured; phase 2 gate: < 150 ms to add a tile) | less |

Checked facts this rests on:
- Dual pane already shows two tabs' panes at once with one active (`PaneFocused`, `SetActive`). Snap layout is that, for N.
- `VideoHost`/`MpvPlayer` are per-instance; only `ExplorerWindow.Video` and `MediaPane.ClaimHost` make it "one per window". All mpvs share one resize thread that keeps the latest size per host, one kill-on-close job, and `KillAll`.
- When another pane takes the player, `LostVideo` leaves a thumbnail and a Play button that resumes at the same place. **That is the ready-made answer for "past the limit".**
- Taking a pane out of the visual tree is what stops and reloads a video (`MediaPane.Unloaded` → `Release`). So tiles must be arranged by numbers, never re-parented. Today's `Host`/`Host2` grid can't do more than two; a small custom `Panel` replaces it.

### Layout rule (plain numbers, in the self-test)
Tiles are an ordered list. Columns = ⌈√n⌉, tiles spread evenly top to bottom, extra ones in the right-hand columns. Swap the axes when the window is taller than wide. This gives 16:9 content near its largest size: with 3 tiles on 1920×1080 every video is 960×540; three plain columns would give 640×360.
Each column has a width share and each tile a height share (dividers change them). Adding or closing a tile makes the shares even again. Edges are rounded to whole pixels from one running total, so neighbours never leave a 1 px gap.
Smallest tile 240×160 DIP: if a new tile would go below that, no drop shape appears and a short note says the window is full. No other limit on tiles.

### The gesture, next to what exists

| Press starts… | Today (unchanged) | New |
|---|---|---|
| left/right edge zone (~15%) | swipe to previous/next, arrow click | nothing new |
| middle, released without moving 5 px | video: pause; twice: Full window / zoom | nothing new |
| middle, moved ≥ 24 DIP | picture that fits: nothing. Video: nothing useful | **snap drag** |
| middle of a zoomed picture (bigger than the tile) | pans | still pans; snap it by its bar, with **Alt+drag**, or the keys |
| video's bottom controls, volume strip, an open video menu (`user-data/uosc/menu/type`, must be observed) | uosc's | nothing new |
| top 32 px in frameless | moves the window | nothing new |

- Only in Full window and fullscreen, not in the side pane.
- **Where you let go decides:** left third of its own tile → it goes there, its folder follows it in the order; right third → folder first, then it; the middle → nothing happens; over **another tile** → the two swap places. With one tile open, its own tile is the whole window, which is exactly your example.
- The drop shape is drawn from the real resulting layout (this tile strong, the new folder faint), so it never lies about where things land.
- Esc, right-click, losing the mouse (`WM_CAPTURECHANGED`), or the tile's file changing cancels it.
- The shape can't be WPF inside the window (mpv's window covers it). It is a click-through overlay window like `EdgeArrowWindow`, whose window setup moves into a shared `OverlayWindow` base. It only fades and jumps, it never animates its size.
- The video itself stays put and keeps playing during the drag.

## 3. Rules per tile

- **Active tile** = last one clicked (or Ctrl+Tab). All keys go there. Framed: accent line on its bar. Frameless: no mark. The window title follows the active tile's folder (AutoHotkey rule kept); the caption names its file.
- **Esc:** text box or rename first (as today) → viewer to folder → closes the tile. A held-down Esc counts once (`e.IsRepeat`), so it can't close everything. With one tile left everything is as today: Esc never closes the last one. A tile still showing its folder when it's the last one becomes the normal window with tabs.
- **In fullscreen or frameless, with 2+ tiles, Esc still means the tile.** F11 leaves fullscreen, T leaves frameless.
- **Closing = closing its tab.** Ctrl+Shift+T brings the tab back (as a tile while the layout is open). Tabs that weren't in the layout wait in the hidden tab strip.
- **Keys while tiled:** Ctrl+W close tile; Ctrl+Tab and Ctrl+1…9 go to a tile; Ctrl+T adds a folder tile; the dual-pane toggle does nothing; F, F11, T act on the window; all other viewer keys on the active tile.
- **New folder tile:** same folder, view and sort (saved per folder already), scrolled to and selecting the file you dragged. From search results: the file's own folder. Shows back/up/address/search; no nav tree, command bar or status bar. Indexing status stays off tiles, like the rest of the status line.
- **Preview-pane setting:** a tile never opens or changes the side pane (`ShowPreviewPane` is written by `SetViewerState` today and read on `Loaded`: both need a tile check).
- **Double-click in a folder tile** always opens pictures and videos in that tile, even with "Open pictures and videos in FileHub" off. Other files open as today; edit-first pictures (PSD…) still go to their app.
- **Folders opened from outside** while the only window is tiled get a new window, so nothing breaks up the layout.
- **Tearing off, reopening at start:** a tile can't be torn off in this version. The layout isn't remembered; its folders come back as tabs.
- **Deleted while shown:** if the file is really gone 300 ms later, the tile goes to its folder (today it would show an empty "Select a file" page; stepping clears the selection for a moment, hence the wait).

## 4. What several videos cost (measured)

Main PC: i5-12600KF, 32 GB, RTX 3060, driver as installed. FileHub's own mpv, FileHub's command line and uosc, windows off-screen at −32000 sharing 1920×1080, `--ao=null`, 8 s each. The test never held the foreground (0 of ~750 samples per run).

| Videos | mpv memory | mpv CPU (whole PC) | GPU decoder | GPU memory | Dropped | All playing after |
|---|---|---|---|---|---|---|
| 1 × 1080p30 | 180 MB | 0.4% | 12% | 140 MB | 0 | 0.33 s |
| 2 × 1080p30 | 401 MB | 0.8% | 20% | 283 MB | 0 | 0.38 s |
| 4 × 1080p30 | 782 MB | 1.7% | 33% | 543 MB | 0 | 0.48 s |
| 6 × 1080p30 | 1.1 GB | 2.5% | 49% | 761 MB | 0 | 0.64 s |
| 9 × 1080p30 | 1.7 GB | 3.3% | 61% | 1.1 GB | 0 | 0.81 s |
| 9 × 1080p30, all paused | 1.6 GB | 0.0% | 0% | 1.1 GB | – | – |
| 9 × 1080p60 | 1.8 GB | 4.5% | 68% | 1.1 GB | 0 | 0.73 s |
| 2 × 4K60 10-bit | 0.9 GB | 1.5% | 61% | 1.6 GB | 0 | 0.51 s |
| 4 × 4K60 10-bit | 1.7 GB | 2.7% | 65% | 3.2 GB | 0 | 0.52 s |
| **6 × 4K60 10-bit** | 2.8 GB | **32%** | **96%** | 4.7 GB | **1,169 frames** | 0.63 s |

Also: resizing 4 playing videos 60 times a second cost 1% more CPU and dropped nothing. Reading all their status messages (what FileHub does) cost at most 12% of one core (9 × 60 fps). Quitting all nine took 0.26 s. The decoder percentage isn't linear (the card changes its clock).
Not measured: with sound devices open, HDR, the owner's other (AMD) PC, FileHub's own memory per tile.

**So:** ordinary videos are fine up to nine at once; the first thing to give out is decoding many 4K60 files. Recommended:
1. At most **9 mpv players per window**. A tenth video takes the player of the tile used longest ago, which shows its thumbnail and a Play button (existing `LostVideo`). Tiles themselves aren't limited.
2. If the players together drop > 30 frames a second for 3 s, pause the playing tile used longest ago and say so on it. Repeat if needed. (Lowering quality doesn't help: the decoder still decodes the full file.)
3. Paused tiles cost no CPU, only memory (~175 MB + ~125 MB on the card), so nothing else is needed.

## 5. Phases (one release each)

Every phase: zero warnings, `--selftest` passes, no new `stall-*.txt`, no foreground change in test mode, notes added to `docs\notes\media-viewer.md`, `tools\map.ps1` rerun.
Token sizes are rough guesses for one subagent, from the amount of code to read and change.

### Phase 1. Groundwork: split the big files, one panel for all panes (~200k)
- **You see:** nothing new. Dual pane works as before.
- **Commit A (move only, builds between steps):** `MediaPane.xaml.cs` (813) → `MediaPane.Picture.cs`, `MediaPane.Video.cs`; `ExplorerPane.xaml.cs` (1,469) → `.Viewer.cs`, `.Nav.cs`, `.Commands.cs`; `ExplorerWindow.xaml.cs` (795) → `.TabDrag.cs`, `.Keys.cs`, `.Viewer.cs`. `App.xaml.cs` (790): the test-hook cases → `App.TestHooks.cs`.
- **Commit B:** new `UI\Controls\TileLayout.cs` (count, size, shares → rectangles; divider moves; drop decision) with self-tests: no gaps, no overlaps, whole pixels, minimum size, n = 1…12, both orientations. New `UI\Controls\TilePanel.cs` (a `Panel` that arranges its children from it and owns the dividers).
- `ExplorerWindow.xaml`: the `Host | Split | Host2` grid becomes the `TilePanel`; `_left/_right` become a list of shown tabs. Full window = "show only this one" on the panel, replacing the column snapshot.
- `ExplorerPane`: the Full-window snapshot of toolbar/nav/status becomes one `ApplyChrome()` that works out what shows from the state. Tiles need that, because a pane can become a tile while its toolbar is hidden.
- **Risk:** dual pane and Full window are used daily. **Test:** `--viewer-state` before/after for Closed/Split/Full/Fullscreen/frameless × single/dual × left/right active, tab switch, tear-off, close; a playing video's mpv pid and time run on through Full ⇄ Split.
- **Real mouse only:** the dual-pane divider feel.

### Phase 2. Tiles without the drag (~250k, the biggest)
- **You see:** "Snap left" / "Snap right" in the picture and video right-click menus and on Ctrl+Shift+Left/Right (unused today); folder on the other side; Esc stages; ✕ on each bar; draggable lines; works with any number of pictures. Only one *video* plays at a time still; others show Play.
- **Files:** new `ExplorerWindow.Tiles.cs` (add, close, swap, focus, leaving the layout), `ExplorerPane.Viewer.cs` (tile mode), `MediaPane.xaml` (✕, active line), `Shortcuts.cs`, `PictureView.cs` + `MediaPane.Video.cs` (menu entries), `App.TestHooks.cs`, `App.xaml.cs` (outside folders).
- Fullscreen is a per-pane state today: while tiled the window sets it on every viewer tile, and a tile opened later takes the window's state.
- **Pictures' memory:** decode for the tile's size, not the window's (`TargetSide`), and share the 256 MB budget between tiles. A tile that grows gets the sharper version through the existing `NeedFull` path (checked).
- `UpdateCrumbs` sets the window title from *any* pane: must check it's the active one.
- **New hooks:** `--window-command snapleft|snapright|tile <n>|closetile|swap <a> <b>|divider <i> <share>`; `--viewer key Esc`; `--viewer-state` gains `tiles` (path, rectangle, state, shown file, mpv, active).
- **Tests:** grow to 9 and back in random orders with rectangles always covering the window; Esc Esc on first, middle, last; Esc twice in the 180 ms slide; delete/rename the shown file and its folder; `--test-asleep` wakes nothing by snapping or browsing; private memory back within 20 MB a minute after closing; time to add a tile < 150 ms.
- **Real mouse/keys only:** which tile really has the keyboard after clicking around; divider feel.

### Phase 3. A video in every tile (~180k)
- **You see:** all tiles play at once, each on its own.
- **Files:** `ExplorerWindow` (`Video` → a small pool), `MediaPane.Video.cs` (`ClaimHost`), `VideoHost.cs`, `MpvPlayer.cs`, `App.TestHooks.cs`.
- `ClaimHost` order: its own player → a free one → a new one while tiled and under 9 → the one used longest ago. Not tiled: limit 1, so dual pane stays exactly as today.
- Leaving the layout keeps one player. The rest quit **first** (off the UI thread), then their window is destroyed. `MpvPlayer.Dispose` alone does not end mpv (checked).
- Window close waits for *all* players (today: the one); `KillAll` in parallel (today one after another).
- **Tests:** pids and positions advance in all tiles; close one, others' positions never jump; freeze one mpv (`freeze`): others play on, it's killed in ~2 s, only its tile says "Playback stopped"; close window / Exit / close a tile with a frozen one: no hang; no `mpv.exe` left; ten videos: the tenth plays, the oldest shows Play and resumes in place.
- **Real eyes only:** flicker while dragging a divider between two playing videos.

### Phase 4. The drag (~200k)
- **You see:** the gesture itself, with the drop shape, swap, and drag by a tile's bar.
- **Files:** new `UI\Controls\SnapDrag.cs` (plain decision: start, cancel, target; self-tested), new `OverlayWindow.cs` (from `EdgeArrowWindow`) and `SnapPreview.cs`; `PictureView.cs`, `VideoHost.cs`, `MediaPane.Edges.cs`, `ExplorerWindow.Tiles.cs`.
- Video: the press has already gone to uosc, so starting a drag sends it the matching button-up and skips the click-to-pause. The video window keeps the mouse; the point is converted to screen pixels for the drop target, so it works across tiles, DPI and monitors.
- **Tests:** `--viewer drag` already posts the real messages: snap left/right, let go in the middle, over another tile, start in the edge zone (must still swipe), start on the controls, zoomed picture (must pan), double-click, click-to-pause; the shape's rectangle equals the tile's final one; the overlay never takes the foreground.
- **Real mouse only:** 24 DIP threshold, thirds, whether anything triggers by accident. Ask you to try it before anything is built on top.

### Phase 5. Frameless seams, sound, limits, polish (~180k)
- **You see:** frameless with no lines at all but still resizable where tiles meet; one tile makes sound at a time; overload protection; tiles survive F11/T/monitor changes cleanly.
- The seam between two videos: the video window answers "not me" (`HTTRANSPARENT`) in its last 4 DIP at a shared edge, so the divider under it gets the mouse. Same trick as `PassToFrame` at the window's border, *expected* to work mid-window. If not, the video window handles the divider drag itself, as it does swipes. In frameless these 4 DIP are the only sign: the resize cursor.
- A folder tile at the top of a frameless window: the top 32 px drag the window, so its buttons need `WindowChrome.IsHitTestVisibleInChrome`, or clicks move the window instead. Empty space there still drags.
- Sound: a new "mute changed by the user" event from `MpvPlayer` (like `LoopChanged`); unmuting one tile mutes the others. Audio files already have one shared player.
- The dropped-frames guard from section 4, tested with six generated 4K60 clips.
- **Real use only:** seams and cursor, two monitors with different scaling, fullscreen on the second monitor, sound.

## 6. Bug risks and how each is stopped

| Risk | Stopped by |
|---|---|
| Something drawn over a video doesn't show | nothing WPF is drawn over mpv: bars sit above the video, drop shape and arrows are overlay windows |
| Video stops or flashes when tiles move | panes never change parent; only rectangles change. The test watches pid and position |
| Black strip while a tile grows | mpv's window is sized a moment after its host, as today; measured fine with 4 at 60 Hz |
| Keys go to the wrong tile | one owner (`_active`), set by click and focus; opening or closing sets focus explicitly to the new or nearest tile |
| Late mpv messages land in a closed or reused tile | existing checks (`h == _host`, `h.User == this`, same path) stay on every callback; closing clears `User` first |
| Closing during a drag, menu or slide | closing first cancels the drag and stops the slide; closing the same tile twice does nothing (`Tabs.IndexOf` check exists) |
| Frozen mpv hangs FileHub | quit/kill off the UI thread before its window goes; no calls to mpv's window from the UI thread; one watchdog each |
| Two players' windows mixed up on reuse | a player is only reused when it shows nothing, moved while hidden, and shown at its first frame |
| Sleeping drive woken | a new folder tile lists from the index as a tab does; only Play/Enter wakes |
| File locked | same reading as today (rename and delete allowed) |
| DPI change with the overlay or layout | layout in DIP rounded at the current DPI; overlay placed in screen pixels each time, hidden when the window moves |
| Fullscreen / frameless half-applied | the window owns those states while tiled; leaving the layout re-applies them once |
| Static event leaks from many panes | closing a tile unloads its pane; test opens and closes 50 tiles and checks memory and mpv count |
| Test mode steals the foreground | a second pane's list focusing did that before (`testing.md`): new tiles skip focusing in `--test`; foreground checked after each step |
| Two chats' work collides | phase 1 touches the largest files: run it only with no other FileHub chat active |

## 7. Your decisions (my reading and recommendation first)

> **7.1 replaced by the owner (2026-12-27):** no more automatic grid. "Drop on any window's left, right, top or bottom to split it there; drop in its middle to swap. Folders drag by their top bar, and the blue shape sits under your mouse." The "Layout rule" in section 2 is gone with it (see `docs\notes\media-viewer.md`).

1. **Third tile and up: FileHub picks the arrangement** (the pictures above), and left/right only decides what comes first. You said "intelligently scale", so I read it that way. The other way is that each drop cuts just that tile in half: more literal, but videos get tiny quickly. *Recommend: automatic, with swapping by drag.*
2. **Second Esc closes that tile's tab**, including the tab you started from. Ctrl+Shift+T brings it back. *Recommend: yes, as you said.*
3. **Esc in fullscreen acts on the tile, F11 leaves fullscreen**, once two or more are open. *Recommend: yes.*
4. **Zoomed-in picture: dragging still pans**; snap it with Alt+drag, its bar, the menu or the keys. *Recommend: yes.*
5. **Sound: one tile at a time**, videos start muted as now. The other way is every tile with its own sound, mixing. *Recommend: one at a time.*
6. **"Infinitely": as many tiles as fit (240×160 smallest), nine videos playing at once**; a tenth pauses the one you used longest ago. *Recommend: yes.*
7. **Sizes go back to even when a tile is added or closed.** The other way keeps your sizes and squeezes the new one in. *Recommend: even.*
8. **The layout isn't remembered** after the window closes; the folders come back as tabs. *Recommend: leave out until you miss it.*

Left out on purpose: saved layouts, tearing a tile off into its own window, dragging tiles between windows, linked playback, top/bottom drop areas.
Total: about 1M subagent tokens over five releases; phases 1–4 give everything in your message except seamless frameless, sound rules and overload protection.

**Owner's answers (2026-12-21):** accepted the recommended answers in section 7. Build order: file split, PDF phases 1-3, then this plan (its phase 1 splits are done with the file split; the TilePanel commit stays with this plan).
