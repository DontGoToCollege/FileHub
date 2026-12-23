# Runs INSIDE the test PC: moving files into a zip, killed and cancelled at every stage, then on a drive that fills up, on FAT32 and with files in use.
. C:\Test\guest.ps1; . C:\Test\zip-guest.ps1
$bad = 0; $n = 0
foreach ($how in '--stop-at', '--cancel-at') { foreach ($stage in $zipStages) {
    New-ZipTest; $want = ZipWant; $n++
    $code = Run @($how, $stage, '--zip', 'move', 'C:\Test\z\k.zip', 'f', 'both', 'C:\Test\z\src\a.bin', 'C:\Test\z\src\d'); $c = ZipCheck $want
    $told = ''; if ($how -eq '--stop-at') { [void](Run @('--filework-left')); $told = ((Report) -split "`r`n")[0] }
    if ($c.Bad -or ($c.Zip -eq 'not there' -and $how -eq '--cancel-at')) { $bad++ }
    "{0} {1,-18} exit {2}: {3} | {4}" -f $how, $stage, $code, $c.Text, $told
} }
if (!(Get-PSDrive N -ErrorAction SilentlyContinue) -or !(Get-PSDrive O -ErrorAction SilentlyContinue)) {
    'create vdisk file=C:\Test\zn.vhdx maximum=64 type=expandable', 'attach vdisk', 'create partition primary', 'format fs=ntfs quick', 'assign letter=N', 'create vdisk file=C:\Test\zo.vhdx maximum=200 type=expandable', 'attach vdisk', 'create partition primary', 'format fs=fat32 quick', 'assign letter=O' | Set-Content C:\Test\zdp.txt -Encoding ascii
    [void](diskpart /s C:\Test\zdp.txt); Start-Sleep 2; [void](Get-PSDrive -PSProvider FileSystem) }
Get-ChildItem N:\ -Force | Where-Object Name -notmatch 'System Volume|RECYCLE' | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
function Fill([double]$leaveMB) { $z = New-Object byte[] 256KB; $f = [IO.File]::Create('N:\fill.tmp'); try { while ((New-Object IO.DriveInfo 'N').AvailableFreeSpace -gt $leaveMB * 1MB) { $f.Write($z, 0, $z.Length); $f.Flush($true) } } catch { } finally { $f.Dispose() } }
# full before it starts, then room for the old zip's part only, then almost enough
foreach ($room in 0.3, 3, 8, 12.3) {
    New-ZipTest 'N:\z'; $want = ZipWant 'N:\z'; Fill $room; $n++
    $code = Run @('--zip', 'move', 'N:\z\k.zip', '-', 'both', 'N:\z\src\a.bin', 'N:\z\src\d'); $c = ZipCheck $want 'N:\z'; if ($c.Bad -or $c.Zip -eq 'not there') { $bad++ }
    "FULL with $room MB free, exit ${code}: $($c.Text) | $(((ZipReport) -split "`r`n")[0])"; Remove-Item N:\fill.tmp
}
# another program eats the room once the new zip is being written
New-ZipTest 'N:\z'; $want = ZipWant 'N:\z'; $n++
$eat = Start-Job { while (![IO.Directory]::GetFiles('N:\z', '*.fhpart').Count) { }; $f = [IO.File]::Create('N:\fill.tmp'); $z = New-Object byte[] 1MB; try { while ($true) { $f.Write($z, 0, 1MB); $f.Flush($true) } } catch { }; try { $f.Dispose() } catch { } }; Start-Sleep 3
$code = Run @('--zip', 'move', 'N:\z\k.zip', '-', 'both', 'N:\z\src\a.bin', 'N:\z\src\d'); [void](Wait-Job $eat -Timeout 20); Remove-Job $eat -Force; $c = ZipCheck $want 'N:\z'; if ($c.Bad -or $c.Zip -eq 'not there') { $bad++ }
"FULL meanwhile, exit ${code}: $($c.Text) | $(((ZipReport) -split "`r`n")[0])"; Remove-Item N:\fill.tmp -ErrorAction SilentlyContinue
# a new archive on a full drive: nothing half made stays
New-ZipTest 'N:\z'; Fill 3; $n++; $code = Run @('--zip', 'make', 'N:\z\new.zip', 'N:\z\src'); $ok = $code -ne 0 -and !(Test-Path N:\z\new.zip) -and !@([IO.Directory]::GetFiles('N:\z', '*.fhpart')).Count -and @(Get-ChildItem N:\z\src -Recurse -File).Count -eq 41; if (!$ok) { $bad++ }
"MAKE on a full drive: ok $ok, exit $code | $(((ZipReport) -split "`r`n")[0])"; Remove-Item N:\fill.tmp
# FAT32, the whole way: all of it is in the zip or a bin
New-ZipTest 'O:\z'; $want = ZipWant 'O:\z'; $n++; $code = Run @('--replace-for-good', '--zip', 'move', 'O:\z\k.zip', '-', 'both', 'O:\z\src\a.bin', 'O:\z\src\d'); $c = ZipCheck $want 'O:\z'; if ($c.Bad -or $c.Zip -eq 'not there') { $bad++ }
"FAT32, exit ${code}: $($c.Text) | $(((ZipReport) -split "`r`n")[0])"
# in use: an original held open, then the zip itself
New-ZipTest; $want = ZipWant; $n++; $l = [IO.File]::Open('C:\Test\z\src\d\n3.bin', 'Open', 'ReadWrite', 'None'); $code = Run @('--keep', '--zip', 'move', 'C:\Test\z\k.zip', '-', 'both', 'C:\Test\z\src\a.bin', 'C:\Test\z\src\d'); $l.Dispose(); $c = ZipCheck $want; if ($c.Bad -or !(Test-Path 'C:\Test\z\src\d\n3.bin')) { $bad++ }
"ORIGINAL in use, exit ${code}: $($c.Text) | $(((ZipReport) -split "`r`n")[0..2] -join ' | ')"
New-ZipTest; $want = ZipWant; $n++; $l = [IO.File]::Open('C:\Test\z\k.zip', 'Open', 'Read', 'Read'); $code = Run @('--zip', 'move', 'C:\Test\z\k.zip', '-', 'both', 'C:\Test\z\src\a.bin'); $l.Dispose(); $c = ZipCheck $want; if ($c.Bad -or $code -eq 0) { $bad++ }
"ZIP in use, exit ${code}: $($c.Text) | $(((ZipReport) -split "`r`n")[0])"
# there, back, and there again: the bytes are the same ones
New-ZipTest; $want = ZipWant; $n++; $code = Run @('--undo', '--zip', 'move', 'C:\Test\z\k.zip', '-', 'both', 'C:\Test\z\src\a.bin', 'C:\Test\z\src\d'); $c = ZipCheck $want; $again = Compare-Object $want (ZipWant); if ($c.Bad -or $again) { $bad++ }
"UNDO, exit ${code}: $($c.Text), as before: $(!$again)"
"ZIP SAFETY: $n runs, $bad bad"
