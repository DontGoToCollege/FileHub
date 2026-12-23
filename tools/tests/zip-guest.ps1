# Runs INSIDE the test PC, after guest.ps1: helpers for the zip safety tests. Everything lives in C:\Test\z (or -Root, on another small drive).
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
function ZipReport { Get-Content C:\Test\data\zip-report.txt -Raw -Encoding UTF8 }
function New-ZipTest([string]$root = 'C:\Test\z', [int]$entries = 60, [int]$big = 6MB) {
    if (Test-Path $root) { cmd /c "rd /s /q `"$root`"" }; Clear-RecycleBin -Force -ErrorAction SilentlyContinue
    Remove-Item C:\Test\data\filework -Recurse -Force -ErrorAction SilentlyContinue; Remove-Item C:\Test\data\zip-held.txt -ErrorAction SilentlyContinue
    [void][IO.Directory]::CreateDirectory("$root\src\d"); $r = New-Object Random 9
    $z = [IO.Compression.ZipFile]::Open("$root\k.zip", 'Create')
    for ($i = 0; $i -lt $entries; $i++) { $b = New-Object byte[] (2000 + $i); $r.NextBytes($b); $s = $z.CreateEntry("f/$i.bin").Open(); $s.Write($b, 0, $b.Length); $s.Dispose() }
    $b = New-Object byte[] $big; $r.NextBytes($b); $s = $z.CreateEntry('big.bin').Open(); $s.Write($b, 0, $b.Length); $s.Dispose(); $z.Dispose()
    for ($i = 0; $i -lt 40; $i++) { $b = New-Object byte[] (3000 + $i); $r.NextBytes($b); [IO.File]::WriteAllBytes("$root\src\d\n$i.bin", $b) }
    $b = New-Object byte[] $big; $r.NextBytes($b); [IO.File]::WriteAllBytes("$root\src\a.bin", $b)
}
# what a zip holds, by content; a zip that can't be read in full holds nothing
function InZip([string]$f) { $h = @(); try { $z = [IO.Compression.ZipFile]::OpenRead($f); try { foreach ($e in $z.Entries) { if ($e.Name) { $s = $e.Open(); try { $h += [BitConverter]::ToString($sha.ComputeHash($s)) } finally { $s.Dispose() } } } } finally { $z.Dispose() } } catch { return $null }; $h }
# every content that has to survive: the zip's own and the originals'
function ZipWant([string]$root = 'C:\Test\z') { @(InZip "$root\k.zip") + @(Get-ChildItem "$root\src" -Recurse -File | ForEach-Object { Hash $_.FullName }) }
# where it all is now: the zip in its place, the originals, and what's in a bin under a name it can be restored by
function ZipCheck([string[]]$want, [string]$root = 'C:\Test\z') {
    $have = @{}; $now = $null; $bins = 0; $noname = 0
    if (Test-Path "$root\k.zip") { $now = InZip "$root\k.zip"; foreach ($h in $now) { $have[$h] = 1 } }
    foreach ($f in Get-ChildItem "$root\src" -Recurse -Force -File -ErrorAction SilentlyContinue) { $have[(Hash $f.FullName)] = 1 }
    foreach ($bin in Bins) { foreach ($d in Get-ChildItem $bin -Force -Directory -ErrorAction SilentlyContinue) { foreach ($it in Get-ChildItem $d.FullName -Force -Filter '$R*' -ErrorAction SilentlyContinue) {
        $i = Join-Path $d.FullName ('$I' + $it.Name.Substring(2)); if (!(Test-Path -LiteralPath $i) -or (Get-Item -LiteralPath $i -Force).Length -lt 30) { $noname++; continue }; $bins++
        $files = if ($it.PSIsContainer) { Get-ChildItem -LiteralPath $it.FullName -Recurse -Force -File } else { $it }
        foreach ($f in $files) { if ($f.Extension -eq '.zip') { foreach ($h in InZip $f.FullName) { $have[$h] = 1 } } else { $have[(Hash $f.FullName)] = 1 } } } } }
    $lost = @($want | Where-Object { !$have[$_] }).Count
    $zip = if ($now) { "whole with $(@($now).Count)" } elseif (Test-Path "$root\k.zip") { 'DAMAGED' } else { 'not there' }
    [pscustomobject]@{ Lost = $lost; Bad = $lost -gt 0 -or $zip -eq 'DAMAGED'; Zip = $zip; Text = "lost $lost of $($want.Count), zip $zip, originals $(@(Get-ChildItem "$root\src" -Recurse -Force -File -ErrorAction SilentlyContinue).Count) of 41, in the bin $bins, without a name $noname, temp files $(@(Get-ChildItem $root -Force -Filter *.fhpart -ErrorAction SilentlyContinue).Count)" }
}
$zipStages = 'planned', 'zip recorded', 'carried', 'added', 'added:20', 'written', 'checked', 'planned:2', 'recorded', 'before old binned', 'old binned', 'replaced', 'before originals', 'originals gone'
