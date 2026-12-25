# On the host, with the test PC borrowed: what "Empty Recycle Bin" can't be tried on in Windows Sandbox. The test PC is
# switched off while a pretend bin is being emptied, then emptybin-guest.ps1 runs with C:'s bin a link and D: on FAT32.
param([Parameter(Mandatory)][string]$Exe, [switch]$NoCuts, [string[]]$Phases = @('linked', 'fat'))
Import-Module ('G:', 'C:' | ForEach-Object { "$_\TestPC\TestPC.psm1" } | Where-Object { Test-Path $_ } | Select-Object -First 1) -WarningAction SilentlyContinue
$vm = Get-TestVM; $bad = 0
function Up { Start-VM $vm; $until = (Get-Date).AddSeconds(120); while ($true) { try { Invoke-TestPC { [void](Get-Process explorer -ErrorAction Stop) } -ErrorAction Stop; break } catch { if ((Get-Date) -gt $until) { throw "didn't come up: $_" }; Start-Sleep 2 } } }
function Note([string]$m) { "$(Get-Date -Format HH:mm:ss) $m" }
Note "copying"
[void](Copy-ToTestPC $Exe)
foreach ($f in 'guest.ps1', 'launch.ps1') { [void](Copy-ToTestPC "$PSScriptRoot\$f") }
foreach ($f in 'sandbox-lib.ps1', 'emptybin-guest.ps1') { [void](Copy-ToTestPC "$PSScriptRoot\$f" 'C:\Share') }
Invoke-TestPC { [void][IO.Directory]::CreateDirectory('C:\Share\after'); Copy-Item C:\Test\FileHub.exe C:\Share\after -Force
  [void](bcdedit /set '{default}' recoveryenabled No); [void](bcdedit /set '{default}' bootstatuspolicy IgnoreAllFailures) }   # see power.ps1
Note "restarting"; Stop-VM $vm -Force -WarningAction SilentlyContinue; Up; Note "up"

