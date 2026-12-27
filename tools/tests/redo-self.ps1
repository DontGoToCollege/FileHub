# Only the self-test (plain logic, no windows), timed, on the debug build. Exit code 1 when a check in it failed.
param([string]$Exe = "$PSScriptRoot\..\..\src\FileHub\bin\Debug\net10.0-windows\win-x64\FileHub.exe")
$box = "$env:TEMP\filehub-tests\self-$PID"; [void][IO.Directory]::CreateDirectory($box); $bad = 1
$env:FILEHUB_INSTANCE = "self-$PID"; $env:FILEHUB_DATA = "$box\data"; $env:FILEHUB_LIBRARY = (Resolve-Path "$PSScriptRoot\..\..\FileHub-Library").ProviderPath
try {
  $sw = [Diagnostics.Stopwatch]::StartNew()
  $p = Start-Process (Resolve-Path $Exe).ProviderPath "--test --selftest `"$box\self.txt`"" -Wait -PassThru; $bad = $p.ExitCode
  Get-Content "$box\self.txt" | Select-String 'FAIL|passed' | ForEach-Object { $_.Line.Substring(0, [Math]::Min(900, $_.Line.Length)) }
  "SELF-TEST: exit $bad in $([int]$sw.Elapsed.TotalSeconds) s"
}
finally { Remove-Item $box -Recurse -Force -ErrorAction SilentlyContinue }
if ($bad) { exit 1 }
