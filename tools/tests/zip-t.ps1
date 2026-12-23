param([string]$mode)
$wt="$PSScriptRoot\..\.."
$env:FILEHUB_INSTANCE='lane-zip'; $env:FILEHUB_DATA="$env:TEMP\filehub-tests\data"; $env:FILEHUB_LIBRARY="$PSScriptRoot\..\..\FileHub-Library"
$exe="$wt\src\FileHub\bin\Debug\net10.0-windows\win-x64\FileHub.exe"
Set-Location $wt
if ($mode -ne 'nobuild') { $o = dotnet build src/FileHub/FileHub.csproj -v q -nologo; if ($LASTEXITCODE -ne 0 -or ($o -match 'warning')) { $o | Select-String 'error|warning' | Select-Object -Unique -First 20; exit 9 } }
$r="$env:TEMP\filehub-tests\selftest.txt"; Remove-Item $r -ErrorAction SilentlyContinue
$p = Start-Process $exe -ArgumentList '--test','--selftest',"`"$r`"" -Wait -PassThru -WindowStyle Hidden
"exit $($p.ExitCode)"; Get-Content $r | Select-String 'FAIL|passed|stopped' | ForEach-Object { $_.Line.Substring(0,[Math]::Min(2500,$_.Line.Length)) }
