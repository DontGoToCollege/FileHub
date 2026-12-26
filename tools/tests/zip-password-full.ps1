# Runs INSIDE the test PC: protected archives made and opened on a drive that fills up (N:, the small virtual disk full.ps1 uses). Needs FileHub-Library in C:\Test (its 7-Zip).
. C:\Test\guest.ps1
$env:FILEHUB_LIBRARY = 'C:\Test\FileHub-Library'; $env:FILEHUB_TEST_PASSWORD = 'full "drive" 7'
if (!(Test-Path "$env:FILEHUB_LIBRARY\7zip\7z.exe")) { 'ZIP PASSWORD FULL: never ran, there is no 7-Zip in C:\Test\FileHub-Library'; exit 1 }
if (!(Test-Path N:\)) { 'select vdisk file=C:\Test\n.vhdx', 'attach vdisk' | Set-Content C:\Test\dp2.txt -Encoding ascii; [void](diskpart /s C:\Test\dp2.txt); Start-Sleep 2 }
$bad = 0; $src = 'C:\Test\zipsrc'; $dir = 'N:\zippassword'
foreach ($p in $src, $dir) { if (Test-Path $p) { Remove-Item $p -Recurse -Force } }; Remove-Item N:\late.tmp -ErrorAction SilentlyContinue
[void][IO.Directory]::CreateDirectory($src); [void][IO.Directory]::CreateDirectory($dir)
$r = New-Object Random 5; for ($i = 0; $i -lt 20; $i++) { $b = New-Object byte[] 1MB; $r.NextBytes($b); [IO.File]::WriteAllBytes("$src\f$i.bin", $b) }
$want = Hashes $src
function Fill([long]$leave) { $f = [IO.File]::Create('N:\late.tmp'); $f.SetLength([Math]::Max(0, (New-Object IO.DriveInfo 'N').AvailableFreeSpace - $leave)); $f.Dispose() }
function Say([string]$what, $code, [bool]$ok) { if (!$ok) { $script:bad++ }; "{0} {1}: exit {2} | {3}" -f $(if ($ok) { 'ok  ' } else { 'BAD ' }), $what, $code, ((Get-Content C:\Test\data\zip-report.txt -Encoding UTF8 -TotalCount 2) -join ' | ') }
# making one: no room for all of it, and the names are taken
foreach ($ext in 'zip', '7z') {
    [IO.File]::WriteAllText("$dir\made.$ext", 'old'); Fill 8MB
    $code = Run @('--zip', 'make', "$dir\made.$ext", $src)
    Say "make .$ext" $code ($code -eq 1 -and @(Get-ChildItem $dir -Force).Count -eq 1 -and [IO.File]::ReadAllText("$dir\made.$ext") -eq 'old' -and !(Lost $want @($src)))
    Remove-Item N:\late.tmp, "$dir\made.$ext"
}
# opening one: another program eats the room as soon as the folder is made
$code = Run @('--zip', 'make', 'C:\Test\locked.zip', $src); $zip = (Get-Content C:\Test\data\zip-report.txt -Encoding UTF8 -TotalCount 1) -replace '^OK (.*) in \d+ ms.*$', '$1'
Say 'made to open' $code ($code -eq 0 -and (Test-Path $zip))
$eat = Start-Job { while (!(Test-Path N:\zippassword\out)) { Start-Sleep -Milliseconds 2 }; $f = [IO.File]::Create('N:\late.tmp'); $n = ([IO.DriveInfo]'N:').AvailableFreeSpace - 1MB; while ($n -gt 0) { try { $f.SetLength($n); break } catch { $n -= 1MB } }; $f.Dispose() }
Start-Sleep 3
$code = Run @('--zip', 'extract', $zip, "$dir\out"); [void](Wait-Job $eat -Timeout 20); Remove-Job $eat -Force
Say 'extract' $code ($code -eq 1 -and !(Test-Path "$dir\out") -and !@(Get-ChildItem N:\ -Recurse -Force -Filter *.fhpart -ErrorAction SilentlyContinue).Count)
Remove-Item N:\late.tmp, $zip, $src, $dir -Recurse -Force -ErrorAction SilentlyContinue
"ZIP PASSWORD FULL: $bad bad"
if ($bad) { exit 1 }
