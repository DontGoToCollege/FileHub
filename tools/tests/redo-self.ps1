param($repo)
$env:FILEHUB_INSTANCE='laneredo'; $env:FILEHUB_DATA="$env:TEMP\filehub-tests\data-self"; $env:FILEHUB_LIBRARY="$PSScriptRoot\..\..\FileHub-Library"
$sw=[Diagnostics.Stopwatch]::StartNew()
$p=Start-Process "$repo\src\FileHub\bin\Debug\net10.0-windows\win-x64\FileHub.exe" "--test --selftest `"$env:TEMP\filehub-tests\self.txt`"" -Wait -PassThru
"exit $($p.ExitCode) in $($sw.Elapsed.TotalSeconds) s"
Get-Content "$env:TEMP\filehub-tests\self.txt" | Select-String 'FAIL|passed' | % { $_.Line.Substring(0,[Math]::Min(900,$_.Line.Length)) }
