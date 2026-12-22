# FileHub Media Viewer: research and build plan

Written 2026-12-15 (FileHub 0.3.184). Reviewed and revised 2026-12-19 (FileHub 0.3.190). Research only: nothing here is
built yet.

**What the 2026-12-19 review changed** (each claim checked against FileHub's code, mpv 0.42's manual and source, and the
current GitHub releases):
- **mpv now comes from mpv's own stable releases**, not daily builds from third parties. Since 0.41 (Dec 2025) mpv
  publishes official Windows builds: `mpv-v0.42.0-x86_64-pc-windows-msvc.zip`, 28.7 MB, a SHA-256 digest and a signature.
  It's a .zip, so FileHub's existing extractor handles it: no 7-Zip step, and no nightly regressions to guard against.
- **One wrong claim fixed:** the doc said mpv never takes focus. mpv 0.42 has `--focus-on` (default `open`), turns on
  Windows' media flyout by default (`--media-controls`, shown as "Unknown app"), and has `--input-vo-keyboard` for exactly
  this kind of embedding. All three are now set explicitly (section 5).
- **The hung-mpv risk was understated.** A cross-process child window means any *synchronous* window message from
  FileHub's UI thread to mpv's window (resize, destroy) blocks FileHub while mpv is hung. New rules cover this:
  asynchronous resizes, and the watchdog runs off the UI thread (section 5).
- **Missing rules added:** which keys go to the viewer and which to the file list, debouncing fast arrow-key browsing,
  never locking the file being viewed, and sleeping drives in the side pane (section 6).
- **The first pass is smaller.** Huge-image tiles, a hand-written GIF/WebP animator, slideshow and wallpaper are moved
  out of it. Animations play through mpv instead, which already handles GIF frame disposal correctly. Every phase now has
  a "done means" checklist (section 10).
- **New spike checks:** a frozen mpv, DPI changes across monitors, and whether mpv needs the Visual C++ runtime
  (section 9).

**The goal:** the Preview pane becomes a full image viewer and video player. You can watch and browse in the side pane, and
dragging (or flinging) its divider to the left turns the whole window into the viewer. Escape, a Back button, or dragging
the left edge back returns to the files. It should cover every picture and video format, play subtitles and HDR movies,
and feel as fast as the rest of FileHub, so nobody needs a separate viewer or player.

---

## 1. The short version (the decisions that matter)

| Question | Answer | Why |
|---|---|---|
| Video engine | **mpv**, run as its own process (`mpv.exe`) and drawn *inside* FileHub's window | The best HDR handling available (libplacebo), every codec, every subtitle format, frame-accurate seeking, and the strongest scripting/customisation of any player. A separate process means a bad file or a GPU driver bug can't crash FileHub, which also runs your taskbar and Start menu. |
| Not VLC | libVLC 3 is old, and libVLC 4 still has no release date | VLC 4 has been "in development" for years. libVLC 3's WPF view relies on a floating overlay window, which is a known source of jank. Its seeking and frame stepping are also weaker than mpv's. |
| Player controls | **uosc** (a polished, modern mpv control bar), themed to FileHub, plus a few FileHub buttons | See section 4: Windows can't draw FileHub's own buttons over a video surface without the floating-window jank. uosc draws the controls *in* the video, so that problem disappears, and it brings track menus, chapters, a playlist and speed control for free. |
| Image viewer | Built in FileHub's own UI (WPF), not mpv and not GlassHouse | WPF zooms and pans pictures on the GPU very smoothly, overlays are free, and it can reuse FileHub's thumbnails as instant placeholders. GlassHouse's code can't be copied in (see section 3), but its hard-won lessons can. |
| Image formats, first release | Windows' built-in decoders (WIC), plus the FFmpeg FileHub already has. The full-size JPEG that camera RAW files carry inside them comes in the next step. | No new dependency. That covers JPG/PNG/GIF/BMP/TIFF/WebP/ICO/JXR/HEIC/AVIF/JXL/EXR/HDR/PSD (merged image)/TGA/DDS/QOI. |
| Image formats, later | A small "decode helper" process running Magick.NET | For true RAW development, layered PSD, SVG, colour profiles and HDR stills. It runs in its own process because Magick has crashed GlassHouse before (see section 3), and FileHub must never go down. |
| Pane → full window | The viewer **never moves**: everything around it collapses | Moving a video surface to a different place in the window recreates it, which is the source of most embedding bugs. Collapsing the siblings is simple and reliable. |
| Where mpv comes from | FileHub's existing **Library** downloader (like FFmpeg, PDFium and 7-Zip), from **mpv's own stable releases** (`mpv-player/mpv`, `mpv-vX.Y.Z-x86_64-pc-windows-msvc.zip`) | Same checked-download pattern (SHA-256 required). Official stable builds since 0.41 (0.42.0 on 2026-11-05) replace third-party daily builds. |
| First pass | Resizable pane + Full window, then pictures (WIC + FFmpeg), then video (mpv + uosc). Animated pictures play through mpv. | A small core that works is something you can keep improving. Tiles, RAW, slideshow and the Magick helper come after it (section 10). |

**The first step is a one-day spike, not the feature** (section 9). It answers the five questions no amount of reading
settles: HDR inside a child window, resize smoothness, keyboard and mouse focus, mpv surviving a tab tear-off, and capture
for background tests.

---

## 2. What FileHub has today (what the viewer plugs into)

- **WPF on .NET 10**, self-contained single-file exe (~141 MB), ReadyToRun, PerMonitorV2 DPI (`app.manifest`).
  `ExplorerWindow` uses `WindowChrome` (FileHub draws the caption, Windows draws the buttons) and is **not**
  `AllowsTransparency`. That matters: native child windows (the video surface) don't work in transparent WPF windows,
  and this one isn't transparent.
- **Window layout** (`UI/Explorer/ExplorerWindow.xaml`): caption row → tab strip → `Host | Split | Host2` (dual pane).
  Each tab is an `ExplorerPane`.
- **Pane layout** (`UI/Explorer/ExplorerPane.xaml`): toolbar, command bar (with the `PreviewToggle` at the top right,
  Alt+P), then `NavCol | splitter | file list | PreviewCol`, then the status bar. **The preview column has no splitter
  today**: `TogglePreview` sets it to a fixed 300 px.
- **PreviewPane** (`UI/Controls/PreviewPane.xaml(.cs)`, 120 lines): a 256 px thumbnail, name, type, properties
  (index-first via `App.Db.GetPropsJson`, then `PropertyReader`), and a text preview for code/txt under 512 KB. It
  already respects **sleeping drives** (`DriveState.IsAsleep`: no file reads).
- **Thumbnails** (`Core/Shell/ShellImaging.cs`): memory cache + `thumbs.db`, WIC for `jpg/png/bmp/gif/tif/webp`,
  PDFium for PDFs, and **FFmpeg out of process** (`ffmpeg.exe` piped PNG) for videos and pictures WIC can't read.
  `ShellImaging.Stored(...)` returns a saved thumbnail **without touching the file**. That is the viewer's instant
  placeholder.
- **Library** (`Core/Shell/Library.cs`): downloads pieces from GitHub `releases`, refuses anything without a SHA-256
  `digest`, swaps them in atomically, and Hub → Dependencies shows them. Today it holds FFmpeg (n9.1 LGPL shared),
  PDFium and 7-Zip.
- **Shortcuts** (`Core/Settings/Shortcuts.cs`): every key is a `Def` in `Shortcuts.All` (rebindable in Hub →
  Shortcuts). `KeyboardHook.SetAppKeys` swallows them while a FileHub window is in front and posts them to it. *New
  viewer keys go in `Shortcuts.All` under a new group.*
- **Default apps** (`Core/Shell/DefaultApps.cs`): already writes UserChoice with Windows' checksum, so FileHub can
  become the default viewer later.
- **Facts the review checked in the code (0.3.190):**
  - `ExplorerWindow`'s `WindowChrome` extends the glass frame 32 px into the client area (`GlassFrameThickness="0,32,0,0"`).
    The video surface sits well below that, but the spike uses the same chrome.
  - **Switching tabs takes the pane out of the window** (`Host.Content = null`, `ExplorerWindow.xaml.cs` ~line 150), it
    doesn't just hide it. WPF then parks an `HwndHost`'s window in a hidden parking window. The spike must copy this.
  - `KeyboardHook.SetAppKeys` swallows every non-global shortcut while a FileHub window is in front and *re-posts* it to
    that window. That's fine for chords, but plain letter keys would also go through this re-posting while you type in the
    search box. Viewer keys stay out of it (section 6).
  - `ShellImaging.WicExts` is `jpg jpeg jpe jfif png bmp gif tif tiff webp`. When WIC fails on one of those, thumbnails
    don't fall back to FFmpeg (line ~281). The viewer must: WebP needs Windows' WebP extension, which can be missing.
  - EXIF orientation is already read (`System.Photo.Orientation`, `ShellImaging.cs` ~line 570), and
    `Native.AllowEfficiencyMode` exists. A process in efficiency mode decodes about 3× slower (CLAUDE.md), so the viewer
    turns it off while open.
  - The bundled FFmpeg 9.1 has `hevc`, `libdav1d`, `libjxl`(+`_anim`), `webp_anim`, `apng`, `gif`, `psd`, `exr`, `hdr`,
    `qoi`, `dds` and `jpeg2000` decoders (checked with `ffmpeg -decoders`).
