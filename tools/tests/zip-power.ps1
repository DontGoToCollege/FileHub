# On the host: moves files into a zip inside the test PC, switches it off at a stage (FileHub waits there), starts it again and looks at every file. A number: seconds after the start instead; 'end': the moment it says it's done.
param([object[]]$Cuts = @('carried', 'written', 'checked', 'recorded', 'before old binned', 'old binned', 'replaced', 'before originals', 'originals gone', 'end', 0.4, 0.9))
Import-Module ('G:', 'C:' | ForEach-Object { "$_\TestPC\TestPC.psm1" } | Where-Object { Test-Path $_ } | Select-Object -First 1) -WarningAction SilentlyContinue
$vm = Get-TestVM; $bad = 0
function Up { Start-VM $vm; $until = (Get-Date).AddSeconds(120); while ($true) { try { Invoke-TestPC { [void](Get-Process explorer -ErrorAction Stop) } -ErrorAction Stop; break } catch { if ((Get-Date) -gt $until) { throw "didn't come up: $_" }; Start-Sleep 2 } } }
Invoke-TestPC { [void](bcdedit /set '{default}' recoveryenabled No); [void](bcdedit /set '{default}' bootstatuspolicy IgnoreAllFailures) }   # see power.ps1
Stop-VM $vm -Force -WarningAction SilentlyContinue; Up
foreach ($cut in $Cuts) {
    $want = Invoke-TestPC { param($cut) Set-ExecutionPolicy -Scope Process Bypass -Force; . C:\Test\guest.ps1; . C:\Test\zip-guest.ps1; New-ZipTest; Remove-Item C:\Test\finished.txt -ErrorAction SilentlyContinue
        @(if ("$cut" -match '^[a-z]' -and $cut -ne 'end') { '--hold-at', $cut }) + @('--zip', 'move', 'C:\Test\z\k.zip', 'f', 'both', 'C:\Test\z\src\a.bin', 'C:\Test\z\src\d') | Set-Content C:\Test\args.txt -Encoding UTF8; Write-VolumeCache C; ZipWant } (,$cut)
    $at = Invoke-TestPC { param($cut) [void](Invoke-CimMethod Win32_Process Create -Arguments @{ CommandLine = 'powershell -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File C:\Test\launch.ps1' })
        if ("$cut" -notmatch '^[a-z]') { Start-Sleep -Milliseconds (1000 * $cut); return "after $cut s" }
        $t = 0; while (!(Test-Path C:\Test\finished.txt) -and !(Test-Path C:\Test\data\zip-held.txt) -and $t++ -lt 1500) { Start-Sleep -Milliseconds 20 }; if (Test-Path C:\Test\data\zip-held.txt) { 'held' } elseif (Test-Path C:\Test\finished.txt) { 'finished' } else { 'NEVER' } } (,$cut)
    Stop-VM $vm -TurnOff -Force -WarningAction SilentlyContinue; Up
    $r = Invoke-TestPC { param($want) Set-ExecutionPolicy -Scope Process Bypass -Force; . C:\Test\guest.ps1; . C:\Test\zip-guest.ps1; $c = ZipCheck $want; [void](Run @('--filework-left')); "$(if ($c.Bad) { 'BAD' } else { 'ok' }): $($c.Text) | $(((Report) -split "`r`n")[0])" } -ArgumentList (,$want)
    if ($r -notmatch '^ok') { $bad++ }; "CUT at $cut ($at) $r"
}
"ZIP POWER: $bad bad"
