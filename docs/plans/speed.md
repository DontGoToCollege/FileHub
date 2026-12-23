# Faster file work: the plan (researched 2026-12-23, not built yet)

Goal (owner): copying, moving, deleting, opening folders and opening files as fast as [RustyFiles](https://github.com/gelenmedya/rustyfiles).

## The answer in short
- **Write it ourselves in C#, using RustyFiles' design.** Its speed comes from which Windows calls it makes and how many at once, not from Rust. The same calls from C# reach the same speed (timed below).
- RustyFiles is MIT: its code may be read and ported, with its copyright line kept beside any ported part (Hub → About / third-party notices). No reverse engineering is needed.
- Arke (the other fast one) is AGPL-3.0: learn from its published measurements, never copy its code.
- Not worth it: shipping RustyFiles' Rust code as a DLL. A second toolchain and a second language to debug, for no speed.

## Where FileHub stands (timed on the owner's PC, 2026-12-23)
1,000 files of 8 KB in 20 folders, median of 3 (Recycle Bin: 2 runs, the slower shown). The Windows engine ran with its windows off, so real use is no faster than this.

| | C: (SATA SSD) | G: (NVMe) | C: to G: |
|---|--:|--:|--:|
| Copy, today (`SHFileOperation`) | 2,795 ms | 1,898 ms | 2,886 ms |
| Copy, `CopyFile2`, 1 at a time | 467 ms | 285 ms | 230 ms |
| Copy, `CopyFile2`, 8 at once | **171 ms** | **184 ms** | **147 ms** |
| Copy, `CopyFile2`, 16 at once | 409 ms | 153 ms | 152 ms |
| Permanent delete, today | 477 ms | 380 ms | |
| Permanent delete, 8 at once | **83 ms** | **63 ms** | |
| Move a folder on the same drive, today | 52 ms | 29 ms | |
| The same as a plain rename | **1 ms** | **under 1 ms** | |
| Folder to the Recycle Bin, today | 518 ms | 268 ms | |

- Copying small files: 10 to 20 times faster is there for the taking. 16 at once was no clear gain over 8 here, so the cap is 8.
- One big file gains little: RustyFiles' own figures are 1.53 s against Explorer's 1.92 s for 4.3 GB. The disk is the limit.
- Bin by rename was not timed here. It is the same rename as a folder move; RustyFiles gives 0.02 s against 2.3 s for 20 folders of 1,000 files.
- **Listing is already fast:** 5,000 files in 5 ms. Nothing to gain there.
- **Folder opens that were slow waited on something else.** One Downloads open took 3,020 ms, of which 2,941 ms was reading the folder's saved view from `meta.db` (`GetFolderView` opens the database for every folder not saved this session). The files took 22 ms.
- **New windows:** the log's slow opens have daily medians of 158 to 289 ms, worst 5.4 s (only slow ones are logged). Test mode gives 45 to 75 ms warm, so real use loses time somewhere. RustyFiles: 52 ms.
- **Opening a file:** 4 slow launches in six days (0.4 to 1.3 s), all inside Windows' launch call. Nothing to win in general.
- Not measured: the hard drives E: and F: (one was in use by indexing or asleep), USB sticks, network shares.

## Phases, in order. Each is its own release.

### 1. Copy and move engine (the biggest gain)
New `Core\Shell\FastCopy.cs` behind the existing `FileOperations.Copy/Move/RenameMany`, so every caller (paste, drop, Copy/Send, undo) gets it.
- Plan first (folders, files, clashes), then `CopyFile2` on several threads: dates, attributes and alternate streams come along. Big files start first; small ones are spread over folders, because threads writing into one folder wait on its lock.
- **Files at once, by the slower drive:** hard drive or USB stick 1, network or unknown 2, SSD up to 8. Two at once makes a hard drive's head jump and is slower than Explorer.
- Same drive: a rename, on **one** thread (RustyFiles measured 42.7 s on 4 threads against 0.59 s on 1). Other drive: copy, check size and date, only then delete the source.
- **No data loss:** never write over a file directly. A replacement is copied to a temporary name and swapped in; a cancelled or failed copy leaves the old file. Check free space first.
- One window of our own: progress, speed, pause, cancel, and one list of clashes (replace, skip, keep both). Shown only if the job lasts over about half a second.
- **Windows' engine stays for the odd cases:** links and junctions, copying into the same folder ("- Copy"), phones and other non-disk places, cloud-only files, and anything refused (in use, needs administrator).
- Undo gets the exact list of what was made (today it compares folder names before and after, and misses files merged into an existing folder).
- Tags follow moves as now. The sleeping-drive rules hold: a paste is a real action, so it may wake the drive.
- Left out until wanted: resuming after a crash, speed limit, byte-by-byte verify.

### 2. Deleting
- Permanent: delete files 8 at once (1 on a hard drive until timed), then folders deepest first. Links are removed as links, never entered. FileHub asks first, as Windows does now.
- Recycle Bin: write the `$I` record, then rename the item to `$R…` in the drive's bin. `RecycleBin.cs` already reads and restores this format, so undo works unchanged.
- Only when all hold, else Windows' engine: fixed NTFS drive, the user's own bin folder exists and is not a link and has the right owner, the bin is on and has room, the item is not cloud-only. Then refresh the bin's icon.
- The format isn't documented by Microsoft, so the self-test pins it, and a hand test restores an item with Explorer itself.

### 3. Opening folders and windows
- Load all saved folder views into memory once at start, and remember "none" too: no folder open touches `meta.db` again. Small, and it can ship before phase 1.
- Find where a real window open loses its time (add per-step times to the slow-open log line), then fix that. Likely fix: keep one hidden spare window ready, as the Start menu already does.
- After FileHub's own delete, move or paste, change the list at once instead of waiting for the folder watcher (300 ms) and a re-read.

### 4. Zip
- "Extract" goes to a temporary folder and is then copied: extract straight to the target, several files at once. RustyFiles: 3.2 s against 26.2 s for 10,000 files.

### 5. Background work steps aside
- Changed-file batches in the log run for seconds, up to 2 minutes. Hold them while a copy, move or delete runs on the same drive, then let them catch up. Time it first: do it only if it shows.

## How each phase is proven
- Before and after with the same small test, plus one hard drive when it's awake anyway: phase 1 must not be slower than Windows' engine there.
- Self-test lines for the plain logic: planning, clash names, files at once per drive kind, the `$I` record.
- Tried on throwaway folders: read-only, in use, long paths, links, a full drive, cancel halfway, replace then cancel. Source and copy are compared byte for byte.

## Target
1,000 small files copied in under 0.25 s on the SSDs, any folder to the bin in under 50 ms, any folder open under 100 ms, a new window under 100 ms.
