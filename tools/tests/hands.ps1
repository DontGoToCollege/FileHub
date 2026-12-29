# On the host, with a test PC borrowed and "on-testpc.ps1 -With ui.ps1, hands-guest.ps1" run: what only a real mouse and keyboard can show, on the
# published exe. FileHub's taskbar in place of Windows' and back, the Start menu and a window right after the start, the slideshow's keys and its place
# in the right-click menu, the screen kept awake, P in the file list, a file dragged out of an archive with a password, and what --press can't
# show of the keys: the keyboard hook beside another program's hotkeys, Win+Alt+Q, the Alt tap and AltGr, a busy window's Ctrl+C, a letter after a
# right-click, a text box's own Ctrl keys, and Delete twice with the mouse answering in between.
#   hands.ps1 [-Only slides,drag,keys] [-Shots <folder for pictures>]     the start and the end always run
#   hands.ps1 -Speed     only the start, and how long the Start menu and the window took there (a check of its own, which may wait)
# -WrongPassword types one and -Limit lowers the time allowed: each to show its check notices.
param([string[]]$Only = @('slides', 'drag', 'keys'), [string]$Shots, [switch]$Speed, [int]$Limit = 1000, [switch]$WrongPassword)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\host.ps1"
$ESC = 0x1B; $ENT = 0x0D; $LEFT = 0x25; $UP = 0x26; $RIGHT = 0x27; $SPC = 0x20; $WIN = 0x5B; $KeyP = 0x50; $KeyE = 0x45
$script:bad = 0
function Must([string]$What, $Ok, [string]$More = '') { if (!$Ok) { $script:bad++; if ($Shots) { Save-TestScreen "$Shots\bad$($script:bad).png" } }; Has $What ([bool]$Ok) $(if ($Ok) { '' } else { $More }) }
function Seen([string]$Pattern = '.') { @(Invoke-TestPC { param($p) Get-Content C:\Test\bars.txt -Encoding UTF8 | Where-Object { $_ -match $p } } $Pattern) }
function Said([string]$Line) { [int](Invoke-TestPC { param($l) @(Get-Content C:\Test\FileHub-Data\logs\*.log -Encoding UTF8 | Select-String $l -SimpleMatch).Count } $Line) }
# the line comes once more than before
function Says([string]$Line, [int]$Before, [double]$Seconds = 15) { [bool](Invoke-TestPC { param($l, $n, $s) $t = [Diagnostics.Stopwatch]::StartNew(); while ($t.Elapsed.TotalSeconds -lt $s) { if (@(Get-Content C:\Test\FileHub-Data\logs\*.log -Encoding UTF8 | Select-String $l -SimpleMatch).Count -gt $n) { return $true }; Start-Sleep -Milliseconds 50 } } $Line, $Before, $Seconds) }
function Does([string]$What, [int[]]$Keys, [string]$Line) { $n = Said $Line; Send-TestKeys $Keys; Must $What (Says $Line $n) ((Log 'Slideshow' 3) -join ' | ') }
# Windows' own list of who keeps the screen on
function Awake { [bool](Invoke-TestPC { $t = (powercfg /requests | Out-String) -split '(?m)^(?=[A-Z]+:\s*$)'; "$($t -match '^DISPLAY:')" -match 'FileHub\.exe' }) }

Invoke-TestPC {
  Add-Type -AssemblyName System.Drawing
  foreach ($d in 'C:\Work\pics', 'C:\Work\to', 'C:\Work\in', 'C:\Test\FileHub-Data') { [void][IO.Directory]::CreateDirectory($d) }
  foreach ($c in @('a one.png', 'Red'), @('b two.png', 'Green'), @('c three.png', 'Blue')) { $b = New-Object Drawing.Bitmap 800, 600; $g = [Drawing.Graphics]::FromImage($b); $g.Clear([Drawing.Color]::($c[1])); $g.Dispose(); $b.Save("C:\Work\pics\$($c[0])"); $b.Dispose() }
  [IO.File]::WriteAllText('C:\Work\pics\pear.txt', 'pear'); [IO.File]::WriteAllText('C:\Work\in\secret.txt', 'the secret')
  '{"Index":{"IndexAllFixedDrives":false,"Roots":["C:\\Work"],"ContentIndexing":false,"MetadataIndexing":false,"ThumbnailCaching":false,"PictureText":false,"GetLibrary":false},"General":{"HubHotkey":"","StartWithWindows":false,"KeepUpToDate":false},"StartMenu":{"ReplaceWinKey":true,"ReplaceWinE":true},"Taskbar":{"Enabled":true},"Explorer":{"OpenFoldersInFileHub":true,"OpenZipAsFolder":true},"Viewer":{"SlideshowSeconds":30}}' | Set-Content C:\Test\FileHub-Data\settings.json -Encoding ascii }

