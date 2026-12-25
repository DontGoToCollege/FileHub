# On the host, with a test PC borrowed: copies FileHub and the scripts into it and runs them there, one after another, printing what they say.
# Without -Run it only copies, for the scripts that drive the test PC from here.
param([string[]]$Run, [string[]]$With, [string]$Exe = "$PSScriptRoot\..\..\dist\test\FileHub.exe")
$ErrorActionPreference = 'Stop'
Import-Module ('G:', 'C:' | ForEach-Object { "$_\TestPC\TestPC.psm1" } | Where-Object { Test-Path $_ } | Select-Object -First 1) -WarningAction SilentlyContinue
$Exe = (Resolve-Path -LiteralPath $Exe).ProviderPath
# 190 MB: only when this build isn't in there yet
$have = Invoke-TestPC { if (Test-Path C:\Test\FileHub.exe) { (Get-FileHash C:\Test\FileHub.exe).Hash } }
if ($have -ne (Get-FileHash -LiteralPath $Exe).Hash) { [void](Copy-ToTestPC $Exe) }
foreach ($f in @('guest.ps1', 'launch.ps1') + $With + $Run | Where-Object { $_ }) { [void](Copy-ToTestPC "$PSScriptRoot\$f") }
foreach ($f in $Run | Where-Object { $_ }) { Invoke-TestPC { param($f) Set-ExecutionPolicy -Scope Process Bypass -Force; & "C:\Test\$f" } (, $f) -ErrorAction Stop }
