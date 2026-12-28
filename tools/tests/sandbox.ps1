# Starts a Windows Sandbox on a desktop of its own (nothing reaches this PC's keyboard, mouse or focus) that runs any
# script dropped into <Work>\cmd, with <Work> as C:\Share. Won't run beside another Sandbox.
#   .\sandbox.ps1 -Work <new scratch folder with what the scripts need>   returns once the Sandbox answers
#   .\sandbox.ps1 -Work <the same folder> -Stop                          closes it
param([Parameter(Mandatory)][string]$Work, [switch]$Stop)
$ErrorActionPreference = 'Stop'
$Work = (New-Item -ItemType Directory -Force $Work).FullName
if ($Stop) {
  # only the one this folder started: its process ids were written down at the start
  foreach ($id in Get-Content "$Work\sandbox.pids") { $p = Get-Process -Id $id -ErrorAction SilentlyContinue; if ($p -and $p.Name -like 'WindowsSandbox*') { Stop-Process -Id $id -Force } }
  return
}
if (Get-Process WindowsSandbox* -ErrorAction SilentlyContinue) { throw 'A Sandbox is already running: not touching it.' }
New-Item -ItemType Directory -Force "$Work\cmd" | Out-Null
Remove-Item "$Work\cmd\*" -Force
Copy-Item "$PSScriptRoot\sandbox-agent.ps1" $Work
@"
<Configuration>
  <Networking>Disable</Networking><ClipboardRedirection>Disable</ClipboardRedirection><PrinterRedirection>Disable</PrinterRedirection>
  <AudioInput>Disable</AudioInput><VideoInput>Disable</VideoInput><MemoryInMB>4096</MemoryInMB>
  <MappedFolders><MappedFolder><HostFolder>$Work</HostFolder><SandboxFolder>C:\Share</SandboxFolder></MappedFolder></MappedFolders>
  <LogonCommand><Command>cmd /c net stop audiosrv /y &amp; powershell -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File C:\Share\sandbox-agent.ps1</Command></LogonCommand>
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
[void][Desk]::Start("$env:SystemRoot\System32\WindowsSandbox.exe `"$Work\test.wsb`"")
for ($i = 0; $i -lt 90 -and !(Test-Path "$Work\cmd\agent.ready"); $i++) { Start-Sleep 2 }
@(Get-Process WindowsSandbox* -ErrorAction SilentlyContinue).Id | Set-Content "$Work\sandbox.pids"
if (!(Test-Path "$Work\cmd\agent.ready")) { throw 'The Sandbox did not answer in 3 minutes' }
'Sandbox ready'
