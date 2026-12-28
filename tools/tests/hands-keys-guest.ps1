# Runs INSIDE the test PC, on its desktop, for the key checks in hands.ps1.
# "other": another program, a window "Other program" at 1500,40 that registers Ctrl+Shift+N and Alt+J as hotkeys (each press adds CSN or AltJ to
# C:\Test\hot.txt) until C:\Test\hot.stop is there. "busy": holds FileHub's UI thread (the window in front must be FileHub's) from
# C:\Test\busy.on until C:\Test\busy.off is there, as a window too busy to read its keys would be.
if ($args[0] -eq 'other') {
  Add-Type -ReferencedAssemblies System.Windows.Forms, System.Drawing @'
using System; using System.IO; using System.Runtime.InteropServices; using System.Windows.Forms;
public class Other : Form {
  [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
  public Other() { Text = "Other program"; StartPosition = FormStartPosition.Manual; Left = 1500; Top = 40; Width = 380; Height = 200; TopMost = true;
    var t = new Timer { Interval = 100 }; t.Tick += (s, e) => { if (File.Exists(@"C:\Test\hot.stop")) Close(); }; t.Start(); }
  protected override void OnShown(EventArgs e) { base.OnShown(e);
    bool a = RegisterHotKey(Handle, 1, 2 | 4, 0x4E), b = RegisterHotKey(Handle, 2, 1, 0x4A); File.WriteAllText(@"C:\Test\hot.on", a && b ? "ok" : "no"); }
  protected override void WndProc(ref Message m) { if (m.Msg == 0x312) File.AppendAllText(@"C:\Test\hot.txt", ((int)m.WParam == 1 ? "CSN" : "AltJ") + "\r\n"); base.WndProc(ref m); }
}
'@
  Remove-Item C:\Test\hot.on, C:\Test\hot.txt, C:\Test\hot.stop -ErrorAction SilentlyContinue
  [System.Windows.Forms.Application]::Run((New-Object Other)); return }
if ($args[0] -eq 'busy') {
  Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Hold {
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
  [DllImport("kernel32.dll")] public static extern IntPtr OpenThread(int access, bool inherit, uint id);
  [DllImport("kernel32.dll")] public static extern int SuspendThread(IntPtr t);
  [DllImport("kernel32.dll")] public static extern int ResumeThread(IntPtr t);
}
'@
  Remove-Item C:\Test\busy.on, C:\Test\busy.off -ErrorAction SilentlyContinue
  $id = 0; $thread = [Hold]::GetWindowThreadProcessId([Hold]::GetForegroundWindow(), [ref]$id)
  if ((Get-Process -Id $id).ProcessName -ne 'FileHub') { Set-Content C:\Test\busy.on 'not in front'; return }
  $h = [Hold]::OpenThread(2, $false, $thread)   # THREAD_SUSPEND_RESUME
  [void][Hold]::SuspendThread($h)
  try { Set-Content C:\Test\busy.on 'held'; $t = [Diagnostics.Stopwatch]::StartNew(); while (!(Test-Path C:\Test\busy.off) -and $t.Elapsed.TotalSeconds -lt 20) { Start-Sleep -Milliseconds 50 } }
  finally { [void][Hold]::ResumeThread($h) }
  return }
