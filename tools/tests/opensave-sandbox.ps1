# The strip under Open and Save windows, tested in Windows Sandbox: nothing reaches this PC's keyboard, mouse or focus
# (the Sandbox window sits on a desktop of its own). Prints PASS/FAIL lines. Won't run beside another Sandbox.
#   .\opensave-sandbox.ps1 -App <folder with a published FileHub.exe> -Work <new scratch folder, deleted by you after>
param([Parameter(Mandatory)][string]$App, [Parameter(Mandatory)][string]$Work)
$ErrorActionPreference = 'Stop'
if (Get-Process WindowsSandbox, WindowsSandboxClient, WindowsSandboxRemoteSession -ErrorAction SilentlyContinue) { throw 'A Sandbox is already running: not touching it.' }
New-Item -ItemType Directory -Force "$Work\app" | Out-Null
Copy-Item "$App\FileHub.exe" "$Work\app\FileHub.exe"
Copy-Item "$PSScriptRoot\opensave-guest.ps1" $Work
Remove-Item "$Work\result.txt" -ErrorAction SilentlyContinue
# the Sandbox has no Edge of its own: this PC's, read-only
$edge = "${env:ProgramFiles(x86)}\Microsoft\Edge\Application"
# the browser removed: its core files are still Edge
if (!(Test-Path "$edge\msedge.exe")) { $edge = Get-ChildItem "${env:ProgramFiles(x86)}\Microsoft\EdgeCore\*\msedge.exe" -ea 0 | Sort-Object { [version]$_.Directory.Name } | Select-Object -Last 1 -ExpandProperty DirectoryName }
$edgeMap = if (Test-Path "$edge\msedge.exe") { "<MappedFolder><HostFolder>$edge</HostFolder><SandboxFolder>C:\Edge</SandboxFolder><ReadOnly>true</ReadOnly></MappedFolder>" }
@"
<Configuration>
  <Networking>Disable</Networking><ClipboardRedirection>Disable</ClipboardRedirection><PrinterRedirection>Disable</PrinterRedirection>
  <AudioInput>Disable</AudioInput><VideoInput>Disable</VideoInput><MemoryInMB>4096</MemoryInMB>
  <MappedFolders><MappedFolder><HostFolder>$((Resolve-Path $Work).Path)</HostFolder><SandboxFolder>C:\Share</SandboxFolder></MappedFolder>$edgeMap</MappedFolders>
  <LogonCommand><Command>cmd /c net stop audiosrv /y &amp; powershell -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File C:\Share\opensave-guest.ps1</Command></LogonCommand>
</Configuration>
"@ | Set-Content "$Work\test.wsb" -Encoding utf8
Add-Type @'
using System; using System.Runtime.InteropServices; using System.Text;
public static class Desk {
  [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct SI { public int cb; public string r, desktop, title; public int x,y,w,h,cx,cy,fill,flags; public short show, r2; public IntPtr r3,i,o,e; }
  [StructLayout(LayoutKind.Sequential)] struct PI { public IntPtr p,t; public int pid,tid; }
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr CreateDesktopW(string n, IntPtr a, IntPtr b, int f, uint access, IntPtr s);
  [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern bool CreateProcessW(string app, StringBuilder cmd, IntPtr a, IntPtr b, bool inherit, uint flags, IntPtr env, string dir, ref SI si, out PI pi);
  static IntPtr desk = CreateDesktopW("fhsandbox", IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
  public static int Start(string cmd) { if (desk == IntPtr.Zero) throw new Exception("no desktop"); var si = new SI { desktop = "winsta0\\fhsandbox" }; si.cb = Marshal.SizeOf(si); PI pi;
    if (!CreateProcessW(null, new StringBuilder(cmd), IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, null, ref si, out pi)) throw new System.ComponentModel.Win32Exception();
    return pi.pid; }
}
'@
[void][Desk]::Start("$env:SystemRoot\System32\WindowsSandbox.exe `"$((Resolve-Path "$Work\test.wsb").Path)`"")
try {
  for ($i = 0; $i -lt 300 -and !((Test-Path "$Work\result.txt") -and (Get-Content "$Work\result.txt" -Tail 1 -ErrorAction SilentlyContinue) -eq 'END'); $i++) { Start-Sleep 2 }
  if (Test-Path "$Work\result.txt") { Get-Content "$Work\result.txt" } else { 'FAIL the Sandbox wrote nothing in 10 minutes' }
} finally {
  # only the one started above: there was none before
  # Windows 11's Sandbox: closing its processes leaves the virtual machine running, `wsb stop` ends it
  $wsb = "$env:LOCALAPPDATA\Microsoft\WindowsApps\wsb.exe"
  if (Test-Path $wsb) { (& $wsb list --raw | ConvertFrom-Json).WindowsSandboxEnvironments | ForEach-Object { & $wsb stop --id $_.Id | Out-Null } }
  Get-Process WindowsSandbox* -ErrorAction SilentlyContinue | Stop-Process -Force
}
