# Timings: FileHub's engine against Windows' own, same files. -Work: folder on drive 1 (inside TEMP's drive), -Other: folder on another drive.
param([string]$Exe, [string]$Work, [string]$Other, [string]$Data, [int]$Rounds = 3, [int]$Files = 1000, [string[]]$Do = @('copy','copyother','move','perm','bin','loose','big'))
$ErrorActionPreference = 'Stop'
$env:FILEHUB_DATA = $Data; $env:FILEHUB_INSTANCE = 'timing'; $env:TEMP = $Work; $env:TMP = $Work
[void][IO.Directory]::CreateDirectory($Data); [void][IO.Directory]::CreateDirectory($Work); [void][IO.Directory]::CreateDirectory($Other)
Add-Type @"
using System; using System.Diagnostics; using System.Runtime.InteropServices;
public static class Sh {
 [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct OP { public IntPtr h; public uint f; public string from; public string to; public ushort flags; public bool aborted; public IntPtr map; public string title; }
 [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperationW(ref OP op);
 public static string Do(uint f, string[] from, string to, bool undo) { var op = new OP { f = f, from = string.Join("\0", from) + "\0\0", to = to == null ? null : to + "\0\0", flags = (ushort)(0x4 | 0x10 | 0x200 | 0x400 | (undo ? 0x40 : 0)) };
  var w = Stopwatch.StartNew(); int r = SHFileOperationW(ref op); return (r != 0 || op.aborted) ? "error " + r : w.ElapsedMilliseconds.ToString(); } }
"@
function FH([string[]]$a) { $p = Start-Process $Exe -ArgumentList (@('--test') + $a) -PassThru -WindowStyle Hidden; if (!$p.WaitForExit(300000)) { $p.Kill(); throw 'hung' }; $p.ExitCode }
function Work-Ms { if ((Get-Content "$Data\filework-report.txt" -TotalCount 1) -match '^OK in (\d+) ms') { $Matches[1] } else { 'not ok' } }
function Del-Ms { if ((Get-Content "$Data\filedelete.txt" -TotalCount 1) -match ': (\d+) ms') { $Matches[1] } else { 'not ok' } }
function Tree([string]$d, [int]$n, [int]$size, [int]$folders) { $b = New-Object byte[] $size; $r = New-Object Random; for ($i = 0; $i -lt $n; $i++) { $f = if ($folders) { "$d\f$($i % $folders)" } else { $d }; if ($i -lt [Math]::Max(1, $folders)) { [void][IO.Directory]::CreateDirectory($f) }; $r.NextBytes($b); [IO.File]::WriteAllBytes("$f\$i.bin", $b) } }
function Wipe([string]$d) { if ([IO.Directory]::Exists($d)) { [IO.Directory]::Delete($d, $true) } }
$res = [ordered]@{}; function Note($k, $v) { if (!$res[$k]) { $res[$k] = @() }; $res[$k] += $v }
foreach ($n in 1..$Rounds) { foreach ($t in $Do) {
  $src = "$Work\t$t"; Wipe $src
  if ($t -eq 'big') { Tree $src 1 1GB 0 } elseif ($t -eq 'loose') { Tree $src $Files 8KB 0 } else { Tree $src $Files 8KB 20 }
  foreach ($who in 'Windows', 'FileHub') {
    $dst = if ($t -eq 'copy') { "$Work\out" } else { "$Other\out" }; Wipe $dst; [void][IO.Directory]::CreateDirectory($dst)
    if (![IO.Directory]::Exists($src) -or @([IO.Directory]::GetFileSystemEntries($src)).Count -eq 0) { Wipe $src; if ($t -eq 'loose') { Tree $src $Files 8KB 0 } else { Tree $src $Files 8KB 20 } }
    Start-Sleep -Milliseconds 700
    $ms = switch ($t) {
      { $_ -in 'copy','copyother','big' } { if ($who -eq 'Windows') { [Sh]::Do(2, @($src), $dst, $false) } else { [void](FH @('--filework','copy',$dst,'skip',$src)); Work-Ms } }
      'move' { if ($who -eq 'Windows') { [Sh]::Do(1, @($src), $dst, $false) } else { [void](FH @('--filework','move',$dst,'skip',$src)); Work-Ms } }
      'perm' { if ($who -eq 'Windows') { [Sh]::Do(3, @($src), $null, $false) } else { [void](FH @('--filedelete','permanent',$src)); Del-Ms } }
      'bin' { if ($who -eq 'Windows') { [Sh]::Do(3, @($src), $null, $true) } else { [void](FH @('--filedelete','bin',$src)); Del-Ms } }
      'loose' { if ($who -eq 'Windows') { [Sh]::Do(3, [IO.Directory]::GetFiles($src), $null, $true) } else { [void](FH @('--filedelete','bin',"$src\*")); Del-Ms } }
    }
    Note "$t / $who" $ms
    Wipe $dst
  }
  Wipe $src
} }
$res.GetEnumerator() | ForEach-Object { "{0,-22} {1}" -f $_.Key, ($_.Value -join ', ') }
Remove-Item $Data -Recurse -Force -ErrorAction SilentlyContinue
