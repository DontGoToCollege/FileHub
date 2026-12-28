# Roadmap: index size, indexing speed, separate stores, drive identity

Research of 2026-12-28. Nothing was changed, built or run; `meta.db` was not opened. **(est)** = estimate. Line numbers are under `src\FileHub` as of that day (another chat had uncommitted work).

## 1. Where the space goes

Data folder (project `FileHub-Data`; no `.location` file), about 19.6 GB:

| File | Size | What |
|---|---|---|
| `meta.db` | 14.0 GB | contents + metadata, both search tables, folder views |
| `thumbs.db` | 5.2 GB | 466,535 thumbnails, 11 KB each; quality 85, never WebP-compacted |
| `index.fhdb` | 172 MB | 2,906,425 names (293,680 folders) |
| `ocr.db` | 121 MB | recognised text |
| `drives\` | 30 MB | set-aside drive lists |

- **`meta.db` grew from 6.4 to 14.6 GB in one evening** (log 2026-12-22, upkeep lines 16:10 → 19:49 → 23:41), during 0.3.236's first pass: unknown types read as text, plus archive file names. Which of the two is bigger is not known.
- It holds 1.39M content rows, against 600k non-empty files of the *listed* types in today's snapshot. The rest are sniffed files, empty rows and rows for files long gone (split unknown).
- Of those 600k listed-type files, **138k (23%)** sit in `node_modules`, `site-packages`, `.git`, `packages`, caches or WinSxS, and 47k (8%) more under Windows, Program Files, ProgramData or AppData. 142k (24%) share name + size + time with another file.
- **RAM** (.NET holds 315-430 MB when settled): entries 139 MB (48 B each), names about 77 MB, folder lookup keyed by full path strings about 80 MB (est; `FileIndex.cs:39`, 112 characters on average).
- **Speed** (logs): content NVMe 235, SSD 440-500, hard drive F: 43 files/s; text in pictures 4.5 files/s. Upkeep merges ran 2,500 s twice on 12-28.

**Content search table, measured** on a 30 MB sample (FileHub source + Python library; SQLite 3.50.4, contentless, optimized):

| detail \ prefix lists | "3 4" (today) | "3" | none |
|---|---|---|---|
| full | 100% | 79% | 57% |
| column | 51% | 44% | 32% |
| none | 30% | 23% | 18% |

`column` and `none` **fail on phrase queries**, and FileHub makes a phrase out of any word with punctuation (`index.fhdb`, `my-file`), so those searches would return nothing. SQLite's own figures: 743 / 340 / 134 MiB ([FTS5 docs](https://sqlite.org/fts5.html)).

## 2. Drive identity (request C): **partly solved**

**What works.** A drive is keyed by GPT partition ID | file system | size (`Core\Indexing\DriveRegistry.cs:66`); MBR disks fall back to the volume serial (`Platform\NativeMethods.cs:535-552`). The label plays no part. On a letter change, unplug or return, the file list is set aside and merged back, and `meta.db`, `thumbs.db` and `ocr.db` rows are renamed to the new letter or parked under `::key\` (`IndexService.cs:243, 263`). The same holds on another PC.

**What still breaks** (from reading the code, not tried with real drives):

1. **Every store still keys by letter path**, and a move rewrites millions of rows. **`tags.json` is not moved at all** (`App.xaml.cs:115` moves only three databases): tags stay on the old letter and apply to whatever is there next.
2. Letter paths in `settings.json` don't follow either: favourites, recent folders, last tabs and window, WebP done/to-do drives, pins (`AppSettings.cs:112-116, 292-322, 375`).
3. `drives.json` is saved only after all moves (`IndexService.cs:308`). A kill mid-move, especially two drives swapping letters, can orphan or mix rows.
4. **Clones** (`IndexService.cs:220`): both plugged in, the second is keyed `id#letter`, so it is new again under another letter. Plugged in alone, a clone is taken for the original and inherits its data.
5. **Reformat, GPT:** the partition ID survives, so (same file system and size) it counts as the same drive and old contents, thumbnails and tags stay. Content rows of vanished files are **never pruned**: the full pass only adds (`ContentIndexer.cs:224`), and re-listing or rebuilding a drive removes none (`IndexService.Missed.cs:58`). While plugged in under the same letter nothing is noticed until the next start (only letters are watched, `IndexService.cs:149`).
6. **Reformat, MBR:** the serial changes, so it is a new drive and the old data lingers.
7. A drive FileHub doesn't index (removable with indexing off) taking a known letter does not park that letter's rows, so folder views and tags can show on it.
8. Network shares and folder roots are identified by path only.

**Fix now (S):** also call `Tags.Moved` in `App.xaml.cs:115` and re-key the settings paths there; save `drives.json` after each move; keep the NTFS serial in `DriveRecord` and, when it changes, drop that drive's derived rows (keep tags). **Fix properly:** per-drive stores with drive-relative paths (section 3).

## 3. Separate stores (request B)

### Today

| Data | Where | Filled by | Depends on |
|---|---|---|---|
| Names, sizes, dates | `index.fhdb`, `drives\*.fhdb` | name pass (file table, watchers, journal) | nothing |
| File text, archive names, unknown-as-text | `meta.db` `content_meta`, `content_fts` | content pass | names |
| File properties | `meta.db` `props`, `props_fts` (keeps path and text a second time) | same pass | names |
| Search filters (width:, taken:) | `meta.db` `details`, `details_fts` | derived from `props.json` | props |
| Picture/scan words | `ocr.db`, **copied into** `content_fts` | OCR pass | names, content rows (finds empty PDFs) |
| Thumbnails | `thumbs.db` | thumbnail pass, browsing | names; video lengths from props |
| **User data**: folder views, `kv` | inside the 14 GB `meta.db` | the user | |
| Tags, settings, drives, journal marks | json files | | |

