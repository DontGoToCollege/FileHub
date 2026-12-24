# Runs INSIDE the test PC: converting on a drive that fills up (N:, the small virtual disk full.ps1 uses). Needs FileHub-Library in C:\Test (its FFmpeg).
. C:\Test\guest.ps1
$env:FILEHUB_LIBRARY = 'C:\Test\FileHub-Library'; $ff = "$env:FILEHUB_LIBRARY\ffmpeg\ffmpeg.exe"
if (!(Test-Path N:\)) { 'select vdisk file=C:\Test\n.vhdx', 'attach vdisk' | Set-Content C:\Test\dp2.txt -Encoding ascii; [void](diskpart /s C:\Test\dp2.txt); Start-Sleep 2 }
$dir = 'N:\convert'; if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }; Remove-Item N:\late.tmp -ErrorAction SilentlyContinue; [void][IO.Directory]::CreateDirectory($dir)
& $ff -y -nostdin -v error -f lavfi -i 'mandelbrot=s=1200x900' -frames:v 1 -q:v 2 "$dir\p1.jpg"; foreach ($k in 2..12) { Copy-Item "$dir\p1.jpg" "$dir\p$k.jpg" }
& $ff -y -nostdin -v error -f lavfi -i 'sine=440:d=300' -c:a libmp3lame -b:a 64k "$dir\s.mp3"
& $ff -y -nostdin -v error -f lavfi -i 'testsrc2=s=640x360:r=25:d=30' -f lavfi -i 'sine=440:d=30' -c:v libopenh264 -b:v 1M -c:a aac "$dir\copied.mkv"
& $ff -y -nostdin -v error -f lavfi -i 'testsrc2=s=640x360:r=25:d=30' -c:v mpeg4 -b:v 1M "$dir\encoded.avi"
$names = (Get-ChildItem $dir).Name; $want = Hashes $dir
# room for a picture or two, and for no whole sound or video
$free = (New-Object IO.DriveInfo 'N').AvailableFreeSpace; $f = [IO.File]::Create('N:\late.tmp'); $f.SetLength([Math]::Max(0, $free - 2MB)); $f.Dispose()
$pictures = 1..12 | ForEach-Object { "$dir\p$_.jpg" }
foreach ($c in @('png', $pictures), @('webp', $pictures), @('wav', "$dir\s.mp3"), @('mp4', "$dir\copied.mkv"), @('mp4', "$dir\encoded.avi")) {
    $code = Run (@('--convert', $c[0]) + $c[1]); $rep = @(Get-Content C:\Test\data\convert-report.txt -Encoding UTF8)
    $made = @(Get-ChildItem $dir | Where-Object { $names -notcontains $_.Name }); $parts = @(Get-ChildItem $dir -Force -Filter *.fhpart).Count; $lost = Lost $want @($dir)
    $broken = 0; foreach ($m in $made) { & $ff -nostdin -v quiet -xerror -i $m.FullName -f null -; if ($LASTEXITCODE) { $broken++ } }
    "{0} {1}: exit {2} (1 wanted, webp may fit: 0), made {3} (broken {4}), temp files {5}, originals lost {6} | {7} | {8}" -f $(if (!$parts -and !$lost -and !$broken -and ($code -eq 0 -or ($rep -match 'The disk is full'))) { 'ok  ' } else { 'BAD ' }), $c[0], $code, $made.Count, $broken, $parts, $lost, $rep[0], @($rep -match '^left')[0]
    $made | Remove-Item -Force
}
Remove-Item N:\late.tmp, $dir -Recurse -Force
