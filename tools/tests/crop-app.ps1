# Cropping in the viewer, in background test mode: a JPEG with camera data, a PNG with see-through parts, a CMYK JPEG, an icon and a video; replaced or copied, sizes and leftovers checked; videos turned in crop mode (one with a rotation flag).
param([string]$S = "$env:TEMP\filehub-tests\crop-$PID", [string]$Library = "$(if ($env:TESTS_PROJECT) { $env:TESTS_PROJECT } else { "$PSScriptRoot\..\.." })\FileHub-Library")
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\preview-lib.ps1" -S $S -Library $Library
New-Item -ItemType Directory -Force $T | Out-Null
Add-Type -AssemblyName PresentationCore, WindowsBase
$rnd = New-Object Random 3; $px = New-Object byte[] (800 * 600 * 4); $rnd.NextBytes($px)
$src = [Windows.Media.Imaging.BitmapSource]::Create(800, 600, 96, 96, [Windows.Media.PixelFormats]::Bgra32, $null, $px, 3200)
function Save($enc, $pic, $file, $meta) { $enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($pic, $null, $meta, $null)); $o = [IO.File]::Create("$T\$file"); $enc.Save($o); $o.Dispose() }
$m = New-Object Windows.Media.Imaging.BitmapMetadata 'jpg'; $m.CameraManufacturer = 'CropCam'
Save (New-Object Windows.Media.Imaging.JpegBitmapEncoder) (New-Object Windows.Media.Imaging.FormatConvertedBitmap $src, ([Windows.Media.PixelFormats]::Bgr24), $null, 0) 'a.jpg' $m
Save (New-Object Windows.Media.Imaging.PngBitmapEncoder) $src 'b.png' $null
Save (New-Object Windows.Media.Imaging.JpegBitmapEncoder) (New-Object Windows.Media.Imaging.FormatConvertedBitmap $src, ([Windows.Media.PixelFormats]::Cmyk32), $null, 0) 'c.jpg' $null
& "$Library\ffmpeg\ffmpeg.exe" -y -nostdin -v error -f lavfi -i testsrc=s=256x256 -frames:v 1 "$T\d.ico"
& "$Library\ffmpeg\ffmpeg.exe" -y -nostdin -v error -f lavfi -i testsrc2=s=640x360:r=25:d=4 -c:v libopenh264 -b:v 1M "$T\e.mp4"
# red top left on black, so which way up a frame is can be read off; r.mp4 is the same picture flagged as a quarter turn anticlockwise
& "$Library\ffmpeg\ffmpeg.exe" -y -nostdin -v error -f lavfi -i "color=black:s=640x360:r=25:d=2,drawbox=x=0:y=0:w=200:h=100:color=red:t=fill" -c:v libopenh264 -b:v 1M "$T\f.mp4"
& "$Library\ffmpeg\ffmpeg.exe" -y -nostdin -v error -display_rotation 90 -i "$T\f.mp4" -c copy "$T\r.mp4"
function Px($f, $x, $y) {   # the colour of a stored pixel, whatever any rotation flag says
  & "$Library\ffmpeg\ffmpeg.exe" -y -nostdin -v error -noautorotate -i $f -frames:v 1 -vf "format=rgb24,crop=1:1:${x}:$y" -f rawvideo "$S\px.raw"
  $b = [IO.File]::ReadAllBytes("$S\px.raw"); if ($b[0] -gt 150 -and $b[1] -lt 100) { 'red' } elseif ($b[0] -lt 80) { 'black' } else { "$b" } }
