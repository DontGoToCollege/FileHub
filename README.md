# FileHub

A Windows 11-style file explorer replacement built on an Everything-style in-memory index, with a
Start-menu replacement, an optional taskbar and a "hub" window for power search and configuration.
It searches file names, file contents (PDFs included) and file properties, and browses sleeping
hard drives and plugged-in iPhones from its index without waiting on them.

.NET 10 · WPF · single-file self-contained x64 executable · no installer, no admin rights.

## Versions

Current version: see `<Version>` in `src\FileHub\FileHub.csproj` and [CHANGELOG.md](CHANGELOG.md).
Every build is kept: the current one at the top level, and a copy per version in `Versions\Archive` (not in git; each version's program is also on the GitHub Releases page). A version that's already archived is refused, so raise `<Version>` in the csproj first.

## Build & publish

```powershell
.\publish.ps1          # -> dist\FileHub.exe (self-contained, single file)
.\publish.ps1 -Run     # publish and start it
```

or `dotnet build src\FileHub\FileHub.csproj` for a debug build. Building also compiles the optional Explorer helper DLL (`src\FileHubHook`, C++), which needs the Visual Studio Build Tools with the C++ workload.

## What is in the shell

| Area | What it does today |
|------|--------------------|
| **Index** (`Core/Indexing`) | Reads every fixed drive into a flat in-memory index (name, parent, size, dates, attributes; names share one compact pool): straight from the NTFS file table when FileHub has administrator rights, otherwise folder by folder with the Win32 large-fetch enumerator. Persisted as a binary snapshot (`index.fhdb`) so it is searchable instantly on the next start; rebuilt in the background when stale. FileSystemWatchers apply live changes; the optional NTFS change journal catch-up (`UsnJournal`) reads what changed while FileHub was closed. Drives can be included, excluded or rebuilt one by one in Hub → Index & database. |
| **Database** (`Core/Database`) | SQLite `meta.db`: FTS5 full-text of file contents (text, code, Office XML, PDF text, words in pictures and scanned PDFs, and the names inside archives), extracted Windows properties (title, author, dimensions, duration, camera…), per-folder view settings. Thumbnails live in `thumbs.db` (optionally compacted to WebP). The content, metadata and thumbnail passes each show their progress on every screen and can be paused on their own. |
| **Search** (`Core/Search`) | Everything-style query language: AND/OR/NOT/groups, wildcards, regex, `ext:` `type:` `size:` `dm:` `dc:` `path:` `infolder:` `parent:` `content:` `meta:` `tag:` `artist:` `camera:` `width:` `duration:` `taken:` `near:` (and other file details) `attrib:` `startwith:` `endwith:` `case:` `ww:` `len:` `empty:`. Parallel scan of the index, live as you type. The Hub has a Query builder, an advanced (multi-key) sort and a syntax page. |
| **Shell integration** (`Core/Shell`) | Real Windows context menu (`IContextMenu`) rendered inside WPF menus with the programs' own icons (custom items and shell-menu mode in the Hub), icons/thumbnails, FileHub's own fast copy/move/delete and Recycle Bin emptying (several files at once, every byte checked before a moved original goes, one progress window, a switch back to Windows' engine), undo and redo with Ctrl+Z and Ctrl+Y, Recycle Bin view, clipboard compatible with Explorer, Windows' own drag picture, drops from browsers and mail, Open-with / Properties dialogs. |
| **Explorer window** (`UI/Explorer`) | Tabs (drag one along the strip to reorder it, off it for a window of its own, onto another window to join it), dual pane (Ctrl+Shift+D) with a comparison of the two folders (Shift+F2), back/forward/up, breadcrumb + editable address bar (which also starts programs: `cmd`, `code .`), pasting text or a picture as a new file, navigation pane (Home, user folders, quick access, This PC with lazy tree, Tags, Network, phones), Details / List / Small / Medium / Large / Extra-large views with a virtualizing tile panel, Group by (name, dates, type, size, extension) with collapsible groups, columns, sort (Shift+click more headers to sort by several columns) and grouping saved per folder (and settable for a folder and all its subfolders), in-folder search using the index, inline rename (F2, the context menu, or double-click the name in icon views), type-ahead, preview pane, command bar, keyboard shortcuts (every one can be changed in Hub → Shortcuts, and while FileHub is in front they win over AutoHotkey and other programs). |
| **Pictures and videos side by side** (`UI/Explorer`) | With a picture or video filling the window, **Snap left** / **Snap right** (right-click menu, or Ctrl+Shift+Left / Right) moves it to that side and opens its folder beside it. Or just drag: hold the left button in the middle of the picture or video, drop it on any side of its tile (left, right, top or bottom), and a see-through shape shows where it lands before you let go; drag onto another tile's side to move it there, or onto its middle to swap the two (a tile's top bar drags it too, folder tiles by their grip or an empty part of their toolbar, and Alt+drag moves a zoomed picture, which otherwise pans). Open something there and snap again for as many as fit. Each tile has its own folder and viewer; drag the lines to resize; Esc goes back to the tile's folder, Esc again (or ✕, Ctrl+W) closes the tile. Videos play in every tile at once, up to nine; a tenth takes the place of the one you used longest ago, which shows Play and carries on where it was. Only one tile makes sound at a time: unmute one and the others go quiet. If your PC can't keep up (many 4K videos), the video you used longest ago pauses and says so. Frameless (T) and fullscreen show no lines between tiles: drag where they meet to resize. Double-click the top left of any viewer to close it. **Slideshow** (P, or right-click a picture) shows the folder's pictures fullscreen, 3, 5, 10 or 30 seconds each; Space pauses, Esc ends. **Camera RAW** files show at full size, from the picture the camera stored in them. **Crop** (right-click a picture or video) saves a copy, or replaces the file and puts the original in the Recycle Bin; a video can be turned there too (Rotate left / right). |
| **PDF viewer** (`Core/Pdf`, `UI/Controls`) | PDFs open in the viewer: continuous scroll, 10–600% zoom, fit width or page, page box, view rotation, forms you can fill in and save (with undo, a flattened copy, and a backup of the original), markup and a drawn or picture signature, a page manager (reorder, rotate, delete, insert, extract, split, merge), redaction, fixing a typo, smaller copies, text selection and copy, find, links, outline and page thumbnails, password-protected files, printing. Pages are drawn by a separate helper process, so a bad PDF can't take FileHub down. |
| **Replacing Windows' Explorer** | Hub → General "Open folders in FileHub" makes folders opened anywhere (desktop, other programs, `explorer.exe /select`, "show in folder") open in FileHub with the file selected. FileHub windows sit on Windows' list of open Explorer windows, so image viewers step through a folder in FileHub's sort order. The exe's folder is kept on PATH, so scripts can run `FileHub.exe "<folder>"`, and `FileHub.exe --selected` tells them what's selected. Each window's title is just the folder's name, as in Explorer. |
| **File Hub window** (`UI/Hub`) | Big search: filter chips, regex/case/word/path toggles, sort, thumbnail grids, preview pane, syntax help. Settings pages (with a search box that finds any setting): Migration (move, copy or reuse FileHub's own data), Index & database, Context menu, File types & open-with overrides, Default apps (sets what Windows opens each kind of file with), Folder views & Explorer defaults, Shortcuts, Start menu, Taskbar, Dependencies, General. |
| **Start menu** (`UI/Start`) | Win-key tap opens FileHub's start menu (low-level keyboard hook; Win+shortcuts keep working), Win+E opens FileHub Explorer, and a click on the taskbar's Start button (on every monitor) opens it too. Search box with ranked quick results (apps first, phone files included) and "See more results in File Hub"; pinned shortcuts (rearrangeable) and Windows folders are user-configurable; power buttons. Styles: Classic (default; the Windows 7 style menu from [Springboard](https://github.com/DontGoToCollege/Springboard), with themes and All Programs incl. Store apps), Tiles and List. Settings also hold Windows' own taskbar tweaks (combine buttons, small buttons, Start on the left, classic right-click menus). |
| **Taskbar** (`UI/Taskbar`) | Optional, off by default: FileHub's own taskbar on any edge of each monitor, with pinned apps, window grouping, previews on hover, jump lists, a tray with a ^ pop-up (drag icons in and out), clock, volume, network and battery (each opens its own Windows page), and auto-hide. Windows' taskbar is hidden while it runs. |
| **Phones** (`Core/Shell/PortableDevices`, `WpdService`) | An iPhone (or any phone or camera Windows sees as a portable device) shows in the navigation pane and This PC and browses like a folder, with thumbnails, through Windows' own WPD (no Apple software). Photos and videos drag straight out with their original dates; the Import window copies the camera roll by month, skipping what's already there. A plugged-in, unlocked phone is indexed in the background, so Explorer, Hub and Start menu searches find its files, and stays searchable after it's unplugged. |
| **Explorer helper** (`src/FileHubHook`, `Platform/ExplorerHelper.cs`) | Optional (off by default), from Springboard: a small C++ DLL loaded into Explorer and unloaded when FileHub exits; groundwork for taskbar features, nothing visible yet. |
| **Tools** (`UI/Tools`) | Right-click: **Find duplicates** (same size from the index, then compared by contents; extras to the Recycle Bin), **Similar pictures**, **Space map** (what takes the space, from the index: blocks coloured by file type with a list by size beside them; pick any drive or folder, Ctrl+L to type one), **Checksums** (MD5/SHA-1/SHA-256, check or compare), **Colour tags** (`tag:red` in searches). Archives (.zip; .7z, .rar, .tar, .iso, .cab with 7-Zip) open like folders; a .zip can be changed from inside, and **Compress to** makes one (or a .7z), with a password if you like. Archives with passwords open too (with 7-Zip). **Convert to** makes a JPEG, PNG, WebP, GIF, MP3, FLAC, WAV, AAC or MP4 beside the original. |
| **Quick preview** (`UI/Controls`) | **Space** shows the selected file in a large card over the folder: pictures (camera RAW too), video, sound, PDFs, text, an archive's contents; two files side by side. The arrow keys move on, Space or Esc closes. |
| **Sleeping hard drives** (`Platform/DriveState`) | A drive whose disk is spun down (asked without waking it; shown with a moon in the navigation pane) is browsed from the index: listings, navigation tree, address bar, icons, saved thumbnails, sorting, grouping and FileHub's own Properties window. Only a real action (opening a file, rename, move, paste, delete, new folder, undo, Windows' Properties) wakes it, in the background, so the window never hangs while it spins up. A picture or video opened from it shows the viewer at once, with its saved thumbnail, while the drive wakes. |
| **Background** | Tray icon, single instance (second launch forwards its arguments), global hotkey for the Hub (default `Ctrl+Alt+Space`), updates that install themselves (`Core/Update`; a switch in Hub → General), optional start with Windows (a sign-in task, so it's up as you sign in), light/dark theme following Windows. |

## A key for everything
Everything in FileHub can be done from the keyboard, mostly with the left hand, and you can change every key. A key belongs to where you are: Delete on a mark in a PDF removes the mark, never the file.

- **Key tips:** tap **Alt** and a letter appears on every button. Type it to press the button; Esc or Alt again puts them away.
- **One key per action:** the letter on a button (Alt), the letter in a right-click menu and the key itself are the same everywhere in one area (File Explorer, pictures, video, PDF, File Hub, Start menu, taskbar), and changing a key changes all of them. In lists a bare letter jumps to a name, so there the key is Ctrl+letter (C is Ctrl+C); in viewers it is the bare letter (C crops a picture, R crops a video).
- **Menu letters:** right-click menus show a letter beside each entry. Press the letter, or the action's own shortcut.
- **Second, left-hand keys** for the ones on the right, for example Ctrl+E or Alt+E opens, Ctrl+R renames, Ctrl+D deletes, Alt+A goes back, Alt+W goes up, and Z and X step through pictures. The old keys still work. Typing a letter in a file list still jumps to a name.
- **Win+Alt+Q** gives the keyboard to what never takes it: the strip under another program's Open or Save window, or FileHub's own taskbar. Press it again, or Esc, to go back. The tray icon's menu can be given a shortcut of its own.
- **Hub, Shortcuts:** every action listed by where it works. Search them, press a key to see what it does, change a key, add a second one, or reset one action, one group or everything. Two actions on the same key in the same place are pointed out.

## Open and Save windows of other programs
While FileHub runs, Windows' own Open and Save windows get a slim strip below them:
- **Folder buttons** (open in FileHub, favourites, recent): one click and the window goes there.
- **Go to folder:** type a few letters and press Enter.
- **Pick in FileHub:** the folder opens in a FileHub window with thumbnails and quick preview. Double-click a file (or press Enter) and its name is filled in; Cancel, Esc or closing that window picks nothing.

FileHub never presses Open or Save. Hub → Settings has the switch and a list of programs to leave alone. There is no strip on programs that draw their own file window, on very old windows without an address bar, or on programs running as administrator while FileHub isn't.

## Command line

```
FileHub.exe                 open Explorer
FileHub.exe C:\some\folder  open Explorer at a folder (Explorer's forms work too: shell:, %vars%, /select, /e, /root)
FileHub.exe --hub [query]   open File Hub
FileHub.exe --start         toggle the start menu
FileHub.exe --tray          start in the background only
FileHub.exe --rebuild       rebuild the index
FileHub.exe --exit          stop the running instance
FileHub.exe --selected [file]       print (or write to file) what's selected in the front FileHub window
FileHub.exe --duplicates [folder]   find duplicate files
FileHub.exe --similar [folder]      find similar pictures
FileHub.exe --spacemap <folder>     show what takes the space
FileHub.exe --checksums <files>     checksums (and compare two files)
FileHub.exe --properties <path>     FileHub's Properties window
FileHub.exe --import-device [id]    import photos and videos from a phone
FileHub.exe --taskbar-settings      FileHub's taskbar settings
FileHub.exe --move-data <folder>    move FileHub-Data to another folder (FileHub restarts; the old one goes to the Recycle Bin)
FileHub.exe --copy-data <folder>    copy FileHub-Data there and keep using the current one
FileHub.exe --use-data <folder>     use a FileHub-Data folder you already have, where it is
FileHub.exe --bring-data <folder>   copy a FileHub-Data folder next to FileHub.exe and use the copy
```

`--test` (with `--tray`) starts a copy whose windows open off-screen and never take focus; [CLAUDE.md](CLAUDE.md) lists the test switches that drive it.

## Data locations

`FileHub-Data\` next to `FileHub.exe` (older versions: `%LocalAppData%\FileHub`, moved on first start; Hub → Migration can move or copy it, or switch to a data folder you already have): `settings.json`, `index.fhdb`, `drives.json`, `meta.db`, `thumbs.db`, `ocr.db` (words read from pictures), `tags.json`, `device-folders.json`, `usn.json`, `logs\`.

An update that is waiting or being installed lies next to `FileHub.exe`: `FileHub.new.exe`, `FileHub.previous.exe` (the version to go back to), `FileHub.update` (a one-line note) and, while downloading, `FileHub.download`. They go away once the new version runs.

## Dependencies (thumbnails for every file type)

FileHub makes thumbnails with its own decoders, so it doesn't depend on what Windows has installed. They live in a `FileHub-Library` folder next to `FileHub.exe`:

- **FFmpeg** (from [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds), LGPL build): every video, including MPEG-2 DVD rips, HEVC and AV1, and pictures Windows can't open, such as HEIC and AVIF.
- **PDFium** (from [bblanchon/pdfium-binaries](https://github.com/bblanchon/pdfium-binaries)): the PDF viewer, the first page of PDFs as their thumbnail, and their text for content search.
- **7-Zip** (from [ip7z/7zip](https://github.com/ip7z/7zip), its x64 .msi unpacked, not installed): opening .7z, .rar, .tar, .iso and .cab like folders, making .7z files, and everything with archive passwords.
- **uosc's subtitle helper** (ziggy, from [tomasklaen/uosc](https://github.com/tomasklaen/uosc), the version that matches the video controls): finding subtitles for **Search online** in the video player's subtitle menu.

FileHub downloads any that are missing when it starts (about 80 MB) and checks each download against the SHA-256 GitHub publishes for it. **Hub → Dependencies** shows what's there and what's missing, with buttons to get, update or remove each one, and a switch to stop the automatic downloads.

## Known limitations

* Reading a drive straight from its NTFS file table needs administrator rights. Without them, and on drives that aren't NTFS, the index is made by listing the folders (parallel per volume), so a full rebuild of a large drive can take a minute or two. The snapshot makes startup instant; live changes are tracked with watchers, and with "Catch up from NTFS's change journal" (needs admin rights) changes made while FileHub was closed are read at start instead of waiting for the timed rebuild.
* Content indexing covers plain text, code, Office XML (docx/xlsx/pptx) and PDF text (read with PDFium, so it needs PDFium from Hub → Dependencies). Only the first few MB of a big text file are read. Words in pictures and scanned PDFs are found with Windows' own text recognition, in the languages Windows has it installed for; handwriting and stylised lettering mostly aren't.
* In the right-click menu, Windows' items that draw themselves appear by their internal name.
* Only .zip files can be changed from inside. The other archives are read-only: files can be opened, copied and dragged out, not added. They need 7-Zip (Hub → Dependencies). An archive with a password can be opened and made (with 7-Zip), but a protected .zip can't be changed from inside. A new protected .zip takes only plain letters, digits and signs without accents as its password; a .7z takes any.
* Phones are read-only (copy off, not onto), and a locked iPhone shows no photos: unlock it first.

## Download

Download `FileHub.exe` from the [latest release](https://github.com/DontGoToCollege/FileHub/releases/latest). It's a single program: no installer, just run it. From then on it keeps itself up to date (Hub → General has the switch).

## License

MIT: free for anyone to use, change and share. See [LICENSE](LICENSE).

Fast copying, moving and deleting follow the design of [RustyFiles](https://github.com/gelenmedya/rustyfiles) (MIT, Copyright (c) 2026 Özer Güzel).

Includes [Microsoft Detours](https://github.com/microsoft/Detours) (MIT), see [its licence](src/FileHubHook/detours/LICENSE.md).
