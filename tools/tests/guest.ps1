# Runs INSIDE the test PC: helpers for the safety tests. Dot-sourced by each remote call.
$ErrorActionPreference = 'Stop'
$env:FILEHUB_DATA = 'C:\Test\data'; $env:FILEHUB_INSTANCE = 'safety'
$fh = 'C:\Test\FileHub.exe'
function Run([string[]]$a) { $p = Start-Process $fh -ArgumentList (@('--test') + ($a | ForEach-Object { if ($_ -match '\s') { "`"$_`"" } else { $_ } })) -PassThru -WindowStyle Hidden; if (!$p.WaitForExit(120000)) { $p.Kill(); throw "hung: $a" }; $p.ExitCode }
function Report { Get-Content C:\Test\data\filework-report.txt -Raw -Encoding UTF8 }
function New-Tree([string]$dir, [int]$small = 40, [int]$big = 2) {
    $r = New-Object Random 7
    foreach ($d in 'a', 'b\deep one', 'c') { [void][IO.Directory]::CreateDirectory("$dir\$d") }
    [void][IO.Directory]::CreateDirectory("$dir\empty")
    $dirs = 'a', 'b\deep one', 'c'
    for ($i = 0; $i -lt $small; $i++) { $b = New-Object byte[] ($r.Next(200, 60000)); $r.NextBytes($b); [IO.File]::WriteAllBytes("$dir\$($dirs[$i % 3])\file $i.bin", $b) }
    for ($i = 0; $i -lt $big; $i++) { $b = New-Object byte[] (9MB + $i); $r.NextBytes($b); [IO.File]::WriteAllBytes("$dir\big $i.bin", $b) }
    [IO.File]::WriteAllBytes("$dir\one byte.bin", [byte[]](42)); [IO.File]::WriteAllText("$dir\a\$([char]0x00e9)t$([char]0x00e9) $([char]0x4e2d).txt", "unicode $dir")
    [IO.File]::WriteAllText("$dir\read only.txt", "read only $dir"); (Get-Item "$dir\read only.txt").IsReadOnly = $true
    [IO.File]::WriteAllText("$dir\hidden.txt", "hidden $dir"); (Get-Item "$dir\hidden.txt").Attributes = 'Hidden'
}
$sha = [Security.Cryptography.SHA256]::Create()
function Hash([string]$f) { $s = [IO.File]::Open($f, 'Open', 'Read', 'ReadWrite,Delete'); try { [BitConverter]::ToString($sha.ComputeHash($s)) } finally { $s.Dispose() } }
function Hashes([string[]]$roots) { $h = @{}; foreach ($r in $roots) { if (Test-Path -LiteralPath $r) { foreach ($f in Get-ChildItem -LiteralPath $r -Recurse -Force -File) { if ($f.Name -notlike '*.fhpart' -and $f.Name -notlike '$I*') { $k = Hash $f.FullName; if (!$h[$k]) { $h[$k] = @() }; $h[$k] += $f.FullName } } } }; $h }
function Bins { Get-PSDrive -PSProvider FileSystem | ForEach-Object { "$($_.Root)`$Recycle.Bin" } }
# every hash of $want must still exist at the old place, the new place or in a bin
function Lost($want, [string[]]$roots) { $have = Hashes ($roots + (Bins)); @($want.Keys | Where-Object { !$have[$_] }).Count }
function Clear-All { foreach ($p in 'C:\Test\src', 'C:\Test\dst', "$other\dst") { if (Test-Path $p) { cmd /c "rd /s /q `"\\?\$p`""; if (Test-Path $p) { throw "not cleaned: $p" } } }; Clear-RecycleBin -Force -ErrorAction SilentlyContinue; Remove-Item C:\Test\data\filework -Recurse -Force -ErrorAction SilentlyContinue }
$other = (Get-Volume | Where-Object { $_.DriveLetter -and $_.DriveLetter -ne 'C' -and $_.DriveType -eq 'Fixed' -and $_.FileSystemType -eq 'NTFS' -and $_.Size -gt 1GB } | Select-Object -First 1).DriveLetter + ':'
