# FileHub changelog

Each version's program is kept in `Versions\Archive` and on the GitHub Releases page; its source is in the git history.

## 0.3.275

### Fixed
- Programs started from the Start menu or taskbar now start in their own folder, as in Windows. OBS and others that load files from there no longer fail ("Failed to load locale"). Shortcuts with an empty "Start in", right-click menu entries and your own open-with programs are covered too.

## 0.3.274

### Added
- In fullscreen and the frameless Full window, moving the mouse to the top of a video, picture, audio file or PDF shows its name at the top left.

### Fixed
- A copy running in test mode makes no sound at all.

## 0.3.273

### Fixed
- Cropping a PNG, or some unusual JPEGs, whose orientation is stored in XMP no longer turns the picture twice. Pictures already cropped that way stay as they are.
- A rare picture whose stored turn can't be cleared is now refused with a message, and nothing is saved.

## 0.3.272

### Changed
- Picture viewer: rotating a picture (outside crop) now saves it into the file, without losing quality. Ctrl+Z undoes it.
- RAW, HEIC, SVG, GIF, animated pictures, lossy WebP, multi-page TIFF and read-only files only turn on screen, as before.

### Known issues
- Ctrl+Z within a moment (0.7 s) of rotating undoes the action before it, not the rotation.
- Renaming the file within that moment drops the rotation.

## 0.3.271

### Fixed
- Moving through a menu with the keys no longer pops up an entry's path tooltip over the entry below; it shows only when the mouse is over the entry.

## 0.3.270

### Fixed
- Testing only: the keyboard shortcut test made sudden full-volume pops in the headphones, because its "silent" sound file wasn't silent. It is now, and the test's player is muted. A new release check refuses the same mistake. FileHub itself works as before.

## 0.3.269

### Changed
- Video player: the speed ruler across the middle of the bar is now a small button left of Subtitles. It opens a list of speeds (0.25x to 4x) and shows the speed on itself when it isn't 1x.

### Docs
- Also in this release, from the chat on file explorer alternatives: 14 more roadmap ideas, researched, nothing built.

## 0.3.268

### Fixed
- The "That name is taken" window: the selected row was white text on a pale highlight and could not be read. It now uses the same row colors as the file list.

## 0.3.267

### Added
- Sort by several columns: Shift+click a column header to add it to the sort (Shift+click it again to flip it); the headers show their order. A plain click sorts by that column alone.
- Ctrl+Shift+click any column header, or Sort by → Reset sort to Name (A to Z), goes back to names.
- Sort by → Advanced sort… sets the levels in a list, and "Set sort for this folder and subfolders" can copy them all.

## 0.3.266

### Fixed
- Opening the Rename all window no longer wakes a sleeping drive; only pressing Rename does.

## 0.3.265

### Removed
- A slow second click on a selected file no longer renames it. Rename by double-clicking the name (icon views), F2 or the right-click menu.

## 0.3.264

### Fixed
- Hub > Shortcuts opens again (0.3.263 showed an error about a name instead of the page).

## 0.3.263

### Added
- Any entry in a right-click or drop-down menu can have the key you want: right-click the entry and press the key. "Automatic" puts FileHub's own back, "No key" takes it off. A favourite folder or program keeps its key wherever it is in the list.
- Hub > Shortcuts has new Menus sections that list those entries, and the keys that used to say "(fixed)" can now be changed there. A few stay as they are, with the reason beside them.
- Sections of the Shortcuts page fold away when you click their heading (remembered), with Expand all and Collapse all. A search opens the sections it finds something in.

### Fixed
- Favourite folders and programs, "Choose folder", colour tags and other lists in menus are numbered 1, 2, 3 again.
- Keys are written plainly ("." rather than "OemPeriod").

## 0.3.262

### Added
- A new Migration page in the Hub shows where FileHub keeps its own data and how big it is, and can move it, copy it, use a data folder you already have, copy one here, or go back to the default. Copies are compared byte for byte; if anything fails or you press Cancel, the data you have stays as it was. A moved folder goes to the Recycle Bin.

### Fixed
- Colour tags, favourites, pins, folder views and other saved paths follow a drive whose letter changes, also while it is set aside because another drive has its letter.
- When a drive changes letter, tags and saved paths of files that are on whatever has its old letter by then stay with that drive.
- If the drive or folder holding FileHub's data isn't there at start, FileHub asks you to put it back (Retry) or quits, instead of starting on other or empty data.
- Using a data folder you already have says when it was last used before it switches.
- Saving settings and colour tags no longer freezes the window while the disk is busy.
- Indexing many files writes to disk less.

## 0.3.261

### Changed
- Opening a picture or video on a sleeping drive shows the viewer at once, with the saved thumbnail and a "Waking" mark, then loads the file when the drive is up.
- Waking several sleeping drives starts them together, so you wait for the slowest one, not for each in turn.
- Space map redesigned: shaded blocks coloured by file type with a legend, a list of the folder's contents by size beside them, a drive and folder picker, and Ctrl+L to type a folder.
- The log now records how long each opened file took to be on screen, and whether its drive was asleep.

### Fixed
- After a sleeping drive wakes, the opened file's details, tags and album art are filled in, also for files FileHub hasn't indexed yet.
- The network, volume and battery icons on FileHub's taskbar each open their own Windows page (right-click: network status, volume mixer, power), and a double-click no longer opens and closes it again.

### Known issues
- The first Start menu (and folder window) right after FileHub starts can take a few seconds instead of under one (2.8 to 4.9 s for the menu on the test PC). This version doesn't change the Start menu.

## 0.3.260

### Fixed
- Moving FileHub's data folder (and moving it back) no longer breaks Start menu pins that are kept inside it: they showed plain icons and didn't open. Saved paths into the data folder, including colour tags, now move with it.

## 0.3.259

### Fixed
- Saving files no longer makes FileHub do a slice of a very large tidy-up of its search index each time, which could take seconds to minutes per batch and freeze a busy disk. Small tidying still happens as you work; the large kind now waits until you've been away from the keyboard and mouse for 5 minutes.

## 0.3.258

### Fixed
- Folder and file icons on a sleeping drive show at once, instead of filling in one by one every time you open the folder.

## 0.3.257

### Fixed
- While the quick preview deletes a file, other keys keep their Ctrl and Shift (a long delete could take Ctrl+C as a plain C).
- The bar under Open and Save windows can no longer get stuck looking for the window it belongs to.
- The test Sandboxes make no sound on this PC.
- Dragging photos or videos from a phone to another program no longer freezes FileHub while they copy.
- Opening a window no longer waits for Windows to list the connected phones.
- "Save to" from a phone no longer replaces a file with an empty one when the copy fails.

Try by hand: with a phone plugged in, drag a video from it to another program, and use "Save to" on a photo.

## 0.3.256

### Changed
- One key per action: in each area, a button's Alt badge, its menu letter and its key now match, and changing a key changes all of them.
- Ctrl+E now opens (it was a second search-box key; Ctrl+F stays) and Ctrl+R renames. Pictures: C crops; the video player's buttons have badges.
- Many badges and menu letters moved to the action's real key. Viewers: previous/next are Z/X, zoom Q/W, rotate R and Shift+R, Open with Shift+T, Show in folder Shift+B. Explorer menus: Open with Shift+Q, New window Shift+R, Terminal G, Compress B, New folder Shift+F, Search in Hub Shift+G. PDF menu: underline V, strikethrough Shift+V.
- The badges on files, folders and drives are now two keys, starting with a right-hand letter (H, J, K...).
- With badges up, Shift+letter no longer presses the plain letter's button. Ctrl+Shift+C copies the path in File Hub, Ctrl+Shift+S saves as in the PDF page manager, a clicked preview takes Shift+T and Shift+B. The search boxes, address bar and PDF markup buttons badge their own keys.
- More project rules are checked automatically: nine new release checks, and a phone (WPD) wait on the window's thread is logged as RULE BROKEN, which fails the app tests; nothing changes in use.

### Fixed
- The bar under Open and Save windows no longer disappears behind the program after a click on its greyed window (before, it took a resize to bring it back); a window slow to fill in is also waited for longer.

Try by hand: open an iPhone in FileHub and browse it.

## 0.3.255

### Fixed
- Down in a search box (the full-screen Start menu, the Hub and Explorer windows) now moves into the results. The box took the key for itself.

## 0.3.254

Everything in FileHub now has a key, and you can change every one.

### Added
- **Key tips.** Tap Alt: a letter appears on every button; type it to press the button. (In FileHub windows a tap of Alt no longer opens the window menu. Small dialog boxes show none: Tab, Enter and Esc work there.)
- **Menu letters.** Menu entries show a letter; the letter, or the action's own shortcut, runs the entry. Windows' own entries no longer underline letters of their own.
- **Left-hand keys.** The shortcuts on the right of the keyboard have a second key on the left. The old keys still work.
- **Win+Alt+Q** gives the keyboard to the strip under an Open or Save window, or to FileHub's taskbar; Esc gives it back. The space map works from the keyboard, and the tray icon's menu can be given a shortcut.
- **A new Shortcuts page** (Hub): shortcuts listed by where they work, search, "press a key to see what it does", second keys, and reset for one action or one place.

