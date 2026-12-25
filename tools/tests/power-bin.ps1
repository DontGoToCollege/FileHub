# On the host: switches the test PC off in the middle of a delete to the bin, once with each of these many files in it, and looks at all 4,000.
param([int[]]$Cuts = @(300, 1500, 3000))
Import-Module ('G:', 'C:' | ForEach-Object { "$_\TestPC\TestPC.psm1" } | Where-Object { Test-Path $_ } | Select-Object -First 1) -WarningAction SilentlyContinue
$vm = Get-TestVM; $bad = 0
function Up { Start-VM $vm; $until = (Get-Date).AddSeconds(120); while ($true) { try { Invoke-TestPC { [void](Get-Process explorer -ErrorAction Stop) } -ErrorAction Stop; break } catch { if ((Get-Date) -gt $until) { throw "didn't come up: $_" }; Start-Sleep 2 } } }
Invoke-TestPC { [void](bcdedit /set '{default}' recoveryenabled No); [void](bcdedit /set '{default}' bootstatuspolicy IgnoreAllFailures) }   # see power.ps1
Stop-VM $vm -Force -WarningAction SilentlyContinue; Up
$n = 4000
foreach ($at in $Cuts) {
Invoke-TestPC { param($n) Set-ExecutionPolicy -Scope Process Bypass -Force; . C:\Test\guest.ps1; Clear-All; $t = [IO.Path]::GetFullPath($env:TEMP) + '\x'; cmd /c "rd /s /q `"$t`" 2>nul"; [void][IO.Directory]::CreateDirectory($t); foreach ($i in 1..$n) { [IO.File]::WriteAllText("$t\$i.txt", "file $i") }; '--filedelete', 'bin', "$t\*" | Set-Content C:\Test\args.txt -Encoding UTF8; Write-VolumeCache C; Remove-Item C:\Test\finished.txt -ErrorAction SilentlyContinue } (,$n)
$seen = Invoke-TestPC { param($at) [void](Invoke-CimMethod Win32_Process Create -Arguments @{ CommandLine = 'powershell -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File C:\Test\launch.ps1' }); $c = 0; $w = [Diagnostics.Stopwatch]::StartNew(); while ($c -lt $at -and $w.Elapsed.TotalSeconds -lt 110) { Start-Sleep -Milliseconds 10; $c = 0; foreach ($d in [IO.Directory]::GetDirectories('C:\$Recycle.Bin')) { $c += [IO.Directory]::GetFiles($d, '$R*').Count } }; $c } (,$at)
Stop-VM $vm -TurnOff -Force -WarningAction SilentlyContinue; "cut with $seen in the bin"; Up
$r = Invoke-TestPC { param($n) Set-ExecutionPolicy -Scope Process Bypass -Force; . C:\Test\guest.ps1; $t = [IO.Path]::GetFullPath($env:TEMP) + '\x'; $bin = @{}; $noname = 0
  foreach ($d in [IO.Directory]::GetDirectories('C:\$Recycle.Bin')) { foreach ($f in [IO.Directory]::GetFiles($d, '$R*')) { $i = [IO.Path]::Combine($d, '$I' + [IO.Path]::GetFileName($f).Substring(2)); try { $b = [IO.File]::ReadAllBytes($i); $bin[[Text.Encoding]::Unicode.GetString($b, 28, $b.Length - 28).TrimEnd([char]0)] = [IO.File]::ReadAllText($f) } catch { $noname++ } } }
  $lost = 0; $wrong = 0; $still = 0; foreach ($k in 1..$n) { $p = "$t\$k.txt"; if ([IO.File]::Exists($p)) { $still++; $c = [IO.File]::ReadAllText($p) } else { $c = $bin[$p] }; if ($null -eq $c) { $lost++ } elseif ($c -ne "file $k") { $wrong++ } }
  "DELETE cut midway: lost $lost, wrong $wrong, without a name $noname, in the bin $($bin.Count), still at the old place $still, of $n" } (,$n)
if ($r -notmatch 'lost 0, wrong 0, without a name 0,') { $bad++ }; $r
if ($seen -lt $at) { $bad++; "cut too early: $seen of $at in the bin" }
}
"POWER BIN: $($Cuts.Count) cuts, $bad bad"
