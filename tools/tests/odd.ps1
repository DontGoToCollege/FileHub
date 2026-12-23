. C:\Test\guest.ps1
$bad = 0
function Say($name, $ok, $more) { if (!$ok) { $script:bad++ }; "{0} {1}: {2}" -f $(if ($ok) { 'ok  ' } else { 'FAIL' }), $name, $more }
# many files, mixed sizes
Clear-All; New-Tree C:\Test\src 3000 4; $want = Hashes 'C:\Test\src'
$code = Run @('--filework', 'move', "$other\dst", 'skip', 'C:\Test\src'); $have = Hashes "$other\dst"
Say 'move 3,000 files' ($code -eq 0 -and !(Test-Path C:\Test\src) -and @($want.Keys | Where-Object { !$have[$_] }).Count -eq 0) ((Report) -split "`r`n")[0]
Say 'read-only and hidden kept' ((Get-Item "$other\dst\src\read only.txt").IsReadOnly -and (Get-Item "$other\dst\src\hidden.txt" -Force).Attributes -match 'Hidden') ''
# a file held open by another program
Clear-All; New-Tree C:\Test\src 12 1; $want = Hashes 'C:\Test\src'; $lock = [IO.File]::Open('C:\Test\src\a\file 0.bin', 'Open', 'ReadWrite', 'None')
$code = Run @('--filework', 'move', "$other\dst", 'skip', 'C:\Test\src'); $lock.Dispose()
Say 'file in use' ((Lost $want @('C:\Test\src', "$other\dst")) -eq 0 -and (Test-Path 'C:\Test\src\a\file 0.bin') -and $code -ne 0) (((Report) -split "`r`n" | Select-Object -Skip 3 -First 3) -join ' | ')
# replacing a file that is held open
Clear-All; [void][IO.Directory]::CreateDirectory('C:\Test\src'); [void][IO.Directory]::CreateDirectory("$other\dst"); [IO.File]::WriteAllText('C:\Test\src\x.txt', 'new'); [IO.File]::WriteAllText("$other\dst\x.txt", 'old')
$lock = [IO.File]::Open("$other\dst\x.txt", 'Open', 'Read', 'Read'); $code = Run @('--filework', 'move', "$other\dst", 'replace', 'C:\Test\src\x.txt'); $lock.Dispose()
Say 'replace a file in use' ([IO.File]::ReadAllText("$other\dst\x.txt") -eq 'old' -and [IO.File]::ReadAllText('C:\Test\src\x.txt') -eq 'new') "exit $code"
# small extra disks: NTFS that fills up halfway, and FAT32
$dp = 'create vdisk file=C:\Test\n.vhdx maximum=64 type=expandable', 'attach vdisk', 'create partition primary', 'format fs=ntfs quick', 'assign letter=N', 'create vdisk file=C:\Test\f.vhdx maximum=200 type=expandable', 'attach vdisk', 'create partition primary', 'format fs=fat32 quick', 'assign letter=O'
$dp | Set-Content C:\Test\dp.txt -Encoding ascii; [void](diskpart /s C:\Test\dp.txt); Start-Sleep 2
"small disks: N $([math]::Round((Get-PSDrive N).Free/1MB)) MB free, O $([math]::Round((Get-PSDrive O).Free/1MB)) MB free"
Clear-All; [void][IO.Directory]::CreateDirectory('C:\Test\src'); $r = New-Object Random 3
for ($i = 0; $i -lt 9000; $i++) { $b = New-Object byte[] 1100; $r.NextBytes($b); [IO.File]::WriteAllBytes("C:\Test\src\s$i.bin", $b) }   # 10 MB of bytes, 36 MB on the disk
$fill = New-Object byte[] 1MB; while ((Get-PSDrive N).Free -gt 20MB) { $f = [IO.File]::Create("N:\fill$(Get-Random).tmp"); for ($k = 0; $k -lt 4; $k++) { $f.Write($fill, 0, 1MB) }; $f.Dispose() }
$want = Hashes 'C:\Test\src'; $code = Run @('--filework', 'move', 'N:\dst', 'skip', 'C:\Test\src')
Say 'drive full halfway' ($code -ne 0 -and (Lost $want @('C:\Test\src', 'N:\dst')) -eq 0 -and @(Get-ChildItem C:\Test\src).Count -eq 9000 -and @(Get-ChildItem N:\dst -Recurse -Filter *.fhpart).Count -eq 0) (((Report) -split "`r`n" | Select-Object -First 4) -join ' | ')
Clear-All; New-Tree C:\Test\src 12 9; $want = Hashes 'C:\Test\src'; $code = Run @('--filework', 'move', 'N:\dst2', 'skip', 'C:\Test\src')
Say 'no room from the start' ($code -ne 0 -and (Lost $want @('C:\Test\src')) -eq 0) (((Report) -split "`r`n" | Select-Object -First 1 -Skip 3) -join '')
Clear-All; New-Tree C:\Test\src 30 1; $want = Hashes 'C:\Test\src'; $code = Run @('--filework', 'move', 'O:\dst', 'skip', 'C:\Test\src'); $have = Hashes 'O:\dst'
Say 'move to FAT32' ($code -eq 0 -and !(Test-Path C:\Test\src) -and @($want.Keys | Where-Object { !$have[$_] }).Count -eq 0) "exit $code"
Clear-All; [void][IO.Directory]::CreateDirectory('C:\Test\src'); [IO.File]::WriteAllText('C:\Test\src\s.txt', 'main'); Set-Content 'C:\Test\src\s.txt' -Stream notes -Value 'extra'
$code = Run @('--filework', 'move', 'O:\dst3', 'skip', 'C:\Test\src')
Say 'extra data FAT32 cannot hold' ($code -ne 0 -and (Get-Content 'C:\Test\src\s.txt' -Stream notes) -eq 'extra') "exit $code"
$want = Hashes 'O:\dst'; $code = Run @('--filework', 'move', "$other\dst", 'skip', 'O:\dst'); $have = Hashes "$other\dst"
Say 'move from FAT32' (@($want.Keys | Where-Object { !$have[$_] }).Count -eq 0) "exit $code, for good: $(((Report) -split "`r`n")[1])"
"ODD: $bad bad"
