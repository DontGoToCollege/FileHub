# FileHub

A Windows 11-style file explorer replacement built on an Everything-style in-memory index, with a
Start-menu replacement and a "hub" window for power search and configuration.

.NET 8 · WPF · single-file self-contained x64 executable · no installer, no admin rights.

## Versions

Current version: see `<Version>` in `src\FileHub\FileHub.csproj` and [CHANGELOG.md](CHANGELOG.md).
Every build is kept: the current one at the top level, and a copy per version in `Versions\Archive` (not in git; each version's program is also on the GitHub Releases page). A version that's already archived is refused, so raise `<Version>` in the csproj first.

## Build & publish

```powershell
.\publish.ps1          # -> dist\FileHub.exe (self-contained, single file)
.\publish.ps1 -Run     # publish and start it
```

or `dotnet build src\FileHub\FileHub.csproj` for a debug build.

## What is in the shell

| Area | What it does today |
|------|--------------------|
| **Index** (`Core/Indexing`) | Crawls every fixed drive with the Win32 large-fetch enumerator into a flat in-memory index (name, parent, size, dates, attributes). Persisted as a binary snapshot (`FileHub-Data\index.fhdb` next to the exe) so it is searchable instantly on the next start; rebuilt in the background when stale. FileSystemWatchers apply live changes. |
| **Database** (`Core/Database`) | SQLite `meta.db`: FTS5 full-text of file contents (text/code/Office XML/PDF), extracted Windows properties (title, author, dimensions, duration, camera…), thumbnail cache (PNG blobs), per-folder view settings. |
| **Search** (`Core/Search`) | Everything-style query language: AND/OR/NOT/groups, wildcards, regex, `ext:` `type:` `size:` `dm:` `dc:` `path:` `infolder:` `parent:` `content:` `meta:` `attrib:` `startwith:` `endwith:` `case:` `ww:` `len:` `empty:`. Parallel scan of the index, live as you type. |
| **Shell integration** (`Core/Shell`) | Real Windows context menu (`IContextMenu`) rendered inside WPF menus, icons/thumbnails via `IShellItemImageFactory`, copy/move/delete/rename through `SHFileOperation` (progress UI, undo, recycle bin), clipboard cut/copy/paste compatible with Explorer, Open-with / Properties dialogs, Windows property store reader. |
| **Explorer window** (`UI/Explorer`) | Tabs (drag one along the strip to reorder it, off it for a window of its own, onto another window to join it), back/forward/up, breadcrumb + editable address bar, navigation pane (Home, user folders, quick access, This PC with lazy tree), Details / List / Small / Medium / Large / Extra-large views with a virtualizing tile panel, columns & sort saved per folder, in-folder search using the index, inline rename, type-ahead, drag & drop with Windows' own drag picture, preview pane, command bar, keyboard shortcuts (every one can be changed in Hub → Shortcuts, and while FileHub is in front they win over AutoHotkey and other programs). |
| **File Hub window** (`UI/Hub`) | Big search: filter chips, regex/case/word/path toggles, sort, thumbnail grids, preview pane, syntax help. Settings pages: Index & database, Context menu (custom items + shell-menu mode), File types & open-with overrides, Folder views & Explorer defaults, Start menu, General. |
| **Start menu** (`UI/Start`) | Win-key tap opens FileHub's start menu (low-level keyboard hook; Win+shortcuts keep working), Win+E opens FileHub Explorer. Search box with ranked quick results (apps first) and "See more results in File Hub"; pinned shortcuts and Windows folders are user-configurable; power buttons. Styles: Classic (default; the Windows 7 style menu from [Springboard](https://github.com/DontGoToCollege/Springboard), with themes and All Programs incl. Store apps), Tiles and List. A click on the taskbar's Start button opens it too. Settings also hold Windows' own taskbar tweaks (combine buttons, small buttons, Start on the left, classic right-click menus). |
| **Explorer helper** (`src/FileHubHook`, `Platform/ExplorerHelper.cs`) | Optional (off by default), from Springboard: a small C++ DLL loaded into Explorer and unloaded when FileHub exits; groundwork for taskbar features, nothing visible yet. Building it needs the Visual Studio Build Tools with the C++ workload. |
| **Tools** (`UI/Tools`) | Right-click: **Find duplicates** (same size from the index, then compared by contents; extras to the Recycle Bin), **Space map** (a treemap of what takes the space, from the index), **Checksums** (MD5/SHA-1/SHA-256, check or compare), **Colour tags** (`tag:red` in searches). Archives (.zip; .7z, .rar, .tar, .iso, .cab with 7-Zip) open like folders; Find duplicates also finds similar pictures; the navigation pane has Tags and Network. |
| **Sleeping hard drives** (`Platform/DriveState`) | A drive whose disk is spun down (asked without waking it) is browsed from the index: listings, navigation tree, address bar, icons and saved thumbnails. Opening, copying, deleting… wakes it first in the background, so the window never hangs while it spins up. |
| **Background** | Tray icon, single instance (second launch forwards its arguments), global hotkey for the Hub (default `Ctrl+Alt+Space`), optional start with Windows, light/dark theme following Windows. |

## Command line

```
FileHub.exe                 open Explorer
FileHub.exe C:\some\folder  open Explorer at a folder
FileHub.exe --hub [query]   open File Hub
FileHub.exe --start         toggle the start menu
FileHub.exe --tray          start in the background only
FileHub.exe --rebuild       rebuild the index
FileHub.exe --exit          stop the running instance
FileHub.exe --duplicates [folder]   find duplicate files
FileHub.exe --similar [folder]      find similar pictures
FileHub.exe --spacemap <folder>     show what takes the space
FileHub.exe --checksums <files>     checksums (and compare two files)
```

## Data locations

`FileHub-Data\` next to `FileHub.exe` (older versions: `%LocalAppData%\FileHub`, moved on first start) — `settings.json`, `index.fhdb`, `meta.db`, `logs\`.

## Dependencies (thumbnails for every file type)

FileHub makes thumbnails with its own decoders, so it doesn't depend on what Windows has installed. They live in a `FileHub-Library` folder next to `FileHub.exe`:

- **FFmpeg** (from [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds), LGPL build): every video, including MPEG-2 DVD rips, HEVC and AV1, and pictures Windows can't open, such as HEIC and AVIF.
- **PDFium** (from [bblanchon/pdfium-binaries](https://github.com/bblanchon/pdfium-binaries)): the first page of PDFs.
- **7-Zip** (from [ip7z/7zip](https://github.com/ip7z/7zip), its x64 .msi unpacked, not installed): opening .7z, .rar, .tar, .iso and .cab like folders.

FileHub downloads any that are missing when it starts (about 80 MB) and checks each download against the SHA-256 GitHub publishes for it. **Hub → Dependencies** shows what's there and what's missing, with buttons to get, update or remove each one, and a switch to stop the automatic downloads.

## Known limitations of this first shell

* Index crawling uses directory enumeration (parallel per volume) rather than reading the NTFS MFT, so a full rebuild of a large drive takes seconds to a minute or two instead of a second. The snapshot makes startup instant; live changes are tracked with watchers, and with "Catch up from NTFS's change journal" (needs admin rights) changes made while FileHub was closed are read at start instead of waiting for the timed rebuild.
* Content indexing covers plain text, code, Office XML (docx/xlsx/pptx) and PDF text (read with PDFium, so it needs PDFium from Hub → Dependencies). Scanned PDFs are pictures of pages with no text, and there's no OCR, so their words aren't found.
* The shell context menu shows Windows' menu items as text (no icons); owner-drawn items appear by verb name.
* Archive browsing is read-only: files can be opened, copied and dragged out, not added. Formats other than .zip need 7-Zip (Hub → Dependencies).

## Download

Download `FileHub.exe` from the [latest release](https://github.com/DontGoToCollege/FileHub/releases/latest). It's a single program: no installer, just run it.

## License

MIT: free for anyone to use, change and share. See [LICENSE](LICENSE).

Includes [Microsoft Detours](https://github.com/microsoft/Detours) (MIT), see [its licence](src/FileHubHook/detours/LICENSE.md).
