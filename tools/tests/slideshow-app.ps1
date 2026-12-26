# The picture viewer's slideshow, in background test mode: order, the video skipped, wrap-around, pause, steps, the menu, Esc and a close.
param([string]$Library = "$PSScriptRoot\..\..\FileHub-Library")
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\lib.ps1" -Name slideshow -Library $Library

function Shows { @(Log | Select-String 'Slideshow: shows ' -SimpleMatch | ForEach-Object { $_.Line -replace '^.*Slideshow: shows ', '' }) }
function State { Send "--viewer-state `"$S\state.json`""; Get-Content "$S\state.json" -Raw | ConvertFrom-Json }
function Next-Shows([int]$n, [double]$Seconds = 20) { Wait-Until { @(Shows).Count -ge $n } "picture $n" $Seconds -Try }

Test-App 12 {
  New-Data @{ Explorer = @{ ShowPreviewPane = $true } }
  foreach ($f in 'a.png', 'c.png', 'd.png') { & "$Library\ffmpeg\ffmpeg.exe" -y -nostdin -v error -f lavfi -i testsrc=s=640x480 -frames:v 1 "$T\$f" }
  & "$Library\ffmpeg\ffmpeg.exe" -y -nostdin -v error -f lavfi -i testsrc2=s=320x240:r=10:d=2 -c:v libopenh264 "$T\b.mp4"
  Start-Copy; Send "`"$T`""
  Send '--viewer select a.png'
  Wait-Until { (State).stage -eq 'sharp' } 'a.png on screen'
  Send '--viewer slideshow time=0.5'
  Send '--viewer slideshow start'
  [void](Next-Shows 4)
  $seen = @(Shows) | Select-Object -First 4
  Check (("$seen") -eq 'c.png d.png a.png c.png') 'in order, the video skipped, round again' "$seen"
  Check ((State).state -eq 'Fullscreen') 'fullscreen while it runs'
  Check (@(Log | Select-String 'Slideshow: screen kept on' -SimpleMatch).Count -eq 1) 'screen kept on'
  Send '--viewer key Space viewer' -Log 'Test viewer key Space' | Out-Null
  $n = @(Shows).Count
  Check (!(Next-Shows ($n + 1) 1.5)) 'paused: stays'
  Check (@(Log | Select-String 'Slideshow: screen given back' -SimpleMatch).Count -eq 1) 'paused: screen given back'
  $names = 'a.png', 'c.png', 'd.png'
  $at = [Array]::IndexOf($names, (Split-Path (State).shown -Leaf))
  Send '--viewer key Right viewer' -Log 'Test viewer key Right' | Out-Null
  [void](Next-Shows ($n + 1))
  Send '--viewer key Left viewer' -Log 'Test viewer key Left' | Out-Null
  [void](Next-Shows ($n + 2))
  $step = @(Shows) | Select-Object -Skip $n
  Check (("$step") -eq "$($names[($at + 1) % 3]) $($names[$at])") 'right and left step' "from $($names[$at]): $step"
  Send '--viewer slideshow pick=10'
  Send '--viewer slideshow menu'
  Check ("$(Show-Log 'Test slideshow menu:' 1)" -match 'Slideshow\* \| Time per picture \[3 seconds, 5 seconds, 10 seconds\*, 30 seconds\]') 'the menu and its time' "$(Show-Log 'Test slideshow menu:' 1)"
  $n = @(Shows).Count
  Send '--viewer key Space viewer' -Log 'Test viewer key Space' | Out-Null
  Check (Next-Shows ($n + 1)) 'carries on'
  Send '--viewer key Esc viewer' -Log 'Test viewer key Esc' | Out-Null
  $after = State; $n = @(Shows).Count
  Check ($after.state -eq 'Split' -and @(Log | Select-String 'Slideshow: ended' -SimpleMatch).Count -eq 1) 'Esc ends it, back to Split' $after.state
  Check (!(Next-Shows ($n + 1) 1.5) -and (State).shown -eq $after.shown) 'nothing changes afterwards'
  Send '--viewer full'
  Send '--viewer key P viewer' -Log 'Test viewer key P' | Out-Null
  [void](Next-Shows ($n + 1))
  Send '--viewer close'
  $n = @(Shows).Count
  Check (@(Log | Select-String 'Slideshow: ended' -SimpleMatch).Count -eq 2 -and !(Next-Shows ($n + 1) 1.5)) 'closing the viewer ends it'
  Check (@(Log | Select-String 'Slideshow: screen kept on' -SimpleMatch).Count -eq @(Log | Select-String 'Slideshow: screen given back' -SimpleMatch).Count) 'the screen is always given back'
  Show-Log 'ERR|Exception|refused' 8
}
"SLIDESHOW: $($script:failed.Count) bad"