- **House rules the viewer must keep** (from `CLAUDE.md`):
  - Speed: under 100 ms, and anything over ~300 ms is a bug.
  - Never periodic whole-index work.
  - A sleeping drive wakes only for a real action.
  - Never block the UI thread (UiWatchdog records stalls).
  - Every window works off-screen in `--test` mode for background testing.
  - RAM matters (375 MB private after start was a win).
  - "Self-sufficient in all file types": no reliance on Microsoft Store codecs.
  - No GPU decode for *thumbnails* (owner's call). That rule is about thumbnails; playback is a different question
    (section 11).

---

## 3. What GlassHouse teaches (and why its code can't be copied in)

GlassHouse is ImageGlass 10.1: **Avalonia 12 + SkiaSharp + Magick.NET, .NET 11, GPLv3**. FileHub is **WPF, .NET 8,
MIT**. Two consequences:

1. **No code transfer.** GPLv3 code pasted into FileHub would force FileHub to become GPLv3. The code is also
   Avalonia/Skia-specific, so it would be a rewrite anyway. Embedding the GlassHouse *app* (a separate Avalonia process)
   inside a WPF window would be a hack with its own focus and z-order bugs. **Re-implement the ideas, not the code.**
2. **Its notes are a list of bugs we don't have to rediscover.** From `GlassHouse/source/CLAUDE.md`:
   - **Prefetch neighbours in a spiral** (+1, −1, +2, −2…) under a **memory budget**. Eviction must sweep *every*
     loaded photo, not just the tracked ones. A decoded image that escaped tracking once held 3.6 GB against a 1 GB
     budget.
   - **A load that returns without showing anything is a blank viewer, not a no-op.** Serialise loads per file, and
     keep a "nothing rendered → reload" backstop.
   - **Throttle decodes by memory, not core count.** A cache miss decodes full-size before shrinking, so 16 parallel
     4K decodes outweighed the whole cache.
   - **Size ceilings:** shrink oversized images to fit rather than failing. Keep the true size for the info panel and
     the decoded size for zoom maths.
   - **ICO/CUR:** open the largest, deepest-colour frame.
   - **CMYK JPEGs** must never reach the screen as CMYK (they render inverted).
   - **Colour profile applied once only** (decode-time *or* view-time, never both: double application looks
     over-saturated).
   - **HDR stills:** PQ/HLG decode against 203-nit reference white. scRGB 1.0 = 80 nits, and anything WIC returns as
     float is scRGB. Use the file's declared peak (MaxCLL/mastering) for the tone curve, but reject a declared 10,000
     (an encoder placeholder). A BT.2408 roll-off beats a hard knee. *Avalonia presents SDR only*, and so does WPF:
     an HDR still in WPF is always tone-mapped.
   - **Magick.NET hazards:** `Ping` then `Read` into the same object double-frees. Dispose on every failure path.
     Cancelling a read crashed versions 14.15–14.17.0, so the floor is 14.17.1. It caused two native crashes in
     GlassHouse from fast scrolling. **This is why Magick goes in a separate helper process in FileHub.**
   - **Full screen:** snapshot the layout *before* entering, restore it on exit, and persist the windowed layout if the
     app closes in full screen.
   - **Thumbnail tiers** must not read the source file. FileHub already does this (`Stored`).
3. **FileHub has an edge GlassHouse lacks:** GlassHouse needs its EggShell library to guess Explorer's sort order for
   next/previous. FileHub *is* the explorer: the viewer's playlist is simply the pane's current list, in its exact
   sort, filter and search order.

---

## 4. The hard technical constraint: "airspace"

Every fast, HDR-capable video renderer on Windows draws into its own native window (a DXGI flip-model swap chain on an
HWND). WPF can host such a window (`HwndHost`), but **a hosted native window always sits on top of everything WPF draws
in that area**. WPF buttons can't overlap it, fade over it, or be semi-transparent on it. That is "airspace"
([Microsoft's write-up](https://learn.microsoft.com/en-us/archive/blogs/dwayneneed/mitigating-airspace-issues-in-wpf-applications)).

The alternatives all lose something important:
- **Render video into a WPF texture** (`D3DImage`, or mpv's render API → OpenGL → D3D9 interop). WPF composes in 8-bit
  SDR through Direct3D 9, so **true HDR is impossible**, and every frame costs an extra GPU copy.
- **Floating transparent window for the controls** (what LibVLCSharp.WPF does). It lags behind window moves, fights
  z-order and Alt+Tab, and steals activation. This is the jank you don't want.

**The plan that avoids all of it:**
- The video surface is a native child window that FileHub owns (`HwndHost`), and mpv draws into it (`--wid`). That gives
  real HDR, full GPU speed and no copies.
- **The controls are drawn by mpv itself, inside the video** (uosc). That means no airspace and no floating window.
- **FileHub's own UI never overlaps the video.** The pane header (file name, Expand, Close) sits *above* the video, and
  the full-window "grab edge" is a thin WPF strip *beside* it (8 px of letterbox black, invisible until hovered).
- **Context menus, tooltips and dialogs** are WPF popups. These are separate top-level windows, so they *can* appear
  over the video. A right-click on the video sends a message to FileHub, which shows a normal FileHub menu.

---

## 5. Video engine: mpv, out of process

### Why mpv
- **HDR:** `--vo=gpu-next` (the default) uses libplacebo. With Windows HDR **on**, `--target-colorspace-hint` switches
  the D3D11 swap chain to HDR and passes it through. With HDR **off**, it tone-maps to SDR (spline curve, per-frame peak
  detection with `--hdr-compute-peak`). It handles Dolby Vision profiles 5 and 8 better than anything else free.
  Community reports say the newer `--target-colorspace-hint-mode` defaults to letting mpv tone-map; `=source` passes the
  file's metadata through to the display
  ([Plex HTPC thread](https://forums.plex.tv/t/hdr-metadata-passthrough-plex-htpc-for-windows/794358)). That is a
  setting to expose.
- **Subtitles:** libass for ASS/SSA with full styling and embedded MKV fonts (`--embeddedfonts`, default on), plus
  SRT, VTT, PGS (Blu-ray), VobSub (DVD) and DVB. Supports external auto-loading (`--sub-auto`, `--sub-file-paths`),
  a second subtitle track (`--secondary-sid`), style override (`--sub-ass-override`), delay, size, position and
  charset detection.
- **Everything VLC does locally**, plus:
  - frame step forward *and* back
  - A-B loop
  - speed changes with pitch correction
  - audio and subtitle delay, audio passthrough (AC3/DTS/TrueHD) and exclusive WASAPI
  - normalisation, deinterlace, aspect/crop/zoom/pan/rotate, the video equaliser, screenshots
  - chapters and MKV editions
  - high-quality scalers and motion interpolation
  - automatic display colour profiles (`icc-profile-auto`)
  - audio files with cover art.
- **Customisable to the bone:** `mpv.conf`, `input.conf`, Lua/JS scripts and script options. FileHub points mpv at its
  own config folder (`--config-dir=FileHub-Data\mpv`), so power users can drop in their own settings and scripts.

### Why a separate process (`mpv.exe --wid=<FileHub's child HWND>`)
- **Crash isolation.** FileHub is now the shell (taskbar, Start menu, Explorer). A decoder or GPU-driver crash in the
  same process would take all of that down. The thumbnail pipeline already isolates FFmpeg for the same reason.
- **mpv supports exactly this:** with `--wid` it creates its own child window inside the given one. Across processes it
  follows the parent's size through a WinEvent hook (`video/out/w32_common.c`, `install_parent_hook`). mpv's own comment
  there says these hooks "don't seem to be as smooth" as the in-process kind. So **FileHub resizes mpv's child window
  itself** (`GetWindow(host, GW_CHILD)` → `SetWindowPos` with `SWP_ASYNCWINDOWPOS | SWP_NOACTIVATE | SWP_NOZORDER`).
  **Spike correction:** made from the UI thread, that call blocked 3 s on a frozen mpv, because the two threads share
  input handling. It must run on a dedicated worker thread that has no windows (see "Spike results").
- **Keyboard and mouse:** the WPF window keeps the keyboard, and FileHub turns its own shortcuts into IPC commands.
  **Hand-test correction:** mpv does *not* get the mouse itself. With `--wid` it disables its own window
  (`EnableWindow(w32->window, 0)` in `w32_common.c`), so every click, move and wheel lands on FileHub's host window.
  FileHub forwards them over IPC (see "Hand test" below). *Correction:* the first draft said mpv
  never takes focus. Its w32 code has no `SetFocus`, but mpv 0.42 has `--focus-on` (default `open`), so FileHub passes
  `--focus-on=never` and `--input-vo-keyboard=no` (the manual: "useful for embedding only"). The spike checks focus after
  clicking the video anyway.
- **The fixed mpv command line.** Command-line options override `mpv.conf`, so a user's config can't break the
  embedding:
  `--wid=<hwnd> --input-ipc-server=<pipe> --idle=yes --force-window=yes --keep-open=yes --focus-on=never
  --input-vo-keyboard=no --media-controls=no --osc=no --osd-bar=no --terminal=no --config-dir=<FileHub-Data\mpv>`
  (`--osc=no` because uosc replaces the built-in controls; `--media-controls=no` because Windows' media flyout would show
  "Unknown app". FileHub can take that over later).
- **Control** goes over mpv's JSON IPC on a named pipe (`--input-ipc-server=\\.\pipe\filehub-mpv-<pid>-<n>`):
  `loadfile`, `set_property`, `observe_property` (time-pos, duration, pause, track-list, video-params…) and
  `client-message`/`script-message` for uosc button clicks.
- **Memory:** mpv's RAM lives in its own process and is freed when the viewer closes (FileHub's private bytes stay
  where they are).
- **Thumbnail-on-hover over the timeline** (thumbfast) *needs* `mpv.exe`, so it works out of the box this way.
- **Licensing is clean:** FileHub downloads mpv at runtime and runs it as a separate program. It never links it, so
  mpv's GPL doesn't touch FileHub's MIT licence.
- **Cost:** process start. Mitigate with **at most one warm mpv per Explorer window**, started the first time a video is
  shown there (not on browsing a folder that has videos: that would start processes on every navigation). It's kept
  while the window is open, and quits after 5 minutes with no video showing. After that, opening a video is just
  `loadfile`. The first draft guessed "~50–150 ms to first frame"; the spike measures it. In dual pane the warm mpv
  moves to the pane that plays: its host window is re-parented, mpv's child goes with it.
- **Risk: a hung mpv can freeze FileHub's window.** Cross-process parent and child windows share input processing, and
  every *synchronous* message between them waits for the other side. The rules:
  - FileHub's UI thread never calls anything on mpv's window. Resizes go through a worker thread (spike item 7). Nothing else
    touches it directly: commands go over the pipe.
  - **The watchdog lives on a background thread**, never the UI thread. If a ping over IPC (`get_property pid`) doesn't
    answer within 2 s, it kills mpv by its process handle and the viewer shows "Playback stopped, retry".
  - **Closing:** send `quit` over IPC, wait up to 500 ms off the UI thread, kill if needed. Only *then* let WPF destroy the
    host window. `DestroyWindow` on a parent destroys the children too, and a still-running hung mpv would block that.
  - Spike item 7 freezes mpv on purpose to prove this.

**In-process libmpv** (mpv's own release also ships `libmpv-vX.Y.Z-x86_64-w64-mingw32-lgpl.zip`, 56 MB, with digest)
is the fallback if the spike shows the out-of-process path has a problem. It is the same `--wid` embedding with the
same airspace answer, just loaded into FileHub. It gives up crash isolation and loses thumbfast (which needs
`mpv.exe`).

### Getting mpv (Library piece)
- **Asset (revised 2026-12-19):** `^mpv-v(\d+)\.(\d+)\.(\d+)-x86_64-pc-windows-msvc\.zip$` from **`mpv-player/mpv`**
  releases. These are mpv's own stable builds: 0.41.0 (2025-12-21), 0.42.0 (2026-11-05, 28.7 MB, `digest` set, `.asc`
  signature beside it). It's a **.zip**, so the existing `Library.Extract` path handles it with no 7-Zip step. Keep
  `mpv.exe` and the DLLs beside it (`vulkan-1.dll`). The official CI build (`ci/build-win32.ps1`) turns on what FileHub
  needs: LuaJIT (uosc and thumbfast are Lua), libplacebo with D3D11, libass, dav1d, libjxl and lcms2. It turns off
  rubberband, so speed changes use mpv's built-in `scaletempo2`, which still keeps the pitch. It's a GPL build, which is
  fine: it's a separate program FileHub downloads and runs, never links.
- *The first draft* chose shinchiro's or zhongfly's daily `.7z` builds. That meant nightly regressions, a 7-Zip
  dependency and expiring URLs. They stay as a manual fallback only.
- **Self-test before swap-in** (still worth it, since a new mpv release can break the pinned uosc): `mpv.exe --version`,
  then `mpv.exe --no-config --vo=null --ao=null --frames=1 av://lavfi:testsrc=size=64x64:duration=1`. That's a built-in
  test pattern, so there's no clip to bundle. Then the same run with FileHub's scripts loaded and `--msg-level=all=warn`,
  failing on any `uosc` error line. **Keep the previous copy** and fall back to it if any step fails.
- **uosc** (LGPL-2.1, 5.13.0 as of 2026-08-03) and **thumbfast** (MPL-2.0) are small Lua scripts. **Embed pinned, tested
  versions in FileHub** and write them to `FileHub-Data\mpv\scripts` with their licence files, rather than downloading
  them. They are tested together with FileHub's theme settings.
- **Spike check:** the MSVC build may need the Visual C++ runtime (`vcruntime140.dll`), which isn't on every clean PC. Check
  its imports (`dumpbin /dependents`). If it needs it, ship the runtime DLLs in the piece's folder (Microsoft allows
  app-local copies) or use the release's `mpv-vX.Y.Z-x86_64-w64-mingw32-full.zip` (65.7 MB, mingw runtime).

---

## 6. The interaction: pane ⇄ full window

### States
```
            Alt+P / toolbar
 Closed  ◄───────────────────►  Split (pane at remembered width)
   ▲                              │  ▲
   │ fling right / drag to edge   │  │ Esc · Back button · Alt+Left · drag/fling the left edge right
   └──────────────────────────────┤  │
                                  ▼  │
          drag far left / fling left / double-click / F / Expand button
                                 Full window ──F11──► True fullscreen (Esc returns to Full window)
```

### The divider (one control, used in Split *and* Full)
- **Hit area** 8 DIP (visible line 1 px), `SizeWE` cursor. In Full mode the same divider sits at the left edge. On hover,
  a grip pill (≈24×64 DIP) fades in at the vertical middle, which is exactly the "hover the left-middle and drag back"
  you described.
- **While dragging:** pane width = pointer to right edge, live (no ghost line). Below ~120 DIP the file list hides
  instead of squeezing (so `FileListControl` never lays out at 3 px wide).
- **Velocity:** keep the last ~100 ms of (time, x) samples. On release:
  - **Leftward fling** (< −1,200 DIP/s, moved ≥ 24 DIP) → **Full**, wherever the pointer stopped.
  - **Rightward fling** (> +1,200 DIP/s) → from Full: back to **Split** at the remembered width. From Split:
    **Closed**.
  - Otherwise, by position: file list narrower than ~200 DIP (or 15% of the space) → **Full**. Pane narrower than
    ~200 DIP → **Closed**. Anything else → **Split** at that width (remembered per window, persisted in settings).
- **Settle animation** 160–200 ms, cubic ease-out (WPF can't animate `GridLength`, so animate a double and set the
  column width per frame). It is **instant when Windows animations are off**
  (`SystemParameters.ClientAreaAnimation`).
- Thresholds are constants first, settings only if you ask.

### Full window = everything else collapses, the viewer stays put
- Collapsing: tab strip, toolbar, command bar, nav pane, file list, status bar and, in dual-pane mode, the other pane.
  **The caption row stays**: Windows' minimise/maximise/close buttons and snap layouts keep working. The caption text
  shows the file name, but **the window `Title` stays the folder name** (your AutoHotkey rule).
- Why not move the viewer into a window-level overlay: re-parenting an `HwndHost` destroys or re-parents its native
  window, and that is the #1 source of embedding bugs. Collapsing siblings never touches it.
- **Layout snapshot** before entering, restored on exit (GlassHouse's lesson), so nav width, dual-pane split and tab-row
  state come back exactly.
- **Next/previous in Full mode moves the file list's selection** (hidden). On return, the list shows the last viewed
  item selected and scrolled into view.
- **Esc order:** true fullscreen → Full window → (in Split, Esc does what it does today).
- **"Back to files" button:** top-left of the viewer's header, ← icon. Alt+Left (the Back shortcut) does the same in
  Full mode.

### Tabs, dual pane, tear-off
- **Switching tabs** removes the pane from the window, and WPF parks the native child window. **Pause** on the way out
  (no ghost audio). Optionally resume on return.
- **Dual pane:** each pane has its own viewer. The window's one mpv plays in whichever pane last started a video, and
  the other pane falls back to the video's stored thumbnail with a Play button. So "starting one pauses the other" comes
  for free, with no second mpv process.
- **Tab tear-off** moves the pane to a new top-level window. Whether mpv's swap chain survives that is a **spike
  question**. If it doesn't: on unload, remember position, track selection and pause state, then on load in the new
  window `loadfile ... start=<pos>`. That's a ~200 ms hiccup on a rare action.

### Opening from the list
- Selecting a picture or video in Split mode shows it in the pane (a video autoplays per the setting in section 11).
- **Enter / double-click** on a picture or video opens the viewer in **Full window** (setting: "Open pictures and videos
  in FileHub", default on). Other files open as today.
- **Space** in the file list plays/pauses the pane's video (Quick Look style), if you want it (section 11).

### Rules the first draft missed (added 2026-12-19)
- **Which keys go where.** In **Split**, the file list keeps every key it has today (arrows move the selection, Enter
  opens, letters jump to a name). Viewer keys act only while the viewer has keyboard focus: after a click on it, or Tab
  into it. In **Full window** and fullscreen the viewer has every key except the Window-group shortcuts (Ctrl+T, Ctrl+W…).
  The new "Media viewer" shortcut group is **left out of `KeyboardHook.SetAppKeys`**. Nothing outside FileHub competes for
  those keys while FileHub is in front, so they don't need the hook's swallow-and-repost, and plain letters typed into a
  text box keep going through Windows' normal path.
- **Fast browsing (holding ↓ in the list, or → in the viewer):** a picture shows its stored thumbnail at once on every
  step. The sharp decode is *latest wins*: starting a new one cancels the previous one (`CancellationToken`), and a result
  for a file that's no longer current is dropped. A **video** waits until the selection has rested ~200 ms before
  `loadfile`, so scrolling past ten videos doesn't start ten loads.
- **Never lock the file being viewed.** Decode from a `FileStream` opened with `FileShare.ReadWrite | FileShare.Delete`,
  read it fully (`BitmapCacheOption.OnLoad`), close it, then `Freeze()` the bitmap. Renaming, moving or deleting the
  shown picture from the list must just work. For video, mpv opens files with sharing that allows rename and delete on
  Windows. The spike confirms it: rename a playing file from the list.
- **Sleeping drives in the side pane.** Selecting is not a real action (owner's rule), so on a sleeping drive the pane
  shows the stored thumbnail with a "Play" or "View" button and doesn't autoplay or decode. A press of that button, Enter
  or a double-click is a real action: `DriveState.WhenAwake`, then load.
- **Files that change while shown:** the list's file-change events already reach the pane. If the shown file changes,
  reload it (pictures) or leave playback alone (videos). If it's deleted, show the next item.
- **Errors are a state, not a blank:** "Can't open this file (reason)" with Open with… and Show in folder. That covers an
  unknown format, a corrupt file, mpv missing (with an Install button going to Hub → Dependencies), and mpv crashed.
  GlassHouse's lesson: a load that ends without showing anything is a bug.
- **Efficiency mode:** while a viewer is open, `Native.AllowEfficiencyMode(false)` for FileHub, and for mpv's process
  (as `ShellImaging` already does for FFmpeg). Restore it when the last viewer closes.

---

## 7. The image viewer

### Rendering (WPF)
- One `Image` with a `MatrixTransform` for zoom, pan and rotate. WPF composites it on the GPU, so panning and wheel-zoom
  stay at monitor refresh with no re-decode.
- **Zoom:** wheel zooms *to the cursor*, smoothed with a short animation. Modes: Fit, Fit-if-larger (default), Fill,
  100%, Lock zoom across images. Double-click toggles Fit ⇄ 100% at the cursor. Drag pans, with a little inertia.
- **Too-big images:** WPF falls back to *software* rendering for bitmaps over the GPU's maximum texture size
  ([WPF software fallback](https://learn.microsoft.com/en-us/archive/blogs/jgoldb/software-rendering-usage-in-wpf);
  query `RenderCapability.MaxHardwareTextureSize`). **First pass:** decode no larger than that limit on the long side
  (usually 16,384 px, which covers a 100 MP photo). Keep the true size for the info panel and the decoded size for zoom
  maths (GlassHouse's lesson). **Later:** for panoramas past the limit, decode only the visible region at full
  resolution as tiles (GlassHouse's mip/tile idea, built WPF-side).
- **Scaling quality:** `RenderOptions.BitmapScalingMode="HighQuality"` while still, `Linear` during a zoom animation or
  drag, back to HighQuality 150 ms after it stops. Downscaling stays sharp because the screen-fit decode is already
  close to screen size.
- **Background:** theme, black, or checkerboard (for transparency).
- **Overlays** (WPF, no airspace with images):
  - prev/next arrows on hover
  - an info panel (EXIF via the existing `PropertyReader`/index props)
  - zoom %
  - for animations, a frame/play bar.
- **Animated GIF/WebP/APNG/AVIF/JXL (revised):** play them **through the video path** (mpv with `--loop-file=inf`).
  FFmpeg has `gif`, `apng`, `webp_anim` and `libjxl_anim` decoders. Hand-compositing GIF frames (disposal modes, partial
  frames, per-frame delays) is a classic source of viewer bugs, and mpv already gets it right, with pause and frame step
  for free. To tell an animated file from a still one, read the frame count from cheap metadata (WIC frame count for
  GIF/WebP, an `acTL` chunk for APNG). Until the video phase ships, animated files show their first frame with an
  "Animated" badge.
- **Rotate/flip** for viewing. Saving a lossless JPEG rotation comes later.
- **First pass:** Copy image, Open with…, Show in folder (when opened from search or as the default app). **Later:**
  slideshow, Set as wallpaper.

### Decode pipeline (never on the UI thread)
1. **Instant placeholder (< 16 ms):** `ShellImaging.Stored(path, 256)`, the thumbnail FileHub already has, stretched.
   It is never a file read, so it's safe on sleeping drives.
2. **Screen-fit decode (< 100 ms for typical photos):** WIC with scaling (`DecodePixelWidth`/`Height`). JPEG uses DCT
   scaling, so a 24 MP JPEG decodes to screen size fast (the first draft guessed ~20–40 ms; phase 2 measures it). Apply
   EXIF orientation (the existing `System.Photo.Orientation` read) and the embedded ICC profile **once**.
   **Colour, made concrete:** WPF's decoder can apply colour contexts by itself. So decode with
   `BitmapCreateOptions.IgnoreColorProfile`, then convert to sRGB in one explicit step (`ColorConvertedBitmap` with the
   frame's `ColorContexts`). That's the only place a profile is applied. CMYK JPEGs take the same step (CMYK → sRGB)
   and must never reach the screen as CMYK. *Acceptance check:* a Display P3 test photo, a CMYK JPEG and an untagged
   photo look right next to the same files in Windows Photos.
3. **Full resolution** in the background, only when zoom goes past the screen-fit scale.
4. **Routing table by extension** (like `ShellImaging.WicExts` today, never "try WIC on everything": game files named
   `.png` flooded it once):
   - WIC: jpg/jpeg/jpe/jfif, png, gif, bmp, tif/tiff, webp, ico, jxr/wdp. **If WIC fails, try FFmpeg** before showing
     an error (Windows' WebP extension can be missing; thumbnails today don't fall back).
   - FFmpeg (existing `ffmpeg.exe`, PNG over a pipe): heic/heif, avif, jxl, exr, hdr, psd (merged image), tga, dds,
     qoi, jp2, pcx, ppm/pgm, sgi.
   - **HEIC check:** iPhone photos are stored as a grid of 512 px tiles. FFmpeg's CLI joins tile grids since 7.1
     (FileHub ships 9.1). Phase 2's acceptance check: an iPhone photo comes out at its full size, not as one tile.
   - **Camera RAW** (cr2, cr3, nef, arw, dng, orf, rw2, raf…): show the **embedded full-size JPEG preview**, the way
     FastRawViewer and Photo Mechanic do. It's instant and good enough to view and cull. *How* (the first draft didn't
     say): most RAWs are TIFF-shaped. Walk the IFDs and SubIFDs and take the largest JPEG (`JPEGInterchangeFormat` and its
     length, or a strip with compression 6/7) for cr2/nef/nrw/arw/dng/orf/rw2/pef/srw. CR3 keeps it in the `PRVW` box
     inside Canon's `uuid` box. RAF stores the JPEG offset and length at bytes 84–91. Orientation comes from IFD0. If none
     is found, fall back to the stored thumbnail. That's a few hundred lines with a self-check over one sample per maker,
     so it's **a step after the first pass**. True RAW development waits for the decode helper.
   - Decode helper (later, section 8): svg, layered psd/psb, true RAW, CMYK/ICC-heavy TIFFs, HDR stills done properly.
5. **Prefetch** only screen-fit decodes, never full resolution (a 4K-screen picture is ~33 MB, a full 24 MP one ~96 MB).
   **First pass:** next and previous only, **at most 2 decodes at a time**, budget **256 MB** (FileHub's own private
   memory after start is ~375 MB, so 512 MB would more than double it). Evict by sweeping every decoded bitmap the viewer
   holds, not a separate list (GlassHouse's 3.6 GB leak). On viewer close, drop everything and call
   `Native.ReleaseMemorySoon`. Later: spiral ±2, ±3 once timings show it's needed. **Never prefetch on a sleeping
   drive.** A real "open" wakes it first (`DriveState.WhenAwake`).
6. **HDR stills** (PQ/HLG AVIF, JXL, EXR, Ultra HDR JPEG): tone-mapped to SDR the GlassHouse way. *Later option:* on an
   HDR desktop, show HDR stills through the mpv surface (`--image-display-duration=inf`), which reuses the video path's
   HDR passthrough.

### Formats and where they come from (first pass)
| Format | Decoder | Notes |
|---|---|---|
| JPEG, PNG, GIF, BMP, TIFF, WebP, ICO, JXR | WIC (in Windows), FFmpeg if WIC fails | Fastest path. Animated GIF/WebP/APNG play through mpv (video phase). |
| HEIC/HEIF, AVIF, JPEG XL | FFmpeg (already shipped) | FileHub's thumbnails already use this. No Microsoft Store extensions needed (HEVC's is paid). |
| EXR, Radiance HDR | FFmpeg | First pass: FFmpeg's simple conversion to 8-bit (highlights clip). Proper tone mapping comes with the decode helper. |
| PSD | FFmpeg | Merged composite only. |
| TGA, DDS, QOI, JPEG 2000, PCX, PPM, SGI | FFmpeg | |
| Camera RAW | Embedded JPEG (a step after the first pass) | Until then, the stored thumbnail. Full development comes later. |
| SVG | Later (decode helper) | |

---

## 8. Later: the decode helper (Magick.NET, out of process)

- `FileHub.exe --decode-host` (same exe, no window): started on demand, exits after ~60 s idle. *Trade-off to settle
  then:* the same exe is simplest, but it puts Magick.NET's ~25 MB of native code inside the 141 MB `FileHub.exe`, and
  each helper start loads the whole .NET app. A small separate helper, downloaded as a Library piece, keeps FileHub's
  exe as it is. Decide when phase 7 starts, with a measured start time for each option.
- Protocol: a named pipe for requests (`path, maxW, maxH, frame`) and a memory-mapped file for pixels, so there's no
  copy through the pipe.
- **Magick.NET-Q16-HDRI** (Apache-2.0, ~25 MB native) brings HEIC/AVIF/JXL via libheif, LibRaw for real RAW, layered
  PSD, SVG, EXR and proper ICC/CMYK handling.
- Why a separate process: GlassHouse's two native heap crashes, Q16-HDRI's large buffers (freed by process exit, not
  FileHub's GC), and the shell must never crash.
- It could later take over FFmpeg's picture work for thumbnails too, avoiding a process start per batch.

---

## 9. Phase 0: the spike (do this first, about a session, throwaway code in the scratchpad)

A bare WPF window with the same `WindowChrome` as `ExplorerWindow` (glass frame 32 px), an `HwndHost` inside a
`ContentControl` (so it can be taken out and put back the way tab switches do with `Host.Content = null`), and
`mpv.exe --wid` from the official 0.42 zip, with the fixed command line from section 5, over a JSON pipe. It answers:

1. **HDR in a child window:** with Windows HDR on, does an HDR10 file pass through? Check `video-target-params`:
   `gamma` should read `pq`. Also check it on a second, SDR monitor. Check the green-lines and dropped-frames reports
   (NVIDIA RTX 3060 here).
2. **Resize smoothness:** drag the divider fast and animate 200 ms. Is there black flashing or stretching? Compare
   mpv's own parent-tracking hook with FileHub calling `SetWindowPos` itself. *Fallback:* hide the surface during the
   animation and show a still frame (`screenshot-raw`) in WPF.
3. **Focus and input:**
   - Does the WPF window keep the keyboard after clicking the video?
   - Does the mouse wheel reach mpv or WPF?
   - Do FileHub's `KeyboardHook` shortcuts still post correctly?
   - Does uosc's timeline drag work?
4. **Re-parenting:** what happens on a tab switch (WPF parks the child) and a tab tear-off (new top-level window)?
5. **Testing in the background:** in `--test` mode (off-screen, no-activate), does mpv still render, and does
   `PrintWindow(…, 2)` capture it? If not, test with `screenshot-to-file` and property dumps instead of `--snap`.
   In test mode the window sits at x ≈ -32768, and DXGI may skip presenting a window that's entirely off-screen. So also
   check *progress* over IPC (`time-pos` advancing, `estimated-frame-number`), which doesn't depend on pixels.
6. **Timings:** cold mpv start, warm `loadfile` to first frame, and memory of an idle mpv.
7. **A frozen mpv** (new): suspend mpv's process (`NtSuspendProcess`) while FileHub resizes, switches tabs and closes
   the viewer. FileHub's window must stay responsive (no `UI thread busy` stall file), and the background watchdog must
   kill mpv and show "Playback stopped" within ~2 s.
8. **DPI** (new): move the window between monitors with different scaling (the owner has two). The video must still
   fill the host exactly, with no gap or overflow.
9. **Packaging** (new): does `mpv.exe` need `vcruntime140.dll` (section 5)? Does renaming or deleting a playing file
   from Explorer succeed? Does a click on the video leave keyboard focus with WPF (`--focus-on=never`,
   `--input-vo-keyboard=no`)?

**Decision gate:** if items 1–4 and 7 pass out of process, build it that way. If the input coupling or tear-off
misbehaves, switch to in-process LGPL libmpv. The UI and IPC-level code is nearly the same either way. Write the
results into this doc (a "Spike results" section) before phase 1 starts, so later chats build on measured numbers
rather than guesses.

---

## Spike results (2026-12-19)

Run headless (`--auto`, `--diag`) on **the owner's other PC, not the main one**: Windows 10 Pro 22H2 (19045.6456),
AMD Radeon integrated graphics (no NVIDIA), **one** monitor 1920×1200 at 120 DPI (125%), SDR (DXGI colour space 0,
8 bits, 270 nits). mpv 0.42.0 official msvc zip, uosc 5.13.0, thumbfast (master), all with `--hwdec=auto-safe`. Test
clips made with FileHub's FFmpeg (libopenh264 720p SDR + .srt; 10-bit SVT-AV1 1080p tagged bt2020/PQ/bt2020nc with
HDR10 mastering metadata, since this FFmpeg has no NVENC here and no x264). Throwaway code and full numbers:
the scratchpad `spike\results.md` / `results-diag.md`. No foreground change was caused by the spike in any run.

| # | Check | Measured | Verdict |
|---|---|---|---|
| 1 | HDR | Windows HDR off on the only output. mpv read the clip right (`gamma pq`, `bt.2020`, max-luma 1000, d3d11va `p010`), target `gamma2.2`/`bt.709` (tone-mapped to SDR, as it should with HDR off), `target-colorspace-hint=auto`, 0 dropped/delayed frames. | **needs-owner** (main PC, HDR on: target gamma should read `pq`) |
| 2 | Resize, 200 ms animations, ~35 frames | (a) mpv's own hook: 4 frames still off one frame later (max 69 px). (b) UI-thread `SetWindowPos(child, ASYNC)`: 0 frames off. (c) the same call made on a worker thread: 1 frame off (48 px). All exactly 0 px after 300 ms. | **pass with (c)**; flicker look is needs-owner |
| 3 | Focus | Starting mpv and loading files changed no focus or active window on our thread or mpv's; foreground never changed. | **pass** headless; click-on-video is needs-owner |
| 4 | Re-parenting | Park (`Content = null`): host goes to WPF's parking HwndWrapper, mpv child survives, video and **audio keep playing** (time-pos, frame number, audio-pts all advance), fills 0 px off on return. Tear-off to a 2nd window and back: same child, keeps playing, 0 px off, also after resizing the new window. | **pass** |
| 5 | Off-screen | At x = -32000 time-pos and frames advance normally. `PrintWindow(…, 2)` captures the video (lit area = exactly the 16:9 picture inside the host), off-screen and at HWND_BOTTOM. `screenshot-to-file` works. | **pass** |
| 6 | Timings (median of 5) | Cold start to IPC ready **39 ms** (first run of a session 60–240 ms). Warm `loadfile` to `playback-restart` **62–68 ms**, but the **first** load after a start takes **0.56–1.1 s** (HDR AV1 1080p: 0.59 s). Idle mpv **61–63 MB** private, playing 720p **220–256 MB**. | **pass** (see plan change 3) |
| 7 | Frozen mpv (NtSuspendProcess) | **Fails as written:** `SetWindowPos(SWP_ASYNCWINDOWPOS)` on mpv's child from the UI thread blocked **3,010 ms** (until mpv was resumed): the parent and child threads share an input queue, and Windows only posts the call for a thread on a *different* queue. From a worker thread: 0 ms. With (c): resize 17 frames in 200 ms, park/unpark 203 ms, UI worst round trip 100 ms; watchdog killed mpv 1.84 s after suspend (2.04 s after its last answer). Close in plan order: quit + 500 ms + kill 574 ms (off UI), then destroy host 2.5 ms, UI worst 0.6 ms. Wrong order (destroy host while mpv hung) blocked the UI thread **4,014 ms** (until the safety resume). `SetParent(mpvChild, NULL)` also blocks (3 s). Kill of a hung mpv: process gone in ~65 ms, its child window with it. | **pass with the worker-thread fix** |
| 8 | DPI | Only one monitor (120 DPI): nothing to move between. On-screen at HWND_BOTTOM: 0 px off. | **needs-owner** (main PC, two monitors) |
| 9 | Packaging | `mpv.exe` imports **VCRUNTIME140.dll, VCRUNTIME140_1.dll, MSVCP140.dll** (present here, not on a clean PC); everything else is System32 or `vulkan-1.dll` beside it. Renaming and then deleting the playing file both succeed, and playback carries on. uosc self-test (`--msg-level=all=warn`): exit 0, no warning lines at all. `--no-config --vo=null … av://lavfi:testsrc` exits 0. Subtitle `.srt` beside the clip auto-loads. | **pass**, ship the VC runtime |

**Decision gate: out of process (`mpv.exe --wid`), as planned.** Items 2–5 and 7 pass once the child resize moves off
the UI thread; nothing measured favours in-process libmpv (not measured, but its window would live on mpv's own thread,
so the same input-queue sharing would apply). Clicking (item 3) passed in the hand test below. **Items 1 (HDR with
Windows HDR on) and 8 (two monitors with different DPI) still need the main PC.** Check them at the start of phase 3,
when the real viewer exists, rather than carrying the throwaway spike across (phases 1–2 don't depend on them).

**Changes the results force on the plan:**
1. **Resize mpv's child from a dedicated worker thread, never the UI thread** (section 5 said `SWP_ASYNCWINDOWPOS` makes
   it safe from anywhere: wrong). The thread has no windows, so it isn't input-attached to mpv and Windows really posts
   the call. Keep only the latest size per host. Same for any other call on mpv's window (`SetParent`,
   `ShowWindow`…): none from the UI thread, and no `SetParent` on mpv's child at all.
2. **The close order is confirmed and mandatory**, including when a whole Explorer window closes: kill/quit mpv
   (off the UI thread) *before* WPF destroys the host, or the UI thread hangs as long as mpv does.
3. **A warm mpv needs one real load before the first video:** the first `loadfile` after a start costs 0.5–1.1 s (GPU
   and decoder setup), later ones ~65 ms. When the warm mpv starts, load the built-in test pattern
   (`av://lavfi:testsrc`, paused, hidden) once, so the user's first video is fast.
4. **A parked host keeps playing, with sound.** Tab switches must pause (or mute) explicitly; WPF's parking does
   nothing to mpv.
5. **Ship `vcruntime140.dll`, `vcruntime140_1.dll` and `msvcp140.dll`** app-local in the mpv Library folder (or check
   for them and fall back to the mingw zip); add a missing-runtime check to the self-test.
6. Testing: `PrintWindow(…, 2)` and `screenshot-to-file` both work off-screen, so `--snap` style checks of the viewer
   are possible in the background.

### Hand test (2026-12-19, real mouse and keyboard, owner away; same PC as above)

Driven with real `SendInput` clicks, keys and drags on `Spike.exe --show sdr.mp4`, checking the foreground before every
input. Flicker was measured from screen captures (~20 per second) as black area beyond the letterbox the frame's size
should have, not judged by eye.

| Check | Result | Verdict |
|---|---|---|
| Click the video, then Space and Right | Keyboard focus stayed on the WPF window. Space paused (WPF saw it), Right seeked. | **pass** |
| Seek precision | A plain `seek 5 relative` from 8 s landed on **0 s** (keyframe seek, and the clip has sparse keyframes). `relative+exact` landed on 13 s. | **fix:** exact seeks |
| Mouse wheel over the video | Reached neither WPF's `PreviewMouseWheel` nor mpv (volume unchanged). | **fix:** host handles it |
| uosc timeline by real mouse | Nothing: no timeline on hover, a drag didn't seek, mpv's `mouse-pos` stayed `hover:false`. Cause: mpv disables its own window under `--wid` (above). | **fix:** forward input |
| uosc with input forwarded over IPC (`mouse x y`, `keydown`/`keyup MBTN_LEFT`) | Timeline appeared, with the thumbfast preview on hover, and a drag seeked. | **pass** |
| Divider animation, 200 ms | With the worker-thread child resize: 1 of 29 frames had a thin black edge (worst 7% of the area). Without it: 5 of 28 (worst 9%). No full black flashes. | **pass** (keep the child resize) |
| Fast window-edge drag (left edge, 450 px in 300–600 ms) | Video kept up: worst 2.3% extra black. | **pass** |
| Window-edge drag where the video touches the edge (right edge) | **The window couldn't be resized from that edge:** the host window took the hit test, so Windows never saw the resize border. | **fix:** hit-test pass-through |
| Tab out/in | Video back, filling the host exactly. Audio kept playing while parked (known, rule 4 above). | **pass** |
| Tear-off and bring back | Video rendered in the new window (0.3% extra black) and back again, playback continuous. | **pass** |
| Frozen mpv, with real clicks and drags | The window answered pings in 0–17 ms, a button click was handled, and the watchdog killed mpv after 2.03 s. **A window-edge drag made during the freeze didn't resize the window.** | **pass** (2 s at most, then recovered) |
| After the watchdog kill | **thumbfast's own helper `mpv.exe` was left running**, and was still there after the spike closed. | **fix:** job object |
| Fullscreen | Video filled the screen (0.6% extra black). | **pass** |

**Changes the hand test forces on the plan (on top of 1–6 above):**
7. **FileHub forwards the mouse to mpv.** The host window's `WndProc` turns `WM_MOUSEMOVE` into `mouse <x> <y>` (physical
   pixels, the host's client coordinates), button down/up into `keydown`/`keyup MBTN_LEFT` (also `MBTN_MID`,
   `MBTN_BACK`/`FORWARD`, double-click `MBTN_LEFT_DBL`), and sends them over a dedicated IPC connection without waiting
   for replies. Right-click opens FileHub's own menu. **The wheel is FileHub's**: volume by default, rebindable. The host
   is FileHub's own window, so this runs on FileHub's side with no cross-process calls. Still to check in phase 3: what
   to send when the mouse leaves, so uosc hides (`TrackMouseEvent` + `WM_MOUSELEAVE`).
8. **Seeks are exact:** the arrow keys send `seek <n> relative+exact`. A keyframe seek can jump many seconds on files
   with few keyframes.
9. **Keep the window's resize border reachable:** where the host touches a window edge, its `WndProc` answers
   `WM_NCHITTEST` with `HTTRANSPARENT` inside the resize border (6 px, WindowChrome's `ResizeBorderThickness`). That
   works because the host lives on FileHub's own UI thread.
10. **Start mpv inside a Windows job object** (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`), so killing mpv, a FileHub crash or
    FileHub's exit always takes its children with it (thumbfast starts its own `mpv.exe`).
11. Accepted: while mpv is frozen, a window-edge drag may do nothing until the watchdog's kill (≤ 2 s). Clicks and
    rendering keep working.

---

## 10. Build phases (each one ships as its own release)

**The first pass is phases 1–3.** Each is small enough to finish properly and ships as its own release. Each has a
**done means** list, checked in the background (pc-testing) before release, plus the owner's own look at what needs
eyes. Everything after phase 3 is an improvement on a base that already works, in the order listed, one release each.

**Every phase's "done means" also includes:** no new `stall-*.txt` files, no `Slow viewer` log lines on the test
folder, a sleeping drive (`--test-asleep`) never woken by browsing, the shown file renamable and deletable from the
list, and FileHub's private memory back within ~20 MB of its start value a minute after the viewer closes.

1. **Media pane shell** (no new dependency).
   - Replace `PreviewPane` with `MediaPane`: a resizable divider with a remembered width, the drag/fling state machine,
     Full window by collapsing siblings, the layout snapshot, Esc/Back/edge-grip, animations.
   - It shows today's preview content (thumbnail, props, text). The key-routing rules (section 6) start here.
   - It's the riskiest piece of the user experience, so it gets done right first.
   - *Done means:* `--viewer full|split|close` and `--viewer-state` work in test mode. Leaving Full restores the layout
     exactly (nav width, dual pane, tab strip, selection scrolled into view). The window title stays the folder name. The
     owner has tried drag and fling with real input.
2. **Picture viewer** (no new dependency).
   - WIC (+ FFmpeg fallback) and FFmpeg formats, stored thumbnail → sharp, zoom/pan/rotate, the size ceiling, prefetch
     ±1 under a 256 MB budget, colour handled once, info overlay, Copy image, the "Open pictures and videos in FileHub"
     setting. Animated files show their first frame.
   - *Done means:* placeholder under 16 ms and sharp under 100 ms for a 24 MP JPEG (logged), holding → through 200
     pictures leaves no stale image and no memory growth, an iPhone HEIC at full size, and the colour acceptance check
     (section 7).
3. **Video player** (the mpv piece).
   - The mpv Library piece (official zip, self-test, keep previous), one warm mpv per window, IPC client, background
     watchdog, the fixed command line.
   - uosc themed from FileHub's accent/theme, plus FileHub buttons (Back to files, Show in folder, Open with).
   - Subtitles and tracks (uosc menus), mute/autoplay per your call, right-click → FileHub menu, the "Media viewer"
     Shortcuts group, a small Hub "Media viewer" page. Animated pictures play here.
   - *Done means:* the spike's checks pass again inside the real `ExplorerPane` (tab switch, tear-off, dual pane, frozen
     mpv). An HDR10 file shows `video-target-params` gamma `pq` with Windows HDR on. No ghost audio after switching tabs or
     closing. The first frame after a warm `loadfile` is logged under budget.

**Phase 1 shipped in 0.3.194 (2026-12-19). What phases 2 and 3 build on:**
- `enum ViewerState {Closed, Split, Full, Fullscreen}` lives in `UI\Controls\MediaPane.xaml.cs`. `ExplorerPane` has
  `SetViewerState(s, animate)`, `ViewerStateChanged`, `LeaveViewer()`, `ToggleFullscreen()`, `StepMedia(±1)`,
  `MediaItem`/`MediaItemChanged`. `ExplorerWindow` reacts to `ViewerStateChanged` (window snapshot, caption, fullscreen) and
  calls `EndFull()` (Split, no animation) before a tab switch, tab close/tear-off, dual-pane toggle or window close.
- **The picture/video host goes in `MediaPane.StageHost`** (an empty, collapsed Grid above today's preview content). Full
  window only collapses siblings and changes column widths: `Media` never changes parent or host.
- Keys: the "Media viewer" group (`Shortcuts.MediaViewer`, left out of `SetAppKeys`) is routed in
  `ExplorerWindow.OnPreviewKeyDown` → `RunMediaShortcut` only while the pane is Full/Fullscreen or
  `Media.IsKeyboardFocusWithin`; Alt+Left in Full means leave. Phase 3 adds play/pause, seek etc. to that group and switch.
  Enter/double-click opening into Full is **not** in phase 1 (phase 2, with its setting).
- Fullscreen swaps in a captionless `WindowChrome` and sizes the window to the monitor with `Native.SetWindowBounds`
  (layout only in `--test`). The Back button shows only in Full, not fullscreen. Whether a bottom, non-auto-hide taskbar
  stays above it is unchecked (both of the owner's taskbars auto-hide).
- Measured (test mode, E-cores): state changes 12-190 ms to idle including the 180 ms settle; one `Slow viewer state
  change Full→Closed: 334 ms` in dual pane (the other pane's list re-showing). No stall files.
- **Testing:** `--viewer full|split|close|fullscreen|leave|next|prev` and `--viewer-state <file.json>` (state, widths,
  what's visible, caption vs Title, selection in view). Real input (owner away, 2026-12-19, all passed): UIA AutomationIds
  `Media`, `ExpandBtn`, `BackToFiles` (present only in their state, so they tell the state); the divider has no UIA
  element, so grab it at `Media`'s left + 1. Fling = 300 px in 8 steps of 12 ms; slow drag = 20+ steps of 30 ms and a
  250 ms hold. In PowerShell, type helper parameters `[int]`: a bare `-150` argument arrives as a string.

**Phase 2 shipped in 0.3.195 (2026-12-19). What phase 3 builds on:**
- `Core\Shell\PictureDecoder.Decode(path, maxLongSide, ct)` → `DecodedPicture` (frozen bitmap, true upright size, frames,
  error, ViaFfmpeg). Routing by extension (`WicExts`, `FfmpegExts`, `RawExts`); WIC failures fall back to FFmpeg. Files are
  read whole with ReadWrite|Delete sharing, then closed. **Colour:** WIC applies a non-sRGB embedded profile while decoding
  (`BitmapCreateOptions.None`); untagged and sRGB files (matched by their rXYZ/gXYZ/bXYZ primaries, `IsSrgb`, not by name:
  Windows' calibrated display profile mentions "sRGB") decode with `IgnoreColorProfile` (the transform costs ~60 ms on a
  24 MP photo at 1920 px). `ColorConvertedBitmap` refuses the decoder's own `ColorContext` ("not valid"), so the plan's
  explicit step doesn't work. CMYK → `FormatConvertedBitmap` Bgra32. Checked: a red patch tagged with
  CalibratedDisplayProfile-4 shows 250,12,1 (Windows' own engine: 251,13,2), CMYK cyan 0,159,214.
- `UI\Controls\PictureView` (in `MediaPane.StageHost`): Image at true size under one MatrixTransform; `Kind` =
  placeholder/sharp/full/error/asleep/none. `MediaPane` owns the pipeline: stored thumbnail (`App.Imaging.Stored`, on the
  UI thread, 0-2 ms warm, ~20 ms first) → screen-fit decode at the **window's** long side (latest wins, `_pending` per key
  with its CTS) → prefetch ±1 through `Neighbor` (= `ExplorerPane.MediaNeighbor`, shared with `StepMedia`), at most 2
  decodes at once (static `Gate`), 256 MB budget. Stepping clears the selection for a moment (`Show(null)`), so hiding a
  picture keeps the cache; only `Release` (Closed, Unloaded) drops it and calls `ReleaseMemorySoon`. Full/fullscreen hold
  `Native.FullSpeed(true)`. `ExplorerPane.OnItemActivated` opens a single picture in Full when
  `Explorer.OpenMediaInFileHub` is on (sleeping drive: `WakeThen`, then `Media.ViewNow`).
- Keys `viewerfit/vieweractual/viewerrotate/viewerrotateleft/viewerinfo/viewercopy` (0, 1, R, Shift+R, I, Ctrl+C) return
  false with no picture shown, so the list keeps them. `ExecuteFor(cmd, sel, woken)` now runs once after a wake (it looped
  under `--test-asleep`).
- Measured (test mode, this PC): 24 MP baseline JPEG 52 ms (smooth, 1.5 MB) to 140-165 ms (noise-heavy, 12.6 MB; a plain
  console decode is 127-144 ms, so it's WIC's own speed); a progressive 14 MP web JPEG ~500 ms at any size (FFmpeg
  ~280 ms but ignores ICC: left as a `shortcut:` in `Decode`; fixed 2026-12-21: WIC decodes a progressive JPEG twice, once
  just to count its scans, unless the last level is set first, so `FromProgressive` counts the scans itself and sets it
  through WIC's COM: 10 MP 145 → 97 ms, 24 MP 620 → 370 ms at 1920 px, same pixels; FFmpeg was slower than that, 115-340 ms); prefetched steps 0-1 ms; 12 MP 36 ms; AVIF via FFmpeg
  ~150 ms. Holding → through 200 pictures (`--viewer hold 199 33`) ended on the right picture, sharp; private memory back
  within 1 MB of its start a minute after the viewer closed (838 MB while showing a 6000×4000 at full resolution). No
  stall files. `--test-asleep C`: browsing with the pane open woke nothing; View and Enter woke once and loaded.
- **Unchecked:** an iPhone HEIC tile grid at full size (no HEIC on this PC; `FromFfmpeg` uses no `-map` so FFmpeg joins the
  grid itself — `ShellImaging.FromFfmpeg`'s thumbnails use `-map 0:V:0`, which may give one 512 px tile), animated WebP
  frame counts, and everything that needs a real mouse (wheel feel, pan glide, double-click, right-click menu) and eyes
  (colour next to Windows Photos): the owner tests these after release. Not done: "shown file deleted → show the next
  item" (the list just clears its selection) and Enter as the View action inside a sleeping-drive Full window.
- **Test gotchas:** every `/select,<file>` launch opens a new window; `--viewer-state` reads the newest window but
  `--pane-command` runs in `ExplorerWindow.Front`, so keep one test window (close the others with WM_CLOSE by title).
  Colour: `--snap` then read pixel runs along the patch row with System.Drawing (synthetic patches, no private photos).

**What phase 3 needs from phase 2:**
- Videos: add a video branch beside `IsPicture` in `MediaPane.Show` (a video host in `StageHost` next to `PictureView`,
  never re-parented); route `OnItemActivated`'s video case (now its default app) through `OpenInViewer`.
- Animated GIF/WebP/APNG: `DecodedPicture.Frames > 1` already marks them; hand those to mpv with `--loop-file=inf` and
  keep the first frame as the placeholder.
- Sleeping drives: reuse the `asleep` stage and `ViewNow` (a Play button instead of View); prefetch never touches videos.
- The 200 ms rest before `loadfile` fits `Show`'s latest-wins: start the timer where `Decode` is called for pictures.
- Keys: add play/pause, seek and the rest to `Shortcuts` and the id list in `ExplorerWindow.OnPreviewKeyDown`; ← → there
  are already `viewernext/viewerprev` (pictures), so seek needs its own ids with a "video shown" check in `RunMediaShortcut`.
- `Release()` is the place to pause/stop mpv on tab switch and close (no ghost audio).

**Phase 3 shipped in 0.3.196 (2026-12-20). What later phases build on:**
- `Library.Mpv` (mpv-player/mpv `mpv-vX.Y.Z-x86_64-pc-windows-msvc.zip`, `FromSystem` copies vcruntime140/vcruntime140_1/msvcp140 from System32 beside it, `SelfTest` = `Mpv.SelfTest`: `--version`, test pattern, then with FileHub's scripts at warn level; a failing new build never replaces the old). uosc 5.13.0 is embedded (`src\FileHub\Assets\mpv`, LogicalName `mpv/...`, no `ziggy` helper, so uosc's "Search online" for subtitles fails) and written by `Mpv.WriteConfig(conf)` once per FileHub version; `uosc.conf` is generated from FileHub's accent/theme (`Mpv.cs`) and live theme changes go through mpv's `script-opts` (uosc re-reads them). thumbfast is **not** shipped yet (phase 6).
- `Core\Shell\MpvPlayer` = one mpv per Explorer window (started at the first video, quits after 5 min without one, job object kill-on-close, out of efficiency mode), JSON IPC on `\\.\pipe\filehub-mpv-<pid>-<n>` plus a fire-and-forget input connection, watchdog ping every 0.5 s with a 2 s timeout, child resize on its own windowless thread, close order quit → 500 ms → kill → destroy host (ExplorerWindow cancels its close once for it; App exit kills every mpv). `UI\Controls\VideoHost` is the HwndHost (mouse forwarding, `keydown/keyup MOUSE_ENTER` — `keypress MOUSE_ENTER` didn't set hover — and `keypress MOUSE_LEAVE`, wheel = volume or seek (`Viewer.WheelSeeks`), HTTRANSPARENT in the 6 px resize border, double-click = Full toggle, right-click = `VideoMenuRequested`). Extra command-line options beyond section 5's: `--input-default-bindings=no` (mpv's own MBTN_LEFT_DBL would toggle mpv fullscreen), `--hwdec`, `--screenshot-dir=Pictures\Screenshots` (overrides mpv.conf's).
- MediaPane: `Player`, `IsVideoShown`, `VideoCommand`, `VideoMessage` (uosc buttons send `script-message filehub <cmd>`), `user-data/filehub/full` for uosc's `<user-data/filehub/full>` disposition. Dual pane: the window's mpv's host moves into the pane that plays; the other pane shows the thumbnail + Play. Tear-off: the new window adopts the player unless the old window's remaining tab is using it. Leaving a video pauses at once and `stop`s 1 s later (stopping closes mpv's audio device); coming back loads at the remembered position and pause state.
- **Measured (test mode, main PC, RTX 3060, d3d11va):** cold first frame 475-750 ms (the test-pattern warm-up doesn't set up the hardware decoder or the audio device, so the first video after an mpv start is always "cold"), warm 150-186 ms with audio, 65-146 ms without; ~100 ms of a warm load is mpv opening WASAPI for each file (`ao=null` loads 41-57 ms). Budget for `Slow viewer … first frame` is 250 ms warm. 6 steps 235 ms apart loaded only the last. Watchdog kill 2-2.5 s after a freeze; closing a window with a frozen mpv ~560 ms, no hang. Rename and delete of the playing file work.
- **Unchecked at release** (owner hand-tests): HDR10 with Windows HDR on (`video-target-params` gamma `pq`), two monitors with different DPI, uosc hover/clicks/menus/speed slider with a real mouse, double-click to Full, the right-click menu on screen (Open with…, Properties), real keys, a light/dark switch while playing, the 5-minute idle quit, the Install button with mpv missing, Autoplay "with sound"/"click to play". The Shortcuts page shows the punctuation keys as `OemPeriod`/`OemComma`/`Oem6`/`OemOpenBrackets`.
- Test hooks: `--viewer play|pause|toggle|seek <s>|seekby <s>|mute|volume <n>|freeze|thaw|retry|input "<mpv command>"|key <gesture> [viewer|list]|listtype <text>|menu`, `--window-command newtab|closetab|nexttab|prevtab|dual|tearoff|focusleft|focusright`, `--viewer-state` adds `mpv` and `windowMpv`, `--page mediaviewer`, Dependencies buttons are named `Get<id>` for `--click`.

**After the first pass** (each its own release, in this order unless you reorder it):
4. **Resume positions** (per path + size + modified, in `meta.db`) and **resume bars on video thumbnails** in the list
   (a feature no standalone player can offer). HDR settings in the Hub (`target-colorspace-hint-mode`).
5. **Camera RAW previews** (embedded JPEG, section 7), **huge-image tiles**, wider prefetch, slideshow, Set as wallpaper.
6. **One-stop shop:** FileHub as the default app for pictures/videos (`DefaultApps`). `FileHub.exe --view <file>` opens
   straight into Full window on that folder (FileHub is resident, so it opens instantly), and Esc reveals the folder.
   Timeline hover thumbnails (thumbfast). Audio files with cover art. Media keys and Windows' media flyout handled by
   FileHub.
7. **Exotic images:** the Magick decode helper, real RAW development, SVG, layered PSD, heavy ICC/CMYK TIFFs, HDR stills
   done properly.

### Data FileHub keeps
- Resume position per video (path + size + modified), in `meta.db` rather than mpv's `watch_later` files, so it can
  feed the list's progress bars.
- Per-window pane width, plus `Viewer` settings in `AppSettings`.
- `FileHub-Data\mpv\` for `mpv.conf`, `input.conf`, `scripts\`, `script-opts\` (a "Edit mpv settings" button for power
  users).

### New shortcuts (group "Media viewer", rebindable)
These act only while the viewer has focus or is in Full window (section 6), so Space, the arrows, Enter and the letters
keep their file-list meaning in Split mode. The group stays out of `KeyboardHook.SetAppKeys`.

| Key | Action |
|---|---|
| Space / K | Play/pause |
| ← → | Seek 5 s (video) / previous/next (pictures) |
| Ctrl+← Ctrl+→ | Previous/next file (video) |
| J / L | Seek 10 s |
| ↑ ↓ | Volume |
| `,` `.` | Frame step |
| `[` `]` | Speed |
| M | Mute |
| C / V | Subtitles on/off / next track |
| A | Next audio track |
| S | Screenshot |
| F / Enter | Full window |
| F11 | True fullscreen |
| Esc | Leave |
| 0 / 1 | Fit / 100% (pictures) |
| R / Shift+R | Rotate |

### Testing (pc-testing rules: background first)
- New CLI hooks:
  - `--view <file>`
  - `--viewer <cmd>` (play, pause, seek, next, full, split, close)
  - `--viewer-state <file.json>`: a dump of mpv properties (time-pos, video-params, video-target-params, hwdec-current,
    track-list) plus pane state and width.
  - These read results as **text**, not screenshots.
- Gesture timing and thresholds, wheel feel and real HDR on the panel need real input or your eyes: ask whether you'll
  step away or test yourself.
- Speed checks go in the log, like `Slow Start menu open`: `Slow viewer: <file> placeholder N ms, sharp N ms` when over
  budget.

---

## 11. Your calls (decided 2026-12-19)

**The owner picked the recommended option for all eight:** autoplay muted in the pane (never on a sleeping drive),
hardware decoding on for playback, uosc themed to FileHub, Full window hides the tab strip, Enter/double-click opens
FileHub's viewer (with a setting to switch back), Space plays/pauses (but never in the middle of typing a name to jump
to it), an opt-in default-app button later, and Full window unmutes unless you muted it yourself.

1. **Video in the side pane:** autoplay muted (recommended) / autoplay with sound / click to play.
2. **Hardware decoding for playback:** recommended **on** (`hwdec=auto-safe`). Your "no GPU decode" rule was about
   thumbnails (device setup per process made them slower). Playback keeps one device open, and 4K HEVC 10-bit HDR in
   software would load the CPU heavily.
3. **Player controls:** uosc themed to FileHub (recommended, for the reasons in section 4) vs. FileHub-drawn controls
   *below* the video only (no overlay, uses some height).
4. **Full window hides the tab strip too?** Recommended yes. The caption row stays either way.
5. **Enter/double-click on pictures and videos** opens FileHub's viewer (recommended, with a setting) or the Windows
   default app.
6. **Space in the file list** plays/pauses the pane (Quick Look style)?
7. **Making FileHub the default app** for pictures and videos (phase 6): an opt-in button in Hub → Default apps.
8. **Sound when going Full window** (new): if the side pane autoplays muted, does Full window unmute? Recommended yes,
   unless you muted it yourself.

---

## 12. Risks and how each is handled

| Risk | Handling |
|---|---|
| HDR passthrough doesn't work in a child window | Spike item 1. Tone-mapped SDR still works, and true fullscreen (F11) could hand mpv its own top-level window as a fallback. |
| Live resize flicker | Spike item 2. Fallback: a still-frame stand-in during animation. |
| A new mpv release breaks something (or the pinned uosc) | Stable releases only (about two a year), a self-test with the scripts loaded before swap-in, keep the previous build. |
| FileHub's UI thread blocked by a synchronous message to a hung mpv | Async resizes only, commands over the pipe, quit/kill before the host window is destroyed, watchdog off the UI thread. Spike item 7. |
| Fast arrow-key browsing piles up decodes or loads | Latest-wins cancellation for pictures, a 200 ms rest before a video's `loadfile`. |
| The viewer locks the file it shows | `FileShare.ReadWrite \| Delete`, read fully, close, freeze. A rename while viewing is in every phase's "done means". |
| A viewer key swallowed while typing in a text box | Viewer keys only with viewer focus or in Full window, never through the keyboard hook. |
| mpv needs a runtime that isn't installed | Spike item 9. Ship the runtime DLLs app-local, or use the mingw build. |
| mpv hang freezes FileHub's window | IPC watchdog kills and restarts at the same position. |
| Decoder or driver crash | Out of process: FileHub shows "Playback stopped, retry" and stays up. |
| Memory creep while browsing pictures | Budgeted cache (256 MB, screen-fit decodes only), authoritative eviction, `Native.ReleaseMemorySoon` after the viewer closes. |
| Waking sleeping drives | Pane preview only reads the index and thumbnails. Opening = a real action = wake first. No prefetch on asleep drives. |
| UI-thread stalls | All decode and IPC is off-thread. Only `Dispatcher.BeginInvoke` results come back. The watchdog's stall files show any regressions. |
| Phone (`::WPD:`) and archive (`ZipFolder`) items | v1: opening copies to temp first (existing `DeviceActions`/7-Zip paths); the pane shows the stored thumbnail. |
| Licences | FileHub stays MIT. mpv is a separate downloaded program. uosc/thumbfast licence files ship with the scripts. Magick.NET is Apache-2.0. No GlassHouse (GPL) code. |

---

## Sources
- mpv manual: <https://mpv.io/manual/master/>. libmpv API: <https://github.com/mpv-player/mpv/blob/master/include/mpv/client.h>.
  mpv's Windows embedding code: <https://github.com/mpv-player/mpv/blob/master/video/out/w32_common.c>.
- mpv official releases (Windows builds since 0.41): <https://github.com/mpv-player/mpv/releases>. Their CI build
  script: <https://github.com/mpv-player/mpv/blob/v0.42.0/ci/build-win32.ps1>. Options checked in the 0.42 manual
  (`DOCS/man/options.rst`): `--wid`, `--focus-on`, `--input-vo-keyboard`, `--media-controls`,
  `--target-colorspace-hint(-mode)`. `gpu-next` became the default in 0.41's release notes.
- Third-party builds (manual fallback only): <https://github.com/shinchiro/mpv-winbuild-cmake/releases>,
  <https://github.com/zhongfly/mpv-winbuild/releases>. Install page: <https://mpv.io/installation>.
- HDR passthrough reports: <https://forums.plex.tv/t/hdr-metadata-passthrough-plex-htpc-for-windows/794358>.
- uosc: <https://github.com/tomasklaen/uosc>. thumbfast: <https://github.com/po5/thumbfast>. Licence listings:
  <https://aur.archlinux.org/packages/mpv-uosc>.
- libVLC 4 status: <https://code.videolan.org/videolan/vlc/-/milestones/103>,
  <https://code.videolan.org/videolan/LibVLCSharp/-/milestones/5>.
- WPF airspace: <https://learn.microsoft.com/en-us/archive/blogs/dwayneneed/mitigating-airspace-issues-in-wpf-applications>.
  WPF software fallback: <https://learn.microsoft.com/en-us/archive/blogs/jgoldb/software-rendering-usage-in-wpf>.
- DXGI flip model: <https://learn.microsoft.com/en-us/windows/win32/direct3ddxgi/dxgi-flip-model>. HDR on Windows:
  <https://learn.microsoft.com/windows/win32/direct3darticles/high-dynamic-range>.
  HDR detection: <https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_6/ns-dxgi1_6-dxgi_output_desc1>.
- Magick.NET: <https://github.com/dlemstra/Magick.NET>. ImageMagick formats: <https://imagemagick.org/formats/>.
- GlassHouse notes: `Projects\GlassHouse\source\CLAUDE.md` (sections 5–7, "Magick.NET-Specific", "Full screen").
