# On the host, with a test PC borrowed and "on-testpc.ps1 -With ui.ps1, hands-guest.ps1" run: what only a real mouse and keyboard can show, on the
# published exe. FileHub's taskbar in place of Windows' and back, the Start menu and a window right after the start, the slideshow's keys and its place
# in the right-click menu, the screen kept awake, P in the file list, and a file dragged out of an archive with a password.
#   hands.ps1 [-Only slides,drag] [-Shots <folder for pictures>]     the start and the end always run
param([string[]]$Only = @('slides', 'drag'), [string]$Shots)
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
$opens = @(Log 'Slow (Start menu|Explorer window) open: \d+ ms' 9)
Must 'both within a second' (!($opens | Where-Object { $_ -match 'open: (\d+) ms' -and [int]$Matches[1] -gt 1000 })) ($opens -join ' | ')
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
  Get-ChildItem "$PSScriptRoot\..\..\FileHub-Library\7zip" -File | ForEach-Object { [void](Copy-ToTestPC $_.FullName 'C:\Test\FileHub-Library\7zip') }
  $made = Invoke-TestPC { $env:FILEHUB_DATA = 'C:\Test\data'; $env:FILEHUB_INSTANCE = 'maker'; $env:FILEHUB_LIBRARY = 'C:\Test\FileHub-Library'; $env:FILEHUB_TEST_PASSWORD = 'open7'
    (Start-Process C:\Test\FileHub.exe -ArgumentList '--test', '--zip', 'make', 'C:\Work\locked.zip', 'C:\Work\in' -Wait -PassThru).ExitCode }
  if ($made -ne 0) { throw "no archive to drag from: exit $made" }
  Open 'C:\Work\to'; Open 'C:\Work\locked.zip\in'
  foreach ($w in 'to 20', 'in 960') { Start-TestApp conhost.exe "--headless powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\Test\hands-guest.ps1 $w 60 900 800" }
  Start-Sleep 4; Calm; $f = At "'secret.txt'"; if ($Shots) { Save-TestScreen "$Shots\drag.png" }
  Invoke-TestDrag $f[0] $f[1] 600 600 -Steps 40
  Must 'dragging a file out of a protected zip asks for the password' (Until { Get-Content C:\Test\bars.txt | Select-String ' opened .*password' } 10) ((Seen) -join '; ')
  Start-Sleep 1; Send-TestText 'open7'; Start-Sleep 1; Keys $ENT 1000; Calm
  Must 'and that drag drops nothing' (!(Invoke-TestPC { Test-Path C:\Work\to\secret.txt }))
  Invoke-TestDrag $f[0] $f[1] 600 600 -Steps 40
  Must 'the next drag brings the file' ((Until { if (Test-Path C:\Work\to\secret.txt) { Get-Content C:\Work\to\secret.txt } } 15) -eq 'the secret') ((Log '.' 4) -join ' | ')
}

# ---- the end
$errors = @(Log ' \[ERROR\] ' 5); Must 'no errors in the log' (!$errors) "$errors"
Start-TestApp C:\Test\FileHub.exe '--exit'
Must 'FileHub closes' (Until { !(Get-Process FileHub -ErrorAction SilentlyContinue) } 30)
Must "closed: Windows' taskbar is back and FileHub's gone" (Until { "$(Get-Content C:\Test\bars.txt | Select-String ' bars ' | Select-Object -Last 1)" -match 'windows=1 filehub=0$' } 10) @(Seen ' bars ')[-1]
Invoke-TestPC { Set-Content C:\Test\bars.stop 1 }
"HANDS: $($script:bad) bad"
if ($script:bad) { exit 1 }