function Flag($f) { "$(& "$Library\ffmpeg\ffprobe.exe" -v error -select_streams v:0 -show_entries stream_side_data=rotation:stream_tags=rotate -of csv=p=0 $f)".Trim(' ,') }
function Open-Crop($name) { Send "--viewer select `"$name`""; Wait-Until { Send '--viewer crop start'; "$(Show-Log 'Test viewer crop start:' 1)" -notmatch 'not cropping' } "cropping $name" 30 }
function Size($f) { & "$Library\ffmpeg\ffprobe.exe" -v error -select_streams v:0 -show_entries stream=width,height -of csv=p=0 $f }
Test-App 10 {
New-Data @{ Explorer = @{ ShowPreviewPane = $true } }; Start-Copy; Send "`"$T`""
$hash = @{}; Get-ChildItem $T -File | ForEach-Object { $hash[$_.Name] = (Get-FileHash $_.FullName).Hash }
foreach ($c in @('a.jpg', 0), @('b.png', 0), @('c.jpg', 1), @('d.ico', 1), @('e.mp4', 1)) {
  $n = @(Get-ChildItem $T -File).Name
  Send "--viewer select `"$($c[0])`""
  Wait-Until { Send '--viewer crop start'; "$(Show-Log 'Test viewer crop start:' 1)" -notmatch 'not cropping' } "cropping $($c[0])" 30
  Send '--viewer crop box=20,20,120,100'; Send "--viewer crop copy=$($c[1])"; Send '--viewer crop save'
  $done = { if ($c[1]) { @(Get-ChildItem $T -File | Where-Object { $n -notcontains $_.Name -and $_.Name -notmatch 'fhpart|tmp|~' }).Count } else { (Get-FileHash "$T\$($c[0])" -ErrorAction SilentlyContinue).Hash -notin $null, $hash[$c[0]] } }
  [void](Wait-Until $done "the crop of $($c[0])" 30 -Try); Wait-Quiet
  $new = @(Get-ChildItem $T -File | Where-Object { $n -notcontains $_.Name }); $same = (Get-FileHash "$T\$($c[0])").Hash -eq $hash[$c[0]]
  "$($c[0]) copy=$($c[1]): original $(if ($same) { 'untouched' } else { 'replaced' }), size now $(Size "$T\$($c[0])"); new: $(($new | ForEach-Object { "$($_.Name) $(Size $_.FullName)" }) -join '; ')"
  Check $(if ($c[1]) { $same -and $new.Count -eq 1 -and (Size $new[0].FullName) -eq '120,100' } else { !$same -and !$new -and (Size "$T\$($c[0])") -eq '120,100' }) "$($c[0]) cropped to 120,100"
}
# a full turn and no box: nothing to save
$was = (Get-FileHash "$T\f.mp4").Hash; $n = @(Get-ChildItem $T -File).Name
Open-Crop 'f.mp4'; foreach ($i in 1..4) { Send '--viewer crop turn=90' }; Send '--viewer crop copy=0'; Send '--viewer crop save'; Wait-Quiet
Check ("$(Show-Log 'Test viewer crop save:' 1)" -match 'not cropping' -and (Get-FileHash "$T\f.mp4").Hash -eq $was -and !@(Get-ChildItem $T -File | Where-Object { $n -notcontains $_.Name })) 'a full turn with a full box saves nothing'
# turned with no crop, replaced
Open-Crop 'f.mp4'; Send '--viewer crop turn=90'; Send '--viewer crop copy=0'
if ($env:CROP_SNAP) { Wait-Quiet; Send "--snap `"$(Split-Path $T -Leaf)`" `"$env:CROP_SNAP`""; Wait-Quiet }
Send '--viewer crop save'
[void](Wait-Until { (Get-FileHash "$T\f.mp4" -ErrorAction SilentlyContinue).Hash -notin $null, $was } 'the turned video' 30 -Try); Wait-Quiet
$got = "size $(Size "$T\f.mp4"), top right $(Px "$T\f.mp4" 340 20), top left $(Px "$T\f.mp4" 20 20), flag '$(Flag "$T\f.mp4")'"
Check ($got -eq "size 360,640, top right red, top left black, flag ''") 'turned right, no crop' $got
# a flagged video (shown 360x640, red bottom left), turned back and cropped to its top left, as a copy
$n = @(Get-ChildItem $T -File).Name; $flag = Flag "$T\r.mp4"
Open-Crop 'r.mp4'; Send '--viewer crop turn=90'; Send '--viewer crop box=0,0,320,180'; Send '--viewer crop copy=1'; Send '--viewer crop save'
$new = { Get-ChildItem $T -File | Where-Object { $n -notcontains $_.Name -and $_.Name -notmatch 'fhpart|tmp|~' } }
[void](Wait-Until { & $new } 'the turned copy' 30 -Try); Wait-Quiet
$c = "$((& $new).FullName)"
$got = if ($c) { "flagged $flag, size $(Size $c), top left $(Px $c 20 20), bottom right $(Px $c 300 160), flag '$(Flag $c)'" } else { 'no copy' }
Check ($got -eq "flagged 90, size 320,180, top left red, bottom right black, flag ''") 'a flagged video turned and cropped comes out upright' $got
Check (Select-String -Path "$T\a.jpg" -Pattern 'CropCam' -Quiet) 'camera data kept'
Check (!@(Get-ChildItem $T -Force | Where-Object { $_.Name -match 'fhpart|tmp|~' }).Count) 'no temporary files left'
Show-Log 'ERR|Exception|crop' 12
}
