# Does this build really start and open a window? --selftest opens none, so it passes on a build that can't.
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\tests\start-check.ps1 -Exe src\FileHub\bin\Debug\net10.0-windows\win-x64\FileHub.exe
# Starts a test copy of its own (own instance name and data, off-screen, never focused), opens one folder window, closes it.
# Exit code 0: it did; 1: it didn't, with one line saying why. Windows PowerShell 5.1; stands alone, no lib.ps1.
#   -Names: also that the version stands by the name: "FileHub 1.2.3 - <folder>" in the folder window's own header, its Windows title only the
#   folder's name (AutoHotkey scripts match it), and "File Hub 1.2.3" as the Hub's title and header.
param([Parameter(Mandatory)][string]$Exe, [switch]$Names)
$ErrorActionPreference = 'Stop'
$name = "start-check-$PID"; $work = Join-Path ([IO.Path]::GetTempPath()) "filehub-$name"; $folder = "$work\$name"; $data = "$work\data"
$app = $null; $why = $null; $clock = [Diagnostics.Stopwatch]::StartNew()

Add-Type @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class StartCheck {
  delegate bool Each(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(Each e, IntPtr l);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] static extern IntPtr SendMessageTimeoutW(IntPtr h, uint m, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr r);
  [DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);
  // the process's visible windows: handle, class, title
  public static List<string[]> Windows(int of) {
    var all = new List<string[]>();
    EnumWindows((h, l) => { int pid; GetWindowThreadProcessId(h, out pid);
      if (pid == of && IsWindowVisible(h)) { var c = new StringBuilder(256); var t = new StringBuilder(256); GetClassNameW(h, c, 256); GetWindowTextW(h, t, 256); all.Add(new[] { h.ToString(), c.ToString(), t.ToString() }); }
      return true; }, IntPtr.Zero);
    return all; }
  public static bool Answers(string h, uint ms) { IntPtr r; return SendMessageTimeoutW(new IntPtr(long.Parse(h)), 0, IntPtr.Zero, IntPtr.Zero, 0, ms, out r) != IntPtr.Zero; }
}
'@

# --test and the copy's own name go on every launch, in the child's environment only
function Start-Own([string]$What) {
  $i = New-Object Diagnostics.ProcessStartInfo $Exe, "--test $What"
  $i.UseShellExecute = $false; $i.WorkingDirectory = $work
  $i.EnvironmentVariables['FILEHUB_INSTANCE'] = $name; $i.EnvironmentVariables['FILEHUB_DATA'] = $data
  $p = [Diagnostics.Process]::Start($i); [void]$p.Handle; $p
}
# in test mode an unhandled error is logged, not shown
function Get-Unhandled {
  foreach ($f in @(Get-ChildItem "$data\logs" -Filter *.log -ErrorAction SilentlyContinue)) {
    $s = [IO.File]::Open($f.FullName, 'Open', 'Read', 'ReadWrite,Delete'); $r = New-Object IO.StreamReader $s
    try { $lines = $r.ReadToEnd() -split "`r?`n" } finally { $r.Dispose() }
    for ($n = 0; $n -lt $lines.Count; $n++) { if ($lines[$n] -match '\[ERROR\] Unhandled') { return "$($lines[$n] -replace '^.*?\[ERROR\] ', ''): $($lines[$n + 1])" } }
  }
}
function Get-Trouble {
  $e = Get-Unhandled; if ($e) { return "it hit an error: $e" }
  if ($app.HasExited) { return "it ended by itself (exit code $($app.ExitCode))" }
  $box = [StartCheck]::Windows($app.Id) | Where-Object { $_[1] -eq '#32770' } | Select-Object -First 1
  if ($box) { "it shows a message: $($box[2])" }
}

