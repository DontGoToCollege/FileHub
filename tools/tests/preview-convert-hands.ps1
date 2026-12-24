# Quick preview and Convert with real keys and mouse on the test PC, on one published build.
# preview-convert-hands.ps1 <published FileHub.exe> <folder made by preview-files.py> <FileHub-Library> [-Shots <folder>] [-Only preview,convert]
param([string]$Exe, [string]$Files, [string]$Library, [string]$Shots = $env:TEMP, [string]$Only = 'preview,convert')
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\host.ps1"
$SPC=0x20; $ESC=0x1B; $ENT=0x0D; $L=0x25; $U=0x26; $R=0x27; $D=0x28; $HOME_=0x24; $CTRL=0x11; $SHIFT=0x10; $F2=0x71; $F=0x46
function Open? { [bool](Ui '#QuickPreviewClose') }
function Shown { (@(Ui 'Text .*#QuickPreviewName|Start of the file|Contents of the archive') -join ' ') }
function Hash { In { (Get-ChildItem C:\Work\p -File | Get-FileHash | ForEach-Object { "$($_.Hash) $(Split-Path $_.Path -Leaf)" }) -join "`n" } }
Enter-TestPC 'FileHub round 2'
try {
  $z = "$env:TEMP\fh-round2.zip"; Compress-Archive "$Files\*" $z -Force
  [void](Copy-ToTestPC $Exe); [void](Copy-ToTestPC $z); [void](Copy-ToTestPC "$PSScriptRoot\ui.ps1"); [void](Copy-ToTestPC "$PSScriptRoot\gui-setup.ps1")
  $lz = "$env:TEMP\fh-lib.zip"; if (!(Test-Path $lz)) { Compress-Archive "$Library\*" $lz -CompressionLevel Fastest }; [void](Copy-ToTestPC $lz)
  In { Set-ExecutionPolicy Bypass -Scope Process -Force; & C:\Test\gui-setup.ps1; Expand-Archive C:\Test\fh-round2.zip C:\Work\p -Force; Expand-Archive C:\Test\fh-lib.zip C:\Test\FileHub-Library -Force }
  Remove-Item $z
  $before = Hash
  Open 'C:\Work\p'; Start-Sleep 3
  Press "'01.jpg'"
  if ($Only -match 'preview') {
    '--- quick preview'
    Keys $SPC 1200; Has 'Space opens it' (Open?); Save-TestScreen "$Shots\p1.png"
    Keys $R 900; Has 'Right goes on' (Open?) (Shown); Keys $SPC 700; Has 'Space closes it' (!(Open?))
    Keys $D 600; Keys $SPC 2500; Has 'keys were back in the list; a video opens' (Open?); Save-TestScreen "$Shots\p2.png"
    Invoke-TestClick 960 500; Start-Sleep 1; Keys $R 1200; Has 'click in the video, then Right' (Open?); Save-TestScreen "$Shots\p3.png"
    Keys $ESC 800; Has 'Esc closes it' (!(Open?))
    Press "'06.cs'"; Keys $SPC 1000; Has 'text' (Open?) (Shown); Invoke-TestClick 960 500; Keys $R 1000; Has 'click in the text, then Right' (Open?) (Shown)
    $c = At '#QuickPreviewClose'; Invoke-TestClick ($c[0] + 40) ($c[1] + 200); Start-Sleep 1; Has 'click beside the card closes it' (!(Open?))
    Press "'05.pdf'"; Keys $SPC 2000; Has 'PDF' (Open?); Save-TestScreen "$Shots\p4.png"; Keys ($CTRL, $F) 900; Has 'Ctrl+F: search box or find' $true (@(Ui "Edit" | Select-Object -First 3) -join ' '); Keys $ESC 500; Keys $ESC 500
    Press "'03.mp4'"; Keys $SPC 1800; Keys $SPC 300; Keys $F2 900; Send-TestText 'renamed'; Start-Sleep 1; Keys $ENT 1200
    Has 'video renamed right after closing' (In { Test-Path C:\Work\p\renamed.mp4 }); In { Rename-Item C:\Work\p\renamed.mp4 03.mp4 -ErrorAction SilentlyContinue }; Start-Sleep 1
    Press "'sub'"; Keys $SPC 900; Has 'a folder' (Open?); Keys $ENT 1500; Has 'Enter opens it' ([bool](Ui "'x.txt'")); Keys 0x08 1500
    Press "'01.jpg'"; Keys ($SHIFT, $D) 500; Keys $SPC 1500; Has 'two side by side' (Open?); Save-TestScreen "$Shots\p5.png"; Keys $ESC 700
    Log 'ERR|Exception|Slow quick' 8
  }
  if ($Only -match 'convert') {
    '--- convert'
    # by position: reading the screen closes the menu (window 1180x760 where a fresh test PC opens it)
    $p = At "'01.jpg'"; Invoke-TestClick $p[0] $p[1]; Start-Sleep 1; Invoke-TestClick $p[0] $p[1] -Button 2; Start-Sleep 2; Invoke-TestClick 746 384; Start-Sleep 1; Save-TestScreen "$Shots\menu.png"; Invoke-TestClick 988 384; Start-Sleep 3
    Has 'Convert to PNG by mouse' (In { Test-Path C:\Work\p\01.png })
    Keys ($CTRL, 0x5A) 2000; Has 'Ctrl+Z takes it away' (In { !(Test-Path C:\Work\p\01.png) }); Keys ($CTRL, 0x59) 3000; Has 'Ctrl+Y makes it again' (In { Test-Path C:\Work\p\01.png })
    Invoke-TestClick $p[0] $p[1]; Keys ($SHIFT, $D) 300; Keys ($SHIFT, $D) 300; Keys $SPC 1200; Keys 0x2E 1500
    Has 'Delete in the preview with three selected deletes nothing' (In { (Test-Path C:\Work\p\01.jpg) -and (Test-Path C:\Work\p\01.png) -and (Test-Path C:\Work\p\02.png) })
    Log 'ERR|Exception|Convert' 10
  }
  $after = Hash; Has 'every original as it was' (!($before -split "`n" | Where-Object { $after -notmatch [regex]::Escape($_) }))
  Has 'no temporary file left' (In { !(Get-ChildItem C:\Work\p -Force | Where-Object Name -match 'fhpart|tmp') })
  '--- a drive that fills up'
  [void](Copy-ToTestPC "$PSScriptRoot\guest.ps1"); [void](Copy-ToTestPC "$PSScriptRoot\convert-full.ps1")
  In { Set-ExecutionPolicy Bypass -Scope Process -Force; Stop-Process -Name FileHub -Force -ErrorAction SilentlyContinue; 'create vdisk file=C:\Test\n.vhdx maximum=120 type=expandable', 'attach vdisk', 'create partition primary', 'format fs=ntfs quick', 'assign letter=N' | Set-Content C:\Test\dp.txt -Encoding ascii; [void](diskpart /s C:\Test\dp.txt); Start-Sleep 2; & C:\Test\convert-full.ps1 }
} finally { Exit-TestPC }
