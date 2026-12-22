# Publishes FileHub as a self-contained, single-file x64 executable.
# Usage:  .\publish.ps1            -> FileHub.exe (and dist\FileHub.exe)
#         .\publish.ps1 -Run       -> publish and launch
# Refuses a version that's already in Versions\Archive: raise <Version> in the csproj first.
param([switch]$Run)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj = Join-Path $root "src\FileHub\FileHub.csproj"
$out  = Join-Path $root "dist"
$version = ([xml](Get-Content $proj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$archive = Join-Path $root "Versions\Archive\FileHub-$version.exe"
if (Test-Path $archive) { throw "Version $version is already archived. Raise <Version> in the csproj, then publish again." }

Write-Host "Publishing FileHub (Release, win-x64, self-contained, single file)..." -ForegroundColor Cyan
dotnet publish $proj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $out | Tee-Object -Variable buildLog
if ($LASTEXITCODE -ne 0) { throw "publish failed" }

# Gate 1: no compiler warnings. A new version always recompiles (the version is in the assembly), so they show here.
$warnings = @($buildLog | Select-String ': warning [A-Z]+\d+' | ForEach-Object { $_.Line.Trim() } | Sort-Object -Unique)
if ($warnings.Count -gt 0) {
    Write-Host "`nNot released: the build has $($warnings.Count) warning(s). Fix them, then publish again:" -ForegroundColor Red
    $warnings | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    exit 1
}

$exe = Join-Path $out "FileHub.exe"

# Gate 2: the built-in self-test (plain logic: search syntax, sizes, dates, sorting...). FileHub is a WinExe, so read its report.
$report = Join-Path ([IO.Path]::GetTempPath()) "FileHub-selftest-$version.txt"
Remove-Item $report -ErrorAction SilentlyContinue
# The PDF viewer's checks run its real helper, so they need the library the released FileHub downloads.
if (-not $env:FILEHUB_LIBRARY) { $env:FILEHUB_LIBRARY = Join-Path $root "FileHub-Library" }
$test = Start-Process $exe -ArgumentList "--selftest", "`"$report`"" -Wait -PassThru
$lines = if (Test-Path $report) { Get-Content $report -Encoding UTF8 } else { @("(no report written)") }
if ($test.ExitCode -ne 0) {
    Write-Host "`nNot released: the self-test failed (exit code $($test.ExitCode)):" -ForegroundColor Red
    $lines | Where-Object { $_ -notlike 'PASS *' } | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    Write-Host "Full report: $report" -ForegroundColor Red
    exit 1
}
Write-Host "Self-test: $($lines[-1])" -ForegroundColor Green
# Every build is kept: the current one at the top level, and a copy per version in Versions\Archive.
New-Item -ItemType Directory -Force (Split-Path $archive) | Out-Null
Copy-Item $exe $archive
Copy-Item $exe (Join-Path $root "FileHub.exe")
$size = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host "Done: $exe ($size MB)" -ForegroundColor Green
if ($Run) { $env:FILEHUB_INSTANCE = $null; Start-Process $exe }   # with that set it would start as a test copy
