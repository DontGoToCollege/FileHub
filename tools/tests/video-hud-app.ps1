# The video player's controls still hear the mouse after many videos (mpv once went deaf to it after about 20), in background test mode.
param([string]$Library, [string]$Exe)
$ErrorActionPreference = 'Stop'
if (!$Library) { $Library = "$(if ($env:TESTS_PROJECT) { $env:TESTS_PROJECT } else { "$PSScriptRoot\..\.." })\FileHub-Library" }
if (!(Test-Path "$Library\mpv\mpv.exe")) { "CANNOT TEST: no mpv in $Library"; exit 1 }
. "$PSScriptRoot\lib.ps1" -Name videohud -Library $Library -Exe $Exe

function State { Send "--viewer-state `"$S\state.json`""; Get-Content "$S\state.json" -Raw | ConvertFrom-Json }
function Mouse { $p = (State).mpv.'mouse-pos'; "$($p.x),$($p.y)" }

Test-App 1 {
  New-Data
  foreach ($f in 'a.mp4', 'b.mp4') { & "$Library\ffmpeg\ffmpeg.exe" -y -nostdin -v error -f lavfi -i testsrc2=s=320x240:r=10:d=5 -c:v libopenh264 "$T\$f" }
  Start-Copy; Send "`"$T`""
  Send '--viewer select a.mp4'
  Send '--viewer full' -Log 'Viewer video: ' | Out-Null
  1..35 | ForEach-Object { Send '--viewer next' -Log 'Viewer video: ' | Out-Null }
  Send '--viewer pointer move 0.4 0.5'
  $was = Mouse
  Send '--viewer pointer move 0.6 0.4'
  Check (Wait-Until { (Mouse) -ne $was } 'the mouse to reach mpv' 5 -Try) 'after 36 videos a mouse move still reaches mpv' "stayed at $was"
}
"VIDEO HUD: $($script:failed.Count) bad"
