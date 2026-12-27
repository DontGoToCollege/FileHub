# Camera RAW in the picture viewer (background test mode): made-up files of each shape with a small and a large JPEG inside, one turned, one broken,
# one looping. Sizes, orientation, 100%, stepping, the quick preview, a slideshow over them, a sleeping drive; crop and convert never touch the RAW.
param([string]$Library = "$PSScriptRoot\..\..\FileHub-Library")
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\lib.ps1" -Name raw -Library (Resolve-Path -LiteralPath $Library).ProviderPath   # (a path that leads nowhere would make the copy download its tools)
Clear-Test
New-Data @{ Explorer = @{ ShowPreviewPane = $true } }
Add-Type -AssemblyName PresentationCore, WindowsBase
# left half red, right half blue
function Jpeg([int]$w, [int]$h) {
  $row = New-Object byte[] ($w * 3); for ($x = 0; $x -lt $w; $x++) { if ($x * 2 -lt $w) { $row[$x * 3 + 2] = 255 } else { $row[$x * 3] = 255 } }
  $px = New-Object byte[] ($row.Length * $h); for ($y = 0; $y -lt $h; $y++) { [Buffer]::BlockCopy($row, 0, $px, $y * $row.Length, $row.Length) }
  $enc = New-Object Windows.Media.Imaging.JpegBitmapEncoder; $enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create([Windows.Media.Imaging.BitmapSource]::Create($w, $h, 96, 96, [Windows.Media.PixelFormats]::Bgr24, $null, $px, $row.Length)))
  $m = New-Object IO.MemoryStream; $enc.Save($m); , $m.ToArray()
}
$small = Jpeg 640 426; $large = Jpeg 3000 2000
function Le([int]$n, [long]$v) { [BitConverter]::GetBytes($v)[0..($n - 1)] }
function Be([int]$n, [long]$v) { $b = [BitConverter]::GetBytes($v)[0..($n - 1)]; [Array]::Reverse($b); $b }
function Ifd([long]$next, [object[]]$entries) { (Le 2 $entries.Count) + ($entries | ForEach-Object { (Le 2 $_[0]) + (Le 2 $_[1]) + (Le 4 $_[2]) + (Le 4 $_[3]) }) + (Le 4 $next) }
function Box([string]$type, [byte[]]$in) { (Be 4 ($in.Length + 8)) + [Text.Encoding]::ASCII.GetBytes($type) + $in }
function Put([string]$name, [int]$length, [object[]]$parts) { $b = New-Object byte[] $length; foreach ($p in $parts) { ([byte[]]$p[1]).CopyTo($b, [int]$p[0]) }; [IO.File]::WriteAllBytes("$T\$name", $b) }
function Tif([int]$magic) { [byte[]](0x49, 0x49) + (Le 2 $magic) + (Le 4 8) }
$at = 1000 + $small.Length; $all = $at + $large.Length
function Nef([string]$name, [int]$turn) { Put $name $all @(@(0, (Tif 42)), @(8, (Ifd 0 @(@(0x112, 3, 1, $turn), @(0x201, 4, 1, 1000), @(0x202, 4, 1, $small.Length), @(0x14A, 4, 1, 300)))), @(300, (Ifd 0 (, @(0x103, 3, 1, 6) + , @(0x111, 4, 1, $at) + , @(0x117, 4, 1, $large.Length)))), @(1000, $small), @($at, $large)) }
Nef 'a.nef' 1; Nef 'b turned.cr2' 6
$info = [byte[]](0x85, 0xC0, 0xB6, 0x87, 0x82, 0x0F, 0x11, 0xE0, 0x81, 0x11, 0xF4, 0xCE, 0x46, 0x2B, 0x6A, 0x48)
$stbl = Box 'stbl' ((Box 'stsz' ((Be 4 0) + (Be 4 0) + (Be 4 1) + (Be 4 $large.Length))) + (Box 'co64' ((Be 4 0) + (Be 4 1) + (Be 8 $at))))
$moov = Box 'moov' ((Box 'uuid' ($info + (Box 'CMT1' ((Tif 42) + (Ifd 0 (, @(0x112, 3, 1, 8))))))) + (Box 'trak' (Box 'mdia' (Box 'minf' $stbl))))
Put 'c.cr3' $all @(@(0, (Box 'ftyp' ([Text.Encoding]::ASCII.GetBytes('crx ') + (Be 4 1)))), @(16, $moov), @($at, $large))
Put 'd.raf' $all @(@(0, [Text.Encoding]::ASCII.GetBytes('FUJIFILMCCD-RAW 0201')), @(84, ((Be 4 $at) + (Be 4 $large.Length))), @($at, $large))
Put 'e.rw2' $all @(@(0, (Tif 0x55)), @(8, (Ifd 0 @(@(0x112, 3, 1, 1), @(0x2E, 7, $large.Length, $at)))), @($at, $large))
Put 'f broken.nef' 5000 @(@(0, (Tif 42)), @(8, (Ifd 4000000000 @(@(0x201, 4, 1, 4500), @(0x202, 4, 1, 900000), @(0x14A, 4, 60000, 4990)))))
Put 'g loop.dng' 5000 @(@(0, (Tif 42)), @(8, (Ifd 8 @(@(0x14A, 4, 1, 8), @(0x8769, 4, 1, 8)))))
[IO.File]::WriteAllBytes("$T\h.jpg", $large)
$raws = Get-ChildItem $T -File; $hash = @{}; $raws | ForEach-Object { $hash[$_.Name] = (Get-FileHash -LiteralPath $_.FullName).Hash }
function State { Remove-Item "$S\state.json" -ErrorAction SilentlyContinue; Send "--viewer-state `"$S\state.json`""; Wait-Until { Test-Path "$S\state.json" } 'the viewer state'; Get-Content "$S\state.json" -Raw | ConvertFrom-Json }
# the state once the file is on show and nothing is being decoded any more
function Shown([string]$name) { $script:st = $null; [void](Wait-Until { $now = State; $script:st = $now; $now.shown -and (Split-Path $now.shown -Leaf) -eq $name -and $now.pendingDecodes -eq 0 -and $now.stage -in 'sharp', 'full', 'placeholder', 'none', 'asleep' } $name 20 -Try); $script:st }

function Shows { @(Log | Select-String 'Slideshow: shows ' -SimpleMatch | ForEach-Object { $_.Line -replace '^.*Slideshow: shows ', '' }) }

Test-App 20 {
  Start-Copy; Send "`"$T`""
  foreach ($c in @('a.nef', '3000x2000'), @('b turned.cr2', '2000x3000'), @('c.cr3', '2000x3000'), @('d.raf', '3000x2000'), @('e.rw2', '3000x2000')) {
    Send "--viewer select `"$($c[0])`""; $st = Shown $c[0]
    Check ($st.stage -eq 'sharp' -and $st.trueSize -eq $c[1]) "$($c[0]): sharp, $($c[1])" "$($st.stage) $($st.trueSize) $($st.error)"
    "    sharp after $($st.sharpMs) ms"
    if ($c[0] -eq 'b turned.cr2') {   # turned right: the red half on top
      Send "--snap t `"$S\turned.png`""; Wait-Until { Test-Path "$S\turned.png" } 'the picture of the window'
      $f = [Windows.Media.Imaging.BitmapFrame]::Create([Uri]"$S\turned.png", 'None', 'OnLoad'); $px = New-Object byte[] ($f.PixelWidth * $f.PixelHeight * 4); $f.CopyPixels($px, $f.PixelWidth * 4, 0)
      $red = @(); $blue = @(); for ($y = 0; $y -lt $f.PixelHeight; $y += 4) { for ($x = 0; $x -lt $f.PixelWidth; $x += 8) { $i = ($y * $f.PixelWidth + $x) * 4; if ($px[$i + 2] -gt 240 -and $px[$i] -lt 20 -and $px[$i + 1] -lt 20) { $red += $y } elseif ($px[$i] -gt 240 -and $px[$i + 2] -lt 20 -and $px[$i + 1] -lt 20) { $blue += $y } } }
      Check ($red.Count -gt 50 -and $blue.Count -gt 50 -and ($red | Measure-Object -Maximum).Maximum -le ($blue | Measure-Object -Minimum).Minimum) 'turned the right way round' "red $($red.Count), blue $($blue.Count)"
    }
  }
  foreach ($n in 'f broken.nef', 'g loop.dng') { Send "--viewer select `"$n`""; $st = Shown $n; Check ($st.stage -in 'placeholder', 'none' -and !$st.error) "$n falls back to the stored thumbnail" "$($st.stage) $($st.error)" }
  Send '--viewer select a.nef'; $st = Shown 'a.nef'
  Check ($st.prefetchCount -ge 2) 'its neighbour is read ahead' $st.prefetchCount
  Send '--viewer full'; Send '--viewer actual'; [void](Wait-Until { (State).decodedSize -eq '3000x2000' } 'every pixel' 15 -Try); $st = State
  Check ($st.decodedSize -eq '3000x2000' -and $st.zoom -eq 100) '100% shows every pixel' "$($st.decodedSize) $($st.zoom)"
  Send '--viewer next'; $st = Shown 'b turned.cr2'; Check ($st.stage -eq 'sharp' -and $st.trueSize -eq '2000x3000') 'next: the RAW after it' "$($st.shown) $($st.stage)"
  Send '--viewer split'
  Send '--viewer select c.cr3'; Send '--viewer key Space list'
  [void](Wait-Until { $script:q = (State).quickPreview.cards[0]; $q.stage -eq 'sharp' } 'the quick preview' 15 -Try)
  Check ($q.stage -eq 'sharp' -and $q.trueSize -eq '2000x3000') 'the quick preview shows it too' "$($q.stage) $($q.trueSize)"
  Send '--viewer key Esc list'
  # the slideshow over them: each at full size, the two without a picture don't stop it
  Send '--viewer split'; Send '--viewer select h.jpg'; [void](Shown 'h.jpg')
  Send '--viewer slideshow time=1.5'; Send '--viewer slideshow start'
  [void](Wait-Until { @(Shows).Count -ge 1 } 'a.nef' 20 -Try)
  Send '--viewer key Space viewer' -Log 'Test viewer key Space' | Out-Null
  $st = State
  Check ((Split-Path $st.shown -Leaf) -eq 'a.nef' -and $st.stage -eq 'sharp' -and $st.trueSize -eq '3000x2000' -and $st.state -eq 'Fullscreen') 'the slideshow shows a RAW at full size' "$($st.shown) $($st.stage) $($st.trueSize) $($st.state)"
  Send '--viewer key Right viewer' -Log 'Test viewer key Right' | Out-Null; $st = Shown 'b turned.cr2'
  Check ($st.stage -eq 'sharp' -and $st.trueSize -eq '2000x3000') 'and a turned one' "$($st.shown) $($st.stage) $($st.trueSize)"
  Send '--viewer slideshow time=0.5'; Send '--viewer key Space viewer' -Log 'Test viewer key Space' | Out-Null
  [void](Wait-Until { @(Shows).Count -ge 9 } 'round again' 40 -Try)
  $seen = (@(Shows) | Select-Object -First 9) -join ','
  Check ($seen -eq 'a.nef,b turned.cr2,c.cr3,d.raf,e.rw2,f broken.nef,g loop.dng,h.jpg,a.nef') 'one after another and round again, past the RAWs without a picture' $seen
  Send '--viewer key Esc viewer' -Log 'Test viewer key Esc' | Out-Null
  Check (!(Log | Select-String 'ERR|Exception')) 'no errors in the log' (Show-Log 'ERR|Exception' 2)
  # crop takes the large JPEG's pixels (900x900 don't fit in the small one). Convert gets one that Windows reads as a TIFF: without a RAW codec
  # that could be a small preview, so it's refused. The RAWs stay as they are
  $enc = New-Object Windows.Media.Imaging.TiffBitmapEncoder; $m = New-Object IO.MemoryStream (, $small); $enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($m, 'None', 'OnLoad')); $o = [IO.File]::Create("$T\i.dng"); $enc.Save($o); $o.Dispose()
  $raws = Get-ChildItem $T -File; $hash['i.dng'] = (Get-FileHash -LiteralPath "$T\i.dng").Hash
  Send '--viewer select a.nef'; [void](Shown 'a.nef')
  Send '--viewer crop start'; $opened = Wait-Until { (State).crop } 'a crop to open' 10 -Try
  Send '--viewer crop box=1000,500,900,900'; Send '--viewer crop copy=0'; Send '--viewer crop save'; Send '--viewer crop cancel'
  [void](Wait-Until { $script:made = @(Get-ChildItem $T -File | Where-Object { $_.Name -notin $raws.Name -and $_.Name -notlike '*.cropping-*' }); $script:made } 'the copy' 20 -Try)
  $size = if ($made.Count -eq 1) { $f = [Windows.Media.Imaging.BitmapFrame]::Create([Uri]$made[0].FullName, 'None', 'OnLoad'); "$($f.PixelWidth)x$($f.PixelHeight)" }
  Check ($opened -and $size -eq '900x900') 'a crop opened and was saved as a copy, at full size' "$size $(Show-Log 'crop' 4)"; "    crop opened: $opened, new files: $($made.Name) $size"
  Send "--pane-files convert `"$T\i.dng`" jpg" 'Test pane files convert' -Seconds 60
  Check ((Log | Select-String "i.dng: Windows can't read this camera's RAW files" -SimpleMatch) -and @(Get-ChildItem $T -File).Count -eq $raws.Count + 1) 'converting one without a RAW codec is refused, not made from a small preview' (Show-Log 'onvert' 3)
  Check (!@($raws | Where-Object { (Get-FileHash -LiteralPath $_.FullName).Hash -ne $hash[$_.Name] })) 'crop and convert leave the RAW as it is'
  Stop-Copy
  # a sleeping drive: only looked at when asked
  Start-Copy '--test-asleep', $T[0]; Send "`"$T`""; Send '--viewer select a.nef'; $st = Shown 'a.nef'
  Check ($st.stage -eq 'asleep') 'on a sleeping drive it waits for View' $st.stage
}
'RAW: 0 bad'
