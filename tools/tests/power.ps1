# On the host: starts work inside the test PC, switches it off, starts it again and looks at every file.
param([string[]]$Moves = @('files:1','files:300','files:900','end'), [object[]]$Deletes = @(1.2, 2, 'end'))
Import-Module ('G:', 'C:' | ForEach-Object { "$_\TestPC\TestPC.psm1" } | Where-Object { Test-Path $_ } | Select-Object -First 1) -WarningAction SilentlyContinue
$vm = Get-TestVM; $bad = 0
function Up { Start-VM $vm; $until = (Get-Date).AddSeconds(120); while ($true) { try { Invoke-TestPC { [void](Get-Process explorer -ErrorAction Stop) } -ErrorAction Stop; break } catch { if ((Get-Date) -gt $until) { throw "didn't come up: $_" }; Start-Sleep 2 } } }
# repeated power cuts bring up Windows' Automatic Repair screen: off, in the throwaway test PC only
Invoke-TestPC { [void](bcdedit /set '{default}' recoveryenabled No); [void](bcdedit /set '{default}' bootstatuspolicy IgnoreAllFailures) }
Stop-VM $vm -Force -WarningAction SilentlyContinue; Up   # a proper restart: a power cut right after would lose that setting
$go = { Remove-Item C:\Test\finished.txt -ErrorAction SilentlyContinue; [void](Invoke-CimMethod Win32_Process Create -Arguments @{ CommandLine = 'powershell -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File C:\Test\launch.ps1' }) }
function Cut($delay) {   # a number: seconds after the start; 'end': the moment it says it's finished
    Invoke-TestPC $go
    if ("$delay" -like 'files:*') { Invoke-TestPC { param($n) $t = 0; while ($t++ -lt 2000) { try { if ([IO.Directory]::Exists('D:\dst\src') -and @([IO.Directory]::EnumerateFiles('D:\dst\src', '*', 'AllDirectories') | Where-Object { $_ -notlike '*.fhpart' }).Count -ge $n) { break } } catch { }; Start-Sleep -Milliseconds 15 } } (,[int]"$delay".Substring(6)) }
    elseif ($delay -eq 'end') { Invoke-TestPC { $t = 0; while (!(Test-Path C:\Test\finished.txt) -and $t++ -lt 3000) { Start-Sleep -Milliseconds 20 } } } else { Start-Sleep -Milliseconds ([int](1000 * $delay)) }
    Stop-VM $vm -TurnOff -Force -WarningAction SilentlyContinue; Up
}
foreach ($d in $Moves) {
    $want = Invoke-TestPC { Set-ExecutionPolicy -Scope Process Bypass -Force; . C:\Test\guest.ps1; Clear-All; New-Tree C:\Test\src 900 3; '--filework', 'move', "$other\dst", 'skip', 'C:\Test\src' | Set-Content C:\Test\args.txt -Encoding UTF8; Write-VolumeCache C; Write-VolumeCache $other[0]; (Hashes 'C:\Test\src').Keys }
    Cut $d
    $r = Invoke-TestPC { param($keys) Set-ExecutionPolicy -Scope Process Bypass -Force; . C:\Test\guest.ps1; $have = Hashes (@('C:\Test\src', "$other\dst") + (Bins)); $lost = @($keys | Where-Object { !$have[$_] }).Count
        $new = Hashes "$other\dst"; $damaged = 0; if (Test-Path "$other\dst") { foreach ($f in Get-ChildItem "$other\dst" -Recurse -Force -File -ErrorAction SilentlyContinue | Where-Object Name -notlike '*.fhpart') { if ((Hash $f.FullName) -notin $keys) { $damaged++ } } }
        [void](Run @('--filework-left')); $say = ((Report) -split "`r`n")[0]
        "lost $lost of $($keys.Count), at the new place $(@($keys | Where-Object { $new[$_] }).Count), damaged there $damaged, original still there: $(Test-Path C:\Test\src) | $say" } -ArgumentList (,$want)
    if ($r -notmatch '^lost 0 of') { $bad++ }; "MOVE cut at ${d}: $r"
}
foreach ($d in $Deletes) {
    Invoke-TestPC { Set-ExecutionPolicy -Scope Process Bypass -Force; . C:\Test\guest.ps1; Clear-All; $t = [IO.Path]::GetFullPath($env:TEMP) + '\x'; if (Test-Path $t) { Remove-Item $t -Recurse -Force }; [void][IO.Directory]::CreateDirectory($t); $p = 1..400 | ForEach-Object { [IO.File]::WriteAllText("$t\$_.txt", "file $_"); "$t\$_.txt" }; @('--filedelete', 'bin') + $p | Set-Content C:\Test\args.txt -Encoding UTF8; Write-VolumeCache C }
    Cut $d
    $r = Invoke-TestPC { Set-ExecutionPolicy -Scope Process Bypass -Force; . C:\Test\guest.ps1; $t = [IO.Path]::GetFullPath($env:TEMP) + '\x'; $bin = @{}; $noname = 0
        foreach ($f in Get-ChildItem 'C:\$Recycle.Bin' -Recurse -Force -File -Filter '$R*') { $i = Join-Path $f.DirectoryName ('$I' + $f.Name.Substring(2)); $txt = [IO.File]::ReadAllText($f.FullName); try { $b = [IO.File]::ReadAllBytes($i); $bin[[Text.Encoding]::Unicode.GetString($b, 28, $b.Length - 28).TrimEnd([char]0)] = $txt } catch { $noname++ } }
        $lost = 0; $wrong = 0; foreach ($n in 1..400) { $p = "$t\$n.txt"; if (Test-Path $p) { $c = [IO.File]::ReadAllText($p) } else { $c = $bin[$p] }; if ($null -eq $c) { $lost++ } elseif ($c -ne "file $n") { $wrong++ } }
        "lost $lost, wrong $wrong, without a name $noname, in the bin $($bin.Count) of 400" }
    if ($r -notmatch '^lost 0, wrong 0, without a name 0') { $bad++ }; "DELETE cut at ${d}: $r"
}
"POWER: $bad bad"
