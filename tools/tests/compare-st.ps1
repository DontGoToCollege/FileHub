$S="$env:TEMP\filehub-tests"
$r="$PSScriptRoot\..\.."
Set-Location $r
$b = dotnet build src/FileHub/FileHub.csproj -v q -nologo
if ($LASTEXITCODE -ne 0) { $b | Select-String 'error' | Select-Object -First 12; exit 1 }
$b | Select-String 'warning|Warn' | Select-Object -First 8
$env:FILEHUB_INSTANCE='lanecmp'; $env:FILEHUB_DATA="$S\stdata"; $env:FILEHUB_LIBRARY="$PSScriptRoot\..\..\FileHub-Library"
$exe=(Get-ChildItem "$r\src\FileHub\bin\Debug" -Recurse -Filter FileHub.exe | Select-Object -First 1).FullName
$p=Start-Process $exe -ArgumentList '--test','--selftest',"$S\st.txt" -Wait -PassThru
"exit $($p.ExitCode)"
Get-Content "$S\st.txt" | Select-String 'FAIL|passed' | Select-Object -First 15
