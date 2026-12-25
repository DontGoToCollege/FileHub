# In Windows Sandbox: C: nearly full (and then filling up) while FileHub copies a folder with a link: no half file, nothing replaced.
if (!(Test-Path C:\Share\sandbox-lib.ps1)) { throw 'Sandbox or test PC only' }   # a failed dot-source would carry on, on this PC
. C:\Share\sandbox-lib.ps1
Stop-App; Wipe C:\T\v; $c = 'C:\T\v'; [void][IO.Directory]::CreateDirectory("$c\outside"); Set-Content "$c\outside\keep.txt" 'kept'
"--- C: nearly full (8 MB free), 20 MB to copy, a link inside"
Tree "$c\big" 40 512KB 4; cmd /c mklink /J "$c\big\f1\j" "$c\outside" | Out-Null; [void][IO.Directory]::CreateDirectory("$c\to"); Set-Content "$c\to\mine.txt" 'mine'
$null = fsutil file createnew "$c\filler" ([IO.DriveInfo]::new('C').AvailableFreeSpace - 8MB)
[void](Run-Wait @('--filework', 'copy', "$c\to", 'skip', "$c\big"))
$half = @(Get-ChildItem "$c\to\big" -Recurse -File -Force -ErrorAction SilentlyContinue | Where-Object { $_.Length -ne 512KB }).Count
$head = Get-Content C:\T\work\filework-report.txt
Check ($half -eq 0 -and (Get-Content "$c\to\mine.txt") -eq 'mine' -and $head[0] -notmatch '^OK') "full drive: half files $half; $($head[0]); $($head[-1])"
"--- the drive fills up during the copy"
Remove-Item "$c\filler"; Wipe "$c\to\big"; Tree "$c\fit" 16 512KB 2
$null = fsutil file createnew "$c\filler" ([IO.DriveInfo]::new('C').AvailableFreeSpace - 40MB)
$job = Start-Job { param($f) Start-Sleep -Milliseconds 100; while ($true) { $free = [IO.DriveInfo]::new('C').AvailableFreeSpace; if ($free -lt 1MB) { break }; $null = fsutil file createnew "$f$([Guid]::NewGuid().ToString('N'))" ([Math]::Min($free - 512KB, 4MB)) } } -ArgumentList "$c\more"
Start-Sleep -Milliseconds 900
[void](Run-Wait @('--filework', 'copy', "$c\to", 'skip', "$c\fit"))
$job | Wait-Job -Timeout 20 | Out-Null; $job | Remove-Job -Force
$made = @(Get-ChildItem "$c\to\fit" -Recurse -File -Force -ErrorAction SilentlyContinue)
Check (@($made | Where-Object { $_.Length -ne 512KB }).Count -eq 0 -and (Get-Content "$c\to\mine.txt") -eq 'mine') "filled by another program: $($made.Count) of 16 whole files, half ones $(@($made | Where-Object { $_.Length -ne 512KB }).Count); $(Get-Content C:\T\work\filework-report.txt -TotalCount 1)"
Remove-Item "$c\filler", "$c\more*" -Force
