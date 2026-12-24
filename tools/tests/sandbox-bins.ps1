# In Windows Sandbox (it has one drive, and can't make virtual ones): the Sandbox's own bin folder with an odd owner, then
# swapped for a link to another folder; then C: nearly full while a folder with a link is copied.
. C:\Share\sandbox-lib.ps1
Stop-App; [void][Sh]::SHEmptyRecycleBinW([IntPtr]::Zero, $null, 7); Wipe C:\T\v; $c = 'C:\T\v'; [void][IO.Directory]::CreateDirectory("$c\outside"); Set-Content "$c\outside\keep.txt" 'kept'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
function Said { Get-Content C:\T\data\logs\*.log | Select-String 'Recycle Bin' | Select-Object -Last 2 | ForEach-Object Line }
function Press-Empty { Send '--pane-command', 'emptybin'; Start-Sleep 4; Send '--click', 'Empty Recycle Bin:DeleteYes'; Start-Sleep 5 }
Start-App; Send '::RecycleBin'; Start-Sleep 3
"--- our bin folder owned by someone else: Windows' engine, after FileHub's question"
Set-Content "$c\mine.txt" 'x'; [void][Sh]::Do(3, @("$c\mine.txt"), $null, 0x654)
$null = icacls $Bin /setowner '*S-1-5-19'; "owner now: $((Get-Acl -LiteralPath $Bin).Owner)"
Press-Empty; Said
Check ([Sh]::BinItems('C:\') -eq 0) "odd owner: emptied by Windows ($([Sh]::BinItems('C:\')) left; no 'Recycle Bin emptied' count of ours needed)"
$null = icacls $Bin /setowner "*$Sid"
"--- our bin folder is a link to another folder"
Set-Content "$c\outside\`$Rnotyours.txt" 'kept'; Set-Content "$c\outside\`$Inotyours.txt" 'kept'
Rename-Item -LiteralPath $Bin "$Sid.real"; cmd /c mklink /J "$Bin" "$c\outside" | Out-Null
"link made: $([bool]((Get-Item -LiteralPath $Bin -Force).Attributes -band [IO.FileAttributes]::ReparsePoint))"
Send '--pane-command', 'emptybin'; Start-Sleep 4; Send '--snap', 'Empty Recycle Bin', 'C:\Share\linked.png'; Start-Sleep 2
Check ((Get-Content "$c\outside\keep.txt") -eq 'kept' -and (Test-Path -LiteralPath "$c\outside\`$Rnotyours.txt") -and (Test-Path -LiteralPath "$c\outside\`$Inotyours.txt")) 'a bin folder that is a link: left alone, its target whole'
Said
Stop-App; cmd /c rmdir "$Bin" | Out-Null; Rename-Item -LiteralPath "$Bin.real" $Sid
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
