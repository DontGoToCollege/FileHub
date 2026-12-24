# Cropping in the viewer, in background test mode: a JPEG with camera data, a PNG with see-through parts, a CMYK JPEG, an icon and a video; replaced or copied, sizes and leftovers checked.
param([string]$S = "$env:TEMP\filehub-tests\crop-$PID", [string]$Library = "$PSScriptRoot\..\..\FileHub-Library")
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
function Size($f) { & "$Library\ffmpeg\ffprobe.exe" -v error -select_streams v:0 -show_entries stream=width,height -of csv=p=0 $f }
Test-App 7 {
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
Check (Select-String -Path "$T\a.jpg" -Pattern 'CropCam' -Quiet) 'camera data kept'
Check (!@(Get-ChildItem $T -Force | Where-Object { $_.Name -match 'fhpart|tmp|~' }).Count) 'no temporary files left'
Show-Log 'ERR|Exception|crop' 12
}
