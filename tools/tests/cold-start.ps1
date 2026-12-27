# How long FileHub takes to start when its program isn't in memory yet, as at sign-in, and whether it holds its window's thread.
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\tests\cold-start.ps1 [-Exe <FileHub.exe>] [-Runs 3]
# Each cold run starts a fresh copy written past Windows' cache (robocopy /J), so every part of it comes from the disk. The best of
# the runs counts: other work on the PC only ever makes a start slower. Exit code 0 and "COLD START: 0 bad", or 1.
# A real sign-in is slower still: everything else starts and reads at the same moment (docs\notes\diagnostics.md, "Slow sign-in").
param([string]$Exe, [int]$Runs = 3, [int]$ReadyLimit = 5000, [int]$HeldLimit = 600)
if (!$Exe) { $Exe = "$PSScriptRoot\..\..\dist\test\FileHub.exe"; if (!(Test-Path $Exe)) { $Exe = $null } }
if ($Exe) { $Exe = (Resolve-Path $Exe).Path }
. "$PSScriptRoot\lib.ps1" -Name coldstart -Exe $Exe
$env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = "$S\net"   # the native libraries a new build unpacks go with the test's folder
$from = Split-Path $Exe
$single = (Get-Item $Exe).Length -gt 50MB   # else a Debug build: the whole folder is the program

# starts the copy at $Exe and reads its log: Ready, the time before FileHub's code, and the longest the window's thread was held
function Measure-Start([string]$What) {
  $n = @(Log | Select-String 'Startup to Ready' -SimpleMatch).Count; $b = @(Log | Select-String 'UI thread busy (\d+)').Count
  Start-Copy
  $line = @(Log | Select-String 'Startup to Ready' -SimpleMatch)[$n].Line
  $ready = [int](@(Log | Select-String 'Ready (\d+) ms after the process started')[$n].Matches[0].Groups[1].Value)
  $before = [int][regex]::Match($line, "before FileHub's code (\d+)").Groups[1].Value
  # from the settings on FileHub has a watched window thread; the watchdog looks only every 250 ms, so the steps count too
  $steps = @([regex]::Matches($line.Substring($line.IndexOf(', settings ')), ', ([^,]+?) (\d+)(?=,|$)') | ForEach-Object { [pscustomobject]@{ Name = $_.Groups[1].Value; Ms = [int]$_.Groups[2].Value } } | Where-Object Name -ne 'waiting its turn')   # several pieces of work, not one
  $steps += @(Log | Select-String 'UI thread busy (\d+)' | Select-Object -Skip $b | ForEach-Object { [pscustomobject]@{ Name = 'watchdog'; Ms = [int]$_.Matches[0].Groups[1].Value } })
  $worst = $steps | Sort-Object Ms | Select-Object -Last 1
  Stop-Copy
  Write-Host ("{0}: Ready {1} ms, before FileHub's code {2} ms, window's thread held {3} ms ({4})" -f $What, $ready, $before, $worst.Ms, $worst.Name)
  [pscustomobject]@{ Ready = $ready; Held = $worst.Ms }
}

Test-App 2 {
  New-Data @{ Taskbar = @{ Enabled = $true } }
  [void](Measure-Start 'first run, unpacks')
  $cold = @(1..$Runs | ForEach-Object {
    $to = "$S\run$_"
    if ($single) { robocopy $from $to (Split-Path $Exe -Leaf) /J /NJH /NJS /NP /NFL /NDL | Out-Null } else { robocopy $from $to /S /XD FileHub-Data /J /NJH /NJS /NP /NFL /NDL | Out-Null }
    if ($LASTEXITCODE -ge 8) { throw "robocopy failed ($LASTEXITCODE)" }
    $was = $Exe; $Exe = "$to\$(Split-Path $Exe -Leaf)"; $script:Exe = $Exe
    try { Measure-Start "cold $_" } finally { $Exe = $was; $script:Exe = $was; [IO.Directory]::Delete($to, $true) }
  })
  [void](Measure-Start 'warm')
  $ready = ($cold | Measure-Object Ready -Minimum).Minimum; $held = ($cold | Measure-Object Held -Minimum).Minimum
  Check ($ready -le $ReadyLimit) "cold: Ready within $ReadyLimit ms" "best of ${Runs}: $ready ms"
  Check ($held -le $HeldLimit) "cold: the window's thread is never held over $HeldLimit ms" "best of ${Runs}: $held ms"
  "COLD START: $($script:failed.Count) bad (best of $Runs cold: Ready $ready ms, held $held ms)"
}
exit 0   # Test-App has already left with 1 if a check failed; without this the exit code is robocopy's own, 1 for "copied"
