# The tiled layout in the running app (background test mode): a picture dragged to each side of the window, a folder tile dragged by its
# toolbar onto another's side and middle, the drop shape, a new tab, closing tiles, the top strip, the Snap key and the dual pane.
# (a proving copy has no FileHub-Library of its own: the real project's)
param([string]$Library = "$(if ($env:TESTS_PROJECT) { $env:TESTS_PROJECT } else { "$PSScriptRoot\..\.." })\FileHub-Library", [string]$Exe, [switch]$Bad)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\lib.ps1" -Name tiles -Library (Resolve-Path -LiteralPath $Library).ProviderPath -Exe $Exe
Clear-Test
New-Data
Add-Type -AssemblyName PresentationCore, WindowsBase
$px = New-Object byte[] (1200 * 800 * 3)
$enc = New-Object Windows.Media.Imaging.PngBitmapEncoder; $enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create([Windows.Media.Imaging.BitmapSource]::Create(1200, 800, 96, 96, [Windows.Media.PixelFormats]::Bgr24, $null, $px, 3600)))
$m = [IO.File]::Create("$T\a.png"); $enc.Save($m); $m.Dispose()

function State { Remove-Item "$S\state.json" -ErrorAction SilentlyContinue; Send "--viewer-state `"$S\state.json`""; Wait-Until { Test-Path "$S\state.json" } 'the viewer state'; (Get-Content "$S\state.json" -Raw | ConvertFrom-Json) }
function Rects($lines) {
  foreach ($l in $lines) { if ($l -match '\[?(Closed|Split|Full|Fullscreen)\]? (-?[\d.]+),(-?[\d.]+) ([\d.]+)x([\d.]+)') {
    [pscustomobject]@{ Kind = $(if ($matches[1] -eq 'Closed') { 'F' } else { 'P' }); X = [double]$matches[2]; Y = [double]$matches[3]; W = [double]$matches[4]; H = [double]$matches[5] } } }
}
# the tiles (or, not tiled, the panes) in order, as parts of the area they cover: "P 0,0 0.5x1 | F 0.5,0 0.5x1"
function Shape($state) {
  $w = $state.windows[0]; $r = @(Rects $(if ($w.tiles) { $w.tiles } else { $w.panes }))
  $x0 = ($r.X | Measure-Object -Minimum).Minimum; $y0 = ($r.Y | Measure-Object -Minimum).Minimum
  $wide = ($r | ForEach-Object { $_.X + $_.W } | Measure-Object -Maximum).Maximum - $x0; $high = ($r | ForEach-Object { $_.Y + $_.H } | Measure-Object -Maximum).Maximum - $y0
  if (!$w.tiles) { $r = @($r | Sort-Object X) }   # the panes come sorted by name
  $(if (!$w.tiles) { 'untiled ' }) + (($r | ForEach-Object { "$($_.Kind) $([Math]::Round(($_.X - $x0) / $wide, 2)),$([Math]::Round(($_.Y - $y0) / $high, 2)) $([Math]::Round($_.W / $wide, 2))x$([Math]::Round($_.H / $high, 2))" }) -join ' | ')
}
function Is([string]$want, [string]$what) { $script:got = ''; [void](Wait-Until { $script:got = Shape (State); $script:got -like $want } $what 6 -Try); Check ($script:got -like $want) $what $script:got }
function Full { Send '--viewer select a.png'; Send '--viewer full'; [void](Wait-Until { (State).stage -in 'sharp', 'full' } 'the picture' 10 -Try) }
function Cmd([string]$c) { Send "--window-command $c" }
function BarDrag($x0, $y0, $x1, $y1) { Send "--viewer bardrag $x0 $y0 $x1 $y1 1" }

Test-App 21 {
  Start-Copy; Send "`"$T`""; Cmd 'size=1200x800'; Full
  foreach ($c in @('left', 0.1, 0.5, 'P 0,0 0.5x1 | F 0.5,0 0.5x1'), @('right', 0.9, 0.5, 'F 0,0 0.5x1 | P 0.5,0 0.5x1'),
                 @('top', 0.5, 0.15, 'P 0,0 1x0.5 | F 0,0.5 1x0.5'), @('bottom', 0.5, 0.9, 'F 0,0 1x0.5 | P 0,0.5 1x0.5')) {
    Send "--viewer drag 0.5 0.5 $($c[1]) $($c[2]) 150"; Is $c[3] "the picture dragged to the $($c[0])"
    Cmd 'closetile'; Is 'untiled P 0,0 1x1' "its folder tile closed again ($($c[0]))"; [void](Wait-Until { (State).stage -in 'sharp', 'full' } 'the picture' 10 -Try)
  }
  Send '--viewer drag 0.5 0.5 0.1 0.5 150'; [void](Wait-Until { (State).windows[0].tiles.Count -eq 2 } 'two tiles' 6 -Try)

  # what the real mouse would find on the folder tile's toolbar
  $f = @(Rects (State).windows[0].tiles)[1]
  $hits = foreach ($dx in 16, 40, 89, 90, 91, 92, 93, 94, 95) { Cmd "hit=$($f.X + $dx),$($f.Y + 22)" }
  $hits = @(Show-Log 'Test hit ' 9)
  Check ($hits[0] -match 'element=Border TileGrip') 'the grip is found by the mouse' $hits[0]
  Check (@($hits -match 'element=Grid ToolbarRow').Count -gt 0) 'an empty part of the toolbar is found by the mouse' ($hits -join "`n")

  Cmd 'tile=2'; BarDrag 0.5 0.02 -0.5 0.9; Is 'P 0,0 1x0.5 | F 0,0.5 1x0.5' 'a folder tile dragged onto the bottom of the picture moves there'
  Cmd 'tile=1'; Send '--viewer holddrag 0.5 0.5 0.95 0.5 150'
  [void](Wait-Until { (State).windows[0].snap.drop -eq 'Right' } 'the drop shape' 6 -Try); $st = State; $shape = $st.windows[0].snap.shape
  Send '--viewer pointer up 0.95 0.5'
  Is 'F 0,0 0.5x0.5 | P 0.5,0 0.5x0.5 | F 0,0.5 1x0.5' 'the picture dragged to its own right: a third tile'
  $p = @(Rects (State).windows[0].tiles)[1]
  $sn = @([regex]::Matches("$shape", '-?[\d.]+') | ForEach-Object { [double]$_.Value })
  Check ($sn.Count -eq 4 -and [Math]::Abs($sn[0] - $p.X) -lt 2 -and [Math]::Abs($sn[2] - $p.W) -lt 2 -and [Math]::Abs($sn[3] - $p.H) -lt 2) 'the blue shape was where the picture ended up' "$shape"

  Cmd 'tile=3'; BarDrag 0.5 0.02 0.75 -0.5; Is 'F 0,0 0.5x0.5 | F 0.5,0 0.5x0.5 | P 0,0.5 1x0.5' 'dropped in the middle of the picture: they swap'
  Cmd 'tile=1'; BarDrag 0.5 0.02 0.05 0.5; Is 'F 0,0 0.5x0.5 | F 0.5,0 0.5x0.5 | P 0,0.5 1x0.5' 'a folder tile dropped on itself does nothing'
  Cmd 'newtab'; Is 'F 0,0 0.25x0.5 | F 0.25,0 0.25x0.5 | F 0.5,0 0.5x0.5 | P 0,0.5 1x0.5' 'a new tab splits the active tile along its longer side'
  if (!$Bad) { Cmd 'closetile' }   # -Bad: the tile stays, so the check must notice
  # a third of 1200 with the divider starts at exactly 0.335: either rounding is right
  Is 'F 0,0 0.33x0.5 | F 0.3[34],0 0.6[67]x0.5 | P 0,0.5 1x0.5' 'closing it shares its space among its row'
  Cmd 'tile=1'; BarDrag 0.5 0.02 1.5 0.03; Is 'untiled F 0,0 1x1' 'dropped on the strip at the top: only that one stays'
  Cmd 'dual'; Is 'untiled F 0,0 0.5x1 | F 0.5,0 0.5x1' 'the dual pane is two halves side by side'
  Cmd 'dual'; Full; Cmd 'snapright'; Is 'F 0,0 0.5x1 | P 0.5,0 0.5x1' 'the Snap right key'
  Check (!(Show-Log 'ERROR|xception' 5)) 'nothing went wrong in the log' (Show-Log 'ERROR|xception' 5)
}
