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

## Ideas from other file managers (researched 2026-12-29, nothing built)

All were researched as if approved; the owner picks which to build. Detail:
[roadmap-explorer.md](roadmap-explorer.md) (also lists what is already covered).

| # | Idea | Finding | Size |
|---|---|---|---|
| E1 | Folder suggestions under the address bar | Recents and the index folder search exist, only the Open/Save strip uses them. | M |
| E2 | Command palette | Actions already have ids and one dispatcher. | M |
| E3 | Shelf / drop stack | Same shape as tag places; Delete there must never delete files. | M |
| E4 | Copy queue per disk | Gate each job's thread; the nested message loop is the trap. | M (L in full) |
| E5 | Named layouts | Only tab paths are saved today. | M |
| E6 | Selection tools | Invert and select by pattern are missing. | S |
| E7 | Git marks and branch | Branch is easy; marks only in trusted folders, since Git can run code from a repo. | M |
| E8 | Column view | The pane assumes one list. | L-XL |
| E9 | FTP, SFTP, WebDAV | Two libraries, stored passwords, a third virtual file system; skipped once before. | XL |
| E10 | Own commands and buttons | Menu items exist; add keys, palette, toolbar. | S-M |
| E11 | Appearance | Separate pieces; themes and toolbar choice first. | M |
| E12 | One-click folder sync | Compare covers one level; needs a full plan and preview. | M-L |
| E13 | Live filter box | Search includes subfolders; nothing narrows just this folder. | S |
| E14 | Flat view | The index gives it instantly. | S |
| E15 | Duplicate, pinned, locked tabs | No tab menu found. | S |
| E16 | Star ratings and labels | Keep in FileHub like tags, or write into files. | S-M |
| E17 | Edit metadata, dates, attributes | Windows' property handlers; rewriting files needs a safety copy. | S-M |
| E18 | Photo culling | A viewer mode on top of E16. | M |
| E19 | Find empty folders | `empty:` matches files only. | S |
| E20 | Smart extract | Extract always makes a folder, so some zips end up double-nested. | S |
| E21 | Batch rename extras | Date and detail tokens, presets, edit as text. | S |
| E22 | Split and join files | Simple, rarely needed. | S |
| E23 | Folder listing, structure copy, flatten | Small; flatten moves files. | S |
| E24 | Compare two files | A custom command to an existing diff tool is enough. | M |
| E25 | What's using this file | Windows' Restart Manager. | S |
| E26 | Create links | Mostly platform calls. | S |
| E27 | Notes on files and folders | Stored like tags. | S-M |
| E28 | Hover preview | Space already previews. | S-M |
| E29 | Cloud status marks | Attributes already read. | S |
| E30 | Secure delete | Unreliable on SSDs; advised against. | S |
| E31 | Manual order, shuffle | Saved with the folder view. | M |
| E32 | Always-on-top mini window | A switch and a small layout. | S |
| E33 | Colour rules, age marks | Query syntax on listed items. | S-M |
| E34 | History of copied file lists | Overlaps the shelf. | S |

Suggested order:
1. E6, E13, E1 (daily use, small, no risk to files).
2. E4, E20, E25, E10, E2.
3. E14, E15, E12, E7, E3, E5.
4. Only if wanted: E16-E18, E11, the small ones, then E8 and E9.
