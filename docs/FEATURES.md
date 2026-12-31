# FileHub: what is on screen, and which file runs it

Format: **name** (where): what it does. `file`. Paths are under `src/FileHub/UI/` unless they start with `Core/` or `Platform/`. `Explorer/` here is FileHub's own window, not Windows' File Explorer.

## Explorer window (the file browser)
Top to bottom. Files: `Explorer/ExplorerWindow.xaml`, `Explorer/ExplorerPane.xaml`.
- **Title text** (top left): "FileHub x.y.z - folder". `Explorer/ExplorerWindow.xaml.cs`
- **Tab strip** (top): tabs with **Close tab**, **New tab** (+). Dragging tabs: `Explorer/ExplorerWindow.TabDrag.cs`
- **Dual pane** button (right end of tab strip): two folders side by side. `Explorer/ExplorerWindow.xaml.cs`
- **Back, Forward, Up, Refresh** (toolbar, left). `Explorer/ExplorerPane.Toolbar.cs`
- **Address bar** (toolbar, middle): clickable folder path (also called breadcrumbs), or type a path or program. `Explorer/ExplorerPane.Toolbar.cs`, `Core/Shell/AddressBar.cs`
- **Search** box (toolbar, right): searches this folder. `Explorer/ExplorerTab.cs`
- **Command bar** (under toolbar, left): **New**, Cut, Copy, Paste, Rename, Delete, Collapse/Expand all groups (only when grouped), **Sort**, **Group**, **View**, **History** (undo/redo), **Settings**, **Terminal**, **Recycle Bin**. `Explorer/ExplorerPane.Toolbar.cs`, `Common/ContextMenuBuilder.cs`
- **Navigation pane** button, **Preview pane** button, **Hub** button (command bar, right).
- **Navigation pane** (left; also called sidebar): user folders, Quick access folders, **Saved searches**, **Tags**, **This PC** (drives, phones), **Network**; a moon marks a sleeping drive. `Explorer/ExplorerPane.Nav.cs`
- **File list** (middle): Details columns, List or icon tiles; group headers; rename box; drag-select; "This folder is empty." `Controls/FileListControl*`
- **Home** and **This PC** pages (in the file list): drives and folders. `Explorer/ExplorerTab.Drives.cs`
- **Preview pane** (right of the list): picture, video, audio, PDF or file details; drag its edge to resize. See Viewers. `Explorer/ExplorerPane.Viewer.cs`, `Controls/MediaPane*`
- **Status bar** (bottom): item and selection counts (left); indexing status, **Real-time** and **Pause indexing** (right). `Explorer/ExplorerPane.xaml`, `Common/IndexingStatus.cs`
- **Compare bar** (bottom, in dual pane, once Compare is chosen): **Select what's different**, **Compare the contents too**, **Close**; marks like "↑ newer" on rows. `Explorer/ExplorerWindow.Compare.cs`, `Controls/MarkLabel.cs`
- **Pick bar** (bottom, when opened from another program's Open/Save window): instructions and **Cancel**. `Explorer/ExplorerWindow.Pick.cs`
- **Quick preview** (large card over the pane, Space): the selected file, or two side by side. `Controls/QuickPreview*.cs`, `Explorer/ExplorerPane.QuickPreview.cs`
- **Tiles** (also called snap layout): pictures, videos and folders tiled in one window, each with a drag grip and **Close tile**. `Explorer/ExplorerWindow.Tiles.cs`, `Controls/TilePanel.cs`
- **Key tips** (tap Alt): letter badges on everything clickable. `Common/KeyTips*.cs`

## Right-click menu (files, folders, empty space)
`Common/ContextMenuBuilder*.cs`
- Open, Open in new tab/window, Open with…, Crop, Cut, Copy, Paste, Delete, Rename, New, Copy as path, Properties, Open in Terminal, Show in Windows Explorer, Search in Hub, Compress with a password…, Pin to FileHub Start, Context menu…; folders also have Paste into folder.
- Empty space: View, Sort by (incl. Advanced sort…), Group by, Refresh, Select all, Copy folder path, Search this folder in Hub.
- Folders and empty space: Set view / sort / group for this folder and subfolders.
- **Copy/Send**, **Colour tag**, **Find duplicates…**, **Space map**, **Checksums…**, **Merge PDFs…**: `Common/ContextMenuBuilder.CopySend.cs`
- **Compress to …** and **Convert to**: `Tools/CompressMenu.cs`, `Tools/ConvertMenu.cs`
- **Windows' own entries** (inline, under "Show more options", or hidden): `Core/Shell/ShellContextMenu.cs`
- Phone files (Save to…, Import from this phone…): `Common/DeviceActions.cs`

## File Hub (search and settings window)
`Hub/HubWindow.xaml`. Left rail: **Find a setting** box, then the pages; at the bottom **Open Explorer**, **Real-time indexing**, **Pause indexing**, indexing status. The page shows on the right.

Pages, in rail order (files in `Hub/`):
- **Search** (the start page): `SearchPage.xaml`
  - top: search box; Query builder, Advanced sort, `.*` regex, `Aa` match case, `W` whole word, `\` full path, recent/saved searches, find duplicates/export
  - below: filter chips **All, Folders, Pictures, Videos, Audio, Documents, Code, Archives, Apps**; Sort list and view buttons (right)
  - results list, **Preview pane** (right), status line (bottom)
- **Index & database**: drives table, rebuild buttons, what to index, file contents, thumbnails. `IndexPage.xaml`
- **Context menu**: Windows entries, built-in items, your custom items. `ContextMenuPage.xaml`
- **File types**: extensions and which program opens them. `FileTypesPage.xaml`
- **Default apps**: Windows' default programs by kind. `DefaultAppsPage.cs`
- **Dependencies**: FileHub's decoder library, Get/Remove. `DependenciesPage.cs`
- **Media viewer**: video and picture settings. `MediaViewerPage.cs`
- **Folder views**: default view, columns, start location, Explorer options. `FolderDefaultsPage.xaml`
- **Start menu**: Windows key and Start button, style, theme, pins, taskbar options. `StartMenuPage.xaml`
- **Taskbar**: FileHub's own taskbar settings. `Taskbar/TaskbarSettingsWindow.cs`
- **Migration**: move, copy or bring FileHub's data. `MigrationPage.xaml`
- **Settings**: theme, startup, tray icon, Open/Save strip, updates, Exit. `GeneralPage.xaml`, `UpdateCard.cs`
- **Search syntax**: search help. `HelpPage.xaml`
- **Shortcuts**: see and change keys. `ShortcutsPage.cs`

## Classic Start menu (Windows 7 style)
Opens beside the taskbar's Start button. `Start/ClassicStartMenu.xaml`
- Left: pinned and recent programs; **All Programs ›** tree; "Search programs and files" box at the bottom.
- Right: user name, places, **Shut down** with **›** (Restart, Sleep, Sign out, Lock).
- Right-click a program: Pin to Start, Remove from this list, Run as administrator, Open file location.
- **Classic Start menu themes** window: `Start/StartThemeWindow.cs`

## Start menu, Tiles and List styles
`Start/StartMenuWindow.xaml`
- Search box (top or bottom, a setting); **Pinned**, **Recent**, **Folders**, **All apps ›**; search shows **Best matches** and "See all results in File Hub".
- Bottom: user name, **Settings** and **Power** buttons.

## Taskbar (FileHub's own; off unless turned on)
One per monitor, bottom by default (can be moved per monitor). `Taskbar/TaskbarWindow.xaml`, `Taskbar/TaskbarManager.cs`. In bottom-bar order:
- **Start** button (left); right-click gives Windows' Win+X menu.
- **Window buttons** and pinned apps. `Taskbar/TaskbarWindow.Buttons.cs`, `Taskbar/Pins.cs`
- **Window preview** (hover a button): live picture and close button. `Taskbar/ThumbnailPreview.cs`
- **Jump list** / button menu (right-click a button): recent items, Pin/Unpin, Close window. `Taskbar/JumpList.cs`
- **Show hidden icons** arrow opening **Hidden icons**. `Taskbar/Flyouts.cs`
- **Tray icons** (also called notification area), including FileHub's volume, network and battery icons. `Platform/ShellTray.cs`, `Taskbar/SystemStatus.cs`
- **Clock** (time, date); click opens the **Calendar**. `Taskbar/Flyouts.cs`
- **Show the desktop** sliver (far end).
- **Bar menu** (right-click empty bar): Auto-hide, Lock, Position, Window buttons, seconds/date, Task Manager, Taskbar settings, Go back to Windows' taskbar. `Taskbar/TaskbarWindow.Buttons.cs`

## FileHub's tray icon
`TrayIcon.cs`. Menu: Open Explorer, Open File Hub, Start menu, Taskbar settings, Rebuild index, Settings, Exit, Restart to update (when one is ready).

## Viewers
In the preview pane, Full window or fullscreen. `Controls/`
- **Viewer header** (top of the pane): **Back to files**, Picture info, **Full window**, Close tile. `MediaPane.xaml`
- **File details** (under the preview): name, type, properties, text preview. `MediaPane.xaml`
- **Edge arrows** (left and right sides): previous/next file. `EdgeSwipe.cs`
- **Picture controls** (bar at the bottom of the picture, Full window and fullscreen): previous/next, zoom, rotate, crop, flip, info, copy, open with, show in folder, fullscreen. `PictureView.cs`
- **Picture viewer**: zoom, pan; right-click menu: rotate, crop, copy image, snap left/right. `PictureView.cs`, `MediaPane.Picture.cs`
- **Slideshow** (P or picture menu). `MediaPane.Slideshow.cs`
- **Crop** mode: frame with handles; **Save as copy, Save, Cancel**. `CropView.cs`; video progress window "Cropping videos": `Tools/CropProgressWindow.cs`
- **Video player** control bar (bottom of the video): Previous, Play, Next, Speed, Subtitles, audio track, volume, loop, Crop, Show in folder, Open with…, Full window, Fullscreen. Buttons: `Core/Shell/Mpv.cs`; actions and menu: `MediaPane.Video.cs`
- **Audio player**: cover art, title, seek bar, previous/play/next, volume, loop. `AudioView.cs`

## PDF viewer
In the same pane. `Controls/PdfView*.cs`
- **Toolbar** (top): Sidebar, page number, zoom, Fit width/page, Rotate, Find, **Markup**, **Manage pages**, Print, Document properties; Save/Undo/Redo when filling a form. `PdfView.Parts.cs`, `PdfView.Save.cs`
- **Sidebar** (left): **Pages**, **Outline**, **Notes** tabs. `PdfSidebar.cs`
- **Markup row** (second toolbar row): Highlight, Underline, Strikethrough, Pen, Arrow, Box, Circle, Note, Add text, Add picture, Signature, Fix text, Redact, colours, Delete, comments, Reduce size. `PdfToolbar.cs`
- **Find bar** (third toolbar row, under the Markup row): `PdfView.Search.cs`. **Password box** (in place of the pages, also in the preview pane: password, Open, Open with…), **Document properties** card (over the page): `PdfView.Panels.cs`
- **Unsaved changes bar** (bottom of the preview pane or viewer, for a file you moved on from): "name has unsaved changes", Save / Discard. `MediaPane.PdfSave.cs`

## Under other programs' Open and Save windows
- **FileHub strip** (below the window): "Go to folder…" search, folder buttons, **▾** all folders, **Pick in FileHub**. `OpenSave/OpenSaveStrip.cs`

## Dialogs and tool windows
In `Tools/` unless a folder is given.
- **Space map** (coloured blocks of what takes space; drive cards on top, size list beside, legend below): `SpaceMapWindow.xaml`
- **Find duplicates**: `DuplicatesWindow.cs`
- **Checksums and compare**: `ChecksumWindow.cs`
- **File work** (copy/move/delete/unzip progress, Pause, Cancel): `FileJobWindow.cs`
- **That name is taken** (replace, skip, keep both): `FileClashWindow.cs`
- **File report / yes-no list**: `FileReportWindow.cs`
- **Delete questions** and **Unsaved changes**: `Common/AskSaveWindow.cs`
- **Batch rename** (several files selected, then Rename): `Explorer/BatchRenameWindow.cs`
- **Properties** (sleeping drive): `PropertiesWindow.cs`
- **Archive password**: `ZipPasswordWindow.cs`
- **Import from iPhone**: `ImportDeviceWindow.cs`
- **PDF pages** (also Merge PDFs): `PdfPagesWindow.cs`
- **Print**: `PrintWindow.cs`
- **Smaller / redacted PDF copy**: `PdfCopyWindow.cs`
- **Your signature**: `SignatureWindow.cs`
- **Query builder**, **Advanced sort**: `Hub/QueryBuilderWindow.cs`, `Hub/AdvancedSortWindow.cs`
- **Menu key** (right-click a menu entry): `Common/MenuKeyWindow.cs`
- **One-line question** and **list editor**: `Common/TextPrompt.cs`, `Common/ListEditorWindow.cs`