# the texts a window shows, read through UI Automation (nothing is pressed or focused)
function Get-Texts([string]$Handle) {
  Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
  $a = [Windows.Automation.AutomationElement]; $text = New-Object Windows.Automation.PropertyCondition $a::ControlTypeProperty, ([Windows.Automation.ControlType]::Text)
  @($a::FromHandle([IntPtr][long]$Handle).FindAll('Descendants', $text) | ForEach-Object { $_.Current.Name })
}
function Get-WrongName {
  $v = ([version](Get-Item -LiteralPath $Exe).VersionInfo.FileVersion).ToString(3)
  if ((Get-Texts $window[0]) -notcontains "FileHub $v - $name") { return "the folder window's header isn't 'FileHub $v - $name'" }
  [void](Start-Own '--hub').WaitForExit(20000)
  for ($i = 0; $i -lt 200 -and !$hub; $i++) { $hub = [StartCheck]::Windows($app.Id) | Where-Object { $_[2] -like 'File Hub*' } | Select-Object -First 1; Start-Sleep -Milliseconds 100 }
  if (!$hub) { return 'the Hub never opened, or its title has no File Hub in it' }
  if ($hub[2] -cne "File Hub $v") { return "the Hub's title is '$($hub[2])', not 'File Hub $v'" }
  if ((Get-Texts $hub[0]) -notcontains "File Hub $v") { return "the Hub's header isn't 'File Hub $v'" }
}

try {
  $Exe = (Resolve-Path -LiteralPath $Exe).ProviderPath
  [void][IO.Directory]::CreateDirectory($folder); [void][IO.Directory]::CreateDirectory($data)
  # nothing of this PC is indexed, nothing is downloaded, no hotkeys
  $settings = @{ Index = @{ IndexAllFixedDrives = $false; Roots = @($folder); ContentIndexing = $false; GetLibrary = $false }; General = @{ HubHotkey = '' }; StartMenu = @{ ReplaceWinKey = $false; ReplaceWinE = $false } }
  [IO.File]::WriteAllText("$data\settings.json", ($settings | ConvertTo-Json -Depth 4))
  [void][StartCheck]::SetErrorMode(0x0003)   # inherited: a crash gives no Windows box on the owner's screen

  $app = Start-Own "`"$folder`""
  $window = $null
  while (!$window -and !($why = Get-Trouble)) {
    if ($clock.Elapsed.TotalSeconds -gt 60) { $why = 'no window came in 60 s'; break }
    $window = [StartCheck]::Windows($app.Id) | Where-Object { $_[2] -eq $name } | Select-Object -First 1
    if (!$window) { Start-Sleep -Milliseconds 100 }
  }
  $opened = $clock.Elapsed.TotalSeconds
  if (!$why -and ![StartCheck]::Answers($window[0], 20000)) { $why = 'its window opened but never answered' }
  if (!$why) { $why = Get-Trouble }
  if (!$why -and $Names) { $why = Get-WrongName }
  if (!$why) {
    $bye = Start-Own '--exit'
    if (!$bye.WaitForExit(20000)) { $bye.Kill() }
    if (!$app.WaitForExit(30000)) { $why = "it didn't close when told to" }
    elseif ($app.ExitCode) { $why = "it crashed while closing (exit code $($app.ExitCode))" }
    else { $why = Get-Unhandled }
  }
}
catch { $why = "$($_.Exception.Message)" }
finally {
  # only the process started here, and its own children
  if ($app -and !$app.HasExited) { & "$env:SystemRoot\System32\taskkill.exe" /PID $app.Id /T /F | Out-Null; [void]$app.WaitForExit(10000) }
  for ($i = 0; (Test-Path -LiteralPath $work) -and $i -lt 50; $i++) { try { Remove-Item -LiteralPath $work -Recurse -Force } catch { Start-Sleep -Milliseconds 200 } }
  if (Test-Path -LiteralPath $work) { "start-check: couldn't delete $work" }
}
if ($why) { "start-check FAILED: $why"; exit 1 }
'start-check: a window opened in {0:N1} s, closed after {1:N1} s' -f $opened, $clock.Elapsed.TotalSeconds
if ($Names) { 'the version stands by every name' }
exit 0