# ---- power cuts while emptying
$make = { Set-ExecutionPolicy -Scope Process Bypass -Force; . C:\Test\guest.ps1
  $t = [IO.Path]::GetTempPath(); $fake = "${t}bin"; $out = "${t}outside"
  foreach ($d in $fake, $out) { if (Test-Path $d) { cmd /c "rd /s /q `"$d`"" } }
  [void][IO.Directory]::CreateDirectory($fake); [void][IO.Directory]::CreateDirectory("$out\sub"); Set-Content "$out\keep.txt" 'kept'; Set-Content "$out\sub\keep2.txt" 'kept'
  function Record([string]$name) { $n = [Text.Encoding]::Unicode.GetBytes("C:\was\$name`0"); [IO.File]::WriteAllBytes("$fake\`$I$name", [byte[]]([BitConverter]::GetBytes(2L) + [BitConverter]::GetBytes(1L) + [BitConverter]::GetBytes([DateTime]::UtcNow.ToFileTimeUtc()) + [BitConverter]::GetBytes([int]($n.Length / 2)) + $n)) }
  foreach ($i in 1..8000) { $name = '{0:D6}.txt' -f $i; [IO.File]::WriteAllText("$fake\`$R$name", 'x'); Record $name }
  foreach ($k in 'BIGDIR', 'BIGDI2') { $d = "$fake\`$R$k"; foreach ($s in 0..19) { [void][IO.Directory]::CreateDirectory("$d\f$s") }; foreach ($i in 0..1999) { [IO.File]::WriteAllText("$d\f$($i % 20)\$i.bin", 'x') }
    cmd /c mklink /J "$d\f3\j" "$out" | Out-Null; cmd /c mklink /D "$d\f4\d" "$out" | Out-Null; cmd /c mklink "$d\f.txt" "$out\keep.txt" | Out-Null; Record $k }
  cmd /c mklink /J "$fake\`$RJUNCT0" "$out" | Out-Null; Record 'JUNCT0'
  '--filedelete', 'purge', $fake | Set-Content C:\Test\args.txt -Encoding UTF8; Write-VolumeCache C; Remove-Item C:\Test\finished.txt -ErrorAction SilentlyContinue }
$look = { Set-ExecutionPolicy -Scope Process Bypass -Force; . C:\Test\guest.ps1
  $t = [IO.Path]::GetTempPath(); $fake = "${t}bin"; $out = "${t}outside"
  function Entries([string]$p) { @([IO.Directory]::GetFileSystemEntries($fake, $p) | ForEach-Object { [IO.Path]::GetFileName($_).Substring(2) }) }
  function Whole { (Get-Content "$out\keep.txt" -ErrorAction SilentlyContinue) -eq 'kept' -and (Get-Content "$out\sub\keep2.txt" -ErrorAction SilentlyContinue) -eq 'kept' }
  $data = Entries '$R*'; $records = @{}; foreach ($n in Entries '$I*') { $records[$n] = 1 }
  $orphans = @($data | Where-Object { !$records[$_] }).Count
  $broken = 0; foreach ($n in $data) { if ($records[$n]) { try { $b = [IO.File]::ReadAllBytes("$fake\`$I$n"); if ([Text.Encoding]::Unicode.GetString($b, 28, $b.Length - 28).TrimEnd([char]0) -ne "C:\was\$n") { $broken++ } } catch { $broken++ } } }
  $whole = Whole
  [void](Run @('--filedelete', 'purge', $fake))
  $ok = $orphans -eq 0 -and $broken -eq 0 -and $whole -and (Whole) -and !(Entries '$R*').Count -and !(Entries '$I*').Count
  "$(if ($ok) { 'ok  ' } else { 'FAIL' }) left $($data.Count) of 8003 items, $($records.Count) records; data without a record $orphans, broken records $broken, targets whole $whole; after a second go: $((Entries '$R*').Count) data, $((Entries '$I*').Count) records, targets whole $(Whole)" }
foreach ($cut in $(if (!$NoCuts) { '$R:7990', '$I:7500', '$R:5000', '$I:3000', '$R:1500', 'end' })) {
  Invoke-TestPC $make
  Invoke-TestPC { param($cut) [void](Invoke-CimMethod Win32_Process Create -Arguments @{ CommandLine = 'powershell -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File C:\Test\launch.ps1' })
    $w = [Diagnostics.Stopwatch]::StartNew(); $fake = "$([IO.Path]::GetTempPath())bin"
    if ($cut -eq 'end') { while (!(Test-Path C:\Test\finished.txt) -and $w.Elapsed.TotalSeconds -lt 60) { Start-Sleep -Milliseconds 10 } }
    else { $kind, $n = $cut -split ':'; while ([IO.Directory]::GetFileSystemEntries($fake, "$kind*").Count -gt [int]$n -and $w.Elapsed.TotalSeconds -lt 60) { Start-Sleep -Milliseconds 5 } } } (, $cut)
  Stop-VM $vm -TurnOff -Force -WarningAction SilentlyContinue; Up
  $r = Invoke-TestPC $look
  if ($r -notmatch '^ok') { $bad++ }; "PURGE cut at ${cut}: $r"
}

# ---- two drives, in the running app
function Guest([string]$phase) {
  # linked runs as administrator: a normal user can't make a link inside $Recycle.Bin
  Start-TestApp powershell.exe "-NoProfile -ExecutionPolicy Bypass -File C:\Share\emptybin-guest.ps1 -Phase $phase" -Admin:($phase -eq 'linked')
  Invoke-TestPC { param($p) $w = [Diagnostics.Stopwatch]::StartNew(); while ((Get-Content "C:\Share\$p.txt" -ErrorAction SilentlyContinue | Select-Object -Last 1) -ne 'end' -and $w.Elapsed.TotalSeconds -lt 180) { Start-Sleep -Milliseconds 200 }; Get-Content "C:\Share\$p.txt" } (, $phase)
}
foreach ($phase in $Phases) {
  if ($phase -eq 'fat') { Invoke-TestPC { [void](Format-Volume -DriveLetter D -FileSystem FAT32 -Force) } }
  "=== $phase"; $r = @(Guest $phase); $r
  if ($r[-1] -ne 'end' -or !($r -match '^PASS') -or ($r -match '^FAIL|Exception')) { $bad++ }
}
"EMPTYBIN: $bad bad"