### Changed
- Where the viewer and the window share a key, the viewer wins.
- A held key acts once, except seeking, volume, stepping, zoom, frames, scrolling and the arrows. A held Win+E or Hub key opens one window.
- Numpad digits work like the digits on the top row.
- New and changed keys apply at once. Keys FileHub takes from other programs keep their Ctrl, Shift and Alt even when a window is busy, and only keys that do something where you are get taken (in a text box, all of FileHub's).
- Menus and tooltips show your keys.
- The Shortcuts page warns only about two actions on one key in the same place. **Reset all** now resets the sort keys too.

### Fixed
- In a text box, Alt+Z no longer undoes a file action.
- In Full window with a text box in use, Alt+Left now leaves Full window.
- While cropping a video, Space presses the crop bar's button instead of playing or pausing.
- A divider you have selected keeps the arrow keys.
- In the quick preview, F2 opens the rename box. A preview you have clicked takes Delete and F2, and its PDF's find and undo.
- The Checksums window's Close button and Esc work.
- In the Hub, AltGr no longer jumps to the search box.

## 0.3.253

Cropping a video can now turn it too.

### Added
- **Rotate left and Rotate right** in a video's crop bar, a quarter turn each time. The picture and the crop box turn together, and **Save** (or Save as copy) writes the video that way. Turning without cropping can be saved too.

## 0.3.252

The tiled Explorer window now lets you arrange tiles yourself instead of using a fixed grid.

### Changed
- **Drop a picture or video on any side of its tile** (left, right, top or bottom): it goes there and its folder opens in the other half.
- **Drag a tile onto another tile:** onto one of its sides to move it there, onto its middle to swap the two.
- **Folder tiles can be dragged too,** by the grip or an empty part of their toolbar.
- **"Close the others" is now a thin strip** at the very top, and drags start in any direction.
- A new tab splits the active tile; closing a tile gives its space to its neighbours.

## 0.3.251

From two chats: "Filehub video player bugs" (video controls, subtitle search) and the any screen size and scaling work.

### Fixed
- **The video player's controls no longer stop appearing** after going in and out of videos for a while (about 20). Moving or clicking the mouse on the video shows them again, without restarting FileHub.
- **Subtitles → Search online works.** It shows results for the file's name; click one and it's downloaded, saved beside the video and turned on. While the search is open you can type another name (Enter searches), and Esc closes the search, not the video. With the video beside the file list, the keys go to the search only while the video has them (click it); in the list, Enter opens the file as usual. A subtitle already beside the video is never replaced: the new one gets "(2)" after its name. FileHub fetches the small search helper it needs by itself (Hub → Dependencies, "uosc subtitle helper"). OpenSubtitles allows only a few downloads a day (5 when tried).
- **Extra large icons stay 6 across on smaller screens;** icons and thumbnails are sharp above 100% scaling.
- **Explorer fits narrow windows:** long navigation names end in …, the navigation pane can't be crushed or crowd out the files, and toolbar and status bar no longer overlap.
- **Fits any screen and scaling:** windows, saved places, menus and taskbar pop-ups stay on their monitor; bigger battery icon.
- **A maximized folder window no longer has a black strip above its tabs.** On low screens the Hub's page list scrolls, its search filters wrap to a second line, and tall dialogs scroll instead of running off the screen.

### Known issues
- While thousands of files change at once, the window can stall for about a third of a second. 0.3.250 does the same.
- Right after Windows starts, the Start menu or the first folder window can take a few seconds to open (1.8 to 4.3 seconds seen on a freshly booted test PC; 0.3.250 passed that check the one time it ran there). Once the PC has been up a while, both versions open equally fast.

**Worth trying by hand:** open a video in a narrow window and in the side view beside the file list, use Subtitles → Search online, then move the window to a screen with another scaling and check that the search and the video controls still fit and respond.

## 0.3.250

From the chat "Find why FileHub's memory grows to gigabytes".

### Fixed
- **FileHub no longer grows to gigabytes** when many files are made and deleted, as builds do (3.5 GB after one night, from 0.45 GB). Deleted files stayed in the list of names until the next start, and all of C: was added to it again every half hour. Now their places are cleared out.
- **C: is no longer listed again every half hour** after one very big burst of changes. That went on until the next start, and each time its files were checked again for contents and thumbnails.
- While a drive is listed again, searches keep finding its files.
- The space map keeps the right folder when it's resized after a drive was listed again.

## 0.3.249

From the chat "Filehub improvements".

### Added
- **FileHub keeps itself up to date.** About once a day it looks at its GitHub page for a newer version, downloads it and checks that the download is exactly what GitHub published. The new version is installed the next time FileHub starts, or right away with "Restart to update" (Hub → General, or the tray icon's menu). If a new version doesn't start, the one before it is put back by itself. The switch is in Hub → General, on by default.
- **Archives with passwords.** Open them like any other archive: FileHub asks for the password and remembers it until it closes. Make them with "Compress with a password…", right below "Compress to" in the right-click menu. A protected .zip takes only plain letters, digits and signs, without accents; a .7z takes any password and hides the file names too. Both need 7-Zip from Hub → Dependencies.
- **Camera RAW at full size** in the viewer and the quick preview: the full picture the camera stored in the file, instead of a small thumbnail. A RAW without one still shows its thumbnail.
- **Slideshow:** press P, or right-click a picture. Fullscreen, pictures only, round and round, 3, 5, 10 or 30 seconds each (right-click while it runs). Space pauses, the arrow keys step, Esc ends it. The screen stays on meanwhile.

### Faster
- **Starting:** the window is held for about 0.15 s at a time instead of 0.7 s, so keys and clicks get through while FileHub starts.
- **Files that other programs keep rewriting** (logs) are read again 5 minutes to an hour apart, instead of every 5 minutes. Their last state is always read.
- **Many deleted files** leave content search at once.

### Fixed
- **Far fewer and shorter freezes while thousands of files change,** also when everything else keeps the processor full, and an open folder keeps up with the changes. A short one can still happen on a completely full PC.

### Changed
- The version stands by the name: "FileHub 0.3.249" on folder windows, "File Hub 0.3.249" on the Hub.
- A zip with a password can't be changed from inside. FileHub says so instead of trying.
- Testing: new checks for updates, real mouse and keyboard, and the version by the name. The test PC gets 5 minutes to come up on a busy PC (from the chat "Make three Hyper-V test PCs"; this release carries its change). The two meet only in the test scripts, so there's nothing to try by hand.

## 0.3.248

- **Empty Recycle Bin** is FileHub's own. It asks first, saying how many items and how much, with Cancel as the default, and shows progress with Cancel if it takes a while. Only your own bin on each local drive is touched; other bins are still emptied by Windows. An item in use stays and is listed. (Built in the chat "FileHub latest research"; tested on the test PC and released in a second chat.)
- Testing: the test PC scripts find the test PC on G: or C: (from the chat "Incomplete request"; this release carries its change and Empty Recycle Bin).
- To try by hand, next time you want to empty the Recycle Bin anyway: the question's count should match; Cancel first (nothing should go), then empty.

## 0.3.247

Nothing changes in daily use: this one is about testing FileHub faster and more reliably. It carries the work of two chats, "Testing environment issues" (the shared test library) and "Swarm performance and reliability analysis" (the self-test and the start check).

### Fixed
- **The built-in self-test no longer fails now and then on a busy PC:** it waits for the thing itself instead of a few seconds.
- **A test copy starts right away on a desktop without a taskbar.** It used to wait a minute there. FileHub itself still waits for Explorer's taskbar at sign-in.

### Changed
- The test scripts share one library (`tools\tests\lib.ps1`) and wait for results instead of fixed pauses: undo and redo take 16 to 24 s instead of 82, zips 21 to 23 s instead of 65. A start check makes sure a build really opens a window.

## 0.3.246

### Faster
- **Pasting into the same folder** (the "- Copy" files) is done by FileHub's own copy engine now, as every other paste is. Names are the ones Windows gives; the one difference: a second copy of "x (2).txt" is "x (2) - Copy (2).txt", where Windows made "x (3) - Copy.txt".
- **Copying a folder with folder links or file links inside** no longer goes to Windows' engine as a whole. The result is what Windows made before: a folder link becomes an empty folder (what it points to is not copied), a file link the file itself. Moving such a folder, and copying it onto one that's there, are still Windows'.

## 0.3.245

### Fixed
- The strip under Open and Save windows: the search box and folder buttons were cut off at the bottom, so their text sat off center. "Go to folder…" now goes away as soon as you click into the box.

## 0.3.244

### Added
- **A FileHub strip under other programs' Open and Save windows,** in most programs: buttons for the folders open in FileHub, your favourites and recent folders (one click and the window goes there), and a search box that finds a folder by a few letters. "Pick in FileHub" opens the folder in a FileHub window, with thumbnails and quick preview; double-click a file (or Enter) and its name is filled in. FileHub never presses Open or Save. Hub, Settings: a switch, on by default, and a list of programs to leave alone.

## 0.3.243

### Added
- **Quick preview: press Space** on a file to see it in a large card over the folder, without opening it: pictures, video, sound, PDFs, text and code, what's inside an archive, and details for everything else. The arrow keys move on through the list, Space or Esc closes, Enter opens. Two selected files show side by side. A sleeping drive isn't woken. The key can be changed in Hub → Shortcuts; Space still plays and pauses a video in the side pane.
- **"Convert to" in the right-click menu,** for one file or many: pictures to JPEG, PNG, WebP or GIF, sound to MP3, FLAC, WAV or AAC, and video to MP4 or only its sound. The new file goes beside the original, which is never touched, and a name that's taken gets a number. Each new file is checked before it gets its name. Undo sends the new files to the Recycle Bin. A video whose picture and sound already fit in an MP4 is copied over as it is, in seconds and without losing quality.

## 0.3.242

### Added
- **Redo (Ctrl+Y)** does the last undone file action again: copy, move, rename, delete, new folder or file, unzip, paste as a file, and everything done with zips. It's in the History menu too, and any new action empties the list.
- **"Compress to" in the right-click menu** makes a .zip, or a .7z with 7-Zip in FileHub's library. It uses the whole processor: 2,000 small files take 0.3 s (Windows: 2.1 s) and one 1 GB file that packs to half its size takes 2 to 3 s (Windows: 62 s, 7-Zip: 68 s).
- **A .zip can be changed from inside:** drop or paste files into it, rename, delete, make a folder. FileHub writes a whole new zip beside the old one and checks all of it, and only then does the old one go to the Recycle Bin. Undo brings it back.
- **Pasting text or a picture makes a file of it** when a folder is open: "Pasted text.txt" or "Pasted picture.png", with its name ready to type over.
- **Programs start from the address bar** in the open folder: `cmd`, `powershell`, `wt`, `code .`. A folder or file of that name comes first.
- **Compare the two panes' folders (Shift+F2):** marks what the other side doesn't have, has newer or older, or has in another size, can select all of it, and compares the contents too when asked.
- Hub, Folder views: "Check every byte of copies too", off by default. It reads each copy back from the disk, as a move to another drive always does. Slower.

### Fixed
- **Files can be dragged out of a zip** onto a folder on the drive Windows is on. That drop was refused.

## 0.3.241

### Added
- **Copying, moving and deleting are much faster.** FileHub now does this work itself, several files at once where the drive allows it, instead of handing it to Windows one file at a time. 1,000 small files are copied in 0.2 s (Windows: 2.5 s) and moved to another drive in 0.4 s (Windows: 3.2 s), checks included; one big file takes about as long as before. A folder goes to the Recycle Bin in one step, whatever is in it.
- **A safety net for moves and replaced files.** On a move to another drive every byte of the copy is read back and compared before the original goes, and the original then goes to the Recycle Bin. A replaced file goes to the bin too. Anything that can't be proven stays where it is and is listed.
- **One window for file work,** with progress, speed, pause and cancel, shown only when a job takes longer than half a second. Names that are already taken are asked about in one list: replace, skip or keep both.
- **Closing FileHub during file work** waits until it's done, unless you say to keep FileHub open.
- **After a crash or power cut** FileHub says which copies and moves were cut off. It doesn't carry on or tidy up by itself.
- Hub, Folder views: a switch to use Windows' own engine instead.

### Changed
- **Nothing is deleted for good without asking.** Windows can silently delete a file that is too big for the Recycle Bin. FileHub now measures first and asks.
- **New windows open faster:** one is kept ready, hidden.
- **Folders open without waiting for the database,** which could hold one up for seconds while indexing was busy.
- **Deleted, moved, pasted and new files show at once** in every open tab.
- **Unzipping goes straight to its folder,** several files at once, and never replaces a file.
- **Indexing waits while files are copied, moved, deleted or unzipped on the same drive,** then catches up.

### Fixed
- **Folders opened from other programs keep opening in FileHub.** Each one used to remove FileHub's folder entry from Windows, so the next went through Windows' Explorer first.

## 0.3.240

### Added
- **A small file says how far indexing has got.** While FileHub reads files, `FileHub-Data\logs\progress.txt` is rewritten every minute: how many files are left, on which drives, and about how long that takes. It never grows, and nothing is added to the log.

## 0.3.239

### Fixed
- **Sleeping drives are no longer woken at every start by PDFs that can't be opened.** A damaged or password-protected PDF was never marked as looked at, so reading text in scanned PDFs tried it again each time FileHub started. It is now tried once, and again only if the file changes.

## 0.3.238

### Changed
- **Sleeping drives are indexed too.** When a drive's turn comes and it's asleep, FileHub now wakes it and reads it. Since 0.3.236 it skipped the drive, so newly covered files there (archives, unlisted text files, words in pictures) weren't found by content search. A drive with nothing left to read stays asleep, and browsing still never wakes one.

## 0.3.237

### Added
- **Crop is easier to find.** Videos have a Crop button in their bottom bar, and right-clicking a picture or video in a folder has Crop too: it opens the file and starts cropping.

### Fixed
- **Database upkeep no longer holds everything else up.** After a big indexing pass it could run for 20 minutes, and meanwhile reading text in pictures nearly stopped and newly saved files weren't found by content search. It now takes turns with them.
- **Broad detail filters are faster** (`width:>0` and the like, with hundreds of thousands of matches).
- **Hub, Index & database:** switching "Find text in pictures and scanned PDFs" off or on takes effect at once (it waited until you left the page), clicks no longer get lost while indexing runs, and the page keeps showing the status after you leave it and come back.

To try by hand: crop a video while Hub, Index & database shows indexing at work. The crop should save normally, and the finished file should turn up in search.

## 0.3.236

### Added
- **Search by file details:** `artist:`, `album:`, `genre:`, `title:`, `author:`, `camera:`, `width:`, `height:`, `duration:`, `bitrate:`, `taken:` and `year:`, for example `type:picture width:>3000 taken:2024` or `duration:3m..5m`. They are also in the Query builder and on the Search syntax page.
- **Search by where a photo was taken:** `near:43.65,-79.38` (add `,5km` for the distance) and `has:location`.
- **Words in pictures and scanned PDFs are found** by content search, screenshots first. It uses Windows' own text recognition, runs in the background and keeps what it read. Hub, Index & database has a switch for it.
- **File names inside zip, cbz, 7z and rar files are found** by content search: the archive is what's listed.
- **More of each Office file is searched:** headers, footers, footnotes, comments, speaker notes and sheet names, and documents over the size limit.
- **Big text files are searched** too, by their first few MB, and so are text files with no extension or one FileHub doesn't know (not in Windows, program and code-library folders).

### Changed
- After this update FileHub reads your Office files, photos, archives and pictures once in the background. Search works meanwhile.
- The content index no longer wakes a sleeping drive to read files.

### Fixed
- Office words with formatting in the middle of them are found whole.
- Reading an archive or Office file for its text no longer keeps other programs from saving, renaming or deleting it at that moment.
- A copy of FileHub run from a build folder is always a test copy, however it is started.

## 0.3.235

### Added
- **Crop pictures** from the right-click menu or the toolbar. "Save as copy" starts ticked and remembers your choice; without it the picture is replaced and the original goes to the Recycle Bin. Date and camera details are kept.
- **Crop videos** from the right-click menu. It runs in the background with progress and Cancel.
- **Double-click the top left of any viewer to close it**, for pictures, videos, audio and PDFs, also frameless, in fullscreen and in tiles.
- **Next after the last file goes back to the first**, and Previous from the first goes to the last. A tick box on the Hub's Media viewer page turns it off.

### Changed
- **Double-clicking a video anywhere else** turns fullscreen on or off, or does nothing when frameless. It no longer closes the video.

### Fixed
- **Drag a tile to its own left or right side to add more tiles again.** 0.3.234 had stopped that.
- **The Recycle Bin on exFAT and FAT drives** shows its files, and Undo brings them back from there.
- A copy of FileHub started for testing can no longer change the sign-in task, the folder entry or PATH of the real one.

## 0.3.234

### Added
- **Drag to the top middle.** In a tiled window, dropping a picture, video or header bar there closes the other tiles and keeps only that one.
- **Window titles name the viewer and the file**, so hotkey programs can tell them apart: "FileHub Video Player - clip.mp4", and the same for Image Viewer, Audio Player and PDF Viewer. Right-click menus are titled "FileHub Context Menu". Folder windows keep the plain folder name.
- **This PC** sorts by drive letter and shows how full each drive is, in red under 20% free. The Space column can be turned off.

### Changed
- **Swipes start anywhere in the outer quarter of each side** of a picture or video. Only a click near the edge steps to the next file.
- **Video volume is a slider in the bottom bar**, not at the right edge.
- **Copy/Send shows folders by their full path**; programs keep their name.
- Home is no longer in the side pane (the Home page itself is still there).
- FileHub runs on .NET 10 (support for .NET 8 ended in November), with a newer SQLite that closes a known security hole.

### Faster
- **Search shows file names at once**; matches inside files follow without moving your selection. Searching inside files is much quicker for short and common words ("the" 4.7 s to under 0.1 s).
- **FileHub gets ready sooner at sign-in**: slow steps no longer hold up its windows, and index work waits until it's ready. The log now times each step.
- Explorer windows open faster when FileHub was in the background.

### Fixed
- **Settings stay.** They save by themselves shortly after a change and at shutdown, survive a crash or a damaged file, and are backed up daily (`FileHub-Data\backups`, 10 kept). One unreadable value no longer resets the rest.
- **Videos remember your volume and mute** across videos and restarts. The "Make this volume the default" button is gone.
- **No blank before a video starts**: its first frame shows until it plays.
- "video-pan-x" no longer appears over a video while you swipe.
- Dropping something onto itself, or into the folder it's already in, does nothing.
- "Add to favourites" in Copy/Send adds the folder you right-clicked, not the one you're in.
- The Classic Start menu lists matches inside files when that setting is on.
- Search no longer misses changes on every drive because one drive can't be caught up, or after a burst of changes. Mounted disk images are left out of the index.
- A stuck Windows Explorer no longer freezes FileHub.

### Limits
- HDR videos show their thumbnail, not their first frame, before they start.

**Worth trying by hand:** flip quickly through videos and swipe from further in; drag the volume slider; snap two tiles and drag one to the top middle; drag a pin in the Start menu and a button on the taskbar; Copy/Send on a folder; sign out and in again.

## 0.3.233

### Fixed
- A new folder or file opens its name box straight away, as in Windows Explorer. Leave it alone and it keeps the name "New folder".

**Worth trying by hand:** Ctrl+Shift+N, type a name and press Enter; then make another and click elsewhere without typing.

## 0.3.232

### Fixed
- Files that change inside excluded folders (the Recycle Bin, System Volume Information, or any you add) no longer get added to search between rebuilds. Ones already added go at the next rebuild.

**Worth trying by hand:** delete a folder, then search for a file that was inside it: no copy from the Recycle Bin should show.

## 0.3.231

### Faster
- **A full index rebuild takes about 9 seconds instead of 7-10 minutes** (2.8 million files on six drives). FileHub now reads each NTFS drive's file table directly; a drive it can't read that way is listed folder by folder, as before.

**Worth trying by hand:** Hub → Index & database → Rebuild, keep using the window while it runs, then search for a file you just made.

## 0.3.230

### Faster
- **No pause while typing.** Every search box (Explorer, the Hub and both Start menus) starts searching as soon as you type, instead of after 45-70 ms.
- **Plain word searches are about twice as fast or better** on 2.8 million files (two letters or more; "report" 18 ms to 9 ms). Results are unchanged.
- **Folder sizes are no longer added up again** after every file change (about 15 ms saved on a folder load).
- **A moved or new folder's files are listed from the index** for the content search, not read from the disk again (which took up to 5 seconds).

### Fixed
- A folder deleted and replaced by another of the same name is now listed afresh, so searches don't keep the old files.

The "Slow folder load" log line now says which part took the time.

**Worth trying by hand:** type in an Explorer window's search box (also in a snapped tile), clear it with Esc, and open a folder from the results.

## 0.3.229

### Added
- **Redact.** In the pencil row, mark areas and apply: a new file is written where each marked page is a picture with the areas painted black, and the original is left alone. Comments, attachments and document details can be removed too. FileHub then lists any of the hidden words still found elsewhere in the new file.
- **Fix text.** Click a line of text, retype it and press Enter. Only where the file's own font has every letter; otherwise it says why. The old wording stays inside the file.
- **Reduce size.** Saves a smaller copy, optionally shrinking large photos.

### Fixed
- A box, line or highlight you had just drawn stayed on screen after you deleted or moved it (the file itself was right).

### Limits
- A redacted copy loses form filling, bookmarks, signatures, and the text (not selectable) on marked pages. Fix text refuses on many documents, and on text drawn as shapes. Not yet checked in Adobe Acrobat.

## 0.3.228

### Added
- **Page manager.** The Pages button on the PDF toolbar opens a grid: drag to reorder, rotate, delete, insert a PDF, picture or blank page, extract, or split. Apply puts the result in the open file (Undo and safe saving work as before); Save as writes a new file.
- **Merge PDFs.** Select several PDFs and right-click.

### Fixed
- Printing and "Flattened copy" could turn pages that inherit their size from the file into Letter size.

### Limits
- Password-protected and XFA files can't be inserted; added files that have forms become plain pages, and the window says so. A signed file's page changes can only be saved as a new file.

## 0.3.227

### Added
- **Mark up a PDF.** The pencil button on the viewer's toolbar (or E) opens highlight, underline, strikethrough, pen, arrow, box, circle, note, add text, picture and signature, in six colours. Move, resize, recolour and delete what you add; the sidebar's Notes tab lists it all. Undo, drafts, backups and safe saving work as for forms.
- **Signature.** Draw it or pick a picture once, then one click places it. It's a picture of your signature, not a certificate.

### Changed
- Saved PDFs no longer grow by the file's own pictures and fonts at each save.

### Limits
- No line width or font size setting (resize a text box to size its text). Added text outside Western European letters is saved as a picture of the text.
- Other programs' stamps, lines and typed text are shown and listed but can't be edited. Not yet checked in Adobe Acrobat.

## 0.3.226

### Added
- **Fill in PDF forms and save them** in the viewer: text, tick boxes, choice buttons, drop-downs and lists, with Tab to move on and the common totals worked out. Save (Ctrl+S), Save as, a flattened copy (the values become part of the page), undo and redo.
- **Your file is protected while saving.** A new copy is written and checked first, then swapped in; the first save keeps the original in `FileHub-Data\pdf-backups` for 30 days. Unsaved changes survive a restart, and closing a tab or window asks first.

### Changed
- A selected file that changes on disk now stays selected.

### Limits
- Forms from Adobe that carry an extra "XFA" layer (US tax forms do) lose that layer when saved, so other programs show what you typed. Tick boxes that should be either/or can then all be ticked. XFA-only forms can't be filled.
- Automatic date formats, checks and hidden parts don't work. Saved forms haven't been checked in Adobe Acrobat.

## 0.3.225

### Added
- **One tile with sound.** Unmuting a video or playing audio in one tile silences the others.
- **No lines between tiles** in frameless and fullscreen. Where two meet you can still drag to resize.
- **Overload guard.** If the videos together keep dropping frames, the one used longest ago pauses and says so.

## 0.3.224

### Added
- **Drag to snap.** In Full window or fullscreen, hold the left button in the middle of a picture or video and drag left or right: a see-through shape shows where it lands, and letting go snaps it there with its folder beside it. Drop it on another tile to swap the two, or drag a tile by its top bar. A zoomed picture still pans; `Alt+drag` snaps it. `Esc` or a right-click cancels.

## 0.3.223

### Added
- **Videos play in every tile at once**, each on its own, up to nine. A tenth takes the player from the tile used longest ago, which shows a thumbnail and Play and resumes where it was. If your videos start with sound, you hear all the playing tiles together for now; "one tile at a time" comes later.

## 0.3.222

### Added
- **Snap pictures and videos side by side with their folders.** In Full window or fullscreen, right-click the picture or video and pick Snap left or Snap right, or press `Ctrl+Shift+Left` / `Right`. The folder opens on the other side; open something there and snap again for more tiles. `Esc` goes back to the tile's folder and `Esc` again closes it; ✕ or `Ctrl+W` closes it at once. Drag the lines to resize. Only one video plays at a time for now.

## 0.3.221

### Changed
- Internal groundwork for snapping pictures and videos side by side: both panes are now arranged by one panel. Dual pane and Full window work as before.

### Fixed
- **The right pane no longer comes back as a 2 px sliver** after you drag the divider and turn dual pane off and on.

## 0.3.220

### Added
- **Print PDFs** from the toolbar, `Ctrl+P` or the right-click menu: pages, copies, fit or actual size, two-sided, greyscale, with a preview and Cancel. Filled-in form fields print. If a printer gets a page wrong, tick "Print as picture".
- **Double-click or Enter opens a PDF in FileHub.** There is a switch for it, and "a PDF opens at" (width, whole page or 100%), on the Media viewer page. Open with works as before.

### Fixed
- **Form thumbnails are no longer blank.** PDF thumbnails now show filled-in fields; all of them are redrawn once after this update.
- A damaged PDF can't stall or take down FileHub while it makes thumbnails or reads text for search: both now run in their own background processes.

## 0.3.219

### Added
- **Read PDFs properly.** Select text by dragging (double-click a word, triple-click a line, Shift+click to extend, `Ctrl+A` for everything) and copy it with `Ctrl+C` or the right-click menu.
- **Find in a PDF** (`Ctrl+F` while the viewer has the focus): a results count, marks on every hit and next/previous, starting from the page you're on.
- **Links** open: web and e-mail links show their address when you point at them, and links inside the document jump to the page. Anything that would start a program or open a file is ignored.
- A sidebar with the **outline** and **page thumbnails**, **document properties** (`I`), and a **password box** for locked PDFs. The password isn't saved anywhere.

## 0.3.218

### Added
- **PDF viewer.** A PDF now opens in the viewer (side pane, Full window and fullscreen) instead of showing only its first page. Scroll through every page, zoom from 10% to 600% (Ctrl+wheel zooms at the pointer), fit width (`0`) or fit page (`9`), jump to a page with the page box, and rotate the view (`R`, `Shift+R`). Filled-in form fields are shown. It remembers where you were in each file until FileHub closes. It needs PDFium from Hub → Dependencies.
- A damaged or password-protected PDF says so and offers Open with. A PDF that crashes the page engine shows Retry and leaves FileHub running, because pages are drawn by a separate helper process.

Not in this version yet: selecting text, search, links, passwords, printing, and editing.

## 0.3.217

### Changed
- **Internal file split, no change for you.** The six largest source files are now 23 smaller ones, ahead of the PDF viewer and snap layout work. Code was only moved.

## 0.3.216

### Added
- **Arrows at the viewer's edges.** Move the mouse to the left or right edge of a picture or video and an arrow fades in; click it for the previous or next file. It works in the side pane, Full window and fullscreen, and an arrow only shows when there is a file that way.
- **Swipe between files.** Press the left button near either edge and drag: left goes to the next file, right to the previous one. The picture or video follows the mouse; letting go past a fifth of the width (or a quick flick) switches, less snaps back. Dragging from the middle still pans a zoomed picture, and clicking the middle of a video still pauses it.

### Fixed
- **No error box after the video player quits unexpectedly.** Moving the mouse over a video whose player had just crashed could show "The collection has been marked as complete"; it is now ignored.

## 0.3.215

### Fixed
- **Edge to edge in Full window and fullscreen.** The 8 px strips beside the picture or video and the thin line at its left are gone.
- **Frameless (T) hides the "Back to files" bar too**, as fullscreen does, so only the picture or video shows. Esc goes back, I shows the info, and the top strip still drags the window.

## 0.3.214

### Added
- **Audio player.** Songs and other audio files (mp3, flac, wav, m4a, ogg, opus and more) now play in FileHub's viewer, in a player of their own, separate from the video player. It shows the cover art (the picture inside the file, else cover/folder/front.jpg or .png beside it), title, artist and album, a seek bar with times, play/pause, previous/next, mute, volume and loop. Opening a song (Enter, double-click) plays it at once in Full window; in the side pane it waits for Play. Volume and loop are remembered. The usual viewer keys work: Space or K play/pause, Left/Right 5 s, J/L 10 s, Up/Down volume, M mute, Ctrl+Left/Right previous/next file. Selecting a song on a sleeping drive doesn't wake it; Play does.

### Fixed
- **One "Open with" in the right-click menu.** Windows' own Open with entry is no longer added below FileHub's.

## 0.3.213

### Fixed
- **A trailing `|` no longer matches every file.** Typing `notes|` (on the way to `notes|report`) used to list the whole index for a moment; an empty side of `|` now adds nothing, so it shows the `notes` results.
- **The Start menu calculator leaves `2026-12` alone.** A year and month is a file name, not a sum (it used to answer 2014); `2026-12-10` already was, and sums like `10-3` still work.
- **Impossible dates are a plain "Bad date"**: `dm:2024-13` or `dm:2024-02-30` used to fail with a range exception inside the date parser.
- The self-test now has 132 checks, including one for each of these.

## 0.3.212

### Fixed
- **F11 and the other F-keys reach FileHub first.** While a FileHub window is in front, its F-key shortcuts (F11 fullscreen included) now win over other programs' global hotkeys, such as AutoHotkey scripts.
- **A slow click on a file being renamed closes the rename box** instead of opening it again.
- **Photoshop files and other edit-first pictures open in their own program.** Double-click and Enter still open everyday photos (jpg, png, gif, webp, heic, avif and similar) and videos in FileHub's viewer; psd, exr, tga, dds and the like go to their default app, and only fall back to the viewer when no app is set. The side pane still previews them.
- **No stretched thumbnail when a video opens in Full window.** The stage stays dark until the first frame of the video, instead of showing a blurry enlarged thumbnail first.

### Added
- **Group button** to the right of Sort in Explorer's toolbar.
- **Videos remember Loop** across videos and restarts.
- **Fullscreen button** on the video player's control bar. F in Full window now switches to fullscreen and back, like F11.
- **Click the middle of a video to pause or play it.** A double-click still switches Full window and leaves playback as it was.
- **Choose how pictures open** (Hub → Media viewer): fit to screen never past 100% (as before), fit to screen, 100%, fit to width (starts at the top) or fit to height (starts at the left).
- **Frameless Full window (T).** Hides FileHub's title bar and frame around the picture or video; the window can still be resized at its edges and moved by dragging the top strip. Remembered until pressed again.

## 0.3.211

### Changed
- **A safety check before every release.** FileHub has a built-in self-test (`FileHub.exe --selftest [report]`, no windows) with 125 checks on the search syntax, sizes, dates, the calculator, name sorting, file types and shortcuts. The release script runs it and refuses to publish if any check fails or the build has a compiler warning.
- **Possible-null mistakes now stop the build** instead of being warnings; the four that were there are fixed (Explorer takeover's window check, the list editor's tool buttons, the top-results merge in sorting).
- Notes for Claude are split into short area notes (`docs\notes`) plus a one-line-per-file map (`docs\MAP.md`, made by `tools\map.ps1`), so work on one part of FileHub no longer loads notes on all of it.

## 0.3.210

### Fixed
- **Folders open instantly while other programs are writing files.** Looking up a folder's contents in the index used to scan the whole index (2.8 million entries) each time, and bursts of file changes ran many of those scans back to back, holding up opening a folder by 0.5-10 s. Each folder now keeps its own list of contents (about 3 µs instead of 5 ms).
- **Explorer windows in icon views open faster.** A new window built its tiles twice, the first time at the wrong size, making about six times as many as fit and throwing them away; Downloads in Extra large icons now opens in about 60 ms instead of 100-190 ms.
- **Taskbar clicks no longer freeze FileHub.** Switching to a window from FileHub's taskbar or its thumbnail previews now happens in the background; a slow program coming to the front used to stall FileHub for over a second.
- **The Start menu opens without waiting on other programs.** Bringing the Classic Start menu to the front used to wait on whichever program was in front first (hundreds of milliseconds, more with a full-screen game). It now appears straight away; the log says when taking the foreground takes over 100 ms.
- **Changes are no longer lost when Windows' watcher overflows.** When too many files changed at once on a drive, FileHub missed them until a later full rebuild (allowed at most every 30 minutes). It now reads the missed changes from the drive's NTFS change journal within a few seconds, and keeps the rebuild only where the journal can't be read.
- **Web pictures turn sharp sooner in the viewer.** Progressive JPEGs (most downloads) were decoded twice by Windows; now once, so a 10-12 MP one is sharp in about two-thirds of the time (24 MP: 620 → 370 ms).
- **Freeze records only when there's a freeze.** No stall record for time spent dragging files, pinned tiles, tray icons or taskbar buttons, and none when the stacks caught FileHub already idle again.
- **Mirrored photos show the right way round.** Pictures whose camera tag says "mirrored" (or mirrored and turned) were shown unflipped in the viewer and thumbnails. Thumbnails already saved for such files stay until the file changes or thumbnails are rebuilt.
- **Colour tags survive saving in Word and similar programs** (they save by renaming the old file aside and the new copy into place), and renames of files outside the index keep their tags too.
- **"Show in folder" from other programs brings the whole selection.** When FileHub takes over an Explorer window, every item selected there is now selected in FileHub, not just the first.

## 0.3.209

### Fixed
- **Leaving the viewer puts the folder back where it was** instead of jumping to the bottom. The Full window squeezes the file list to nothing, and in icon views that rewrapped the files into one long column and lost the scroll position. FileHub now remembers it and restores it once the list has its width back. It scrolls further only if the file you ended on (after next/previous) isn't on screen.

### Changed
- The temporary viewer log lines from 0.3.207 are gone (the wrong-file bug is fixed, confirmed by the owner).

## 0.3.208

### Fixed
- **Double-clicking a picture or video opens that file, not another one.** The file list held on to the mouse after the second click. As the Full window slid the list away under the still-pressed button, Windows' drag-to-select picked whichever file passed under the pointer (about 60 ms later), and the viewer switched to it. Going back then scrolled the list to that wrong file. The viewer log lines from 0.3.207 stay in until this is confirmed.

## 0.3.207

### Changed
- **The log now records what the media viewer opens**: the file you open, each viewer state change, any selection change while the viewer is up (with the code that caused it), and the file it loads. This is to find why opening one picture or video sometimes shows another. These lines come out again once that's fixed.

## 0.3.206

### Added
- **Picture viewer toolbar** (part of the HUD, so H shows or hides it; on by default), at the bottom of the Full window and fullscreen, modelled on GlassHouse's: previous/next file, zoom out/in, fit, 100%, rotate left/right, flip horizontally/vertically, picture info, copy image, Open with…, Show in folder, fullscreen and back to files. Each button's tooltip names its key.
- **New picture keys:** zoom in `=` or numpad `+`, zoom out `-` or numpad `-`, flip horizontally Ctrl+;, flip vertically Ctrl+' (all changeable in Hub → Shortcuts).
- **"Make this volume the default" button** in the video player's control bar (the sliders icon next to Mute): every video starts at that volume from then on.

### Changed
- **Changing a video's volume unmutes it**: the volume slider, the mouse wheel and the arrow keys all do.
- **The picture details panel is no longer part of the HUD**: only I or the info button shows it. In 0.3.205 it kept appearing in the Full window.

### Fixed
- **Any tab can be moved to the far left**, including one dragged in from another window. A tab moved past another only once its middle passed the other's middle, so a tab wider than the first one could never become first.

## 0.3.205

### Added
- **H shows or hides the on-screen controls (HUD)** in the video player and picture viewer. Both start shown. Videos and pictures each remember their own choice, so hiding it for videos leaves pictures as they were.
  - Videos: the timeline, control bar and volume slider stay on screen. With H off, they show only when the mouse is near them, as before.
  - Pictures: the details panel (Full window), the badge and the zoom readout. With H off, the picture shows on its own.
- Change the key under Hub → Shortcuts ("Show or hide the on-screen controls").

## 0.3.204

### Changed
- **The video player's volume slider shows whenever the control bar does**, at the video's right edge. Before, it only faded in with the mouse right at that edge, so it was easy to miss. The mouse wheel over a video still changes the volume too.

## 0.3.203

### Fixed
- **A drag picture can't get stuck on a FileHub window any more.** If one is left behind (a drag that ended without FileHub hearing about it), it disappears within half a second of no mouse button being held. A real drag always has a button held, so a slow drag that pauses over a folder or the taskbar isn't cut off. The log notes each one it clears (`Drop picture: cleared one left behind`).

## 0.3.202

### Fixed
- **Double-clicking a picture or video no longer starts a drag.** Opening it in the Full window moved the file list under the still-pressed mouse button, which FileHub took as a drag, so the drag picture and the no-entry sign followed the mouse.

## 0.3.201

0.3.200 was built and archived but never released (Play at the end of a video still did nothing in it).

### Changed
- **Videos in the preview pane wait for Play** (new default for Hub → Media viewer → Videos in the side pane). Opening a video in the Full window (double-click, Expand) still plays it.
- **Videos start muted everywhere**, the Full window too. The player's control bar has a new **Mute** button (the speaker icon next to Next file); the volume slider still shows at the video's right edge, and the mouse wheel still changes the volume.
- **Send in the right-click menu can move files to a folder**: your favourite folders, Choose folder… and Add this folder to favourites now sit above the programs. Send moves the files (they leave where they were); Copy still copies.

### Fixed
- **The preview pane stays off** after you open a picture or video with a double-click and go back to the files. It used to turn on and stay on.
- **Play at the end of a video starts it again from the beginning** when loop is off. Before, nothing happened. A video that ends now goes back to its first frame, paused.

## 0.3.199

0.3.198 was built and archived but never released (it tried to restart FileHub outside the sign-in task's job object; Task Scheduler doesn't allow that, and the job turned out not to be the problem).

### Changed
- **Freeze records say when all of FileHub was stalled**: when even the stack tool can't attach for 15 s, the log now says so. On 2026-12-20 two one-minute freezes matched Windows' own services hanging on start and Windows Update downloading, so the whole PC was stalled, not FileHub's window.

## 0.3.197

### Fixed
- **No more error boxes when Windows' screen compositor restarts** (a graphics driver reset under heavy load, e.g. Photoshop plus a big copy): the windows redraw by themselves, and it's only logged now.
- **Big copies and moves dropped into FileHub no longer freeze the drag**: the copy starts after the drop finishes, so the program you dragged from and its drag picture are free at once.
- **Much less background work during heavy disk use**: Windows' file watcher sometimes reports a change with no name, which read as "all of C: changed" and made the content index re-list ~200k files every 15 s, nonstop. Those are ignored, and a change never re-lists a whole drive.
- **Dropping files on another program (Discord, a browser) brings it to the front**, like Explorer, instead of FileHub keeping the keyboard.
- **Start menu icons never block or go blank**: they load on the menu's own threads (they used to load on the window's thread, freezing it for seconds at sign-in or during big copies), showing the file type's icon until the real one arrives. Apps on other or sleeping drives stay listed after sign-in and never wake the drive for an icon.

### Added
- **Start menu search finds Windows Settings pages and Control Panel items** ("windows update", "mouse", "dark mode"…), ranked above files; words can come in any order.
- **Tab dragging reworked**: a torn-out tab stays exactly under the cursor (on either monitor's scaling), tearing out needs a deliberate 32 px pull, a dragged window joins another window's tabs at the spot under the cursor and keeps sliding along them (pull it out again to tear it off), and reordering follows the cursor smoothly.
- **Drag files onto tabs**: hovering a tab for a moment switches to it, and dropping on a tab copies or moves into its folder (same drive moves, Ctrl copies, Shift moves).

## 0.3.196

### Added
- **Video player (media viewer, step 3 of 3).** Videos now play in the media pane and fill the window when opened, with mpv doing the playing:
  - **mpv comes into FileHub's library** (Hub → Dependencies): mpv 0.42's own Windows build from its GitHub releases, checked against GitHub's SHA-256 and tested before it replaces the copy you have (a new version that fails keeps the old one). It's fetched by itself at start like the other decoders.
  - **In the side pane a video plays muted** once the selection has rested for a moment (scrolling past ten videos doesn't start ten). **Enter or a double-click opens it in Full window** with sound (unless you muted it yourself), when "Open pictures and videos in FileHub" is on.
  - **Controls drawn in the video** (uosc), in FileHub's colours (they follow light/dark at once), with FileHub's own buttons: Back to files, previous/next file, Show in folder, Open with…, Full window. Subtitles, audio tracks and speed come from its menus; subtitles beside the video load by themselves.
  - **Right-click** a video for FileHub's menu: Play/Pause, Mute, Subtitles, Audio track, Speed, Full window, Fullscreen, Screenshot (saved to Pictures\Screenshots), Show in folder, Open with…, Properties.
  - **Keys** (Hub → Shortcuts → Media viewer, rebindable): Space or K play/pause, ← → 5 s, J L 10 s, ↑ ↓ volume, , . frame step, [ ] speed, M mute, C subtitles on/off, V next subtitle, A next audio track, S screenshot, Ctrl+← → previous/next file. In the side pane they work once you click the video; in Full window always. **Space in the file list** plays/pauses the pane's video, except while you're typing a name to jump to it.
  - **Animated GIF/WebP/APNG play** (looping, silent) instead of showing their first frame.
  - **New Hub → Media viewer page:** autoplay in the side pane (muted, with sound, or click to play), hardware decoding, what the mouse wheel does over a video (volume or seek), and Edit mpv settings (FileHub-Data\mpv, for your own mpv.conf and scripts).
  - **Never in the way:** mpv runs as its own program (one per window, started at the first video, gone 5 minutes after the last), so a crash or hang can't take FileHub down: a frozen mpv is stopped within about 2 seconds and the pane offers Retry at the same place. Switching tabs or closing pauses at once, so there's no sound left playing. The playing file can be renamed or deleted from the list. On a sleeping drive the pane shows the stored thumbnail with a Play button and the drive wakes only when you press it.

## 0.3.195

### Added
- **Picture viewer (media viewer, step 2 of 3).** Pictures now show in the media pane itself, sharp, and fill the window when opened:
  - **Enter or a double-click on a picture opens it in Full window** (new setting "Open pictures and videos in FileHub", on by default, in Hub → Folder defaults and the Explorer options menu; off opens its default program as before). Videos keep opening in their own program until the video player comes.
  - **Instant, then sharp:** the stored thumbnail shows at once and the full picture replaces it, decoded in the background at screen size (a 24 MP photo in about 50-160 ms; progressive web JPEGs take longer). The next and previous pictures are made ready ahead, so stepping through a folder with ← → is instant. Holding → never leaves an old picture behind.
  - **Zoom, pan, rotate:** the wheel zooms to the mouse, drag pans (with a little glide), double-click switches Fit ⇄ 100%, 0 fits, 1 is 100%, R and Shift+R rotate. Zooming past screen size loads the full resolution.
  - **Formats:** JPEG, PNG, GIF, BMP, TIFF, WebP, ICO, JPEG XR through Windows (FFmpeg if Windows can't read one), and HEIC/HEIF, AVIF, JPEG XL, EXR, HDR, PSD, TGA, DDS, QOI, JPEG 2000, PCX, PPM and SGI through FileHub's FFmpeg. Camera RAW shows its preview thumbnail. Animated GIF/WebP/APNG show their first frame with an "Animated" badge.
  - **Colour right:** pictures with a colour profile (wide-gamut phone photos) are converted once to the screen's sRGB, CMYK JPEGs show in proper colour, and photos turned by the camera show upright.
  - **Info panel** (I, or the button in the pane's header): size, date, camera details. **Right-click:** Copy image (full size), Open with…, Show in folder, Rotate. Ctrl+C copies the picture while the viewer has focus.
  - A file that can't be shown says why ("Can't open this file (…)") with Open with… and Show in folder, never a blank.
  - The shown picture is never locked: rename, move or delete it from the list at any time.
  - **Sleeping drives stay asleep:** selecting a picture there shows its stored thumbnail with a View button; View, Enter or a double-click wakes the drive and loads it.
  - Closing the viewer hands its memory back to Windows within seconds.
- New keys in Hub → Shortcuts → Media viewer: Fit (0), 100% (1), Rotate right (R), Rotate left (Shift+R), Picture info (I), Copy image (Ctrl+C).

### Fixed
- The preview pane read text files (.txt, .md, .csv, .log) on a sleeping drive, which could wake it.
- A file action on a drive that still reported itself asleep right after being woken (Open, Delete, Paste… from the menu) could wake it again and again instead of running once.

### For testing
- `--viewer fit|actual|rotate|rotateleft|copy|view|zoom <factor>|hold <n> <ms>`; `--viewer-state` now reports the picture (stage, decoded and true size, zoom, rotation, frames, error, prefetch, timings, private memory).
- `Slow viewer: <file> placeholder N ms, sharp N ms` in the log when a picture is over budget (16 ms / 100 ms, FFmpeg formats 400 ms).

## 0.3.194

### Added
- **The preview pane is now the media pane (media viewer, step 1 of 3).** It shows the same preview as before (sleeping drives included), and:
  - **Its divider can be dragged.** The width is remembered per window and kept for next time. A narrow file list hides instead of squeezing, and the pane gives way when the window or dual pane makes room tight.
  - **Drag or fling to Full window.** Fling the divider left (or drag it far left, double-click it, press the ↗ button or F) and the pane fills the window: tabs, toolbar, folders, list, status bar and the other dual pane step aside. The caption shows the file's name; the window title stays the folder's name. Fling right to go back, or fling right again to close the pane. Moves settle in about 180 ms, instantly when Windows animations are off.
  - **Leaving Full window** with Esc, Alt+Left, the ← Back to files button or by dragging its left edge back puts everything back exactly as it was, with the last file you viewed selected and scrolled into view.
  - **In Full window:** ← and → step through the folder's files, F11 is true fullscreen (Esc returns).
  - **New "Media viewer" group in Hub → Shortcuts** (F, F11, Esc, ←, →). These keys act only while the media pane has focus or fills the window, so the file list keeps its own keys.
- **Right-click → Copy/Send:** Copy to favourite folders (or Choose folder…, Add this folder to favourites) and Send to favourite programs, which starts the program with the files the way a drop on it does (Add program…, or right-click an .exe).

### For testing
- `--viewer full|split|close|fullscreen|leave|next|prev` and `--viewer-state <file.json>` (test mode).

## 0.3.193

### Fixed
- **Freeze records no longer make freezes look longer or cost much CPU.** The stack record of a UI freeze now runs beside the measurement (the logged time was the freeze plus the several seconds the record took), at most every 10 minutes instead of every minute, and not in the first 30 seconds after start.

## 0.3.192

### Added
- **The log names what a slow contents-index update read.** A batch of changed files that takes over half a second logs how many paths it had, how long listing, checking and reading took, and its three biggest files, so CPU spikes from other programs' files can be traced.

## 0.3.191

### Fixed
- **FileHub no longer keeps a CPU core busy while other programs write their logs.** Every write to a big text file (UniGetUI's 9 MB chocolatey.log, Discord's and Claude's logs) made the contents index read the whole file and index its text again, which on this PC used 722 of 927 CPU seconds in an hour. A file that keeps changing is now read again at most every 5 minutes; the first change after a quiet spell is still indexed at once.

## 0.3.190

### Fixed
- Folders on a sleeping drive look the same as on an awake drive. Each one shows the preview it had when the drive was last awake (the program, document or picture peeking out), and a folder that was never previewed shows Windows' "folder with contents" sheet when it isn't empty. Everything comes from FileHub's own index and thumbnails, so the drive stays asleep.

## 0.3.187

### Fixed
- Folders on a sleeping drive show their picture previews again. They're drawn from the index and the first picture's saved thumbnail, so the drive stays asleep. (Since 0.3.183, folder previews saved earlier no longer matched, so folders on a sleeping drive showed a plain folder.)

## 0.3.186

### Fixed
- A window you closed no longer comes back after FileHub restarts. "Reopen the last tabs" now brings tabs back across a restart only if their window was still open when you exited FileHub; a window closed earlier, or anything open at a crash, starts fresh at your start folder.

## 0.3.185

### Fixed
- "Open folders in FileHub" lets go of Windows Explorer whenever FileHub isn't running: closing FileHub, a crash, or ending it in Task Manager gives folders and drives straight back to Explorer (a small helper watches FileHub and undoes the setting the moment it ends). FileHub takes them back on its next start.

## 0.3.184

### Fixed
- Details view: double-clicking the empty space right of the last column opens that row's file or folder (0.3.183 only selected it).

## 0.3.183

### Changed
- Details view: clicking the empty space right of the last column selects that row (it already lit up on hover there).
- Click-to-rename is harder to set off by accident: it no longer starts on an item selected less than a second ago, or on the click that brings the window to the front. A slow second click on a file that was already selected still renames it.
- The drop highlight (file list, folder pane, address bar) holds steady when a drag jiggles along an item's edge: moving to another folder lights it at once, going dark waits a moment.

### Fixed
- Folder previews showed Photoshop's icon for a folder of .psd files (and Windows' picture for other types FileHub decodes itself): they now use the same decoders as the files' own thumbnails. Every folder preview is redrawn once.

## 0.3.182

### Fixed
- Dragging an image or file from a browser over a folder in the file list now lights that folder up, as a file dragged from disk does, so it's clear where it will land.

## 0.3.181

### Changed
- Taskbar: pinned and unpinned icons share one order, as on Windows' taskbar. Drag a pinned icon past open apps, or an open app in between pinned ones, and it stays there after a restart. Pinning or unpinning an app keeps it where it is.

### Fixed
- Taskbar: Discord (and other apps that install each update into a new `app-x.y.z` folder, like Slack) showed two icons after an update: the pin still pointed at the old version's folder, so the new window didn't count as pinned. Pins now follow the newest version.

## 0.3.180

### Fixed
- FileHub's Properties window (sleeping drives) sat on "Countingâ€¦" for big folders: it walked the folder one subfolder at a time, and each step scanned the whole index. It now counts everything under the selection in one pass over the index, so size and contents show at once.
- Properties for several selected items showed only the one you right-clicked. On a sleeping drive FileHub's window now shows them together: how many files and folders, their type and location ("All in F:\"), total size and everything they contain. On an awake drive, Windows' own Properties now opens for all of them at once too.

## 0.3.179

### Added
- FileHub's own Properties window for sleeping drives. Properties on a file or folder on a sleeping hard drive no longer wakes it: it shows what FileHub's index knows (type, location, size, created and modified dates, attributes; for a folder, its total size and how many files and folders it holds; for photos, videos and music, the details the metadata index read). A "Wake drive for full properties" button wakes the drive and opens Windows' own Properties. On an awake drive, Properties opens Windows' window as before.

## 0.3.178

Built and archived but not released: its Properties window had each value a few pixels below its label (fixed in 0.3.179).

## 0.3.177

### Fixed
- "Set view / sort / group for this folder and subfolders" on a sleeping hard drive woke the drive, because it listed the subfolders from the disk. On a sleeping drive it now takes them from FileHub's index, so only FileHub's own saved settings change and the drive stays asleep.

## 0.3.176

### Added
- Click-again to rename, like Windows Explorer: clicking a file or folder that's already selected (and the only one selected) opens its name for editing after Windows' double-click time (about half a second) if no second click follows. A quick double-click still opens it, and a click that starts a drag doesn't rename.

## 0.3.175

### Changed
- The log collapses a line that repeats back to back: it's written once, then "(the line above repeated N more times)" when something else is logged, plus a reminder every 10,000 repeats while it keeps going. A runaway loop like 0.3.173's (530,000 identical lines in under a minute, 19 MB of log) now costs a few lines, and skipping the repeats also skips reopening the log file for each one.

## 0.3.174

### Fixed
- Renaming (or any other file action) on a sleeping hard drive never woke the drive and never finished. FileHub "woke" the drive by listing its top folder, which Windows answers from memory without touching the disk. The rename then saw the drive still asleep and tried again, hundreds of thousands of times a minute, which also made the window choppy. FileHub now wakes a drive by reading its first sector straight from the disk (about 5-10 s for a hard drive to spin up), and an action runs once after the wake whatever the drive reports.

## 0.3.173

### Changed
- Right-clicking on a sleeping hard drive no longer starts waking it. A sleeping drive now wakes only when you actually do something with a file: open it, finish a rename or move, paste, delete, show properties, make a new folder or file, or undo. Browsing, selecting and opening the right-click menu leave it asleep. While it sleeps, the menu still leaves out Windows' own entries, as before.

## 0.3.172

### Fixed
- Opening a folder on a sleeping hard drive woke the drive and froze the window for about 5 seconds again. Since 0.3.150 each folder you open is reported to Windows' list of open windows, and working out that location read the disk. On a sleeping drive FileHub now builds the location from the path alone, without touching the disk.

## 0.3.171

### Added
- Right-click â†’ "Set group for this folder and subfolders": the same one-time copy as Set view and Set sort, for grouping (or none). The folder menu now lists them in pairs: View / Set view, Sort by / Set sort, Group by / Set group.

### Changed
- Selecting a group by its header is now Ctrl+click (was Alt+click). Shift+click is unchanged.

### Fixed
- A phone (or other portable device) plugged in while FileHub runs now shows up under This PC in the side pane within a few seconds, and goes away when it's unplugged. Before, the side pane only listed devices that were there when the window opened. This PC and Home refresh too when they're open.

## 0.3.170

### Added
- Grouped folders: Alt+click a group's header to add that group to the selection (or take it out again), and Shift+click a header to extend the selection through that group.

### Fixed
- "Set sort for this folder and subfolders" now starts each sort in the same order as picking it normally: dates newest first, everything else Aâ†’Z or smallest first. Before, it kept whatever order the folder was in, so Date modified could come out oldest first. The column headers, the Sort menu, sort hotkeys and the Hub's search now share that one rule too (a sort that isn't a date no longer keeps the previous sort's descending order).

## 0.3.169

### Fixed
- Grouped folders: selected files couldn't be dragged by a group's header. Pressing a header always started a selection box. Now, when the header is part of the selection, moving the mouse drags the selected files (a closed group's header carries all its files), and a click still opens or closes the group. An unselected header still starts a selection box as before.

## 0.3.168

### Fixed
- Content search: a file open in another program while FileHub read it (a spreadsheet open in Excel) was saved as empty, so its words couldn't be found until it changed again. It's now skipped and read on a later pass. Files deleted before FileHub got to them (old app versions being cleaned up) are skipped quietly too, which removes most of the "Extract failed" lines from the log.
- Getting FFmpeg failed while its download site was mid-way through its daily rebuild. FileHub now takes the file from an earlier release when the newest one doesn't have it yet.
- A file-type icon that failed to load once stayed blank until FileHub restarted. It's now tried again the next time it's needed.

## 0.3.167

### Fixed
- iPhone: when the phone refused a request (opening it, listing a folder, copying a file), FileHub carried on with nothing and logged "Object reference not set to an instance of an object". Each failure is now caught where it happens and logged with what failed and Windows' error code; a phone that couldn't be opened is tried again on the next request.

## 0.3.166

### Fixed
- Dropping iPhone files on a FileHub window no longer freezes it while they copy (9 videos held it for seconds each): they copy in the background, keeping the phone's dates.
- Only the first of several dropped iPhone files was saved ("Couldn't save the dropped items").
- The same iPhone file asked for twice at once (dropped twice quickly) failed with Windows' "Not implemented" box; the second now waits for the first copy.

## 0.3.165

### Fixed
- iPhone files can be dropped on FileHub's side pane and address bar (they showed a no-entry sign): both now take files that aren't on disk yet, like the file list does (a phone's, a browser's, a mail attachment).
- Files dragged off the iPhone keep the phone's date instead of today's.

## 0.3.164

### Added
- Drag photos and videos straight out of an iPhone folder into any folder, the desktop or an app. Each file is copied off the phone only when you drop it, with its original date.
- Phone folders remember their view, sort and grouping, like any folder. The right-click menu in a phone folder (or on one) has "Set view for this folder and subfolders" and "Set sort for this folder and subfolders".
- The Start menu's search (both styles) finds files on your iPhone too. They open through a copy, and a phone folder opens in Explorer.
- Hub â†’ Index & database lists each phone FileHub keeps: how many files and folders, and whether it's plugged in.

### Fixed
- The phone index stopped on a big folder (thousands of photos) and never finished: a slow but working iPhone was taken for a locked one after 30 seconds.
- USB sticks no longer show up a second time as "portable devices" in This PC and the side pane.
## 0.3.163

### Added
- Search finds the files on your iPhone. When a phone is plugged in (and unlocked), FileHub reads all its folders in the background â€” under a second for thousands of photos â€” and again every 10 minutes while it stays connected, so Hub and Explorer searches show its photos and videos alongside your drives. Same query language (names, ext:, type:, size:, date:, paths), merged into your sort, with the Folder column showing where each one is (Apple iPhone\Internal Storage\â€¦). Results open, copy, Open withâ€¦, Save to folderâ€¦ and Open containing folder like any file. The phone stays searchable after you unplug it; searching from inside a phone folder searches just that folder. Indexing status has a Phone line.

### Fixed
- F5, View, Sort by and Select all work while an iPhone file is selected (they were ignored).
- Save to folderâ€¦ on iPhone files leaves no half-copied file when the phone stops part way.

## 0.3.162

### Changed
- Browsing an iPhone remembers what it has seen. Each phone folder's listing is kept (and saved for next time), so going back to a folder â€” Back/Forward, a hotkey, the next session, even with the phone locked or unplugged â€” shows it at once instead of asking the phone again. The phone is asked again after 2 minutes or on F5. Thumbnails go into FileHub's thumbnail store, so they appear instantly on later visits and after restarts instead of downloading again.
- Right-click on iPhone files: Copy (to the clipboard), Open withâ€¦, Save to folderâ€¦ and Show more options (Windows' own entries â€” Send to, Edit withâ€¦, 7-Zipâ€¦, through a local copy of the file); folders get Open in new tab/window. A phone folder's background has Select all and Import from this phoneâ€¦ instead of New and Paste (the phone is read-only).

### Fixed
- iPhone files show their type's icon (the app they open with) instead of a blank white page.
- Ctrl+C on iPhone files copies them to the clipboard (it opened a "Save to" dialog), and Open withâ€¦ and Open in new tab/window work on them.

## 0.3.161

### Fixed
- Browsing an iPhone is snappy and no longer freezes. Backing out of a folder (or moving between folders) used to hang the window while it waited behind thumbnail loading on the single device thread. Now the folder name, the window title and "Up" come from a cache and never touch the device on the UI thread, and folder navigation runs at a higher priority than thumbnail loading, so moving around is instant while thumbnails fill in behind it.

## 0.3.160

### Added
- Browse an iPhone (or any phone/camera) like a folder. It now appears in the navigation pane on the left (under This PC) and opens right in the Explorer view â€” walk its folders, see photo and video thumbnails, sort and select, the same as any folder. Double-click a photo or video to open it, or right-click to "Save to folderâ€¦". Thumbnails come straight from the device (no full download) and are cached. (Dragging files straight out to a folder is coming next; the Import window is still there for bulk copying.)

## 0.3.159

### Added
- Import photos and videos from an iPhone (or iPad, or any phone or camera Windows sees as a portable device). The device shows up in Home and This PC; double-click it to open an import window that lists the whole camera roll â€” taken date, size and month folder â€” in well under a second. Pick what you want (or "Select new" for everything not already imported), choose a destination (default `Pictures\iPhone`), and Import copies the originals at full speed, keeps the month-folder layout and each file's dates, and skips anything already there. No iTunes or Apple drivers needed, and it works even with the phone just unlocked and plugged in.

## 0.3.158

### Fixed
- Other programs' "show in folder" (GlassHouse, browsers' downloads and anything else using Windows' "open folder and select item") now opens the folder in FileHub with the file selected, in about a third of a second. With "Open folders in FileHub" on, Windows used to hand FileHub only the folder and then wait 20 seconds for a window it could select the file in. FileHub's windows now register the way Windows looks for them.

## 0.3.157

### Fixed
- A folder opened with a file to select (show in folder, `/select`) could lose the selection: if its first listing didn't have the file yet, FileHub gave up. It now keeps trying until the folder has finished loading.
- The log now names files other programs ask FileHub to select, and the command lines of launches from other programs.

## 0.3.156

### Fixed
- "Show in folder" taken over from Explorer: FileHub selected the folder's first file when the Explorer window came up in front, and further clicks waited about 10 seconds. FileHub now makes the Explorer window see-through instead of hiding it (a hidden one held up Windows) and waits for its selection to settle before swapping it.

## 0.3.155

### Added
- With "Open folders in FileHub" on, a Windows Explorer window that opens on a folder is swapped for a FileHub window on the same folder with the same file selected. Other programs' "show in folder" (GlassHouse, browsers' downloads) and `explorer.exe /select` now land in FileHub with the file selected, instead of FileHub showing the folder and Explorer turning up late. Home, This PC, Control Panel and the Recycle Bin stay in Explorer, and FileHub's own "Open in Windows Explorer" still opens Explorer.

## 0.3.154

### Added
- Other programs' "show in folder" (GlassHouse and others that ask the open folder window) now selects the file in a FileHub window showing its folder, opening its group if it's closed, instead of opening Windows' Explorer.

## 0.3.153

### Fixed
- Group by: a selection box over a group's header now highlights the header, and over a closed group it selects that group's files (before, closed groups gave nothing and headers never showed as selected). Select all and closing or opening a group keep closed groups selected too.

## 0.3.152

### Added
- **Group by** in Explorer: Sort â†’ Group by, or right-click empty space â†’ Group by. Group by Name, Date modified, Date created, Type, Size or Extension; each folder remembers its choice. Click a group's header to close or open it. Drag a box from or across headers to select files; a box touching a header selects that group's files.
- **Collapse all / Expand all groups** in one click: two buttons right after the trash can while a folder is grouped, or Ctrl+Shift+Up / Ctrl+Shift+Down (change them in Hub â†’ Shortcuts). Closed groups stay closed when you leave a folder and come back, for as long as FileHub runs.

### Fixed
- Typing in the Classic Start menu's search no longer wakes a sleeping hard drive: results on a drive that's asleep show the icon for their file type, read from Windows' type list instead of the file. The recently-used apps list checks the index for them too.

## 0.3.151

### Added
- Drives whose disk is asleep show a small moon beside them in the Explorer navigation pane (checked every few seconds without waking them). FileHub browses a sleeping drive from its index and wakes it only to open or change files.

## 0.3.150

### Added
- FileHub's Explorer windows now appear on Windows' list of open Explorer windows. Programs that follow "Explorer's sort order" (image viewers such as GlassHouse, and others) now step through a folder in FileHub's order. They can also see the selection and the sort column, and scripts using `Shell.Application` can read the window's folder and selected items. This is read-only: other programs can't navigate or change a FileHub window, and `explorer.exe <folder>` never reuses one. (0.3.149 was a test build, archived but not released.)

## 0.3.148

### Changed
- "Open folders in a new window" (Explorer â†’ Settings, Hub â†’ Folder views) is now **Open folders in a new tab**, off by default: when on, double-clicking a folder opens it in a new tab.
- Back as it was: "Open folders from the Start menu and other programs in a new window" (0.3.147 had turned it into a new-tab toggle by mistake).

## 0.3.147

### Changed
- Explorer â†’ Settings: "Open folders from the Start menu and other programs in a new window" is now "â€¦in a new tab", the other way round. Off (as before): each folder gets its own window. On: they open as a tab in the last window.

## 0.3.146

### Removed
- Libraries is gone from the navigation pane.

## 0.3.145

### Fixed
- Folders opened from the Start menu (Downloads, Documents, a pinned folderâ€¦) opened as a tab in the last Explorer window. They now follow "Open folders from the Start menu and other programs in a new window" (on by default) and get a window of their own.

### Changed
- "Open folders in a new window" (double-clicking a folder inside FileHub) stays off unless you turn it on.

## 0.3.144

### Fixed
- Dropping files back into the folder they came from (or anywhere a drop is refused) left the drag picture stuck on screen.

## 0.3.143

### Added
- **Find a setting.** A search box at the top of the Hub's sidebar filters every settings page (Taskbar sections included) by the words you type; pick a result to open its page with the setting outlined for a moment.
- **Copy files when moved to another drive** (Explorer â†’ Settings, and Hub â†’ Folder views; on by default): dragging files to another drive copies them like Windows does (hold Shift to move, Ctrl to copy). Off: they move.

### Changed
- Hub â†’ Taskbar shows the taskbar settings as a page in the Hub instead of opening a separate window (the taskbar's right-click menu and the tray icon still open the window).
- The drag picture is drawn from FileHub's saved thumbnails (up to three stacked, with a count), so it's instant and the same every time.

### Fixed
- Dragging files to another drive moved them: a drop always used the source's allowed effects instead of deciding copy or move again.
- The drag picture vanished after a moment and then stopped showing for later drags: FileHub lost track of a drag that ended outside its windows.

## 0.3.142

### Added
- **Drag tabs like Windows 11.** Drag a tab along the tab strip to reorder it; pull it off the strip and it becomes a window of its own that follows the mouse; let go over another Explorer window's tabs and it joins that window. A window's only tab drags the whole window.
- **Windows' own drag picture.** Dragging files shows the see-through picture Explorer shows (thumbnail and count), over Explorer, the desktop and FileHub's own windows.
- **Open folders in a new window** (Explorer â†’ Settings): double-clicking a folder opens it in a window of its own.
- **Open in new window** in a folder's right-click menu (Explorer and Hub results).
- **FileHub's shortcuts come first.** While a FileHub window is in front, its shortcuts reach it before AutoHotkey, PeaceKeys or any program that registered the same keys.

### Changed
- **No more fixed keys.** Ctrl+1â€¦9 (tabs), Ctrl+Shift+1â€¦6 (views), Alt+D, Ctrl+E, Alt+Z, F1 and the keyboard's Back/Forward keys are now in Hub â†’ Shortcuts and can be changed like the rest.
- All Programs in the Classic Start menu highlights the row under the mouse, like the rest of the menu.

### Fixed
- Deleting a file (or any change in the open folder) no longer makes the list flicker: changed rows are patched in place instead of the whole list being rebuilt twice, and a reload that finds nothing new leaves the list alone.

## 0.3.141

### Fixed
- A sleeping drive shows a drive icon in the navigation pane and This PC, not a folder icon.
- Folders and files on a sleeping drive with no saved thumbnail show their usual icon instead of a blank one (the icon lookup failed off the UI thread).

## 0.3.140

### Added
- **Sleeping hard drives stay asleep while you browse.** FileHub asks Windows whether a drive's disk is spun down
  (without waking it) and, while it is, lists its folders, the navigation tree, drive names and the address bar from the
  index, shows each file's type icon or saved thumbnail, and leaves the preview to what the index knows. Opening,
  copying, pasting, deleting, renaming or Properties wakes the drive first in the background ("Waking F: to openâ€¦" in the
  status bar) and then runs, so the window no longer hangs while the disk spins up. Folders that scripts open with
  `FileHub.exe "<path>"` are answered from the index too.
- **Similar pictures** in Find duplicates (Find: Similar pictures): resized, re-saved or lightly edited copies, compared
  from the thumbnails FileHub already keeps (nothing is read from the pictures). Rows show a thumbnail; "Tick all but the
  largest" keeps the best copy.
- **.7z, .rar, .tar, .iso and .cab open like folders** with 7-Zip, which FileHub now gets like FFmpeg and PDFium
  (Hub â†’ Dependencies; from 7-Zip's GitHub release, checked against its SHA-256, unpacked without installing anything).
- **Tags in the navigation pane**: one entry per colour with how many items carry it; it lists them from the index.
- Colour tags now follow renames and moves made by **any** program while FileHub runs (and while it was closed, with the
  change journal option on).

### Fixed
- Two of the freezes at start: the taskbar's pinned-app icons load after the bar shows (4.5 s once), and the tray
  icon's menu is built at its first right-click (5 s once, waiting on Windows' fonts).
- Opening a folder from a script no longer reads the disk just to check whether it is inside a zip.

## 0.3.139

### Fixed
- **Tray icons missing after FileHub restarts** (its own taskbar): when Explorer's taskbar was still in front for a moment
  at start, FileHub took the front a few seconds later but never asked programs to re-add their icons, so only icons that
  changed (Discord) came back. It now asks as soon as its tray is in front.

## 0.3.138

### Added
- **Find duplicates** (right-click a folder or empty space â†’ Find duplicatesâ€¦, or `FileHub.exe --duplicates [folder]`).
  Files of the same size come straight from the index, then their first and last 64 KB are compared, then whole files.
  The biggest sets show first, as they're confirmed. Tick the copies to remove (or "Tick all but the newest/oldest") and
  they go to the Recycle Bin as one action you can undo; a set always keeps at least one copy.
- **Space map** (right-click a folder â†’ Space map, or `--spacemap <folder>`): nested blocks sized by what each folder and
  file takes, coloured by type, from the index (no disk reads). Click a folder's block to go into it; right-click to open it.
- **Checksums** (right-click files â†’ Checksumsâ€¦, or `--checksums <files>`): MD5, SHA-1 and SHA-256 in one read, a box to
  check against a pasted checksum, and for two files whether their contents are the same.
- **Colour tags** (right-click â†’ Colour tag): a coloured dot by the name in every view, `tag:red` / `tag:any` in searches.
  Tags follow renames and moves made in FileHub; they're kept in `FileHub-Data\tags.json`.
- **Zip files open like folders**: double-click a .zip to look inside, open files from it, copy or drag them out, or
  "Extract â€¦ to <zip name>". Off in Explorer's settings menu (Open .zip files as folders) to have its program open it.
- **Network and Libraries in the navigation pane.** Network lists the computers Windows finds; a computer lists its shared
  folders (`\\NAME` in the address bar works too). Libraries lists your libraries and their folders.
- **Catch up from the NTFS change journal** (Hub â†’ Index & database, off by default, needs admin rights): what changed
  while FileHub was closed is read from each drive's change journal at start instead of waiting for the timed rebuild.

## 0.3.137

### Added
- **Compact thumbnails (WebP), a manual option in Hub â†’ Index & database.** Pick drives (or all of them) and a WebP
  quality, and FileHub remakes those drives' saved thumbnails from the original files as WebP, in the background.
  Your files are only read, never changed. A grid shows, for every drive, its thumbnails, the space they take now,
  the estimated space after, what that saves, and roughly how long it takes; the quality note says how big that
  quality comes out (from 360 of this PC's thumbnails: 80 takes 61% of today's space and measured sharper than JPEG 85)
  and that a WebP thumbnail takes about 2.5 ms to show the first time instead of about 0.3 ms. It can be paused (the
  Thumbnails pause), stopped, and carries on where it stopped after a restart; the status shows on every screen.
  New thumbnails are still saved as JPEG (Windows can't write WebP). Off by default: nothing changes until you start it.

### Changed
- The word-start lists are now a grid like the drives list, with how fast each choice indexes against the lists in use.

## 0.3.136

### Added
- **Choose the content index's word-start lists (Hub â†’ Index & database â†’ File contents).** A search for part of a
  word ("conf") is answered from ready-made lists of 2-, 3- or 4-letter word starts; each list makes those searches
  faster and the index bigger. Five choices (Off, 3, 3 and 4 as before, 2 and 3, 2, 3 and 4) each show the index size
  they'd give, worked out from your index's real size, and how long finding the matches takes for 2-, 3- and
  4-letter starts (measured on a 5 GB content index). Nothing changes until you press Apply: it empties the content
  index and reads every document again in the background (hours on a big index); metadata is kept. On this PC
  3-letter lists alone would take the 4.95 GB content index to about 3.7 GB, with 4-letter searches going from about
  10 ms to about 60 ms.

## 0.3.135

### Changed
- **Memory goes back to Windows after the startup passes.** The content and thumbnail passes' first scan builds big
  lookup lists of everything already indexed, and .NET kept that memory until its next full collection, which can be
  hours later: FileHub sat at about 1 GB right after starting when only about 455 MB was in use. Now one compacting
  cleanup runs 10 seconds after the last scan ends and hands the free memory back at once; the log says what it freed
  and how long it paused.

## 0.3.134

Archived, never released: its cleanup ran once per scan while the other scan's lists were still in use, so it freed
little and paused for up to 172 ms.

## 0.3.133

### Changed
- **File names share one block of memory.** The index kept each of its 2.6 million file names as a separate string.
  They now live in one shared pool, 1 byte a character for names that fit (nearly all), the way Everything does it.
  Measured on this PC's index: the process uses about 105 MB less after loading (459 â†’ 351 MB), and a full .NET
  cleanup pause is 3-4x shorter (about 52 â†’ 15 ms), which is the pause that also holds up FileHub's keyboard and mouse
  hooks. Every search and sort gives exactly the same results as before (checked on 17 queries against the old build).
  Speed is about the same overall: name and extension sorts and simple searches are a little faster; sorting by path
  is about 8% slower and regex/wildcard searches about 15% slower (now compiled, which won back part of it).
- The index snapshot saves faster (no full copy of the index first) and loads faster (names go straight into the
  pool): about 0.4-0.6 s â†’ 0.3 s to save and 0.9 â†’ 0.7 s to load.

### Added
- `--test --search-bench <file>`: times 17 name searches and sorts on the real index, measures a full GC pause, checks
  the name pool and a snapshot round trip, and writes it all to a file (for comparing builds).

## 0.3.132

### Added
- **Thumbnail quality setting** (Hub â†’ Index & database â†’ Thumbnail cache). A slider from 30 to 100 sets how thumbnails
  are saved in thumbs.db, with an estimate of the space each quality takes (measured on real thumbnails). The default is
  now 70, about three quarters of the space the old fixed quality 85 took. It applies to thumbnails made from now on;
  Rebuild thumbnails on a drive remakes its old ones. Windows' JPEG encoder makes quality 75 about a third bigger than
  74 or 76, so 75 is saved as 74.
- **Memory limit for thumbnails and icons.** Choose a limit by size (MB, the new default: 200 MB) or by count (the old
  fixed 4,000 pictures, which could reach 1 GB in Extra large icons). The page shows what's in memory now and what each
  choice works out to with the views you use.

## 0.3.131

### Fixed
- **No more PC hiccups every half hour.** The file-contents and thumbnail passes re-checked every one of the
  2.6 million indexed files every 30 minutes, reading through both multi-GB databases each time, even with nothing
  changed. They now do that once per start (and after a rebuild); files that change are still picked up as they change.
  The content index's tidy-up step runs at most every 30 minutes, and only after something new was written.
- **Far fewer disk writes.** The 155 MB index snapshot was rewritten every 10 minutes whenever any file on the PC had
  changed (about 20 GB a day). It's now saved at most hourly, and still on exit.

## 0.3.130

### Fixed
- **A file saved again shows its new thumbnail.** FileHub kept each thumbnail in memory by the file's path alone, so a
  GIF re-saved from Photoshop kept showing its old picture until FileHub restarted. The file's modified time is now
  part of that key.
- **A file still being written gets its thumbnail once it's done.** A picture FileHub looked at while a program was
  still writing it (Photoshop took over a minute on a big GIF) showed only its icon until FileHub restarted. Now, for a
  file written in the last 2 minutes, a failed thumbnail isn't remembered: the icon shows meanwhile and FileHub tries
  again after 3, 6, 12, 24, 48 and 96 seconds.
- Folder windows also notice a file saved again at the same size.

## 0.3.129

### Fixed
- **The taskbar stays down over a full-screen game or video even when another monitor has the focus.** Each monitor is
  now judged by its own top window (past hidden, minimized and cloaked windows, overlays, toasts and helpers), not by
  the focused window, so clicking something on the other monitor no longer brings the bar back up over the game when you
  move the mouse to its edge. It's rechecked when the focus or the window list changes and when the focused window moves.
  The log says when a bar goes below a full-screen window and back on top.

## 0.3.128

### Fixed
- **Taskbar menus stay on their own monitor.** Right-clicking near the end of FileHub's taskbar opened the menu partly
  on the next monitor; every taskbar menu (the bar's and the window buttons') now opens at the pointer but is kept
  within the bar's length.

## 0.3.127

### Fixed
- **Icon views no longer cut names in half.** Each tile is now as tall as its icon plus whole lines of name, so a name
  gets up to three lines (two in Small icons) and a longer one ends in "â€¦" instead of being chopped through a line.
  Hover over it for the whole path. Tiles are a little taller than before (Medium 116 â†’ 139 px, Large 182 â†’ 203 px).

## 0.3.126

### Changed
- The Query builder and Advanced sort buttons are icons only; their names show when you hover over them.

### Fixed
- Cancel (and Esc) in Advanced sort now close it; Esc closes the Query builder too.

## 0.3.125

### Added
- **Query builder** (Hub â†’ Search, next to the search box). Pick what you're looking for in plain words, one line at
  a time: Name contains / starts with / is exactlyâ€¦, Kind, Extension, Size, Date modified or created (today, in the
  last 30 days, between two datesâ€¦), Folder (with Browseâ€¦), Full path, Text inside the file, Details (camera,
  artistâ€¦), Attribute and Name length. Lines go in groups that match "all" or "any" of them, and several groups make
  a search in stages ("big videos, and also in one of these two folders"). It writes FileHub's own search text into
  the search box as you go, so the results and the match count update live, and the text it shows teaches the syntax.
  Plain words already in the search box become its first lines.
- **Advanced sort** (next to the Query builder), like Excel's Sort: "Sort by" one column, "Then by" others where the
  first ties, each A to Z or Z to A (smallest/largest, oldest/newest), with move up/down, copy and delete for each
  level. The button lights up while more than one level is in use; picking a sort from the Sort list or a column
  header goes back to a single one.
- Test mode: `--click [TitlePart:]ButtonName` presses a named button without focusing anything, and
  `--query-selftest` logs what the Query builder makes for every kind of line and what the search finds with it.

## 0.3.124

### Added
- **Shortcuts page in the Hub.** Every keyboard shortcut is listed there and can be changed: click it, press the new
  keys and it's saved at once (Esc cancels). Each has a Reset, and there's Reset all. Two actions on the same keys are
  marked in orange. The keys are read through FileHub's keyboard hook, so Win combinations and the Win key alone can
  be recorded too. The global ones (Start menu, Explorer, File Hub) take effect straight away; the Explorer window,
  file list and Hub keys read their binding each time. The Hub hotkey moved here from Settings.

### Changed
- **Search syntax page:** one example per row, and both columns wrap, so long examples no longer run into their
  descriptions at any window width. `content:` mentions PDFs, searched since 0.3.123. The keyboard shortcuts moved to
  the new Shortcuts page.

## 0.3.123

### Added
- **Search inside PDFs.** The content search now reads the text of PDF files (with PDFium, which FileHub already gets
  for PDF thumbnails), so a search finds words on a PDF's pages, in Explorer, the Hub and the Start menu. PDFs are
  read whatever their file size (up to 256 MB), since most of a PDF is pictures and fonts; their text is capped at the
  content size limit. Scanned PDFs (pictures of pages) have no text to find. Existing settings get PDF added to the
  content file types once; the next content pass reads the PDFs already on the PC.

## 0.3.122 (archived, never released)

Crashed while reading a PDF's text (its text buffer was half the size PDFium writes); fixed in 0.3.123.

## 0.3.121

### Changed
- **A side taskbar is sized right without adjusting it.** With icons only, a taskbar on the left or right is now
  automatically 18 wider than the bar's size (its height at the bottom), just enough for two columns of tray icons,
  so a bottom bar and a side bar look right together at the same setting. Icons stay the same size on both. Before,
  a side bar wide enough for two tray columns made the bottom bar just as tall.

## 0.3.120

### Fixed
- **Tray icons on a side taskbar use more than one column again** when the bar is wide enough (two from about 56
  wide). 0.3.117 forced a single column at any width, so widening the bar never brought the columns back.
- **Icons grow much more gently with the taskbar.** They stay 24 up to a size of 48, then grow 2 for every 8 more
  (32 at 80, at most 40), instead of jumping with every small change in size.

## 0.3.119

### Changed
- **FileHub starts as you sign in, not half a minute later.** "Start FileHub with Windows" now uses a Task Scheduler
  logon task, which runs the moment you sign in. The old startup (Run key) entry waited behind Windows' startup delay:
  28 seconds on this PC. Where the task can't be made (it needs admin rights), the Run key is still used.
- **Full speed while starting.** For its first 30 seconds FileHub runs at above-normal priority and stays out of
  Windows' efficiency mode. At sign-in the content and thumbnail passes wait 20 seconds, so the desktop comes first.
- **The first Start menu open is as quick as the rest.** The Start menu is built in the background once FileHub has
  started, so the first Win key press only shows it.
- Started at sign-in, FileHub waits for Explorer's taskbar before adding its tray icon, Start button hook and own taskbar.
- The log now notes how long startup took and any Start menu or Explorer window open over 100 ms.

## 0.3.118 (archived, never released)

The same, but the logon task was never made (a missing task raised an error the check didn't expect), so it fell back to the Run key.

## 0.3.117

### Changed
- **FileHub's taskbar on the side of the screen fits better.** Tray icons sit in one column instead of two, and the
  clock shows two lines ("12:20" over "12/12", like the bottom bar's two lines) instead of three; the full time and
  date are in its tooltip.
- **Icons grow with the taskbar.** Making the bar bigger now makes the window buttons, the Start logo and the tray
  icons bigger too (up to 40-pixel window icons), and the buttons space out to match.
- **The taskbar can't be made too thin.** Its smallest size is now 40, so the icons, tray and clock never get squashed
  or cut off.

### Fixed
- **Right-click menus no longer cover the taskbar.** A window button's menu (jump list) and the bar's own menu open
  just off the bar, on any edge, like the hidden-icons pop-up. A tray icon's standard menu (such as Peace's) that
  opens over the bar is moved just off it too.

## 0.3.116

### Fixed
- **FileHub's auto-hide taskbar stays down over full-screen apps.** Borderless windowed games and full-screen videos
  (YouTube in a browser) no longer bring the bar up when the mouse touches the screen edge. FileHub now judges full
  screen by the window's shape, as Windows' own taskbar does, and checks again when the app in front changes size,
  so going full screen inside a browser counts too.

## 0.3.115

### Fixed
- **TypeScript files are no longer sent to FFmpeg as videos.** `.ts` is both a video format (MPEG transport stream) and
  TypeScript code; the thumbnail pass tried every TypeScript file as a video (623 failed in one day). A `.ts` file now
  goes to FFmpeg only if it really is a video stream.

## 0.3.114

### Fixed
- **Short clips are fast again on hard drives.** Keyframe-only thumbnails (0.3.113) gave nothing for about a fifth of
  short clips, and reading them a second time slowed F: (mostly phone videos) from 22.7 to 13.1 a second. Keyframe-only
  is now used for videos of a minute or more; short clips get the exact frame straight away.

## 0.3.113

### Changed
- **Video thumbnails decode one keyframe.** FFmpeg takes the keyframe at or just before the spot instead of decoding on
  to the exact frame: about 2.2x faster where decoding is the limit (D:, 26 â†’ 58 a second). Very short clips still get the
  exact frame.
- **No idle lanes between batches.** The next 200 files start as soon as every file of the current batch is under way,
  instead of waiting for its slowest one.
- **Folders of videos show their thumbnails sooner.** A video without a thumbnail yet takes its length from the index
  instead of an extra read of the file.
- **The thumbnail pass and its FFmpeg runs are kept out of Windows' efficiency mode**, as the contents pass already was.

## 0.3.112

### Changed
- **Video thumbnails about 55% faster on hard drives.** The thumbnail pass takes each video's length from the metadata
  FileHub already indexed instead of opening the file an extra time to read it (F: 17 â†’ 26 videos a second).

## 0.3.111

### Fixed
- **Video thumbnails made before FFmpeg arrived are made again with it, once.** Windows' thumbnailer had picked title
  cards and white flashes; the old picture stays until the new one is ready.
- **No blank video thumbnails.** When the frame at 10% is a fade, a white flash or black, FileHub looks a third and then
  half way in.

## 0.3.110

### Added
- **FileHub makes every thumbnail itself.** It keeps its own decoders in a `FileHub-Library` folder beside FileHub.exe:
  FFmpeg for every video (MPEG-2 DVD rips, HEVC, AV1â€¦) and pictures Windows can't open (HEIC, AVIFâ€¦), and PDFium for
  PDFs. Missing ones are downloaded at startup from their GitHub releases and checked against GitHub's SHA-256. Files
  that got no thumbnail before are tried again when one arrives.
- **Hub â†’ Dependencies** shows each piece, what it's for, whether it's in the library or missing, with Get, Update and
  Remove buttons, Get all missing, and a switch for getting them by themselves.

### Changed
- **Faster video thumbnails on hard drives.** With FFmpeg each video is its own process, so a hard drive's videos run on
  four lanes: about 9 a second on E: against about 3 through Windows' thumbnailer.

## 0.3.109

### Fixed
- **Thumbnails no longer stall on videos Windows can't decode.** Windows' thumbnailer could spend 5-170 s on one file
  (MPEG-2 DVD rips without the MPEG-2 extension) and hold up a whole batch of 200. Past 15 s a file is now stored as
  failed and a fresh lane carries on.
- **Content index upkeep no longer rewrites the whole index.** After every content pass it merged the full-text index
  down to one piece, reading and rewriting gigabytes (100-480 s of heavy disk use every 30 minutes). It now only joins
  pieces of the same size.

## 0.3.108

### Added
- **Pause contents or thumbnails on their own.** Hub â†’ Index & database â†’ "Pause: Contents & metadata / Thumbnails"
  pauses that pass on every drive until you untick it or FileHub exits. Pause indexing still pauses everything, and
  resuming it leaves a pass you paused on its own paused.

## 0.3.107

### Fixed
- **Rebuild contents / thumbnails show that they're working.** While a drive's old data is removed (up to half a
  minute) the status says "clearing E:â€¦", and while a full rebuild of the file index runs (minutes on a big one) both
  passes say they wait for it, instead of looking idle.

## 0.3.106

### Changed
- **Clear drop target while dragging.** The folder a drag would drop into lights up with an accent outline: folders in
  the file list (every view), folders in the side tree and parts of the address bar. Dropping into the open folder
  itself lights nothing, and places that can't take the drop stay unlit.

## 0.3.105

### Added
- **Drop files on the address bar.** Drag files onto any part of the path (a drive or a folder above the current one) to
  move them there, like Explorer: moved on the same drive, copied to another drive, Ctrl copies. The part lights up
  while it would take the drop.

## 0.3.104

### Fixed
- **Pins in the Classic Start menu can be rearranged.** Drag a pinned program up or down; it moves as you go and the new
  order is saved (it stays after a restart).

### Changed
- **Recently opened programs no longer join the pinned list.** The Classic menu shows only your pins. Hub â†’ Start menu â†’
  "Show recently opened programs under the pinned ones" brings them back.

## 0.3.103

### Fixed
- **"Use for all" sets every type of a kind.** An app that tells Windows about only some types (Notepad lists only .txt)
  now gets the rest too (.log, .md), with the same command it uses for the types it lists. The app list no longer shows
  "(1 of 3)".

## 0.3.102

### Changed
- **Default apps are set from FileHub itself.** Windows 11 refused to show its "Select an app" box to another program
  (it pointed to Settings instead), so each kind now has a list of the apps that can open it and a "Use for all" button
  that makes the chosen app the default for every type of that kind it can open, written the way Windows Settings
  writes it (the same signed UserChoice as GlassHouse's one-click default, checked first against defaults Windows wrote
  on this PC). Types Windows still guards itself (browser links and PDF) open that app's page in Windows Settings.

## 0.3.101

### Added
- **Hub â†’ Default apps.** What Windows opens videos, music, photos, web links, email, PDFs and text with, at a glance,
  including the types of each kind still opening with nothing or something else (those are what bring up "use legacy
  Windows Media Player?"). Change opens Windows' own "Select an app" box (the only way Windows lets a default be
  changed) for the main type and then for each other type that doesn't match, so one pass sets a whole kind; "Match the
  other N" just brings the stragglers in line. Cancel stops.

## 0.3.100

### Fixed
- **Thumbnails and icons no longer go missing in a window.** When a picture was asked for again while its first request
  was still waiting (a folder's list rebuilt, or the same folder open twice), the second request was dropped and those
  items never got their picture; Refresh kept them, so only a new window helped. Repeat requests now wait for the same
  load, and an item whose picture didn't load asks again the next time it's shown.

## 0.3.99

### Changed
- **No "Tasks" heading in a taskbar button's right-click menu.** An app's own actions (Brave's New window, Steam's,
  Claude's) now sit at the top without it, as on Windows 11; "Recent" and "Pinned" file lists keep their headings.

## 0.3.98

### Added
- **The window under the pointer lights up in a taskbar preview**, as on Windows 11, so it's clear which of a group's
  windows a click goes to.

## 0.3.97

### Changed
- **Grouping windows of the same app is on by default**, as on Windows (turn it off under right-click the taskbar â†’
  Window buttons, or Taskbar settings â†’ Window buttons).

## 0.3.96

### Added
- **Group windows of the same app (taskbar, off by default).** Right-click the taskbar â†’ Window buttons â†’ "Group windows
  of the same app", or Taskbar settings â†’ Window buttons. Two or more windows of one app (a private and a normal Brave
  window, say) share one button in the first one's place: hovering shows a live preview of each (in a column on a side
  bar), clicking brings up the one used last, and clicking again goes on to the next. A pinned app's windows group on
  its pin.

### Fixed
- **Start, the clock and ^ reach the screen's corner.** The small gap round each one's highlight wasn't part of the
  button, so a pointer pushed into the corner (Start at the top of a side bar) missed it. Window buttons too.

## 0.3.95

### Fixed
- **Steam's tray menu keeps the taskbar up.** Steam draws that menu in its helper process (steamwebhelper.exe), so
  FileHub didn't see it as Steam's and hid the auto-hidden bar and ^ under it. Menus from a program's own helper
  processes now count as that program's.

## 0.3.94

### Fixed
- **The ^ pop-up really stays above the bar when it gains a row.** 0.3.93's re-placing never ran: it read WPF's idea of
  the pop-up's position, which still said "parked off-screen" after FileHub moved it natively. It now reads the window's
  real position and waits for the new size before placing it.

## 0.3.93

### Changed
- **Start shows Windows 11's logo.** Its blue gradient over four squares, drawn at whole pixels with a clear gap
  (scaled up, the squares' edges blurred together and looked squished).
- **Drag a tray icon onto ^ to hide it.** Holding it over ^ opens the hidden icons, so it can be dropped among them, as on
  Windows 11.

### Fixed
- **The ^ pop-up no longer slips under the bar.** It's placed again whenever it grows (an icon moved into it), instead of
  growing down behind the taskbar.

## 0.3.92

### Fixed
- **Taskbar ^ opens every time.** A foreground change arriving just after the hidden-icons pop-up opened (seen after
  using a window button's right-click menu) hid it at once, so ^ seemed dead however often it was clicked. The pop-up
  now ignores that and keeps the front for its first half second; the log names what tried to take it.
- **Taskbar icons spaced like Windows 11's.** Icons-only buttons are 52 px wide (were 48), and a running app shows a
  short dash under its icon (longer and coloured when it's in front) instead of a line across the whole button, which
  made the icons look crammed since 0.3.89.
- **Start lines up with the app icons.** The Start button is one icon-button wide and its logo follows the icon size,
  so it stays aligned when the bar is made thicker or thinner.
- **Unquoted paths with spaces open as one place.** `FileHub.exe shell:My Music` (no quotes, as scripts often write it)
  arrives as two pieces; FileHub now joins them back into the path, as Windows' Explorer reads its whole command line,
  instead of opening one and handing the other to Explorer (which opened Documents).

## 0.3.91

### Fixed
- **Folders update by themselves.** The folder you're looking at now shows files other programs add, delete, rename or
  write (an image dropped from the browser, a download, a move made from another window) within a moment, without
  pressing F5, as Windows' Explorer does.
- **A window that opens maximized keeps its status bar on screen.** It only made room for its frame when it was
  maximized after opening, so one restored maximized lost its bottom edge.

## 0.3.90

### Added
- **Drop images and files from a browser into a folder.** Dragging a picture (or a mail attachment, or a file out of a
  zip) onto a FileHub folder no longer shows the "not allowed" cursor: it's saved into that folder (or into the folder
  you drop it on), named as the source names it, with " (2)" added if that name is taken. A dropped plain link is
  downloaded.
- **Icon views are centred.** The room left over at the end of each row is split between the left and the right, so
  the grid sits in the middle with empty space to right-click on both sides.

### Fixed (taskbar)
- **Window buttons keep their order after a restart.** The order you drag them into is remembered per app (in
  settings.json, next to the window sizes); a new window of an app goes where that app was.
- **The ^ pop-up and the bar stay open while you use a tray icon's menu**, so you can work through several icons in a
  row; they close when something else comes to the front.

## 0.3.89

### Added (taskbar)
- **Pinned apps.** Each pin keeps its place on the bar: a button that starts the app, which turns into the app's windows
  while it has any open on that monitor. The first time, your pins are copied from Windows' own taskbar (the ones it
  actually shows, in its order). Right-click a window or pin for Pin to taskbar / Unpin from taskbar (a pin's
  right-click also shows its jump list); drag a program or shortcut onto the bar to pin it; drag pins to reorder them.
  Running windows get a faint line under them, the active one the accent line, pins none.
- **Window previews on hover.** Rest the pointer on a window button for a moment to see the window live (Windows draws
  it), with its title and a close button; click the preview to bring the window up. A minimized window shows its icon.
  Window buttons no longer have a tooltip (the preview shows the title).

## 0.3.88

### Fixed (taskbar)
- **A side bar is as slim as the bottom one.** With icons-only buttons the bar has one thickness wherever it sits (the
  side width now follows the bottom height, 40 pixels by default); bars with titles keep their own side width. A slim
  side bar stacks a short clock ("2:39" / "PM" / "12/11") so it fits, and the smallest side width is now 32.
- **The ^ on a side bar is a full-width row** with a bigger arrow, not a thin sliver.

## 0.3.87

### Added (taskbar)
- **Match taskbar sizes across monitors** (on by default; in the bar's right-click menu and Taskbar settings â†’ General):
  every monitor's bar gets the same height and side width, and resizing one resizes them all.
- **Network, volume and battery are tray icons now**: drag them into ^ to hide them, or anywhere along the tray to
  reorder them, like any other icon (scrolling and middle-click on volume still work).

### Fixed (taskbar)
- **No more second speaker icon.** Windows' own volume (and network and power) tray icons are hidden, as FileHub draws its own.
- **Icons can be reordered inside the ^ pop-up too** (only the bar's order could be changed).
- **Bars moved to the side start slim** (80 pixels, the clock's width) instead of 200.

## 0.3.86

### Fixed
- **Deleting, copying, moving, pasting and dropping files no longer freeze the window.** Windows' file operation now runs on its own thread while FileHub keeps responding (a 2.3 s freeze on Delete was logged). Its progress and confirm dialogs still appear as before.
- **Open in Terminal opens PowerShell when Windows Terminal isn't installed** (it opened Command Prompt), like the Start menu's Terminal pin.
- **The first window and folder after FileHub starts open faster.** FileHub's own code now ships precompiled (ReadyToRun) instead of compiling itself on first use, which caused most of the 0.4-1.9 s "slow folder load" and "UI thread busy" lines in the log.

## 0.3.85

### Fixed (taskbar)
- **Icons-only buttons show their icon in the middle** (it sat at the left edge).
- **The ^ pop-up and the calendar open at once.** They're built while FileHub is idle and kept (hidden, not closed)
  after use, instead of being built on every click.
- **Tray icons come back out of ^.** Drag one from the pop-up anywhere onto the bar and it goes on the bar, even when
  the bar's tray is empty.
- **You can see what you're dragging.** A dragged window button or tray icon is drawn faded, and a tray icon moves
  into place live as you drag it.
- **Unlocked, the bar can be dragged to another edge** from any empty spot on it.

## 0.3.84

### Fixed
- **Removing pinned shortcuts in Settings now reaches the Start menu.** The Pinned shortcuts list only saved when you left the Start menu page or closed the Hub, so the Start menu kept showing removed pins. Every add, remove, move and edit now saves at once.

### Added
- **Sort Order column** in Pinned shortcuts: #1 is the top of the Start menu's list.
- **Shift and Ctrl multi-select** in Pinned shortcuts: Remove, Move up and Move down act on every selected pin, and a selected group moves together. Clicking a column header no longer sorts the grid (that hid the real order).
- **The Classic Start menu grows with its pinned list**, up to the monitor's height between the taskbar and the far edge of the screen; only then does the list scroll.

## 0.3.83

### Added
- **Jump lists on the taskbar.** Right-clicking a window button now shows the app's own jump list, as on Windows'
  taskbar: its tasks (Claude's New Chat, Steam's Library, Brave's New private window â€¦), its recent or frequent items,
  then the app itself (opens another window) and Close window (Close all windows when it has several).
  Shift+right-click gives Restore, Minimize, Maximize and Close.
- **Drag to rearrange.** Drag window buttons along the bar to reorder them, and tray icons to reorder them, onto ^ or
  into the ^ pop-up to hide them, or out of it onto the bar to show them. The tray order is remembered.

### Fixed
- **The taskbar stays on top.** It goes back above every other always-on-top window whenever another window comes to
  the front, and only drops below a window Windows itself counts as full screen (a game, a full-screen video, F11);
  before, a borderless window filling the screen (such as Steam's) could push it underneath. The Win key or Start
  brings it back over a full-screen window.
- **No more squashed bars.** A left or right bar can't be made narrower than 80 pixels, nor a top or bottom one lower
  than 32, so the clock and icons always fit; a thinner size saved earlier is raised to that. The resize edge is wider.
- **The clock lines up with the tray icons** (it sat slightly off their centre).

## 0.3.82

### Added
- **Taskbar in the Hub's list.** Hub â†’ Taskbar opens the taskbar settings window (where FileHub's taskbar is turned on).

### Fixed
- **Windows' taskbar no longer fights back.** Explorer kept showing its hidden taskbar (its auto-hide reveals it when the
  pointer reaches the edge), and FileHub hid it again each time, in bursts. Explorer's taskbars now also get an empty
  window region while FileHub's runs, so they can't be seen or clicked even when Explorer shows them; it's removed again
  when FileHub's taskbar is turned off or FileHub exits.
- **The tray no longer asks every program to re-add its icons every few seconds.** When Explorer's taskbar came back in
  front of FileHub's tray window, FileHub took the top again and announced it; now it just takes the top again.

## 0.3.81

### Added
- **FileHub's own taskbar (first version, off until you turn it on).** Replaces Windows' taskbar on every monitor:
  Start button (FileHub's Start menu; right-click for Windows' Win+X menu), a button with icon and title per window
  (only that monitor's windows, or all), the tray with apps' icons (on the bar or under ^, following Windows' own
  "Other system tray icons" switches unless you choose per program), volume (scroll to change, middle-click to mute),
  network and battery icons (click for Windows' Quick Settings), a clock with a calendar flyout, and a show-desktop
  button. Right-click the bar for quick settings: auto-hide, lock, edge for this monitor, button style, seconds, date.
  Unlocked, drag it to another edge or drag its inner edge to resize. The full settings are in their own window
  (tray menu â†’ Taskbar settings, Hub â†’ Start menu, or the bar's menu): General, Window buttons, Tray, Clock and date,
  Calendar, Monitors (edge and size per monitor). Windows' taskbars are hidden while it's on and come back when you
  turn it off or FileHub exits (or at the next start if FileHub ever crashes).
- `FileHub.exe --taskbar-settings` opens the taskbar settings.

## 0.3.80

### Fixed
- **New menu entries no longer sink to the bottom of a customised menu.** An entry your saved menu layout doesn't know yet
  now appears right after the entry it's built next to, in the menu and in the menu editor, so "Set sort for this folder
  and subfolders" sits right below Sort by.

## 0.3.79

### Added
- **Set sort for this folder and subfolders.** Below "Set view for this folder and subfolders" in a folder's right-click
  menu: pick a sort field, or Ascending/Descending for the current field, and it's copied into the folder's and every
  subfolder's own saved sort (a one-time copy, like the view one).

## 0.3.78

### Added
- **Per-drive control in Hub â†’ Index & database.** The drive list has:
  - an **Include** box per drive: untick it and the drive is handled like an unplugged one (its files leave the index and
    searches; its saved contents and thumbnails are kept, so ticking it again brings it back quickly);
  - a **Size** column with what each drive takes in the database; hover it for the split between contents & metadata
    and thumbnails, in size and percent (contents & metadata is estimated from the drive's share of rows: the full-text
    index can't be split by drive);
  - buttons for the selected drive: **Rebuild contents & metadata**, **Rebuild thumbnails**, **Rebuild both**, and
    **Deleteâ€¦**, which wipes everything FileHub keeps for that drive (a connected drive is also switched off; an
    unplugged one is forgotten).
- thumbs.db gets a small index of thumbnail sizes (built once, about 50 MB), so the sizes show in a fraction of a second.

## 0.3.77

### Changed
- **Thumbnails on hard drives about twice as fast.** On a hard drive FileHub now reads files in the order they sit on
  the disk (fewer head movements) and decodes pictures on three threads while one thread keeps reading, instead of
  reading and decoding one picture at a time. Videos run two at a time. A test batch of 380 files on a hard drive went from
  roughly 55 ms to 23 ms a file.
- **The folder you're looking at comes first.** While a folder on a hard drive is making its thumbnails, the background
  thumbnail pass on that drive waits, so the folder on screen isn't stuck behind it.

## 0.3.76

### Fixed
- **Videos missing their thumbnail.** Windows' video thumbnailer fails now and then (a busy drive), and FileHub used to
  keep that one failure as "this file has no thumbnail" for good, so some videos showed only an icon while the index said
  thumbnails were done. Now a failed file is tried once more on the next pass (or when its folder is opened), and only a
  second failure is kept. Videos already marked that way get their one retry automatically.

## 0.3.75

### Fixed
- **Programs started from FileHub see PATH changes.** Like Explorer, FileHub now re-reads the environment when Windows
  announces a change (an installer adding to PATH, or FileHub putting itself on PATH), so a program opened from a FileHub
  window gets the current PATH instead of the one FileHub started with. Before, AutoHotkey opened from FileHub couldn't
  find `FileHub.exe` by name.

## 0.3.74

### Added
- **Start FileHub by name, like explorer.exe.** FileHub keeps its own folder on your user PATH (no admin), checked every
  time it starts, so scripts, cmd and PowerShell can use just `FileHub.exe` without its full path: for example
  AutoHotkey `Run, FileHub.exe "D:\Some folder"`. On a new computer, run FileHub once; if the exe moves, its next start
  swaps the old folder for the new one. Programs already running when it's first added (AutoHotkey, a console) need a
  restart to see it.

## 0.3.73

Built and archived but not released: it registered FileHub under the per-user App Paths key, which Windows 11 turned out
to ignore when a program starts something by name. 0.3.74 removes that key and uses the user PATH instead.

## 0.3.72

### Changed
- **Recycle Bin columns.** In the Recycle Bin, Details view now shows an **Original location** column (the folder each
  item was deleted from) and the date column is named **Date deleted**, which is what it always held. Both sort when
  clicked. Other folders keep their columns as before.

## 0.3.71

### Added
- **History and undo (Alt+Z or Ctrl+Z).** New History button beside View lists the last file actions in plain words
  ("Deleted 3 files in Downloads: 1831.mp4, cat.mp4, dog.jpg", long lists cut off with "â€¦"): deletes, moves, copies,
  renames, batch renames and new folders/files. Alt+Z undoes the newest; clicking an entry undoes that one. A delete
  is undone by putting the files straight back from the Recycle Bin; a copy by recycling the copies. Permanent deletes
  are listed but can't be undone. History â†’ "Keep the last N actionsâ€¦" sets how many are kept (10 by default).
- **Recycle Bin in FileHub.** A Recycle Bin button beside Terminal opens FileHub's own view of it: original names,
  when they were deleted, size. Right-click: Restore, Delete for good, Restore all items, Empty Recycle Bin.
  `FileHub.exe shell:RecycleBinFolder` (or the Recycle Bin's `::{645FF040-â€¦}` CLSID) opens it from scripts.

## 0.3.70

### Added
- **Scripts can ask FileHub what's selected**: `FileHub.exe --selected` prints the selected paths of the FileHub window
  in front (or the last one used), one per line as UTF-8; `FileHub.exe --selected <file>` writes them to a file
  instead (UTF-8 with BOM, easy for AutoHotkey's FileRead). Exit code 2 when no FileHub window is open. Answers in
  about 35 ms: the query is handled before the rest of FileHub loads.
- **Double-click the address bar** (folder names too) to show the whole path, selected, ready to copy.

## 0.3.69

### Changed
- **Explorer windows remember their size.** The last window you close saves its size, place and maximized state in
  settings.json (`Explorer.LastWindow`), and every new window opens that way (each one already open moves the next
  30 px down and right). If its monitor is gone, it opens centred at the saved size.

## 0.3.68

### Changed
- **An Explorer window's real title is just the folder's name** ("Downloads"), so AutoHotkey and the taskbar see that,
  while the top of the window still reads "FileHub - ver. 0.3.68 - Downloads". FileHub now draws that text itself;
  Windows still draws the frame and its minimize, maximize and close buttons (snap layouts keep working).

## 0.3.67

### Changed
- **Shorter window titles**: "FileHub - ver. 0.3.67 - Downloads" instead of the folder's full path followed by
  "- FileHub - ver. 0.3.66". The full path is off by default (View â†’ Show full path in the title bar brings it back).
- **Folders opened by other programs get their own window** (scripts, shortcuts, folders opened in Windows), like
  Explorer, instead of piling up as tabs. New **Settings** button beside View: turn this off, switch "Open folders in
  FileHub instead of Windows Explorer", or open all settings.
- **Sharp folder previews.** Windows draws a folder's preview at 256 px at most with a small, soft picture inside;
  FileHub now draws the folder itself with its first picture or video at full sharpness (Windows' preview stays for
  folders without one).

## 0.3.66

### Fixed
- **Clicking the taskbar's Start button opens FileHub's menu again after the taskbar restarts.** FileHub remembered
  where Start was when it started, so after Explorer restarted (or a taskbar program was uninstalled, moving Start)
  clicks opened Windows' own menu. It now re-reads where every taskbar is while the mouse moves.

### Changed
- **The Start button on every monitor's taskbar opens FileHub's menu**, not just the main one, and the Classic menu
  lines up with the Start button of the taskbar it opens beside.
- **Programs that joined the Classic menu's list by being opened can be removed**: right-click â†’ Remove from this list.

### Fixed (also)
- **The Terminal pin can be unpinned.** Without Windows Terminal it shows as PowerShell, and the right-click menu
  didn't recognise it as a pin.

## 0.3.65

### Fixed
- **Clicking a full-screen app's close button no longer opens the Start menu.** With an auto-hide taskbar on the
  right or top edge, Explorer hides the taskbar by making it invisible without moving it, so its Start corner still
  sat over the app's X and FileHub took the click as Start. Start clicks now count only while the taskbar shows.

## 0.3.64

### Fixed
- **The Terminal pin works without Windows Terminal.** It ran `wt.exe`, which isn't there unless Windows Terminal is
  installed; it now opens Windows PowerShell in that case, and shows its icon.

### Changed
- **File Hub and Explorer sit at the bottom of the Classic Start menu's right column**, under their own separator
  (File Hub used to be in the middle).
- **Import from StartIsBack says what it can't bring over:** programs pinned there directly rather than through a
  shortcut aren't found, so add those with Browse.

## 0.3.63

### Added
- **Hub â†’ Start menu â†’ Import from StartIsBack.** Adds the programs pinned in StartIsBack's Start menu to FileHub's
  pinned list, in StartIsBack's order. The shortcuts are copied into `FileHub-Data\Pins`, so unpinning them in
  StartIsBack later doesn't break FileHub's pins. Pins already there aren't added twice.

## 0.3.62

### Added
- **Hub â†’ General â†’ Open folders in FileHub instead of Windows Explorer.** Makes FileHub Windows' default for
  opening folders and drives, for your account only: double-clicked folders and drives, shortcuts to folders, and
  scripts that run a folder (AutoHotkey's `Run "D:\..."` or `Run "shell:Downloads"`) open in FileHub. Off by
  default; switching it off gives folders back to Explorer.
- **FileHub understands every path form Explorer does**, on its command line and in the address bar:
  `shell:Downloads` and the other shell: names, `%USERPROFILE%`-style variables, `file:///` addresses, This PC's
  `::{...}` name, and Explorer's `/select,`, `/e,`, `/root,` and `/n` switches. Places with nothing on disk
  (Control Panel, Recycle Bin) still open in Explorer.
- **The full folder path in the title bar** (View â†’ Show full path in the title bar, on by default). Task Manager
  lists each window by its title, so it shows the path too.

## 0.3.61

### Added
- **Double-click a file's name to rename it** (icon views). Double-clicking the picture or icon still opens it;
  Details and List open on double-click as before.

### Changed
- **The rename box in icon views sits over the name, as wide as the tile, with the text centred and wrapping**,
  like Windows' Explorer, instead of a left-aligned box below the tile's edge.

## 0.3.60

### Added
- **View â†’ Show file type icons on thumbnails.** Turns off (or back on) the small program icon in the bottom-right
  corner of picture and video thumbnails. On by default; the Hub's results follow the same setting.

## 0.3.59

### Fixed
- **One New in the right-click menu of a folder's empty space.** FileHub's own New (Folder and Text Document) showed
  next to Windows' New, which lists every file type. When Windows' New is in the menu, FileHub's is left out.

### Changed
- **Date sorts start newest first.** Date modified, Date created and date details such as Date taken now start
  newest first like Date already did, from the Sort by menu, a column header or the Hub's sort list. Picking the
  same sort again still flips the order, and going back to Name, Size or Type starts Aâ†’Z / smallest first.

## 0.3.58

### Fixed
- **Extra large icons fit six across a full-width window, like Windows' own Explorer.** Each slot was 300 pixels
  wide; it is now 272 (the 256-pixel picture plus its margin), so a 1920-pixel window with the navigation pane
  shows six instead of five.
- **Tiles no longer overlap their neighbours.** In every icon view each tile was 12 pixels wider than its slot, so
  neighbouring tiles (and their highlight) ran into each other.

## 0.3.57

### Fixed
- **The Classic Start menu's search box shows where you're typing while the taskbar is shown.** A window without
  focus shows no blinking cursor, so with an auto-hide taskbar there was no way to see the typing position (for
  example after the arrow keys). The menu now draws its own blinking cursor, solid right after each key.

## 0.3.56

### Fixed
- **An auto-hide taskbar shows alongside the Classic Start menu.** Explorer shows an auto-hidden taskbar only while
  the taskbar itself is the active window, so the menu now opens without taking focus and gives it to the taskbar
  on its monitor. FileHub reads your typing for the menu meanwhile (Enter, the arrow keys, Esc and Backspace work as
  before). A right-click, a click in the search box or the power menu's arrow hands focus to the menu, and the
  taskbar then hides as usual. Esc or Win gives focus back to the window you were in. Taskbars that are always shown
  work as before.

## 0.3.55

### Fixed
- **The Win key opens the Classic Start menu again.** 0.3.54's way of keeping an auto-hide taskbar up tied the
  menu to Explorer's taskbar, and the menu then closed as soon as it opened. That part is taken out, so an
  auto-hide taskbar stays hidden while the menu is open, as it did before 0.3.54. Opening on the monitor under the
  mouse stays.

## 0.3.54

### Fixed
- **The Start menu opens on the monitor the mouse is on.** With more than one monitor, the Win key always opened
  it on the main one, and the Tiles/List styles didn't use the other monitor's display scaling. Both menus now
  open on the monitor under the mouse, beside that monitor's taskbar and at its own scaling.
- **An auto-hide taskbar stays up while the Classic Start menu is open.** It used to stay hidden, leaving the
  menu on its own at the screen's edge. The menu now also sits above where the taskbar shows instead of covering
  it.

## 0.3.53

### Improved
- **A new saved search shows up in Explorer windows that are already open.** Before, only windows opened after
  saving it listed it under Saved searches; removing one now updates open windows too.
- **Roomier command bar in dual pane and narrow windows.** When a pane is narrower than about 820 pixels, the
  New, Sort, View, Terminal and Hub buttons show just their icons (the name is in the tooltip) and the search box
  gets narrower, so the buttons no longer run into each other.
- **Faster "same size and content" duplicates.** Files of the same size are first compared by their first 64 KB;
  only files that still match are read whole. Big files that differ early are no longer read to the end.

## 0.3.52

### Fixed
- **F2 with several items selected opens Rename all.** It started renaming just one of them; only the right-click
  menu opened the batch window.
- **Ctrl+Z undoes a rename in Explorer.** 0.3.50 said a batch rename could be undone with Ctrl+Z, but Windows keeps
  Undo only for its own File Explorer, so nothing happened. FileHub now remembers its last rename (one item or a
  batch) and Ctrl+Z puts the old names back.
- **A saved search clicked in Explorer's navigation pane brings the Hub to the front** (it opened behind Explorer).
- Classic theme lists read out the theme names to screen readers; "1 group of duplicates", not "1 groups".

## 0.3.51

### Added
- **Springboard's Start menu is now in FileHub.** A new Classic style (Windows 7 style, from the Springboard project)
  is the default: pinned programs with your recent apps under them, All Programs as a folder tree (Store apps
  included), places (Documents, Pictures, Music, Downloads, This PC, File Hub, Control Panel, Settings, Run) and
  shut down with restart, sleep, sign out and lock. Its search lists programs first, then files and folders from
  FileHub's index, the calculator and the web row. Pins are shared with the Tiles and List styles, which are still
  in Settings â†’ Start menu â†’ Layout.
- **Classic themes.** Dark, Light, Glass and Midnight, plus your own: Settings â†’ Start menu â†’ Edit themesâ€¦ changes
  colours, transparency, blur and corner roundness with a live preview. Your themes are saved in
  `FileHub-Data\Themes` (Springboard's theme files can be copied in as they are).
- **The taskbar's Start button opens FileHub's menu** (left click; right-click still opens Windows' quick menu). The
  Classic menu opens beside the Start button, on whichever edge the taskbar is.
- **Taskbar and Windows Explorer settings** (from Springboard): combine taskbar buttons, smaller buttons, Start on
  the left, and classic right-click menus in Windows' File Explorer. "Apply" restarts Explorer.
- **Explorer helper** (from Springboard, off by default): a small DLL FileHub can load into Explorer as groundwork for
  future taskbar features. It does nothing visible yet and leaves Explorer when FileHub exits.

## 0.3.50

### Added
- **Explorer: reopen tabs.** A new Explorer window brings back the tabs the last one closed with (turn it off in
  Settings â†’ Folder views & Explorer defaults). Ctrl+Shift+T reopens the last tab you closed.
- **Explorer: folder sizes.** Folders show their total size in the Size column, worked out from the index, so it's
  instant. Sorting by size sorts folders too.
- **Explorer: rename many at once.** Select several items and press F2 (or right-click â†’ Rename allâ€¦): find and
  replace (optionally a regular expression), a new-name pattern with a counter (`Holiday {n}`), change case or
  extension, with a live preview. It runs as one operation.
- **Explorer: dual pane.** The button at the right of the tab strip (or Ctrl+Shift+D) shows two tabs side by side;
  clicking a tab puts it in the pane you last used. Drag or cut/paste between them.
- **Hub: recent and saved searches.** The clock button (or Alt+Down in the search box) lists recent searches and
  saved ones; "Save this searchâ€¦" names the current one. Saved searches also show in Explorer's navigation pane.
- **Hub: find duplicates.** The â‹¯ button finds files with the same name and size, or the same size and content
  (slower), among the current matches (or everything), biggest waste first.
- **Hub: export.** The â‹¯ button copies the paths of all results or saves them as a CSV file.
- **Start menu: Recent.** The apps you opened from the menu and your recent files (from Windows' Recent list).
- **Start menu: calculator.** Type a sum like `12*7+3`; the answer is the first row, and Enter copies it.
- **Start menu: All apps.** An A-Z list of the apps in the Start menu folders (Store apps aren't listed yet).
- **Start menu: web search.** A "Search the web for â€¦" row at the end of the results (the address can be changed in
  Settings â†’ Start menu).

### Fixed
- **Startup no longer freezes on a sleeping hard drive.** Opening Explorer checked each user folder on the window's
  thread; one on a hard drive that was spinning up froze the window for 11 seconds. Home now lists those folders from
  the index.
- **Much less memory while indexing.** The content and thumbnail passes kept the full path of every file still to do
  (millions on a big machine); they now look each path up when it's read. And the file index no longer doubles in
  size after its first new files.

## 0.3.49

### Changed
- **Uses far less memory.** About 65 MB less from the start. The exe is no longer compressed, so the download is
  bigger (about 140 MB instead of 69 MB).

## 0.3.48

### Fixed
- **Content indexing runs at full speed.** Windows was putting FileHub in efficiency mode (it runs from the tray with
  no window), so on a laptop with fast and slow cores the content pass ran on slow cores at low clock speed, about 3x
  slower. FileHub now turns efficiency mode off for itself while a content pass runs, and lets Windows decide again
  afterwards.
- **Bigger, faster saves during a content pass.** Files are saved up to 2,000 at a time (less for big files) instead
  of 500, and the search index skips its tidy-up on every save during the pass, then tidies once at the end. Together
  that's about twice as fast in tests. The progress count now moves in bigger steps.

## 0.3.47

### Fixed
- **Content indexing is much faster while files keep changing.** Every time a file changed during a pass, the pass
  stopped, read the changed files one at a time, then read the batch it had just finished all over again. On a busy
  computer that happened after almost every batch, so it crawled along at about 50-70 files a second on an NVMe drive.
  Changed files are now read in parallel while the pass carries on, the batch isn't read twice, and a file that's
  already indexed as it is now is skipped.
- **The one-time content index upgrade shows its progress.** It used to say only "Upgrading the content index" with
  no count, so it looked stuck. It now counts up ("12,500 / 300,000"). Clearing the content index also says it's
  clearing, then rebuilding, instead of looking like nothing happened.

## 0.3.46

### Fixed
- **The editor's keys keep working after its buttons.** After "Add separator", "Move to top" and the other buttons
  under the list, Delete, the arrow keys and Alt+Up / Alt+Down did nothing until you clicked a row, because the
  button kept the keyboard. The buttons now hand it back to the list.

## 0.3.45

### Fixed
- **Backspace and typing keep working when a folder opens in another view.** Going from a Details folder into a
  Large icons one (or back) rebuilt the list and left keyboard focus nowhere again, so Backspace and type-to-select
  did nothing until a click (0.3.42 only covered a folder with the same view). The list now takes focus back
  whenever it loses it to nothing while its window is active.

## 0.3.44

### Added
- **Set a view for a whole folder tree.** Right-click a folder (or empty space in one) â†’ "Set view for this folder
  and subfolders" â†’ Details, Large iconsâ€¦ FileHub writes that view into the folder's and every subfolder's own
  saved view once. It is a copy, not a rule: change any subfolder's view later and only that folder changes, and
  folders made afterwards start with your default view. Sort order and columns of each folder are kept.
- **Context menu editor (and Sort options): select, drag and move many rows.** Click a row to select it (it's
  highlighted), Ctrl+click and Shift+click (or Shift+arrows, Ctrl+A) to select more. Drag the selected rows to a new
  place; the list scrolls when you drag to its top or bottom edge. Buttons move the selection to the top, up, down or
  to the bottom (Alt+Up / Alt+Down too). Ticking one of several selected rows ticks them all; Space toggles them.
- **Add your own separators** in the context menu editor ("Add separator" puts one below the selected row;
  "Remove separator" or Delete removes ones you added; Windows' own separators are unticked instead).

### Changed
- **Scrollbars keep a thumb you can grab.** In a folder of thousands of files the scrollbar thumb used to shrink to a
  few pixels; it now stays at least about 56 pixels tall (shorter lists keep their larger thumb).
- In the editors, clicking a row's name now selects the row instead of ticking it; tick with the box on the left.

## 0.3.43

### Fixed
- **No more "not responding" when a hard drive is asleep.** Opening a file, launching a Start-menu result or pin,
  and right-clicking used to touch the drive on FileHub's window thread, so the whole window froze while a sleeping
  drive spun up (Windows then offered to end FileHub). Opening and launching now run in the background, so the
  window stays responsive and the program opens once the drive is awake. If a right-click's drive doesn't answer
  within a quarter second, the menu opens at once with FileHub's own entries and a note to right-click again for
  Windows' entries.
- **The Start menu no longer checks pinned items on disk while opening.** Each open checked every pin and folder
  on the window thread; on 2026-11-23 that froze the menu for 13 seconds while the thumbnail pass was reading the
  hard drives. The check now runs in the background and remembers its results, so icons still show straight away.

## 0.3.42

### Added
- **The right-click menu editor ("Context menuâ€¦") says where each entry comes from.** A new "From" column names
  the program that added it (WinRAR, 7-Zip, VLC media player, StartIsBack, FileHub, Windowsâ€¦), with the entry's
  icon beside its name, so "Extract Here" is plainly WinRAR's. Entries a registry tweak added (like Take
  Ownership) show the command they run, such as "Command (cmd.exe)". FileHub finds this by asking each non-Windows
  menu handler which entries it adds (about 20â€“80 ms when the editor opens).

### Fixed
- **Backspace goes back right after you open a folder.** Opening a folder (Enter or double-click) replaced the
  list along with the row that had keyboard focus, so focus was left nowhere and Backspace / Alt+Left did nothing
  until you clicked. The list now keeps the keyboard when its folder changes.
- **Typing a name jumps to it.** Windows' built-in type-search in the list caught every letter (and compared it
  with full paths), so FileHub's own "type the first letters to select" never ran. It now works: type "A", Enter.

## 0.3.41

### Fixed
- **The Start menu stays open when the Win key opens it.** In 0.3.40 it took the keyboard but hid itself at once:
  taking the foreground sends the menu a stray "deactivated" message, which it took for a click elsewhere. It now
  closes only when Windows really puts another window in front (watched while the menu is open), so clicking any
  other window, the desktop or the taskbar still closes it.
- **More right-click entries show their icons.** Windows hands many icons over with handles that read as negative
  numbers, and 0.3.40 skipped those (VLC, MediaInfo and Take Ownership showed theirs only some of the time). Handlers
  that give their icon as the old "unchecked" bitmap (Windows' Share) now show it too.

## 0.3.40

### Added
- **Program icons in the right-click menu.** Windows' own entries (VLC, 7-Zip, WinRAR, Take Ownership and the like) show
  the icon their program gives them, as in Windows' menu.
- **Default-program badge on thumbnails.** In the icon views (medium and up), a file's thumbnail carries its type's
  small icon in the bottom-right corner, such as VLC's cone on videos, as Explorer draws it. Types whose registration
  asks for no badge (Explorer leaves those bare too) stay bare.

### Fixed
- **The Start menu takes the keyboard when the Win key opens it.** Typing goes straight to its search box instead of
  the window that was in front, and clicking anywhere else closes it, as Windows' and StartIsBack's do.
- **Checkboxes are readable in dark mode.** Ticks were invisible until the mouse was over the box (the Context menu
  window was the worst); checkboxes now use the theme, with a filled accent box when ticked.
- **A folder can't be dropped onto itself or into one of its own subfolders.** The drop is refused (no-drop cursor)
  instead of Windows' "The destination folder is a subfolder of the source folder".

### Testing
- `--test` mode has `--snap <title part> <file.png>`, which saves a window as WPF draws it (PrintWindow comes back blank
  while the screen is locked or off).

## 0.3.39

### Added
- **Drives are recognised by their partition, not their letter.** Each drive is known by its GPT partition ID (or, on
  older MBR disks and exFAT/FAT drives, its 64-bit volume serial), together with its file system and size, all kept in
  `drives.json` in the data folder. Reading these needs no admin rights and writes nothing to the drives. A drive under
  a new letter, or a portable drive moved to another PC, keeps its file list, its file contents and its thumbnails: the
  saved data moves to the new letter (500 rows at a time, shown on the Index status line), and only that drive is
  re-read for changes. Files that haven't changed are never read again.
- **Unplugged drives show as offline instead of being wiped.** Their files leave search results until they're back:
  the file list waits in `drives\` in the data folder, and the contents and thumbnails stay in the database.
  Hub â†’ Index & database lists them as "offline Â· kept Â· last seen as G: <date>".

### Changed
- A new drive, or a folder added in Settings, is crawled on its own. A drive appearing, disappearing or changing letter
  no longer rebuilds the whole index. Drive letters are checked every 3 seconds.
- The thumbnail pass no longer deletes the thumbnails of drives that aren't plugged in.
- A watcher error from a drive that was just unplugged no longer starts a full rebuild.
- On first start, the data that 0.3.38 and earlier stored by drive letter is taken over by the drive under that letter.
  A drive that's unplugged at that moment can't be identified, so its old data is dropped, as before.

## 0.3.38

### Added
- **Drives table on Hub â†’ Index & database.** One row per indexed drive: letter, name, kind (NVMe, SSD, removable, hard
  drive), and how far each pass has got there: names, contents & metadata, and thumbnails, as a percentage with the file
  counts ("37% (12,345 / 33,000)"). The drive a pass is on says "working", "waiting for contents" or "paused". A
  percentage never shows 100% while files are left; "â€”" means that pass hasn't run since FileHub started.

## 0.3.37

### Changed
- **The thumbnail status says where it is and why it waits.** While working it names the drive and its kind
  ("Thumbnails 1,200 / 272,588 (G: NVMe)"). While hard-drive thumbnails wait for content indexing (both read every file,
  so they don't run on a hard drive at once) it names those drives and how far content indexing has got
  ("hard drives E:, F: wait for content indexing (3,400 / 52,000)"). The log's "Thumbnails: making" line splits the
  count by drive.

## 0.3.36

### Added
- **The log now catches FileHub freezing.** Any moment its windows are stuck for over 300 ms is logged (`UI thread busy N ms`);
  one over 1 s also saves what every thread was doing to `logs\stall-<time>.txt` (needs dotnet-stack, installed by rules-band).
  Opening a file whose launch takes over 300 ms inside FileHub is logged too (`Slow open`). This is to find why opening a file
  sometimes takes seconds: a quiet test opened an image in about 0.45 s, with FileHub's own part about 30 ms.

## 0.3.35

### Fixed
- **Deleting a big folder could freeze FileHub for seconds.** Removing a folder from the index scanned the whole index once per
  subfolder (a folder with 5,000 subfolders: about 7 s, during which folder listings and searches waited). It now takes one pass
  (5,000 subfolders: a few milliseconds).

## 0.3.34

### Fixed
- **Exit from the tray could leave FileHub running.** A program renaming a file in some ways (Brave does it) made Windows
  report the drive itself (C:\) as the old name. FileHub then re-read every document on that drive in one go: gigabytes of
  memory, a full CPU core for half an hour, and the database held the whole time, so closing windows on Exit waited for it.
  That drive-wide re-read no longer happens.
- **A big folder moved or renamed is re-indexed 500 files at a time**, so its text is never all in memory and the database
  is only ever held briefly.
- **Exit always ends the program.** If something still holds it up, FileHub stops anyway after 15 seconds. Nothing saved
  is lost: an unfinished database write is simply rolled back.
- **Folder views stick when you go back and forth.** Switching a folder to Large icons, opening another folder and coming
  back showed Details again: the view was saved in the background and the save could wait behind the drive-wide re-read
  above. A view now applies the moment it's set, and the newest one is what gets saved.

## 0.3.33

### Changed
- **Window titles show the version.** Explorer reads "Home - FileHub - ver. 0.3.33" and the Hub "File Hub - ver. 0.3.33",
  so it's easy to see which build a PC is running.

## 0.3.32

### Changed
- **The log shows how fast each drive's contents are indexed.** When the content pass finishes a drive it writes one
  line, for example "Drive E: contents done, 12,400 files in 38 min (5 files/s)", so a slow hard drive is easy to spot.
- **The log names the version.** Each start now reads "FileHub 0.3.32 starting", so a sent log shows which build ran.
### Fixed
- **"Idle" no longer shows while indexing is still at work.** Resuming after a pause showed "Content indexing idle" and
  "Thumbnails idle" while the pass was still finishing the files it was reading (minutes on a hard drive); it now reads
  "resumingâ€¦" until the pass reports progress. A pass cut short to start over no longer flashes "up to date" either.
  Finished passes read "Content index up to date (â€¦)" and "Thumbnails up to date (â€¦)"; "idle" only means none is running.

## 0.3.31

### Changed
- **Every screen shows the same indexing status.** The Hub's side panel and Hub â†’ Index & database now list
  thumbnails too, next to the name index and file contents, exactly as Explorer's status line does ("Thumbnails
  8,800 / 45,663"). All three now come from one place, so a background task added later appears on all of them at
  once. Each line names its task ("Thumbnails idle", "Content indexing paused at 12,000 / 390,000"). The Start menu
  still shows none.

## 0.3.30

### Fixed
- **Thumbnails are made while content indexing runs.** The thumbnail pass used to wait until content indexing had
  nothing left to do, so on a PC still working through a big first content pass (hours with hard drives) no
  thumbnails were made ahead of time at all, and nothing said why. Now both run together on NVMe, SSD and removable
  drives; only a hard drive's thumbnails wait for content indexing to finish (two passes reading one hard drive at
  once would slow both), and the status line then says "Thumbnails 12,000 / 45,000 (hard drives wait for content
  indexing)".

## 0.3.29

### Fixed
- **Folder previews no longer sit on a white square.** Some of Windows' folder previews (seen at Extra large icons)
  come back with "straight" transparency, where see-through pixels still carry white; FileHub read them as the other
  kind and painted that white on. It now tells the two apart.

## 0.3.28

### New
- **Thumbnails are made ahead of time.** A background pass makes a thumbnail for every picture, video and PDF in your
  folders and elsewhere (not Windows, program or code-library folders: theirs are made when you open such a folder,
  then kept), so icon views show them at once instead of when a folder is first opened. It runs after the content
  pass, in the same drive order (NVMe, SSD, removable, hard drive; a hard drive one file at a time), and files you save
  or change get theirs right away. Explorer's status line shows "Thumbnails 1,200 / 45,000" while it works. On this PC:
  45,663 thumbnails in about 90 seconds.
- **Small icons show thumbnails too**, like Medium, Large and Extra large.

### Changed
- **Thumbnails live in their own file, thumbs.db**, next to meta.db, so making thousands of them never waits on content
  indexing (or the other way round) and they can be cleared on their own. One 256 px thumbnail per file serves every
  view size (scaled while loading, under 1 ms). They're stored as JPEG (about 13 KB for a photo, against 88 KB as
  PNG before), or PNG when the image has see-through parts. 45,663 thumbnails take 0.6 GB. Thumbnails of deleted files
  are dropped, and free space goes back to the disk on its own. The old cache in meta.db is removed.

## 0.3.27

### Faster
- **Content indexing goes drive by drive, fastest drives first, and no longer slows down hard drives.** FileHub now
  asks Windows what each drive is: NVMe drives are indexed first, then other SSDs, then removable drives, then hard
  drives (drives of the same kind in letter order). On each drive, small files go first and the largest last, each
  group A to Z by folder.
- **Hard drives are read one file at a time again**, in folder order, while SSDs and NVMe drives are read on several
  threads. 0.3.25 read every drive with several threads at once, which sent a hard drive's head jumping between
  folders and made it slower than before. A drive Windows can't describe is treated as a hard drive. The log notes
  what each drive was taken for ("Drive D: hard drive â€¦").
- On this PC's NVMe a fresh content index now fills at about 2,000 files a second while it works through the small
  files (it was about 500).

## 0.3.26

### Faster
- **Small files are indexed first.** Within each place (your folders, then elsewhere, then Windows and programs),
  content indexing now does files under 64 KB first, then under 1 MB, then the big ones. Storing a file costs about
  what its text weighs, so the number of searchable files climbs much faster; the few big files fill in last. Files
  in the same folder are still read together, so a hard drive doesn't have to jump around. Photos and other files read
  only for their details count as small. Every file is still indexed in full.

## 0.3.25

### Faster
- **Content indexing reads several files at once.** It used to read one file, store it, then read the next, so on a
  hard drive every file waited for the disk (35â€“80 files a second). Now 2â€“8 files are read at the same time while the
  previous 500 are being stored, so a slow drive no longer holds everything up.
- **Your own files are indexed first.** A first run or a repair now starts with your folders (Desktop, Documents,
  Downloads, Musicâ€¦), then everything else, then Windows, programs and code libraries, so the files you look for
  become searchable within minutes instead of somewhere in the middle of a million.
- The progress count now covers only the files that still need reading.

## 0.3.24

### Changed
- **Explorer's status line shows when file contents are being indexed.** Next to "Index: N items" it now says
  "Indexing content 12,000 / 389,000" (or "Repairing the content indexâ€¦") while that runs, and goes back to the item
  count when it's done. Before, only Hub â†’ Index showed it, so a content repair or first run looked like nothing
  was happening.

## 0.3.23

### Fixed
- **A damaged content database now repairs itself.** If meta.db gets damaged (SQLite: "database disk image is
  malformed"), content search used to find nothing and the content indexer failed every 5 seconds, for good. FileHub
  now notices on the first failed search or write, replaces meta.db with a fresh one and reads your files again in the
  background. Folder view settings are carried over when they can still be read; thumbnails are simply made again.
  Nothing to click. It happens at most once per run, so damage that keeps coming back can't loop.

## 0.3.22

### Fixed
- **The Start menu searches file contents on every PC.** "Also search file contents" was off unless you ticked it on
  that PC, so on a PC where nobody had, typing a word that's only inside a file found nothing. It's now on by default,
  and switched on once for existing installs (you can still turn it off in Hub â†’ Start menu).

## 0.3.21

### Faster
- **Typing in the Start menu and Hub is quicker once file contents join in** (from the third letter). Putting your
  own documents first among the content matches now runs on every core: "want" 60â€“88 â†’ 42 ms, "report"
  93 â†’ 67 ms.
- **Sorting by Type or Extension is about twice as fast** (it no longer copies two extensions per comparison):
  10,000 results 44 â†’ 18 ms.
- **Sorting a big folder in Explorer no longer freezes the window.** The sort runs in the background and the list
  updates when it's done (a folder of 81,000 files took 0.3 s, during which the window didn't respond).

## 0.3.20

### Faster
- **Sorting by name, Z to A, is as fast as A to Z.** Names that start with a non-English letter (í•œêµ­ì–´, Ð ÑƒÑÑÐºÐ¸Ð¹, Ã©â€¦)
  come last in A to Z, so they come first in Z to A, and every comparison against them used to take the slow path.
  Now the quick check knows those letters sort after English ones. All 785,000 results for "e", by name, either
  direction: 73â€“88 ms in the Hub.

## 0.3.19

### Faster
- **Sorting big search results is fast.** The Hub shows the first 5,000 results but used to sort every match: sorting
  all 1.1 million files by name took 7 s, by path several seconds. Now each core keeps only its best 5,000, and name
  sorts compare a short key per result before reading names. Every file sorted by name: 7 s â†’ 0.3 s; by path: 0.3 s
  (100k results took 2.8 s before); by size or date: under 0.1 s. Typing with a sort picked no longer lags.
- **Sorting a folder by name is up to 6Ã— faster.** Names that start the same (common in big folders) used to be
  compared letter by letter from the start; the identical part is now skipped in one step. A folder of 81,000 files:
  2 s â†’ 0.3 s; 25,000 files: 170 â†’ 73 ms. The order is exactly the same as before.
- Sort by Path now keeps each folder's files together (folder by folder), and works on any number of results; it used
  to give up on sorting past 400,000.

## 0.3.18

### Faster
- **Photo thumbnails appear several times faster.** JPEG, PNG, BMP, GIF, TIFF and WebP thumbnails are now decoded
  by FileHub itself on several threads at once, instead of queueing for Windows' thumbnailer, which makes them one
  at a time (~23 ms each). A folder of 210 new photos: 4.9 s â†’ 0.7 s; a screenful of Large icons: all 20 within
  0.1 s. Videos, PDFs and other files still use Windows' thumbnails. Photos taken sideways are turned upright from
  their camera tag, as before.
- Saving a thumbnail to FileHub's cache no longer delays it showing (the save happens afterwards).
- More loader threads on PCs with more cores (half the cores, 3 to 8).

## 0.3.17

### Smaller, and it stays that way
- **meta.db looks after itself.** It had grown to 7.8 GB, of which 5.5 GB was empty space left behind by the 0.3.16
  content-index upgrade and never given back. The first time 0.3.17 runs, it compacts the file once in the background
  (seconds; searches keep working), then switches it to give free space back on its own. After that, every 30 minutes
  (after each content pass) FileHub returns unused space to the disk in small steps and merges the content index into
  one piece when it has split into more than 10. Nothing to click, on every PC.
- Content searches get a little faster from the tidier index (ranked "meeting": 18 â†’ 11 ms).
- Clear thumbnails no longer runs a whole-database VACUUM in memory (on a multi-GB file that needed GBs of RAM).
- Saving a thumbnail to the cache never waits more than 0.3 s on other database work; it skips the cache instead.

## 0.3.16

### Faster
- **Content searches are instant again.** `content:wants` took 27 s with the type tabs (each click re-ran it): matching
  the results to files scanned the whole 1.1-million-entry index once per folder. Now it's a lookup (27 s â†’ 25 ms;
  Documents tab 31 ms).
- **As-you-type content search no longer stalls the Start menu.** The content index now has prefix indexes for 3- and
  4-letter word starts, and half-typed words found in thousands of files skip the costly best-match ranking ("con":
  1.4 s â†’ 0.1 s).
- **Smaller content index.** It no longer keeps a second copy of every file's text (FileHub never reads it back).
  The first start of 0.3.16 converts the existing index in the background (about 5 minutes; search keeps working).
  The database file keeps its size until the freed space is reused.

### Bug fixes
- A typed `content:` search in the Start menu keeps the best-match order instead of re-sorting by name length.
- Files saved the "safe" way (write a temp file, rename it over the original) no longer leave a duplicate entry.

## 0.3.15

### Bug fixes
- **Content search works from a plain search everywhere.** The Hub and Explorer only looked inside files when you
  typed `content:`; now any plain search of 3+ characters also lists files whose contents match, after the file-name
  matches (Explorer still sorts the name matches by the folder's sort). The Start menu (with "Also search file
  contents" on) keeps at least a third of its list for content matches, so file names can't crowd them out, and
  matches word beginnings like everywhere else.
- **Files saved while the content indexer is busy are indexed right away.** During a long pass (the first run, or
  the check every 30 minutes) changed files waited until the whole pass finished, which could take many minutes.
- **Moved, renamed, copied or newly created folders get their contents indexed straight away** instead of at the
  next 30-minute pass.
- **Files an app re-creates while saving are re-read**, and short 8.3 names from Windows (`NEWTEX~1.TXT`) no
  longer add duplicate entries.
- **Content searches are about 25Ã— faster** (e.g. 680 ms â†’ 50 ms): the database no longer loads each matching
  file's full text just to get its path.

## 0.3.14

### Bug fixes
- **Content searches in an Explorer folder keep the best-match order.** In a real folder (not Home or This PC) the
  results were re-sorted by the folder's sort (usually Name), so your own documents ended up wherever their name
  fell among hundreds of matches. They now stay best match first, like Explorer's search results by relevance;
  picking a sort while searching still re-sorts them.

## 0.3.13

### Changed
- **Content searches list your own documents first.** `content:` results used to come in disk order, so a note on
  the Desktop could sit behind 1,500 program and library files that mention the same word. Now (when no sort is
  picked) they're ordered: your folders (Desktop, Documents, Downloads, Pictures, Music, Videos, OneDrive) first,
  then elsewhere, then Windows, program folders, app data and code libraries (venv, node_modulesâ€¦); within each,
  documents (txt, md, docx, pdfâ€¦) before code, then best match first.
- Quieter log: the "folder removed from index" line for every temp folder is gone; removals of 10,000+ entries are
  still logged.

## 0.3.12

### Bug fixes
- **The index can no longer wipe itself.** On top of 0.3.11's fix:
  - A "deleted" or "moved away" report for something that's still on disk is ignored (apps that delete and re-create
    a file while saving, late or garbled watcher reports).
  - FileHub refuses to save an index that lost more than half its entries without a rebuild; it keeps the good
    snapshot on disk and rebuilds instead, and logs why.
  - Any single change that removes 10,000+ entries is logged with the folder and the counts.
- **Sort options and Context menu lists:** clicking a row's name, or anywhere in its tick column, ticks it (before,
  only the small box itself reacted), and ticks made with the keyboard or accessibility tools now count.

## 0.3.11

### New
- **Sort by shows the current sort and order** with a tick, like Explorer, in the right-click menu too, and each
  sort's hotkey beside it.
- **Sort hotkeys:** Ctrl+Alt+1 Name, 2 Date, 3 Date modified, 4 Type, 5 Size, 6 Date created (press again to flip the
  order), Ctrl+Alt+PageUp Ascending, Ctrl+Alt+PageDown Descending.
- **Sort by â†’ Moreâ€¦** (also Sort options â†’ "Choose sorts and hotkeysâ€¦") opens a large list like Explorer's: tick which
  sorts Sort by shows, put them in order, and set or change each one's hotkey. Besides the basics (now with Location)
  it offers file details FileHub indexes: Title, Author, Tags, Dimensions, Duration, Artist, Album, Genre, Year, Date
  taken, Camera, Rating and more. It warns when two sorts share a hotkey.
- **"Context menuâ€¦"** at the bottom of every right-click menu (after Properties): tick which entries show and put
  them in order, for that kind of thing: one file type (e.g. .txt files), all files, folders, files and folders
  together, or empty space in a folder. Windows' own entries are included; "Reset to defaults" undoes it.

### Bug fixes
- **The index could suddenly empty itself.** A file-watcher event that named the drive itself (it happens when Windows
  loses track of a rename) removed the whole drive from the index, and the next save stored an empty index. Such
  events are now ignored, and every folder removed from the index is logged.

## 0.3.10

### New
- **Choose what's in Sort by:** Sort options â†’ "Show in Sort by" ticks which sorts the Sort by menus offer (Name, Date,
  Date modified, Date created, Type, Size, Extension). With "Remember sort for each folder" each folder can have its
  own list (folders you haven't changed use the default list); with "Use the same sort for all folders" it's one list
  everywhere. "Reset this folder to the default sort" also restores the default list.
- **Explorer's view keys:** Ctrl+Shift+1 Extra large icons, 2 Large, 3 Medium, 4 Small, 5 List, 6 Details (shown in
  the View menus).

### Changed
- **Date sorts newest first** when you pick it; going from Date to another sort goes back to Aâ†’Z.
- **Details view: the area to the right of the last column is empty space,** like Explorer. Clicking it clears the
  selection or starts a drag-select, and right-clicking it gives the folder menu (View, Sort by, New, Pasteâ€¦).
  Clicking inside the columns still selects the row.

### Bug fixes
- **Ctrl+Shift+N makes a new folder** again; it opened a new window instead.

## 0.3.9

### New
- **Move data folderâ€¦** in Settings â†’ General (next to Open data folder): pick a folder and FileHub closes, moves its
  data and logs into a `FileHub-Data` folder there, and starts again. Works across drives (it copies, then removes the
  old folder; several GB can take a few minutes). It refuses a folder that already has files in it. The chosen
  location is remembered in `FileHub-Data.location` next to `FileHub.exe`; pick the exe's own folder to go back to the
  default. Also available as `FileHub.exe --move-data <folder>`.

## 0.3.8

### New
- **Folders show what's inside them** in Medium, Large and Extra large icons views, like Windows Explorer: pictures and
  videos peek out of the folder.
- **"Date" sort option:** sorts photos by when they were taken and everything else by date modified.
- **Sort options** at the bottom of Sort by (toolbar and right-click menu): remember the sort for each folder (as
  before), or use the same sort for all folders, plus "Reset this folder to the default sort".
- **FileHub keeps its data next to the program**, in a `FileHub-Data` folder beside `FileHub.exe`, instead of
  `%LocalAppData%\FileHub`. The old folder is moved there the first time this version starts. (If the program's folder
  can't be written to, or the move fails, it keeps using the old folder.)

### Bug fixes
- **Picking the current sort again flips its order** (Aâ†’Z â†” Zâ†’A), like clicking a column header, instead of needing
  Ascending/Descending.

## 0.3.7

### Bug fixes
- **Search no longer finds text in files that were moved, renamed or deleted along with their folder.** Renaming or
  deleting a folder left its files' text and details in the content index under the old location; renaming a file
  left its old name there too. They're now removed right away (the new location is picked up by the next scan).
- **Cut and paste into the same folder does nothing,** like Explorer, instead of showing a Windows error.
- **Saving the index retries for a moment** if another program (such as a virus scanner) briefly holds its temp file,
  instead of failing.
- Fixed an internal mix-up when a file or folder was moved to a different folder while FileHub was watching.

## 0.3.6

### Bug fixes
- **Drop-down boxes are readable in dark mode.** They kept Windows' light look with light text (and the open list was
  white), so settings like Position, Style, Tile size and Search box were nearly invisible. They now follow the
  theme: dark box, readable text, themed list with hover and selection highlight, and an arrow like the rest of the app.

### Other
- `--page <name>` opens the Hub on a page (e.g. `--page startmenu`).

## 0.3.5

### Bug fixes
- **Clicking a folder inside a multi-selection now selects just that folder.** It used to keep the whole selection
  when the clicked item was the first selected one (usually a folder, since folders sort first), while clicking a file
  worked. The same fix applies to clicking a row's blank area, type-ahead, drag start and right-click.

## 0.3.4

### Other
- **Background test mode** (`--test`, for automated checks): windows open off-screen without ever taking focus or
  staying on top, the start menu stays open while unfocused, and `--set-text [Title:]Name "text"` fills a text box
  without focusing it. This lets FileHub be checked while you keep using the PC. Normal launches are unaffected.
- Verified with it: typed text in the Start menu and Explorer search boxes now starts exactly at the hint (0.3.3 fix).

## 0.3.3

### Bug fixes
- **Typed text in search boxes was shifted right.** Every text box applied its padding twice, so text and the cursor
  started well to the right of the "SearchÃ¢â‚¬Â¦" hint (Start menu, Explorer search, and other boxes). Text now starts
  exactly where the hint does.

## 0.3.2

### Enhancements
- **Drag-select (rubber band) in Explorer.** Drag from empty space, or from a row's blank area right of the Name
  column in Details view, to select everything under the box. Ctrl toggles and Shift adds to the earlier selection;
  dragging past the top or bottom edge scrolls and keeps selecting. Works in Details, List and icon views.
- **Start menu customization** (Hub > Start menu > Layout), with the original look kept as the default:
  - Style: Tiles (icon grid + folder chips) or List (two columns: pinned list and folders, like classic start menus).
  - Search box at the top or the bottom; tile size small / medium / large; menu width and height; show or hide the
    Windows folders section; "Reset layout to defaults".
- **Pin and unpin from anywhere.** "Pin to FileHub Start" / "Unpin from FileHub Start" in the right-click menu of any
  file or folder (Explorer, Hub, Start search results). In the start menu, right-click a tile to unpin it, move it
  (to front, earlier, later) or open its location, or drag tiles onto each other to reorder; right-click a folder
  shortcut to remove it.

### Bug fixes
- **Explorer search box tooltip** opened as one very wide line pushed away from the box; it is now wrapped and
  anchored directly under the search box, and waits a little longer before appearing.
- **Start menu position** is recalculated once the window exists, so the first opening can't use a wrong DPI guess.
  Search result paths in the start menu are trimmed instead of showing a horizontal scrollbar.

## 0.3.1

### Bug fixes
- **File changes are no longer lost when FileHub closes.** The name index is now saved on exit when real-time
  indexing changed it since the last save (before, up to 10 minutes of new, renamed or deleted files were forgotten,
  and files made just before closing could not be found until the next scheduled rebuild).
- **Changes made during a cancelled rebuild are kept.** They are now applied to the current index instead of dropped.
- **Sorted searches no longer crash when a file is deleted mid-search.** Sorting by name, type or extension and the
  Start menu ranking now skip files the live indexer removed while the search was running.

## 0.3.0

### Bug fixes
- **Content and metadata indexing no longer takes days.** Saving each file's text used to scan every document already
  stored (143 ms per file with only 2,300 documents, and slower as the database grew). Text rows are now found by row ID,
  so a save takes well under 1 ms no matter how big the database gets. Existing indexed content is carried over
  automatically on the first start (a one-time pause of a few seconds).
- **Content search works again.** Every content search failed with a SQL error ("LIMIT clause should come after UNION")
  and silently returned nothing, in the Hub search and in Start menu content search.

## 0.2.0

### Enhancements
- **Hub hotkey takes priority over other apps.** Ctrl+Alt+Space (or whatever is set) is now captured by FileHub's
  low-level keyboard hook before apps that registered the same hotkey (e.g. Claude desktop) can see it.
  RegisterHotKey is only used as a fallback if the hook cannot be installed.
- **Win key takes precedence over StartIsBack and the Windows Start menu.** The physical Win press is now fully
  held back, so no other start-menu program ever sees a bare Win tap. When another key is pressed with Win,
  FileHub replays "Win + that key", so Win+R, Win+D, Win+Shift+S, Win+Tab etc. keep working. Win+L locks directly.
  The hook runs on its own high-priority thread and re-installs itself every 30 s so it stays first in line.
- **Alt+Left / Alt+Right / Alt+Up** now navigate back / forward / up (WPF reports Alt combos as a "system" key;
  that was not being translated). Alt+D, Alt+P and Alt+Enter are fixed by the same change.
- **Modern scrollbars.** Thin, rounded, theme-aware scrollbars (light/dark) that widen on hover, everywhere in the app.
- **Pause indexing** toggle (Explorer status bar and Hub sidebar): pauses crawling, live change processing
  (changes queue up and are applied on resume) and content/metadata extraction.
- **Real-time indexing** toggle (Explorer status bar and Hub sidebar, remembered across restarts): new, changed,
  renamed and deleted files are applied to the index as they happen without a rebuild. Off = the index only
  changes on a rebuild.

### Bug fixes
- **Slow folder opening in Explorer.** Navigation now works in layers:
  1. the folder opens instantly from the in-memory index (no disk access);
  2. the real disk listing is read in the background and swapped in *in place* only if something differs
     (selection and scroll position are kept);
  3. the saved per-folder view, sorting and file-type names are all prepared off the UI thread.
  Also: SQLite now uses a private cache with WAL so reads never wait behind the content indexer's writes;
  the file watcher ignores FileHub's own data folder (its database/log writes were feeding back into the
  indexer); duplicate change events are coalesced; per-folder child lookups in the index are cached instead of
  scanning every entry; watcher-overflow rebuilds are limited to one per 30 minutes; F5 refresh keeps selection
  and scroll. Folders that still take more than 400 ms are logged as "Slow folder load" in the log file.

## 0.1.0
- Initial shell: indexed Explorer, File Hub, Start menu replacement, context menus, settings pages.