# ---- the start: the taskbars change places, and the first key presses are answered
Start-TestApp conhost.exe '--headless powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\Test\hands-guest.ps1'
if (!(Until { Test-Path C:\Test\bars.txt } 180)) { throw 'the watcher never started' }
$l = @(Seen ' bars ')[-1]; Must "before the start: only Windows' taskbar" ($l -match 'windows=1 filehub=0') $l
# once before it counts: the first start of an exe that was just copied reads all of it from the disk, with Defender looking on
foreach ($go in 1, 2) {
  Invoke-TestPC { Remove-Item C:\Test\FileHub-Data\logs\*, C:\Test\bars.txt -ErrorAction SilentlyContinue }
  Start-TestApp C:\Test\FileHub.exe '--tray'
  $ready = Until { Get-Content C:\Test\FileHub-Data\logs\*.log -ErrorAction SilentlyContinue | Select-String 'Ready \d+ ms after' } 120
  if ($go -eq 1) { Calm 10; Start-TestApp C:\Test\FileHub.exe '--exit'; if (!(Until { !(Get-Process FileHub -ErrorAction SilentlyContinue) } 40)) { throw 'the first start never closed' } }
}
Must 'FileHub starts' $ready
Send-TestKeys $WIN
Must 'the Win key opens the Start menu right after the start' (Until { Get-Content C:\Test\bars.txt | Select-String ' opened Start$' } 5) ((Log '.' 5) -join ' | ')
Keys $ESC 300; Send-TestKeys $WIN, $KeyE
Must 'and Win+E a window' (Until { Get-Content C:\Test\bars.txt | Select-String ' opened (?!Start$)' } 5) ((Seen) -join '; ')
Calm
if ($Speed) {
  $opens = @(Log 'Slow (Start menu|Explorer window) open: \d+ ms' 9)
  Must 'both within a second' (!($opens | Where-Object { $_ -match 'open: (\d+) ms' -and [int]$Matches[1] -gt $Limit })) ($opens -join ' | ')
  Start-TestApp C:\Test\FileHub.exe '--exit'; [void](Until { !(Get-Process FileHub -ErrorAction SilentlyContinue) } 30)
  Invoke-TestPC { Set-Content C:\Test\bars.stop 1 }
  "START SPEED: $($script:bad) bad"
  exit [int]($script:bad -gt 0)
}
Log 'Ready \d+ ms after' 1
$l = @(Seen ' bars ')[-1]; Must "Windows' taskbar is hidden and FileHub's is there" ($l -match 'windows=0 filehub=1$') $l
# how long there was none at all
$gap = 0; $from = $null
foreach ($l in Seen ' bars ') { $ms = [int]($l -split ' ')[0]; if ($null -ne $from) { $gap = [Math]::Max($gap, $ms - $from); $from = $null }; if ($l -match 'windows=0 filehub=0') { $from = $ms } }
Must "never long without a taskbar ($gap ms)" ($gap -le 1500 -and @(Seen "filehub=1$").Count) ((Seen ' bars ') -join '; ')

