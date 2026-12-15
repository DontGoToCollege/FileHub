# FileHub Media Viewer: research and build plan

Written 2026-12-15 (FileHub 0.3.184). Research only: nothing here is built yet.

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
| Image formats, first release | Windows' built-in decoders (WIC), plus the FFmpeg FileHub already has, plus the full-size JPEG that camera RAW files carry inside them | No new dependency. That covers JPG/PNG/GIF/BMP/TIFF/WebP/ICO/JXR/HEIC/AVIF/JXL/EXR/HDR/PSD (merged image)/TGA/DDS/QOI and RAW viewing. |
| Image formats, later | A small "decode helper" process running Magick.NET | For true RAW development, layered PSD, SVG, colour profiles and HDR stills. It runs in its own process because Magick has crashed GlassHouse before (see section 3), and FileHub must never go down. |
| Pane → full window | The viewer **never moves**: everything around it collapses | Moving a video surface to a different place in the window recreates it, which is the source of most embedding bugs. Collapsing the siblings is simple and reliable. |
| Where mpv comes from | FileHub's existing **Library** downloader (like FFmpeg, PDFium and 7-Zip) | Same checked-download pattern (SHA-256 required). Both shinchiro's and zhongfly's Windows builds publish digests today. |

**The first step is a one-day spike, not the feature** (section 9). It answers the five questions no amount of reading
settles: HDR inside a child window, resize smoothness, keyboard and mouse focus, mpv surviving a tab tear-off, and capture
for background tests.

---

## 2. What FileHub has today (what the viewer plugs into)

- **WPF on .NET 8**, self-contained single-file exe (~141 MB), ReadyToRun, PerMonitorV2 DPI (`app.manifest`).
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
- **mpv supports exactly this:** its Windows code has a dedicated cross-process path that tracks the parent window's
  size through a WinEvent hook (`video/out/w32_common.c`, `install_parent_hook`). FileHub can also resize mpv's child
  window directly for smoothness.
- **mpv never steals keyboard focus.** It has no `SetFocus` call, so the WPF window keeps the keyboard. FileHub sends
  keys over IPC, and mpv still gets mouse input for its controls (it captures the mouse while dragging the timeline).
- **Control** goes over mpv's JSON IPC on a named pipe (`--input-ipc-server=\\.\pipe\filehub-mpv-<pid>-<n>`):
  `loadfile`, `set_property`, `observe_property` (time-pos, duration, pause, track-list, video-params…) and
  `client-message`/`script-message` for uosc button clicks.
- **Memory:** mpv's RAM lives in its own process and is freed when the viewer closes (FileHub's private bytes stay
  where they are).
- **Thumbnail-on-hover over the timeline** (thumbfast) *needs* `mpv.exe`, so it works out of the box this way.
- **Licensing is clean:** FileHub downloads mpv at runtime and runs it as a separate program. It never links it, so
  mpv's GPL doesn't touch FileHub's MIT licence.
- **Cost:** process start. Mitigate with **one warm, idle mpv per viewer**, started when the pane first opens (or when a
  folder with videos is shown), kept until the window closes. After that, opening a video is just `loadfile`: the first
  frame in ~50–150 ms with hardware decoding.
- **Risk:** a cross-process child window shares an input queue with its parent, so a *hung* mpv could make FileHub's
  window sluggish. Mitigate with a watchdog: if IPC doesn't answer within 2 s, kill mpv, which detaches the window, and
  start a fresh one at the same position.

**In-process libmpv** (zhongfly publishes an LGPL `libmpv-2.dll`, 28 MB 7z with digests) is the fallback if the spike
shows the out-of-process path has a problem. It is the same `--wid` embedding with the same airspace answer, just loaded
into FileHub, and it gives up crash isolation.

