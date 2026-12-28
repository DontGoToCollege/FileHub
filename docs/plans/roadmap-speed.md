# Speed roadmap: opening and operating, mostly on hard drives (researched 2026-12-28)

Nothing here is built. `speed.md` (0.3.241: copy, move, delete, zip, folder windows) is not repeated. "Measured" = read from FileHub's own logs; "estimate" = not timed.

## Where the time goes on a double-click

| Step | Time | Source |
|---|---|---|
| Sleeping hard drive spins up | **E: 10.5 s (4 times), F: 4.7-4.8 s (3 times)** | measured, `Woke …` lines |
| Video in FileHub's viewer, player warm | median 33 ms, 9 in 10 under 72 ms | measured, 285 opens |
| Same, "cold" (player hasn't shown a video yet) | median 74 ms, 9 in 10 under 831 ms, worst 4.8 s | measured, 233 opens |
| Starting mpv and warming it | median 223 ms, 9 in 10 under 1.3 s, worst 3 s | measured, 100 starts |
| Picture | stored thumbnail in a few ms; sharp: only slow ones (over 100 ms) are logged: 56, median 121, worst 446 ms | measured |
| Another program opens it (`ShellExecute`) | only calls over 300 ms are logged: files mostly 0.3-1.3 s, two of 16-18 s (cause unknown). **Time until that program shows its window is not logged** | measured / gap |
| Defender's scan on open, network shares | not measured | gap |

Windows on this PC puts hard disks to sleep after **5 minutes** on mains power (`powercfg`, read 2026-12-28).

**File size mostly doesn't matter.** A player reads the header and the index (in an MP4 often [at the end](https://trac.ffmpeg.org/wiki/HowToCheckIfFaststartIsEnabledForPlayback): one extra seek), not the 200 GB. Size matters when a program reads the whole file, and when copying.

### What cannot be made instant
- A platter that stopped must spin up. Only not stopping it, or having the bytes elsewhere (RAM, SSD), avoids that.
- A first read from a hard drive costs head seeks (tens of ms), more for a fragmented file.
- Another company's program starting cold is its own time (Windows' Photos got slow enough that Microsoft [starts it at sign-in](https://www.windowslatest.com/2024/06/28/microsofts-solution-to-run-photos-app-faster-on-windows-11-is-to-launch-it-at-startup)).
- Copying 200 GB at about 220 MB/s is about 15 minutes (arithmetic).

## Ideas, ranked

### 0. No code: let the disks sleep later
Set Windows' "Turn off hard disk after" from 5 minutes to 1-3 hours. **Feel:** most spin-up waits disappear. **Cost:** noise, a little power and heat. Applies to all disks; a drive's or USB box's own timer may still stop it (not checked). The owner's choice.

### 1. Show the viewer at once on a sleeping drive (S)
Today a double-click shows "Waking E: to view…" in the status bar and nothing else until the disk is up (`ExplorerPane.Commands.cs`, the `WakeThen` around `OpenInViewer`). Instead open the viewer immediately with the saved thumbnail and its "Waking" mark, then wake: `MediaPane.ViewNow()` already does this from the asleep state, and mpv can start meanwhile.
**Feel:** picture on screen at once. **Gain (estimate):** first pixel 5-10 s → under 0.1 s; real frame a little sooner (mpv start overlaps). **Risks:** 256 px thumbnail looks soft full screen; files with no thumbnail show an icon; the picture path must be checked to be in the asleep state by the time `ViewNow` runs. **Measure:** `--test-asleep` plus a time-to-first-pixel log line. The owner's sleep rule holds (opening is a real action).

### 2. Wake several drives together (S, about one line)
`DriveState.WhenAwake` wakes them one after another. A paste from a sleeping F: to a sleeping E: waits 15 s; side by side it is 10.5 s. **Risk:** two disks starting at once draw more current (normal at PC power-on).

### 3. Measure what is still blind (S, before 6-9)
One log line per open: drive, kind, was it asleep, time to first pixel, and for other programs time to their window (`SEE_MASK_NOCLOSEPROCESS` + `WaitForInputIdle`; won't work for apps that hand over to a running copy). Add the drive to the video "first frame" line: slow cold ones are mostly "file open" (up to 4.7 s) and the log can't say why. Possible cause, unproven: a disk in a low-power state that Windows still calls awake. Defender: record a few opens with its [performance analyzer](https://learn.microsoft.com/en-us/powershell/module/defenderperformance/get-mpperformancereport) (needs administrator).

### 4. Background passes step aside while you open or play (S-M)
`StepAside` holds indexing only during FileHub's own copy/move/delete. Extend it to "a file is being opened or played from this drive". **Evidence:** copies beside the content pass took 2-3x as long on the SATA SSD and up to 7x on a hard drive (`StepAside.cs`). **Gain (estimate):** similar for opens, only while a pass runs (mostly after a start). Also possible: Windows' [background mode](https://learn.microsoft.com/windows/win32/api/processthreadsapi/nf-processthreadsapi-setpriorityclass) for low disk priority (per thread; FFmpeg children need their own handling). **Risk:** a long film pauses indexing for hours; hold only the drive in use and tune. **Measure:** open 10 files during a pass and without.

### 5. "Wake E:" on intent (S)
A button or key on a sleeping drive, pressed on the way in, so the spin-up overlaps choosing the file. **Gain:** up to the full 5-10 s. Waking by itself on hover or selection would break the owner's rule (browsing never wakes): only as an explicit, off-by-default option if they ask.

### 6. Have mpv running before the first video (S)
It already starts when a selection rests. Also start it when a folder with videos is shown, or keep a warmed one with the spare window. **Gain (estimate):** 0.2 s, at times 1.3 s, off the first video in a window. **Risk:** extra memory (not measured) for a player that may go unused.

### 7. SSD copy of small files from sleeping drives (M-L)
When a picture or small document on a hard drive is viewed (later: files in recently used folders, while the drive is awake), keep a copy on C:, checked against the index's size and date, capped at a few GB. **Feel:** that 13 KB or 5 MB photo opens sharp at once with the disk still asleep. **Gain (estimate):** 5-10 s → under 0.2 s, only for cached files. **Risks:** private files duplicated on C: (must be clearable and leave with deletes), stale copies, more code around deletes. **Owner's call:** should such an open leave the drive asleep, or wake it quietly? Other programs can't use the cache. A RAM cache is not worth writing: Windows already keeps what was read until it needs the memory.

### 8. FileHub as the viewer for opens from anywhere (M)
The warm viewer only serves double-clicks inside FileHub. `FileHub.exe <file>` shows its folder with the file selected; add a "view this file" switch and register it for pictures and video ([QuickLook](https://github.com/QL-Win/QuickLook) gets its speed by staying resident like this). **Gain (estimate):** 1 s or more against a cold Photos; measure with idea 3 first. **Risk:** default-app registration, and the owner may like their other players.

### 9. Moves on hard drives: copy a batch, then verify (M)
Today each file is written, flushed and read back before the next, so the head shuttles (1,000 small files: 2.7-4.6 s to move against 0.3-1.2 s to copy, `speed.md`). Copy a batch, then verify it, then recycle originals. **Gain (estimate):** 2x or more on many small files; nothing on one big file. **Risk:** changes the safety order (no original goes before its check, but more are half-done at a crash). Needs the owner's yes and the old safety tests again.

### 10. Very large copies without filling the RAM cache (S)
Add [`COPY_FILE_NO_BUFFERING`](https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-copyfile2_extended_parameters_v2) over, say, 1 GB. **Feel:** the PC and recent folders stay quick during and after a 200 GB copy. Copy speed about the same (estimate). **Risk:** Microsoft advises against pausing such copies, and FileHub has Pause.

### 11. Instant video start from a sleeping drive (XL, prototype only)
Keep the first 20 s of recently watched or pinned videos on the SSD (about 200 MB each at film bitrates), play that, switch to the hard drive file when it is up, using mpv [EDL](https://git.tjdev.de/mirror/mpv/src/branch/master/DOCS/edl-mpv.rst). **Risks:** its "open later" option is documented as fragile and subject to change; a visible seam; resume points need their own piece. Try by hand with mpv before any FileHub code.

## Low value, or not now
- **Prefetching head/tail (MP4 `moov`, MKV cues) on hover:** "file open" is typically about 10 ms on an awake drive. Revisit if idea 3 shows hard drives are the slow ones. On a sleeping drive it would wake it.
- **Folder metadata so browsing never touches disk:** already done (index, thumbs.db, saved views), as in [Everything](https://www.voidtools.com/support/everything/indexes). Listing 5,000 files takes 5 ms.
- **Reading in disk-position order:** hard drive thumbnails already do (`FSCTL_GET_RETRIEVAL_POINTERS`). The content pass and on-screen thumbnail loading don't; background gain only.
- **SSD block cache** ([PrimoCache](https://www.romexsoftware.com/en-us/primo-cache/overview.html), paid, no code): can serve repeat reads from SSD. Keep delayed writes off (data loss on power cut). Untested; price not checked. Windows' own tiering needs a new storage pool, not existing disks (from memory, not verified).
- **Dev Drive / Defender exclusions:** the faster [scan mode](https://learn.microsoft.com/en-us/defender-endpoint/microsoft-defender-endpoint-antivirus-performance-mode) is for Dev Drive (ReFS) volumes only; exclusions weaken protection. No.
- **Network:** nothing proposed until measured.

## Suggested order
0 (owner tries it today), then 1 + 2 together, then 3, then 4-6. Decide 7-9 with the numbers from 3.