if ($Only -contains 'slides') {
  Open 'C:\Work\pics'; Press "'b two.png'"; Calm   # (the first one is selected already: a click on it would rename it)
  $n = Said 'Slideshow: started'; Keys $KeyP 300; Calm
  Start-TestApp C:\Test\FileHub.exe '--selected C:\Test\selected.txt'; $s = Until { Get-Content C:\Test\selected.txt -ErrorAction SilentlyContinue }
  Must 'P in the file list goes to the name with a p' ("$s" -match 'pear\.txt' -and (Said 'Slideshow: started') -eq $n) "selected: $s"
  Press "'a one.png'" -Double; Calm; Must 'nothing keeps the screen on yet' (!(Awake))
  Does 'P in the viewer starts the slideshow' $KeyP 'Slideshow: started at a one.png'
  Must 'Windows keeps the screen on for it' (Awake)
  Does 'Space pauses it' $SPC 'Slideshow: paused'; Must 'paused: the screen may go off' (!(Awake))
  Does 'Right shows the next' $RIGHT 'Slideshow: shows b two.png'; Does 'Left the one before' $LEFT 'Slideshow: shows a one.png'
  Does 'Space goes on' $SPC 'Slideshow: carries on'; Must 'and the screen stays on again' (Awake)
  Does 'Esc ends it' $ESC 'Slideshow: ended'; Must 'ended: the screen may go off' (!(Awake))
  # reading the screen would close the menu; Slideshow is its last entry, and Up from nowhere goes there
  Calm; Invoke-TestClick 900 500 -Button 2; Start-Sleep 1; if ($Shots) { Save-TestScreen "$Shots\menu.png" }
  $n = Said 'Slideshow: started'; Keys $UP 300; Send-TestKeys $ENT
  Must 'Slideshow, last in the right-click menu, starts it' (Says 'Slideshow: started' $n) ((Log '.' 3) -join ' | ')
  Does 'Esc ends that one too' $ESC 'Slideshow: ended'
}

if ($Only -contains 'drag') {
  # (the library isn't in git: proving against the last release, only the real project has it)
  $root = if ($env:TESTS_PROJECT) { $env:TESTS_PROJECT } else { "$PSScriptRoot\..\.." }
  Get-ChildItem "$root\FileHub-Library\7zip" -File | ForEach-Object { [void](Copy-ToTestPC $_.FullName 'C:\Test\FileHub-Library\7zip') }
  $made = Invoke-TestPC { $env:FILEHUB_DATA = 'C:\Test\data'; $env:FILEHUB_INSTANCE = 'maker'; $env:FILEHUB_LIBRARY = 'C:\Test\FileHub-Library'; $env:FILEHUB_TEST_PASSWORD = 'open7'
    (Start-Process C:\Test\FileHub.exe -ArgumentList '--test', '--zip', 'make', 'C:\Work\locked.zip', 'C:\Work\in' -Wait -PassThru).ExitCode }
  if ($made -ne 0) { throw "no archive to drag from: exit $made" }
  Open 'C:\Work\to'; Open 'C:\Work\locked.zip\in'
  foreach ($w in 'to 20', 'in 960') { Start-TestApp conhost.exe "--headless powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\Test\hands-guest.ps1 $w 60 900 800" }
  Start-Sleep 4; Calm
  # a list just navigated to can be missing from what's on screen for a while: wait for the file itself
  $t = [Diagnostics.Stopwatch]::StartNew(); while (!@(Ui "'secret.txt'").Count -and $t.Elapsed.TotalSeconds -lt 30) { Start-Sleep 1 }
  $f = At "'secret.txt'"; if ($Shots) { Save-TestScreen "$Shots\drag.png" }
  Invoke-TestDrag $f[0] $f[1] 600 600 -Steps 40
  Must 'dragging a file out of a protected zip asks for the password' (Until { Get-Content C:\Test\bars.txt | Select-String ' opened .*password' } 10) ((Seen) -join '; ')
  Start-Sleep 1; Send-TestText $(if ($WrongPassword) { 'open8' } else { 'open7' }); Start-Sleep 1; Keys $ENT 1000; Calm
  Must 'and that drag drops nothing' (!(Invoke-TestPC { Test-Path C:\Work\to\secret.txt }))
  Invoke-TestDrag $f[0] $f[1] 600 600 -Steps 40
  Must 'the next drag brings the file' ((Until { if (Test-Path C:\Work\to\secret.txt) { Get-Content C:\Work\to\secret.txt } } 15) -eq 'the secret') ((Log '.' 4) -join ' | ')
}

