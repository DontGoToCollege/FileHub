# Shell roadmap: own desktop, taskbar buttons, modules

Research 2026-12-28 against 0.3.256. Nothing built or tried; claims not marked with a link or a file:line are from memory. Sizes: S, M, L, XL.

## Order: 2, then 3, then 1

1. **Taskbar buttons (2):** small, annoying today, needs nothing else. 
2. **Modules (3):** tidies what starts at launch, so the desktop is born with an off switch.
3. **Desktop (1):** the biggest and riskiest; reuses files, menus and drag and drop already there.

## 2. Taskbar buttons

### What each click does today

| Click | Result | Where |
|---|---|---|
| Wi-Fi/network, volume, battery: left **or right** | All six send Win+A (Windows' Quick Settings). Nothing about the icon clicked | `UI\Taskbar\Flyouts.cs:527` |
| Same, double-click | Win+A twice (mouse-up of each click, `:480` and `:501`), so it probably opens and closes | `Flyouts.cs` |
| Volume wheel / middle-click | ±2% a notch / mute | `Flyouts.cs:503`, `:497`; `SystemStatus.cs:85` |
| Hover | Tooltip: "Volume: 40%", "Wi-Fi: <adapter name>" (not the network's name), "Battery: 80%" | `SystemStatus.cs:78,123,141` |
| Clock | FileHub's calendar; links send Win+N, open date settings, taskbar settings | `TaskbarWindow.xaml.cs:367`, `Flyouts.cs:211-213` |
| Show desktop strip | Win+D | `TaskbarManager.cs:499` |
| Start right-click | Win+X | `TaskbarWindow.xaml.cs:330` |

Why it may show nothing useful: the chord is injected while Explorer's taskbar is hidden with an empty region (`TaskbarManager.cs:430`). Whether Quick Settings then appears at all is **unverified**; check by hand first.

### What to do

| Stage | What | Size |
|---|---|---|
| A | A different target per icon: network `ms-availablenetworks:` ([list](https://winaero.com/windows-11-uri-commands-to-launch-apps-directly)), volume `ms-settings:sound`, battery `ms-settings:powersleep`. Right-click: a small menu (network status, Bluetooth, volume mixer, power) ([ms-settings](https://learn.microsoft.com/windows/apps/develop/launch/launch-settings-app)) | S, **cheap win** |
| B | Volume flyout: slider, mute, output device. Reuses `Flyout` and the CoreAudio code already in `SystemStatus` | S/M, **cheap win** |
| C | Battery flyout: percent, time left, saver state (`SystemInformation.PowerStatus`), brightness slider | S, brightness M |
| D | Wi-Fi flyout: list, connect, disconnect | M/L |
| E | Bluetooth: radio switch and paired list; connecting stays in Settings | M |

Own flyouts fit better than Windows' once they exist: they follow the bar's edge and monitor and don't depend on Explorer. Keep a "More settings" link in each. Keep Win+N for notifications.

APIs, all from an unpackaged app:
- **Volume:** CoreAudio, documented. *Listing* outputs is documented; *switching* needs the undocumented [IPolicyConfig](https://github.com/sgiurgiu/DefaultAudioChanger/blob/master/DefaultAudioChanger/PolicyConfig.h), which a Windows update can break. Per-app volume: `IAudioSessionManager2`.
- **Wi-Fi:** `wlanapi.dll` (`WlanGetAvailableNetworkList`, `WlanConnect`, `WlanSetProfile` for a new password). Since 24H2 [these need location permission](https://learn.microsoft.com/windows/win32/nativewifi/wi-fi-access-location-changes), else access denied; fall back to `ms-availablenetworks:`. A password field is risk enough to leave new networks to Windows at first.
- **Brightness:** laptop panel through [WMI](https://learn.microsoft.com/en-us/windows/win32/wmicoreprov/wmisetbrightness-method-in-class-wmimonitorbrightnessmethods); external monitors through DDC/CI (`dxva2`), which some monitors and docks don't pass.
- **Bluetooth:** WinRT [Radio API](https://learn.microsoft.com/en-us/uwp/api/windows.devices.radios.radio.setstateasync); call `RequestAccessAsync` first, a refusal can look like success. No NuGet: hand-made vtables as in `WinOcr.cs`.
- **Calendar:** done. Appointments would need a packaged app or an account connection: skip.

Risk is low (nothing touches files). Injected chords and popups can't be tested in test mode; they need the owner's eye.

## 3. Modules

**What and why:** the owner picks which pieces run; an unused piece costs no memory, hooks or changes to Windows. Coarse switches in one place, not plugins: everything stays in the one exe, "off" means never started. No separate assemblies (they would complicate the updater for no gain).

### Today (`App.xaml.cs` `OnStartup`, `ApplySettings`)

| Piece | Starts at launch | Needs | Switch today |
|---|---|---|---|
| Core | pipe server, settings, logs, watchdog, updater, tray icon, logon task | - | tray, start with Windows, keep running, keep up to date |
| Name index | snapshot load, file watchers, 3 s drive poll, rebuild when stale | - | **none for the whole** (real time, journal, per drive) |
| Contents, thumbnails, picture text | three background threads | index | content, metadata, picture text; thumbnail *caching* (whether it stops the pass: unverified) |
| Phone | `WpdService.StartWatching` | - | none |
| Start menu | keyboard hook (Win), Start button mouse hook, Explorer helper DLL, prewarm | index for file results | Win key, Start button, helper; **none for the whole** |
| Taskbar | bars, own tray window, hides Windows' taskbar | Start button uses the Start menu | `Taskbar.Enabled` (complete) |
| Folder takeover | folder verb, guard PowerShell, `ExplorerTakeover`, Win+E, a hidden spare window | Explorer window | open folders in FileHub; Win+E; spare none |
| Open/Save strip | window watcher | index for its search | `OpenSaveStrip` |
| Viewers | decoder download; inside the Explorer window | Library, Explorer window | open media / PDF in FileHub, get library |
| Other | exe's folder added to the user PATH | - | none, and nothing removes it |

### What depends on the index
Search in Explorer (`ExplorerTab.cs:625`), Start menu (`ClassicStartMenu.xaml.cs:532`, `StartMenuWindow.xaml.cs:404`) and the strip (`OpenSaveStrip.cs:231`); folder sizes (`FileItem.cs:311`), Space map, Duplicates; **browsing a sleeping drive** (`ExplorerTab.cs:411`). `Explorer.UseIndexForSearch` exists but nothing reads it: there is no search without the index.

With the index off: the Start menu still finds programs and settings; file search boxes say "Indexing is off" with a Turn on button; folder sizes blank; Space map and Duplicates greyed with the reason; Compare reads the disk; **sleeping drives wake when browsed**, and the chooser must say so (it bends the owner's sleeping-drive rule). The status line says "Indexing off", through `IndexingStatus`.

### What "off" must undo
- Folder takeover: `SetFolderHandler(false)`, `ExplorerTakeover.Set(false)`, drop the spare window, release Win+E.
- Start menu: uninstall both hooks (keep the keyboard hook if shortcuts need it), dispose the helper; the taskbar's Start button then sends the Win key.
- Taskbar: `TaskbarManager.Stop()` already does it. Strip: `OpenSaveStrips.Set(false)`. Start with Windows: already deletes its task.
- Index: stop watchers and passes, free the memory. **Never delete data**; offer "Delete index data" separately. On again: force a rebuild, or changes made meanwhile are missed.
- PATH: add the missing remove.

### Stages
| Stage | What | Size |
|---|---|---|
| A | Hub page "Pieces" over existing switches; add `StartMenu.Enabled` and the PATH switch | S |
| B | `Index.Enabled`, with every caller above handling "off" | M (most of the risk) |
| C | First-run chooser, only when there is no settings.json; upgrades keep what they have. Folder takeover and taskbar unticked | S |
| Later | Finer: viewers one by one, phone, strip search | S each |

Self-test: each combination's "what should start" as a pure function, so a new start-up line can't ignore its switch. Risk: code that assumes `App.Index` is filled; keep the object, just don't start it.

## 1. Own desktop

**What and why:** FileHub draws the desktop (wallpaper, icons), so it can be changed freely while Windows' own stays untouched underneath.

### The ways

| Way | For | Against |
|---|---|---|
| **A. Own window per monitor, kept at the bottom** (recommended) | Explorer untouched; if FileHub dies the window is gone and Windows' desktop is there, nothing to restore | Win+D needs handling |
| B. Child of Progman / WorkerW (wallpaper apps) | Show desktop works by itself | Undocumented (message 0x052C), [changed in 24H2](https://github.com/S1mkin/desktop-habitats/pull/5), dies with Explorer; a parent across processes joins input queues, and this project has already had a window freeze that way (`start-menu.md`) |
| C. A plus hiding Explorer's icons | Windows' wallpaper (slideshow, live) shows through | State to restore after a crash |
| D. Replace explorer.exe as the shell | Total control | No. [Shell Launcher](https://learn.microsoft.com/windows/configuration/shell-launcher) isn't on Pro, so it means the Winlogon `Shell` registry value; Quick Settings, notifications, Win+A/N/V, Start and parts of UWP/Settings hang on Explorer (not verified one by one); FileHub's own tray and appbar forward to Explorer (`ShellTray.cs:105-135`); a crash leaves a blank screen |

**Recommended: A**, opaque, painting the wallpaper itself (`IDesktopWallpaper` gives each monitor's picture and fit).

### Window behaviour
- **Win+D / Show desktop:** since 24H2 it [raises the desktop over windows](https://github.com/mzak-dev/desktopWidgets/pull/1) instead of just minimizing them, so a bottom window gets covered. Watch for Progman coming forward and lift above it until another window is activated ([the Rainmeter way](https://github.com/OyangDer/still-today/pull/1)); some flicker is reported. **Prototype this first**; if it's bad, try B.
- **Snap, Alt+Tab, taskbar:** no frame, `WS_EX_TOOLWINDOW`: none of them offer it. It must also have that style or `TaskbarManager.FullscreenOn` (`:256`) takes it for a full-screen app and drops the bar.
- It takes focus on click (rename, keys) and refuses to move up (`WM_WINDOWPOSCHANGING`).
- Monitors: one window each, per-monitor DPI, re-laid on display changes. Virtual desktops: a tool window should show on all (test).

### To rebuild

| Item | Reuse | New |
|---|---|---|
| Icons from the user's and Public desktop (OneDrive-moved too) | `KnownFolders`, `ExplorerTab.Live` | merge, free placement, saved positions per monitor layout |
| Selection, rename | `FileListControl` marquee and rename | a free-position panel |
| Right-click, file work, undo, Recycle Bin | `ContextMenuBuilder` (real shell menu), `FileOperations` | the background menu: New, View, Sort, Display, Personalize |
| Drag and drop | `ShellDrag`, `VirtualDrop` | drop onto a program or the Recycle Bin |
| Recycle Bin, This PC icons | `RecycleBin` | full/empty icon |
| Keys | the action table (`plans\hotkeys.md`) | a "desktop" place |

Easy to forget: shortcut arrows and OneDrive overlay badges, icon sizes (Ctrl+wheel), auto-arrange, importing current positions (`IShellWindows` desktop → `IFolderView`), wallpaper slideshow and Spotlight changes, third-party desktop menu entries, never waking a sleeping drive for a shortcut's icon.

### Safe way back
Way A gives it for free: kill or crash and Windows' desktop is visible. Add: a right-click "Show Windows' desktop" entry, `--desktop-off`, and after two crashes in a row start with it off. A hung (not dead) FileHub leaves a frozen desktop: Task Manager ends it.

**Size XL** (usable first version L). **Risks:** it moves and deletes real files (reuse the existing engine, review as "risky"); Windows updates to Show desktop; months of small parity gaps. **Depends on:** nothing hard; modules first. **Stages:** 0 throwaway prototype, A against B on this PC (S) · 1 wallpaper, icons, open, saved positions, off by default (L) · 2 menus, rename, drag and drop, file keys (M) · 3 multi-monitor, sorting, virtual icons, import (M) · 4 FileHub-only extras (groups/fences, per-monitor folders).

## Other shell work worth knowing about

| Idea | Honest view | Size |
|---|---|---|
| Per-app volume mixer, media controls (play/skip) on the bar | Useful, follows flyout B | M |
| Taskbar: only this virtual desktop's windows | Already skips cloaked windows (`TaskList.cs:209`); more desktop control is [three documented calls](https://learn.microsoft.com/windows/win32/api/shobjidl_core/nn-shobjidl_core-ivirtualdesktopmanager), the rest undocumented | - |
| Own Alt+Tab | Hook and live thumbnails exist; worth it only if something specific about Windows' annoys | M |
| Own notification list | Needs a [manifest capability](https://learn.microsoft.com/en-us/windows/apps/develop/notifications/app-notifications/notification-listener), i.e. package identity; keep Win+N | L, skip |
| Window snapping | Windows' is good and respects FileHub's bar; skip | - |
| Settings hub | Start search already finds Settings pages; don't rebuild Settings | - |
| Quick Settings of our own | Falls out of flyouts B-E | M after those |

## Not verified
Why the owner sees nothing useful on a click; `ms-availablenetworks:` on this build (26200); Win+D with a bottom window here; which Explorer features a replaced shell loses; tool windows across virtual desktops; Wi-Fi permission prompt for this exe.