### Getting mpv (Library piece)
- Asset: `mpv-x86_64-<date>-git-<hash>.7z` from **shinchiro/mpv-winbuild-cmake** (the main build listed on mpv.io) or
  **zhongfly/mpv-winbuild**. Both put a SHA-256 `digest` on every asset today (checked 2026-12-15: 30–34 MB). Prefer the
  non-`v3` build: `v3` needs AVX2, and you work from several PCs.
- `Library.Extract` handles zip/tgz/msi today. **A .7z needs the 7-Zip piece** (`7z x`), so 7-Zip must install first.
- **These are daily git builds, so regressions happen.** Before a newly downloaded mpv replaces the working one, run a
  self-test: `mpv.exe --no-config --vo=null --ao=null --frames=1` on a tiny bundled clip. **Keep the previous copy** and
  fall back to it if the test fails. zhongfly keeps only 30 days of builds, so pinning a URL won't work.
- **uosc** (LGPL-2.1) and **thumbfast** (MPL-2.0) are small Lua scripts. **Embed pinned, tested versions in FileHub**
  and write them to `FileHub-Data\mpv\scripts` with their licence files, rather than downloading them. They are tested
  together with FileHub's theme settings.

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
- **Dual pane:** each pane has its own viewer, and mpv starts only in a pane that actually shows a video. Starting
  playback in one pane pauses the other.
- **Tab tear-off** moves the pane to a new top-level window. Whether mpv's swap chain survives that is a **spike
  question**. If it doesn't: on unload, remember position, track selection and pause state, then on load in the new
  window `loadfile ... start=<pos>`. That's a ~200 ms hiccup on a rare action.

