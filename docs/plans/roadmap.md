# FileHub roadmap: large developments (researched 2026-12-28, nothing built)

The owner asked for research and notes only. Start nothing here without their go-ahead. Details, numbers and what was not verified:
[speed](roadmap-speed.md), [indexing and drives](roadmap-indexing.md), [desktop, taskbar, modules](roadmap-shell.md).

## The owner's five

| # | Idea | Finding | Size |
|---|---|---|---|
| 1 | Own desktop layer | Feasible: a FileHub window per monitor at the bottom, Explorer stays the shell, so a crash just shows Windows' desktop. Win+D needs a prototype first. Don't replace explorer.exe. | XL (usable first version L) |
| 2 | Taskbar buttons | Wi-Fi, volume and battery all just send Win+A. First a different target per icon, then own volume, battery, Wi-Fi, Bluetooth panels. | S, then M/L |
| 3 | Modular pieces | A "Pieces" page over existing switches, new off switches for Start menu, indexing and PATH, then a first-run chooser. | S + M |
| 4 | Separate indexes | One file per kind and per drive (names stay one file); user data out of `meta.db`. | XL |
| 5 | Indexes tied to drive IDs | **Partly solved.** Databases follow a letter change; tags and settings paths don't; a reformatted GPT drive keeps old rows. | S to fix |

## The extra ideas the owner picked (checklist, 2026-12-28; numbers are the checklist's)

| # | Idea | Note for whoever builds it | Size |
|---|---|---|---|
| 1 | Viewer opens at once on a sleeping drive | speed doc, idea 1 | S |
| 2 | Wake several drives together | speed doc, idea 2 | S |
| 5 | SSD copies of viewed files from sleeping drives | ask: does such an open leave the drive asleep, or wake it quietly? (speed doc, 7) | M-L |
| 6 | Instant video from sleeping drives | experimental; try by hand with mpv first (speed doc, 11) | XL |
| 7 | Video player started early | speed doc, 6 | S |
| 8 | FileHub as the viewer from any program | speed doc, 8 | M |
| 9 | Faster moves on hard drives | changes the safety order: the old move safety tests again (speed doc, 9) | M |
| 10 | Very large copies without filling the RAM cache | speed doc, 10 | S |
| 11 | Log how long opens take | first: its numbers decide how 5-8 are done (speed doc, 3) | S |
| 12 | Remove index entries for files that are gone | never prune an unplugged or unlisted drive (indexing doc, 1) | S |
| 22 | Search unplugged drives | their file lists are already kept on disk, not searched | M |
| 25 | Same settings, tags and views on every PC | easier after separate stores (4) | M |
| 26 | Volume mixer and media controls on the taskbar | after the volume panel (2) | M |
| 27 | Own Alt+Tab | shell doc, "Other shell work" | M |

**Not wanted at this time** (not a permanent no: fine to bring up again when relevant, the owner may have forgotten them): 3 "Wake drive" button, 4 indexing stepping aside for opens, 13 skipping code libraries and caches, 14 capping unknown text files, 15 thumbnail WebP, 16 shorter prefix lists, 17 disk-order reading, 18 duplicates indexed once, 19 slimmer details tables, 20 less RAM, 21 looser search for odd files, 23 drive health warnings, 24 folder backup. The research docs still describe some of them.

## Suggested order
1. Log open times (11), the sleeping-drive viewer and waking together (1, 2), drive-ID gaps (5 above), taskbar targets (2 above).
2. Stale index entries (12), early video player (7), large copies (10).
3. Modules (3), then separate stores (4).
4. Viewer everywhere (8), SSD copies (5), faster moves (9), search unplugged drives (22).
5. Own desktop (1), mixer (26), Alt+Tab (27), same setup everywhere (25), instant video (6).

No code, owner's choice: Windows sleeps hard disks after 5 minutes here; a longer timeout means fewer waits.