Already there: per drive Include, rebuild (contents+metadata as one, thumbnails) and Delete; global clear; pause per pass; picture-text and metadata switches.

### Proposed

```
user.db                 folder views, kv (never cleared by a rebuild)
index.fhdb              names (stays one file)
drives\<id>\text.db     listed document and code types
           \other.db    unknown-as-text + archive names   (the big, optional one)
           \details.db  props, props_fts, details
           \ocr.db      text + its own search table (no copy into text.db)
           \thumbs.db
```

- Each kind has on/off, rebuild, delete and repair = delete the file and refill. Deleting a file is instant (today: 500-row steps plus a later merge).
- **Per drive pays off:** paths are stored without a letter, so a letter change rewrites nothing and section 2 points 1, 3 and most of 7 go away. Merges get much smaller, and an unplugged drive is simply not opened.
- **Search:** it already loops over two tables, unions paths and matches them against the name index. Make that one connection per file, in parallel, adding the drive letter on the way out. No `ATTACH` needed. Ranks from separate tables aren't exactly comparable: interleave by each file's order, and keep the "over 5,000 matches, no ranking" rule across the total. Expected not slower (est); time it with 18 small databases against one before committing.
- **Migration without re-reading:** folder views are copied; `details.db` is rebuilt from `props.json`; OCR's table from `ocr.db`; thumbnail rows are copied per drive. The exception is `content_fts`: it keeps no text, so rows can't be copied out. Either (a) **copy and prune**: copy `meta.db`, delete the rows that belong elsewhere, `optimize`, once per target (needs about 14 GB spare and heavy I/O, wakes no indexed drive), or (b) keep `meta.db` as a read-only legacy store, searched too, that shrinks as files change or a drive is rebuilt by choice. Recommend (b) first, (a) as a button. Do not delete the old file until the new ones are checked.

## 4. Developments, ranked

| # | What and why | Gain | Size | Risk / depends on | Measure first |
|---|---|---|---|---|---|
| 1 | **Prune orphan rows** (gone or newly excluded files). They cost disk and take up search result slots | unknown, maybe large (est) | S | deletes derived data only; never prune a drive that is unplugged or failed to list | the content pass already loads every stored path: log how many match no file |
| 2 | **Don't read contents of code libraries and caches** (switch, default off for `node_modules`, `site-packages`, `.git`, caches, WinSxS). Today only *unknown* types are skipped there | 23% fewer listed files; 1.5-3 GB, faster passes (est) | S | loses search inside libraries; needs 1 to reclaim space | count and bytes per folder kind from the snapshot |
| 3 | **Fix drive identity gaps** (section 2) | correctness; tags never lost | S | the reformat drop must be sure the serial really changed | self-test with made-up drive records |
| 4 | **Lower cap for unknown-type text** (e.g. 256 KB, against 4 MB read / 2M characters) | 1-4 GB (est) | S | words deep in big dumps not found | size histogram of sniffed files |
| 5 | **Prefix lists "3" only** (already a setting, no code) | about 2.5 GB (est from 21%) | none | re-reads every document; 4-letter searches about 50 ms | Hub → Index & database shows the content index size |
| 6 | **Separate stores per kind and drive** (section 3) | control, repair, instant delete, short merges, solves C | XL | search merging, migration; do 1-4 first | prototype the parallel search |
| 7 | **`detail=none` for the "other" store** only, with punctuated words split into AND | about 70% of that store | M, after 6 | looser matches there; no ranking quality checked | relevance on 20 real queries; `contentless_delete` passed one delete in the sample |
| 8 | **Read hard drives in on-disk order** (first cluster via `FSCTL_GET_RETRIEVAL_POINTERS` or the file table already parsed). Today: index order, one reader | 1.3-2.5x on first passes of small files (est) | M | one extra open per file; no help for tiny files stored in the file table | time 500 uncached files on F: both ways |
| 9 | **Store identical files once** (hash after size match; many paths → one row) | up to 24% of listed files; less after 2 (est) | L | hashing reads whole files; deletes need reference counts | hash a 2,000-file sample of the duplicates |
| 10 | **Slim `props_fts`** (contentless, no path column) and keep folder paths once in a folder table | 0.3-0.7 GB (est) | M, best within 6 | table rebuild from `props.json`, no file reads | row count × average path length |
| 11 | **Folder lookup by (parent, name)** instead of full-path strings | about 70 MB RAM (est) | M | hot code; `--search-bench` hashes must match | memory line before and after |

**Also, no development:** thumbnail **WebP compaction is built but never run**; about 2 GB (est; samples gave 0.54-0.61 of the JPEG size, at a lower starting quality than today's 85).

**Not worth it:** compressing `index.fhdb` or `ocr.db` (under 0.3 GB together, load is 1.1 s); memory-mapping the snapshot; another tokenizer (trigram is far bigger); more readers per hard drive (measured slower). **Already done:** file-table listing, name pool, contentless content table, journal catch-up, per-drive-kind reading, small-files-first, re-read back-off.

## 5. Not verified

- The split of the 14 GB between tables, prefix lists, sniffed files and orphans (needs `meta.db`).
- Sample ratios are from code and docs text; the owner's mix may differ. Query speed per variant was not timed.
- Section 2 is code reading only. That a quick format keeps the GPT partition ID and changes the NTFS serial is general Windows knowledge, not tested here.
- Today's logs don't say what made the 40-minute merges.
