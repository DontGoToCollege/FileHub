# Quick preview tests: a test copy on a desktop of its own (nothing can take the foreground). Dot-source it; $S is the throwaway folder.
param([string]$S = "$env:TEMP\filehub-preview", [string]$Library = "$PSScriptRoot\..\..\FileHub-Library")
$T = "$S\t"; $D = "$S\data"
$exe = (Get-ChildItem "$PSScriptRoot\..\..\src\FileHub\bin\Debug" -Recurse -Filter FileHub.exe | Select-Object -First 1).FullName
$env:FILEHUB_INSTANCE = "preview-$(Split-Path $S -Leaf)"; $env:FILEHUB_DATA = $D; $env:FILEHUB_LIBRARY = $Library
Add-Type @'
using System; using System.Runtime.InteropServices; using System.Text;
public static class Desk {
  [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct SI { public int cb; public string r, desktop, title; public int x,y,w,h,cx,cy,fill,flags; public short show, r2; public IntPtr r3,i,o,e; }
  [StructLayout(LayoutKind.Sequential)] struct PI { public IntPtr p,t; public int pid,tid; }
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr CreateDesktopW(string n, IntPtr a, IntPtr b, int f, uint access, IntPtr s);
  [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern bool CreateProcessW(string app, StringBuilder cmd, IntPtr a, IntPtr b, bool inherit, uint flags, IntPtr env, string dir, ref SI si, out PI pi);
  [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
  static IntPtr desk = CreateDesktopW("fhpreview", IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
  public static int Run(string exe, string args, int waitMs) { if (desk == IntPtr.Zero) throw new Exception("no desktop"); var si = new SI { desktop = "winsta0\\fhpreview" }; si.cb = Marshal.SizeOf(si); PI pi;
    if (!CreateProcessW(null, new StringBuilder("\"" + exe + "\" " + args), IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, null, ref si, out pi)) throw new System.ComponentModel.Win32Exception();
    if (waitMs > 0) WaitForSingleObject(pi.p, (uint)waitMs); return pi.pid; }
}
'@
function New-Data($more = @{}) {
  New-Item -ItemType Directory -Force $D, $T | Out-Null
  $j = @{ Index = @{ IndexAllFixedDrives = $false; Roots = @($T); ContentIndexing = $false }; General = @{ HubHotkey = '' }; StartMenu = @{ ReplaceWinKey = $false; ReplaceWinE = $false }; Explorer = @{ ShowPreviewPane = $false } }
  foreach ($k in $more.Keys) { $j[$k] = $more[$k] }
  [IO.File]::WriteAllText("$D\settings.json", ($j | ConvertTo-Json -Depth 5))
}
function Start-Copy { $script:fh = [Desk]::Run($exe, '--test --tray', 0); for ($i = 0; $i -lt 100 -and !(Get-ChildItem "$D\logs" -Filter *.log -ea 0 | Get-Content | Select-String 'Startup to idle' -Quiet); $i++) { Start-Sleep -Milliseconds 200 }; Start-Sleep 1 }
function Send($a, $ms = 500) { [void][Desk]::Run($exe, "--test $a", 15000); Start-Sleep -Milliseconds $ms }
function State { Remove-Item "$S\state.json" -ErrorAction SilentlyContinue; Send "--viewer-state `"$S\state.json`"" 100; for ($i = 0; $i -lt 200 -and -not (Test-Path "$S\state.json"); $i++) { Start-Sleep -Milliseconds 100 }; Get-Content "$S\state.json" -Raw | ConvertFrom-Json }
function Key($g, $focus = 'list', $ms = 500) { Send "--viewer key $g $focus" $ms }
function Say($what) { $s = State; $q = $s.quickPreview
  "$what | open=$($q.open) $($q.openMs) ms sel=$(if ($s.selected) { Split-Path $s.selected -Leaf }) side=$(if ($s.shown) { Split-Path $s.shown -Leaf })"
  foreach ($c in $q.cards) { "    $(Split-Path $c.file -Leaf): $($c.as)/$($c.part) stage=$($c.stage) content=$($c.contentMs) sharp=$($c.sharpMs) text=$($c.textLength) rows=$($c.rows) note='$($c.note)' view=$($c.viewButton) mpv=$($c.mpv.stage),pause=$($c.mpv.pause),mute=$($c.mpv.mute),first=$($c.mpv.firstFrameMs) audio=$($c.audio.stage) pdf=$($c.pdf.pages) err=$($c.error)" } }
function Mpvs { @(Get-CimInstance Win32_Process -Filter "Name='mpv.exe'" | Where-Object { $_.CommandLine -match "filehub-mpv-$fh-" }).Count }
function PdfHosts { @(Get-CimInstance Win32_Process -Filter "Name='FileHub.exe'" | Where-Object { $_.ParentProcessId -eq $fh -and $_.CommandLine -match '--pdf-host' }).Count }
function Stop-Copy { Send '--exit' 500; for ($i = 0; $i -lt 100 -and (Get-Process -Id $fh -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 100 }; if (Get-Process -Id $fh -ErrorAction SilentlyContinue) { "still running: stopping own pid $fh"; Stop-Process -Id $fh -Force } }
function Show-Log($pat, $n = 30) { Get-ChildItem "$D\logs" -Filter *.log | ForEach-Object { Get-Content $_.FullName } | Select-String $pat | Select-Object -Last $n | ForEach-Object { $_.Line } }