if ($Only -contains 'keys') {
  [void](Copy-ToTestPC "$PSScriptRoot\hands-keys-guest.ps1")
  $guest = '--headless powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\Test\hands-keys-guest.ps1'
  Invoke-TestPC { [void][IO.Directory]::CreateDirectory('C:\Work\keys'); foreach ($f in 'cat.txt', 'k-one.txt', 'k-pear.txt', 'k-two.txt') { [IO.File]::WriteAllText("C:\Work\keys\$f", $f) } }
  function Folders { [int](Invoke-TestPC { @(Get-ChildItem C:\Work\keys -Directory).Count }) }
  function Hot { "$(Invoke-TestPC { Get-Content C:\Test\hot.txt -ErrorAction SilentlyContinue })" }
  function Lies([string]$Name) { [bool](Invoke-TestPC { param($n) $t = [Diagnostics.Stopwatch]::StartNew(); while (!(Test-Path "C:\Work\keys\$n") -and $t.Elapsed.TotalSeconds -lt 10) { Start-Sleep -Milliseconds 50 }; Test-Path "C:\Work\keys\$n" } $Name) }
  # the drag section's window lies over the spot the other program opens at: out of its way, or the click there lands on FileHub
  Start-TestApp conhost.exe '--headless powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\Test\hands-guest.ps1 in 20 60 900 800'
  Start-TestApp conhost.exe "$guest other"
  if ("$(Until { Get-Content C:\Test\hot.on -ErrorAction SilentlyContinue } 30)" -ne 'ok') { throw "the other program didn't get its hotkeys" }
  Open 'C:\Work\keys'; Press "'k-one.txt'"; Calm

  # the hook: FileHub's key is FileHub's while it is in front, and the other program's while that is
  Keys 0x11, 0x10, 0x4E 800; Calm
  Must 'in front, FileHub takes Ctrl+Shift+N from a program that registered it' ((Folders) -eq 1 -and !(Hot)) "folders: $(Folders); other: $(Hot)"
  Keys $ESC 500
  Invoke-TestClick 1690 140; Start-Sleep 1; if ($Shots) { Save-TestScreen "$Shots\other.png" }; Keys 0x11, 0x10, 0x4E 800
  Must 'with the other program in front, the key is its own' ((Folders) -eq 1 -and (Hot) -match 'CSN') "folders: $(Folders); other: $(Hot)"
  Press "'k-two.txt'"; Calm

  # key tips: a bare Alt tap, not AltGr (Ctrl with the right Alt), not another program's Alt+key
  $n = Said 'KeyTips: shown'; Send-TestKeys 0x12
  Must 'a tap of Alt shows the key tips' (Says 'KeyTips: shown' $n 5) ((Log '.' 4) -join ' | ')
  if ($Shots) { Save-TestScreen "$Shots\keytips.png" }
  Keys $ESC 500
  $n = Said 'KeyTips: shown'; Keys 0x11, 0xA5 1500; Must 'AltGr shows none' ((Said 'KeyTips: shown') -eq $n)
  Keys 0x12, 0x4A 1500
  Must "another program's Alt+J is no Alt tap" ((Said 'KeyTips: shown') -eq $n -and (Hot) -match 'AltJ') "other: $(Hot)"
  Keys $ESC 500; Press "'k-one.txt'"; Calm

  # Ctrl+C while the window is too busy to read it until the keys are up again: it must not arrive as a C (a jump to cat.txt)
  Desk "Set-Clipboard 'nothing'"
  Start-TestApp conhost.exe "$guest busy"
  if ("$(Until { Get-Content C:\Test\busy.on -ErrorAction SilentlyContinue })" -ne 'held') { throw 'FileHub could not be held busy' }
  Keys 0x11, 0x43 500
  Invoke-TestPC { Set-Content C:\Test\busy.off 1 }; Calm
  Desk "(Get-Clipboard -Format FileDropList).Name | Set-Content C:\Test\clip.txt"
  Invoke-TestPC { Remove-Item C:\Test\selected.txt -ErrorAction SilentlyContinue }
  Start-TestApp C:\Test\FileHub.exe '--selected C:\Test\selected.txt'; $s = "$(Until { Get-Content C:\Test\selected.txt -ErrorAction SilentlyContinue })"
  $c = "$(Invoke-TestPC { Get-Content C:\Test\clip.txt -ErrorAction SilentlyContinue })"
  Must 'Ctrl+C on a busy window copies the file when it gets to it' ($c -eq 'k-one.txt' -and $s -match 'k-one\.txt') "clipboard: $c; selected: $s"

  # a global chord: Win+Alt+Q gives the taskbar the keys
  $n = Said 'has the keys'; Send-TestKeys $WIN, 0x12, 0x51
  Must 'Win+Alt+Q gives the keyboard to the taskbar' (Says 'has the keys' $n 5) ((Log '.' 4) -join ' | ')
  Keys $ESC 800; Calm

  # a letter after a real right-click (reading the screen would close the menu)
  Press "'k-pear.txt'" -Button 2; Start-Sleep 1.5; Keys 0x52 800; Send-TestText 'plum'; Start-Sleep 1; Keys $ENT 800; Calm
  Must 'right-click, then R: renamed' (Lies 'plum.txt')
  # a text box keeps its own Ctrl keys: Ctrl+Z there undoes typing, never the rename before it; Ctrl+A and Ctrl+C are the text's
  Press "'cat.txt'"; Press "'plum.txt'"; Calm; Keys 0x71 800; Keys 0x11, 0x5A 800; Keys $ESC 800; Calm
  Must 'Ctrl+Z in the rename box undoes no file' (Lies 'plum.txt')
  Desk "Set-Clipboard 'nothing'"; Press "'cat.txt'"; Press "'plum.txt'"; Calm
  Keys 0x71 800; Keys 0x11, 0x41 300; Send-TestText 'whole.txt'; Start-Sleep 1; Keys 0x11, 0x41 300; Keys 0x11, 0x43 500; Keys $ENT 800; Calm
  Desk "Get-Clipboard -Raw | Set-Content C:\Test\clip.txt"
  $c = "$(Invoke-TestPC { Get-Content C:\Test\clip.txt -ErrorAction SilentlyContinue })".Trim()
  Must "and Ctrl+A, Ctrl+C there are the text's" ((Lies 'whole.txt') -and $c -eq 'whole.txt') "clipboard: $c"
  # New, then Folder, on the empty part of the list
  $p = At "'k-two.txt'"; Invoke-TestClick $p[0] ($p[1] + 250) -Button 2; Start-Sleep 1.5; if ($Shots) { Save-TestScreen "$Shots\newmenu.png" }
  Keys 0x11, 0x10, 0x46 1500; Calm
  Must "right-click the background, then Ctrl+Shift+F (New folder's left-hand key, its entry under New): a new folder" ((Folders) -eq 2) "folders: $(Folders)"
  Keys $ESC 500

  # Ctrl+E is Open with the Ctrl really down: the folder opens (a folder made now lands inside it) in the same tab, not a
  # new one as a Ctrl+click would, so Back returns here and the next new folder lands here
  Press "'New folder'"; Calm; Keys 0x11, 0x45 1500; Calm; Keys 0x11, 0x10, 0x4E 1500; Calm; Keys $ESC 500
  $inside = [int](Invoke-TestPC { @(Get-ChildItem 'C:\Work\keys\New folder' -Directory).Count })
  Keys 0x12, 0x25 1500; Calm; Keys 0x11, 0x10, 0x4E 800; Calm
  Must 'Ctrl+E opens a folder in the same tab, and Back returns' ($inside -eq 1 -and (Folders) -eq 3) "inside the folder: $inside; folders: $(Folders)"
  Keys $ESC 500

  # Delete, the question answered with the mouse, Delete again: the second press must not count as the first one still held
  Invoke-TestPC { $k = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer'; if (!(Test-Path $k)) { $null = New-Item $k -Force }; Set-ItemProperty $k ConfirmFileDelete 1 -Type DWord }
  foreach ($f in 'cat.txt', 'k-two.txt') {
    Press "'$f'"; Calm
    $n = @(Seen ' opened Delete$').Count; Keys 0x2E 500
    $asked = Until ([scriptblock]::Create("@(Get-Content C:\Test\bars.txt | Select-String ' opened Delete$').Count -gt $n")) 8
    Must "Delete on $f asks" $asked ((Log '.' 4) -join ' | ')
    if (!$asked) { break }
    Calm; Press '#DeleteYes'; Calm
    Must "yes, by mouse: $f is gone" (Until ([scriptblock]::Create("!(Test-Path 'C:\Work\keys\$f')")) 10)
  }
  Invoke-TestPC { Set-Content C:\Test\hot.stop 1 }
}

# ---- the end
$errors = @(Log ' \[ERROR\] ' 5); Must 'no errors in the log' (!$errors) "$errors"
Start-TestApp C:\Test\FileHub.exe '--exit'
Must 'FileHub closes' (Until { !(Get-Process FileHub -ErrorAction SilentlyContinue) } 30)
Must "closed: Windows' taskbar is back and FileHub's gone" (Until { "$(Get-Content C:\Test\bars.txt | Select-String ' bars ' | Select-Object -Last 1)" -match 'windows=1 filehub=0$' } 10) @(Seen ' bars ')[-1]
Invoke-TestPC { Set-Content C:\Test\bars.stop 1 }
"HANDS: $($script:bad) bad"
if ($script:bad) { exit 1 }
