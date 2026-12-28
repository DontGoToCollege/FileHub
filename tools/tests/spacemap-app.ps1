# The space map: the side list, blocks coloured by file type, Ctrl+L to type a folder, Back and Up.
# Keys on the blocks (arrows, Enter, Backspace) are in keys-global-app.ps1. Not here: the drive cards (a test index holds one folder, no whole drive).
# -Bad gives the files no known type, to show the colour check notices blocks that aren't coloured by type.
param([switch]$Bad)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\lib.ps1" -Name spacemap
Clear-Test
New-Data @{ Index = @{ GetLibrary = $false } }
$G = "$T\stuff"
$ext = if ($Bad) { 'qqq', 'qqq', 'qqq' } else { 'mp4', 'jpg', 'zip' }
foreach ($f in @("Movies\big.$($ext[0])", 4000000), @("Photos\p.$($ext[1])", 2000000), @("a.$($ext[2])", 1000000)) {
  [void][IO.Directory]::CreateDirectory((Split-Path "$G\$($f[0])")); [IO.File]::WriteAllBytes("$G\$($f[0])", (New-Object byte[] $f[1]))
}
Add-Type -AssemblyName PresentationCore, WindowsBase
# the map's folder changed: how often it has been shown
function Shows([string]$folder) { @(Log | Select-String "Test space map: $([regex]::Escape($folder))$").Count }
function Goes([string]$folder, [scriptblock]$do, [string]$what) {
  $n = Shows $folder; . $do
  Check (Wait-Until { (Shows $folder) -gt $n } $what 8 -Try) $what (Show-Log 'space map' 3)
}
function Rows { "$(Log | Select-String 'Test space map made' | Select-Object -Last 1)" -replace '^.*blocks, (\d+) rows.*$', '$1' }
# pixels of one type's colour, at any shading: the same share of red, green and blue
function Count-Colour($px, [int]$rgb) {
  $r = ($rgb -shr 16) -band 255; $g = ($rgb -shr 8) -band 255; $b = $rgb -band 255; $m = [Math]::Max($r, [Math]::Max($g, $b))
  $n = 0
  for ($i = 0; $i -lt $px.Length; $i += 16) {   # every 4th pixel
    $top = [Math]::Max($px[$i], [Math]::Max($px[$i + 1], $px[$i + 2])); if ($top -lt 60) { continue }
    if ([Math]::Abs($px[$i + 2] / $top - $r / $m) -lt 0.05 -and [Math]::Abs($px[$i + 1] / $top - $g / $m) -lt 0.05 -and [Math]::Abs($px[$i] / $top - $b / $m) -lt 0.05) { $n++ }
  }
  $n
}

Test-App 7 {
  Start-Copy; Send "`"$G`""
  Goes $G { Send "--spacemap `"$G`"" } 'the space map opens on the folder'
  Check ((Rows) -eq '3') 'the side list: both folders and the file' (Rows)
  Send "--snap `"Space map`" `"$S\map.png`""; Wait-Until { Test-Path "$S\map.png" } 'the picture of the window'
  $f = [Windows.Media.Imaging.BitmapFrame]::Create([Uri]"$S\map.png", 'None', 'OnLoad'); $px = New-Object byte[] ($f.PixelWidth * $f.PixelHeight * 4); $f.CopyPixels($px, $f.PixelWidth * 4, 0)
  $video = Count-Colour $px 0x8E4EC6; $picture = Count-Colour $px 0x30A46C; $archive = Count-Colour $px 0xA07553
  # a legend swatch is a few dozen samples; a block is thousands
  Check ($video -gt 2000 -and $picture -gt 1000 -and $archive -gt 500) 'the blocks are coloured by type' "video $video, picture $picture, archive $archive"
  Send '--focus "Space map:window"' -Log 'Test focus Space map:window' -Seconds 8 | Out-Null
  Goes "$G\Movies" { Send '--press Ctrl+L' -Log 'Test press Ctrl+L:' -Seconds 8 | Out-Null; Send "--set-text `"Space map:PathBox`" `"$G\Movies`""; Send '--press Enter' } 'Ctrl+L, a typed path and Enter go there'
  Check ((Rows) -eq '1') 'and the list follows' (Rows)
  Goes $G { Send '--click "Space map:BackButton"' } 'Back'
  Send '--press Ctrl+L' -Log 'Test press Ctrl+L:' -Seconds 8 | Out-Null; Send "--set-text `"Space map:PathBox`" `"$G\Photos`""; Send '--press Enter'
  Goes $G { Send '--click "Space map:UpButton"' } 'Up'
}
'SPACE MAP: 0 bad'
