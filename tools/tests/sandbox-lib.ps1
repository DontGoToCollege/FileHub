# Helpers for the scripts run inside Windows Sandbox (sandbox.ps1): dot-source. FileHub builds are in C:\Share\after (and
# \before, to compare); everything they make is under C:\T.
if ($env:USERNAME -ne 'WDAGUtilityAccount' -and !($env:USERNAME -eq 'tester' -and (Get-CimInstance Win32_ComputerSystem).Model -eq 'Virtual Machine')) { throw 'Sandbox or test PC only' }
$App = 'C:\Share\after\FileHub.exe'
[void][IO.Directory]::CreateDirectory('C:\T')
Add-Type @"
using System; using System.Diagnostics; using System.Runtime.InteropServices;
public static class Sh {
 [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct OP { public IntPtr h; public uint f; public string from; public string to; public ushort flags; public bool aborted; public IntPtr map; public string title; }
 [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperationW(ref OP op);
 // flags: 0x1 many targets, 0x4 silent, 0x10 yes to all, 0x40 undo, 0x200 make folders, 0x400 no error windows
 public static int Do(uint f, string[] from, string to, ushort flags) { var op = new OP { f = f, from = string.Join("\0", from) + "\0\0", to = to == null ? null : to + "\0\0", flags = flags }; return SHFileOperationW(ref op); }
 [StructLayout(LayoutKind.Sequential)] struct Q { public int size; public long bytes, items; }
 [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBinW(string root, ref Q q);
 public static long BinItems(string root) { var q = new Q(); q.size = Marshal.SizeOf(q); SHQueryRecycleBinW(root, ref q); return q.items; }
 [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHEmptyRecycleBinW(IntPtr h, string root, uint flags);
}
"@
$Sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$Bin = "C:\`$Recycle.Bin\$Sid"
function Wipe([string]$d) { if (Test-Path -LiteralPath $d) { cmd /c "rmdir /s /q `"\\?\$d`"" } }
function Tree([string]$d, [int]$n = 1000, [int]$size = 8KB, [int]$folders = 20) {
  $b = New-Object byte[] $size; $r = New-Object Random 7
  for ($i = 0; $i -lt $n; $i++) { $f = if ($folders) { "$d\f$($i % $folders)" } else { $d }; if ($i -lt [Math]::Max(1, $folders)) { [void][IO.Directory]::CreateDirectory($f) }; $r.NextBytes($b); [IO.File]::WriteAllBytes("$f\$i.bin", $b) }
}
# everything under a folder as lines, links not entered: what two copies of it must agree on
function State([string]$d) {
  if (!(Test-Path -LiteralPath $d)) { return '(nothing)' }
  $out = New-Object Collections.Generic.List[string]
  function Walk($at, $rel) {
    foreach ($i in Get-ChildItem -LiteralPath $at -Force | Sort-Object Name) {
      $n = "$rel$($i.Name)"; $link = [bool]($i.Attributes -band [IO.FileAttributes]::ReparsePoint)
      if ($i.PSIsContainer) { $out.Add("$n\ [$($i.Attributes)] w=$($i.LastWriteTimeUtc.Ticks)"); if (!$link) { Walk $i.FullName "$n\" } }
      else { $s = (Get-Item -LiteralPath $i.FullName -Force -Stream * | ForEach-Object Stream) -join ','; $out.Add("$n [$($i.Attributes)] $($i.Length) w=$($i.LastWriteTimeUtc.Ticks) $(if (!$link) { (Get-FileHash -LiteralPath $i.FullName).Hash.Substring(0,16) }) $s") }
    }
  }
  # read twice: NTFS can list a just-filled folder with an old write time until it has been opened once
  Walk $d ''; $out.Clear(); Walk $d ''
  $out -join "`n"
}
function Log-Count([string]$text) { @(Get-Content C:\T\data\logs\*.log -ErrorAction SilentlyContinue | Select-String $text -SimpleMatch).Count }
function Wait-Until([scriptblock]$ready, [string]$what, [double]$seconds = 60) { $t = [Diagnostics.Stopwatch]::StartNew(); while (!(& $ready)) { if ($t.Elapsed.TotalSeconds -gt $seconds) { throw "Waited $seconds s in vain for: $what" }; Start-Sleep -Milliseconds 50 } }
# a test copy of FileHub in the tray, its own data folder; Send hands a second launch's command to it
function Start-App([string]$exe = $App) {
  $env:FILEHUB_INSTANCE = 'box'; $env:FILEHUB_DATA = 'C:\T\data'
  [void][IO.Directory]::CreateDirectory($env:FILEHUB_DATA)
  if (!(Test-Path "$env:FILEHUB_DATA\settings.json")) { '{"Index":{"IndexAllFixedDrives":false,"Roots":["C:\\T\\index"],"ContentIndexing":false},"General":{"HubHotkey":""},"StartMenu":{"ReplaceWinKey":false,"ReplaceWinE":false}}' | Set-Content "$env:FILEHUB_DATA\settings.json" }
  [void][IO.Directory]::CreateDirectory('C:\T\index')
  $n = Log-Count 'Startup to idle'; Start-Process $exe -ArgumentList '--test','--tray'; Wait-Until { (Log-Count 'Startup to idle') -gt $n } 'FileHub to start'
}
function Send([string[]]$a, [string]$exe = $App) { Start-Process $exe -ArgumentList (@('--test') + ($a | ForEach-Object { "`"$_`"" })) -Wait }
function Stop-App { Get-Process FileHub -ErrorAction SilentlyContinue | Stop-Process -Force; Wait-Until { !(Get-Process FileHub -ErrorAction SilentlyContinue) } 'FileHub to end' 20 }
function Run-Wait([string[]]$a, [string]$exe = $App) {
  $env:FILEHUB_INSTANCE = 'work'; $env:FILEHUB_DATA = 'C:\T\work'; $env:TEMP = 'C:\T'; $env:TMP = 'C:\T'
  [void][IO.Directory]::CreateDirectory($env:FILEHUB_DATA)
  $p = Start-Process $exe -ArgumentList (@('--test') + ($a | ForEach-Object { "`"$_`"" })) -PassThru -WindowStyle Hidden
  $null = $p.Handle; if (!$p.WaitForExit(120000)) { $p.Kill(); return 'hung' }; $p.ExitCode
}
function Check($ok, [string]$what) { if ($ok) { "PASS $what" } else { "FAIL $what" } }
