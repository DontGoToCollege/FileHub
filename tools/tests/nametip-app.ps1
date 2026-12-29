# The bare viewer's file name at the top left: fullscreen, frameless Full window and a tile, every kind of file, not elsewhere.
param([string]$Library, [string]$Exe)
$ErrorActionPreference = 'Stop'
if (!$Library) { $Library = "$(if ($env:TESTS_PROJECT) { $env:TESTS_PROJECT } else { "$PSScriptRoot\..\.." })\FileHub-Library" }
if (!(Test-Path "$Library\mpv\mpv.exe")) { "CANNOT TEST: no mpv in $Library"; exit 1 }
. "$PSScriptRoot\lib.ps1" -Name nametip -Library $Library -Exe $Exe

function State { Send "--viewer-state `"$S\state.json`""; Get-Content "$S\state.json" -Raw | ConvertFrom-Json }
function Over([string]$at = '0.5 0.05') { Send "--viewer pointer move $at"; (State).nameTip }
function Named([string]$file, [string]$what) {
  Send "--viewer select `"$file`""
  $script:tip = $null
  $ok = Wait-Until { $script:tip = Over; $script:tip.text -eq $file } "the name of $file" 15 -Try
  Check ($ok -and $script:tip.x -eq 0) "$what shows its name at the top left" "got '$($script:tip.text)' at $($script:tip.x),$($script:tip.y)"
}

Test-App 15 {
  New-Data @{ Viewer = @{ Frameless = $true } }
  $ff = "$Library\ffmpeg\ffmpeg.exe"
  foreach ($f in 'a.mp4', 'b.mp4') { & $ff -y -nostdin -v error -f lavfi -i testsrc2=s=320x240:r=10:d=20 -c:v libopenh264 "$T\$f" }
  $long = 'c ' + ('very long name ' * 12) + '.png'
  & $ff -y -nostdin -v error -f lavfi -i color=white:s=640x480 -frames:v 1 "$T\$long"
  & $ff -y -nostdin -v error -f lavfi -i testsrc2=s=160x120:r=5:d=1 "$T\d.gif"
  & $ff -y -nostdin -v error -f lavfi -i anullsrc=d=5 "$T\e.wav"
  [IO.File]::WriteAllText("$T\f.pdf", "%PDF-1.4`n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj`n2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj`n3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]>>endobj`ntrailer<</Root 1 0 R>>`n%%EOF")
  Start-Copy; Send "`"$T`""
  Send '--viewer select a.mp4'
  Check (!(Over)) 'the side pane shows none'
  Send '--viewer full'
  Named 'a.mp4' 'a video in frameless Full window'
  Check (!(Over '0.5 0.6')) 'moving away hides it'
  Over | Out-Null; Send '--viewer next'
  Check (Wait-Until { (State).nameTip.text -eq 'b.mp4' } 'the next name' 10 -Try) 'the name follows a video-to-video step'
  Named $long 'a picture'
  Check ($tip.width -le $tip.maxWidth + 16 -and $tip.maxWidth -gt 0) 'a long name stays inside the stage' "$($tip.width) of $($tip.maxWidth)"
  Send "--snap `"Name tip`" `"$S\tip.png`""
  Named 'd.gif' 'an animated picture'
  Named 'e.wav' 'audio'
  $mpvs = @(Get-CimInstance Win32_Process -Filter "Name='mpv.exe'" | Where-Object { $_.CommandLine -match "filehub-mpv-$($script:app.Id)-" })
  Check ($mpvs.Count -ge 2 -and !@($mpvs | Where-Object { $_.CommandLine -notmatch '--ao=null' })) 'every mpv of a test copy, video and audio, is silent' "$($mpvs.Count) players"
  Named 'a.mp4' 'a video again'
  $mute = (State).mpv.mute; Send '--viewer mute'
  Check (Wait-Until { (State).mpv.mute -ne $mute } 'the mute state' 5 -Try) 'mute still reads back without sound' "$mute"
  Named 'f.pdf' 'a PDF'
  Check ($tip.y -gt 0) "a PDF's toolbar stays uncovered" "y $($tip.y)"
  Send '--viewer fullscreen'
  Named 'a.mp4' 'a video in fullscreen'
  Send '--viewer close'; Send '--viewer select a.mp4'; Send '--viewer full'; Send '--window-command snapright' -Log 'Snap: 2 tiles'
  Send '--window-command tile=2'
  Check (Wait-Until { (Over).text -eq 'a.mp4' } 'a name in a tile' 10 -Try) 'a tile shows its name' ((State).windows | ConvertTo-Json -Depth 4 -Compress)
} -Keep:([bool]$env:NAMETIP_KEEP)
"NAMETIP: $($script:failed.Count) bad"