### Opening from the list
- Selecting a picture or video in Split mode shows it in the pane (a video autoplays per the setting in section 11).
- **Enter / double-click** on a picture or video opens the viewer in **Full window** (setting: "Open pictures and videos
  in FileHub", default on). Other files open as today.
- **Space** in the file list plays/pauses the pane's video (Quick Look style), if you want it (section 11).

---

## 7. The image viewer

### Rendering (WPF)
- One `Image` with a `MatrixTransform` for zoom, pan and rotate. WPF composites it on the GPU, so panning and wheel-zoom
  stay at monitor refresh with no re-decode.
- **Zoom:** wheel zooms *to the cursor*, smoothed with a short animation. Modes: Fit, Fit-if-larger (default), Fill,
  100%, Lock zoom across images. Double-click toggles Fit ⇄ 100% at the cursor. Drag pans, with a little inertia.
- **Too-big images:** WPF falls back to *software* rendering for bitmaps over the GPU's maximum texture size
  ([WPF software fallback](https://learn.microsoft.com/en-us/archive/blogs/jgoldb/software-rendering-usage-in-wpf);
  query `RenderCapability.MaxHardwareTextureSize`). Show a screen-fit version below that limit, and when zoomed in past
  it, decode only the visible region at full resolution as tiles. This is GlassHouse's mip/tile idea, built WPF-side.
- **Background:** theme, black, or checkerboard (for transparency).
- **Overlays** (WPF, no airspace with images):
  - prev/next arrows on hover
  - an info panel (EXIF via the existing `PropertyReader`/index props)
  - zoom %
  - for animations, a frame/play bar.
- **Animated GIF/WebP/APNG/AVIF-sequence:** decode frames on a background thread with a small frame budget. Pause and
  step frames with `,` and `.`.
- **Rotate/flip** for viewing. Saving a lossless JPEG rotation comes later.
- **Slideshow**, **Copy image**, **Set as wallpaper**, **Open with…**, **Show in folder** (when opened from search or
  association).

### Decode pipeline (never on the UI thread)
1. **Instant placeholder (< 16 ms):** `ShellImaging.Stored(path, 256)`, the thumbnail FileHub already has, stretched.
   It is never a file read, so it's safe on sleeping drives.
2. **Screen-fit decode (< 100 ms for typical photos):** WIC with scaling. JPEG uses DCT scaling, so a 24 MP JPEG
   decodes to screen size in ~20–40 ms. Apply EXIF orientation and the embedded ICC profile (`ColorConvertedBitmap` to
   sRGB) once.
3. **Full resolution** in the background, only when zoom goes past the screen-fit scale.
4. **Routing table by extension** (like `ShellImaging.WicExts` today, never "try WIC on everything": game files named
   `.png` flooded it once):
   - WIC: jpg/jpeg/jpe/jfif, png, gif, bmp, tif/tiff, webp, ico, jxr/wdp.
   - FFmpeg (existing `ffmpeg.exe`, PNG over a pipe): heic/heif, avif, jxl, exr, hdr, psd (merged image), tga, dds,
     qoi, jp2, pcx, ppm/pgm, sgi.
   - **Camera RAW** (cr2, cr3, nef, arw, dng, orf, rw2, raf…): show the **embedded full-size JPEG preview**, the way
     FastRawViewer and Photo Mechanic do. It's instant and good enough to view and cull. True RAW development waits for
     the decode helper.
   - Decode helper (later, section 8): svg, layered psd/psb, true RAW, CMYK/ICC-heavy TIFFs, HDR stills done properly.
5. **Prefetch in a spiral** (±1, ±2…) within a memory budget (default 512 MB, setting), with authoritative eviction and
   decodes throttled by budget (section 3). **Never prefetch on a sleeping drive.** A real "open" wakes it first
   (`DriveState.WhenAwake`).
6. **HDR stills** (PQ/HLG AVIF, JXL, EXR, Ultra HDR JPEG): tone-mapped to SDR the GlassHouse way. *Later option:* on an
   HDR desktop, show HDR stills through the mpv surface (`--image-display-duration=inf`), which reuses the video path's
   HDR passthrough.

### Formats and where they come from (first release)
| Format | Decoder | Notes |
|---|---|---|
| JPEG, PNG, GIF, BMP, TIFF, WebP, ICO, JXR | WIC (in Windows) | Fastest path. Animated GIF/WebP frames via WIC. |
| HEIC/HEIF, AVIF, JPEG XL | FFmpeg (already shipped) | FileHub's thumbnails already use this. No Microsoft Store extensions needed (HEVC's is paid). |
| EXR, Radiance HDR | FFmpeg | Tone-mapped. |
| PSD | FFmpeg | Merged composite only. |
| TGA, DDS, QOI, JPEG 2000, PCX, PPM, SGI | FFmpeg | |
| Camera RAW | Embedded JPEG | Full development comes later. |
| SVG | Later (decode helper) | |

---

## 8. Later: the decode helper (Magick.NET, out of process)

- `FileHub.exe --decode-host` (same exe, no window): started on demand, exits after ~60 s idle.
- Protocol: a named pipe for requests (`path, maxW, maxH, frame`) and a memory-mapped file for pixels, so there's no
  copy through the pipe.
- **Magick.NET-Q16-HDRI** (Apache-2.0, ~25 MB native) brings HEIC/AVIF/JXL via libheif, LibRaw for real RAW, layered
  PSD, SVG, EXR and proper ICC/CMYK handling.
- Why a separate process: GlassHouse's two native heap crashes, Q16-HDRI's large buffers (freed by process exit, not
  FileHub's GC), and the shell must never crash.
- It could later take over FFmpeg's picture work for thumbnails too, avoiding a process start per batch.

---

## 9. Phase 0: the spike (do this first, about a session, throwaway code in the scratchpad)

A bare WPF window with `WindowChrome` (like `ExplorerWindow`), an `HwndHost`, and `mpv.exe --wid` over a JSON pipe. It
answers:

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
6. **Timings:** cold mpv start, warm `loadfile` to first frame, and memory of an idle mpv.

**Decision gate:** if items 1–4 pass out of process, build it that way. If the input-queue coupling or tear-off
misbehaves, switch to in-process LGPL libmpv. The UI and IPC-level code is nearly the same either way.

---

## 10. Build phases (each one ships as its own release)

1. **Media pane shell.**
   - Replace `PreviewPane` with `MediaPane`: a resizable divider with a remembered width, the drag/fling state machine,
     Full window by collapsing siblings, the layout snapshot, Esc/Back/edge-grip, animations.
   - It shows today's preview content (thumbnail, props, text).
   - *Testable without any new dependency*, and it's the riskiest UX piece, so it gets right first.
2. **Image viewer:** WIC + FFmpeg + RAW previews, placeholder → sharp, zoom/pan/rotate, tiles for huge images,
   prefetch, animation, info overlay, slideshow, the "Open pictures in FileHub" setting.
3. **Video player:**
   - The mpv Library piece (+ 7z extract + self-test + keep previous), a warm mpv per viewer, IPC client, watchdog.
   - uosc themed from FileHub's accent/theme, plus FileHub buttons (Back to files, Show in folder, Open with).
   - Subtitles and tracks, HDR settings, resume positions, right-click → FileHub menu, Shortcuts group, the Hub
     "Media viewer" page.
4. **Exotic images:** the Magick decode helper, real RAW, SVG, layered PSD, ICC/CMYK, HDR stills done properly.
5. **One-stop shop:**
   - FileHub as the default app for pictures/videos (`DefaultApps`). `FileHub.exe --view <file>` opens straight into
     Full window on that folder (FileHub is resident, so it opens instantly), and Esc reveals the folder.
   - Audio files with cover art.
   - Timeline hover thumbnails (thumbfast).
   - **Resume bars on video thumbnails in the file list** (watched-progress from FileHub's own database: a feature no
     standalone player can offer).

### Data FileHub keeps
- Resume position per video (path + size + modified), in `meta.db` rather than mpv's `watch_later` files, so it can
  feed the list's progress bars.
- Per-window pane width, plus `Viewer` settings in `AppSettings`.
- `FileHub-Data\mpv\` for `mpv.conf`, `input.conf`, `scripts\`, `script-opts\` (a "Edit mpv settings" button for power
  users).

### New shortcuts (group "Media viewer", rebindable)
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

## 11. Your calls (none needed until building starts)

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
7. **Making FileHub the default app** for pictures and videos (phase 5): an opt-in button in Hub → Default apps.

---

## 12. Risks and how each is handled

| Risk | Handling |
|---|---|
| HDR passthrough doesn't work in a child window | Spike item 1. Tone-mapped SDR still works, and true fullscreen (F11) could hand mpv its own top-level window as a fallback. |
| Live resize flicker | Spike item 2. Fallback: a still-frame stand-in during animation. |
| mpv nightly regression | Self-test before swap-in, keep the previous build. |
| mpv hang freezes FileHub's window | IPC watchdog kills and restarts at the same position. |
| Decoder or driver crash | Out of process: FileHub shows "Playback stopped, retry" and stays up. |
| Memory creep while browsing pictures | Budgeted spiral cache, authoritative eviction, `Native.ReleaseMemorySoon` after the viewer closes. |
| Waking sleeping drives | Pane preview only reads the index and thumbnails. Opening = a real action = wake first. No prefetch on asleep drives. |
| UI-thread stalls | All decode and IPC is off-thread. Only `Dispatcher.BeginInvoke` results come back. The watchdog's stall files show any regressions. |
| Phone (`::WPD:`) and archive (`ZipFolder`) items | v1: opening copies to temp first (existing `DeviceActions`/7-Zip paths); the pane shows the stored thumbnail. |
| Licences | FileHub stays MIT. mpv is a separate downloaded program. uosc/thumbfast licence files ship with the scripts. Magick.NET is Apache-2.0. No GlassHouse (GPL) code. |

---

## Sources
- mpv manual: <https://mpv.io/manual/master/>. libmpv API: <https://github.com/mpv-player/mpv/blob/master/include/mpv/client.h>.
  mpv's Windows embedding code: <https://github.com/mpv-player/mpv/blob/master/video/out/w32_common.c>.
- mpv Windows builds: <https://github.com/shinchiro/mpv-winbuild-cmake/releases>,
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
