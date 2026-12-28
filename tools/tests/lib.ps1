# The shared helpers for every script here that drives a test copy of FileHub. Add what's missing here, not in a script of your own.
#   . "$PSScriptRoot\lib.ps1" -Name redo      gives $S (throwaway folder), $T (files to work on), $D (the copy's data)
#   New-Data; Start-Copy                      a --test copy on a hidden desktop of its own: nothing it does can take the owner's focus
#   Send '--undo' -Log 'Test undo:'           drives it, and goes on when that log line appears (without -Log: when the copy is quiet)
#   Wait-Until { Test-Path $f } 'the file'    never Start-Sleep and hope: that's slow on a quiet PC and fails on a busy one
#   Check (Test-Path $f) 'the file is there'
#   Test-App 5 { ... }                        all of that goes in here: 5 = how many checks it has. Whatever happens it closes the copy, deletes $S,
#                                             says what failed or never ran, and exits 1 if anything did
# At most two copies run at once on this PC: Start-Copy waits its turn.
param([Parameter(Mandatory)][string]$Name, [string]$Folder = "$env:TEMP\filehub-tests\$Name-$PID", [string]$Exe, [string]$Library = "$PSScriptRoot\..\..\FileHub-Library")
$ErrorActionPreference = 'Stop'
if (!$Exe) { $Exe = (Get-ChildItem "$PSScriptRoot\..\..\src\FileHub\bin\Debug" -Recurse -Filter FileHub.exe | Sort-Object LastWriteTime | Select-Object -Last 1).FullName }
if (!$Exe) { throw 'No debug build: run dotnet build first.' }
# read-only: PowerShell ignores case, so a script's own $s or $t would silently become the folder that gets deleted
foreach ($v in @{ S = $Folder; T = "$Folder\t"; D = "$Folder\data" }.GetEnumerator()) { Set-Variable $v.Key $v.Value -Option ReadOnly -Force }
$env:FILEHUB_INSTANCE = "$Name-$PID"; $env:FILEHUB_DATA = $D; $env:FILEHUB_LIBRARY = $Library
$script:app = $null; $script:turn = $null; $script:passed = 0; $script:failed = New-Object Collections.Generic.List[string]
Add-Type @'
using System; using System.ComponentModel; using System.Runtime.InteropServices; using System.Text;
public static class TestDesk {
  [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct SI { public int cb; public string r, desktop, title; public int x,y,w,h,cx,cy,fill,flags; public short show, r2; public IntPtr r3,i,o,e; }
  [StructLayout(LayoutKind.Sequential)] struct PI { public IntPtr p,t; public int pid,tid; }
  [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern IntPtr CreateDesktopW(string n, IntPtr a, IntPtr b, int f, uint access, IntPtr s);
  [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern bool CreateProcessW(string app, StringBuilder cmd, IntPtr a, IntPtr b, bool inherit, uint flags, IntPtr env, string dir, ref SI si, out PI pi);
  [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
  static IntPtr desk = CreateDesktopW("fhtests", IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
  // the process id; or -id when it was still running after waitMs
  public static int Run(string exe, string args, string dir, int waitMs) {
    if (desk == IntPtr.Zero) throw new Exception("no hidden desktop");
    var si = new SI { desktop = "winsta0\\fhtests" }; si.cb = Marshal.SizeOf(si); PI pi;
    if (!CreateProcessW(null, new StringBuilder("\"" + exe + "\" " + args), IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, string.IsNullOrEmpty(dir) ? null : dir, ref si, out pi)) throw new Win32Exception();
    bool late = waitMs > 0 && WaitForSingleObject(pi.p, (uint)waitMs) != 0;
    CloseHandle(pi.p); CloseHandle(pi.t); return late ? -pi.pid : pi.pid; }
}
'@

function Check($ok, [string]$what, [string]$more = '') {
  if ($ok) { $script:passed++; "PASS $what" } else { $script:failed.Add($what); "FAIL $what   $more" }
}
# failed and never-run checks first, as a report should
function Finish([int]$Of = 0) {
  $missing = [Math]::Max(0, $Of - $script:passed - $script:failed.Count)
  $script:failed | ForEach-Object { "FAILED: $_" }
  if ($missing) { "NEVER RAN: $missing of $Of checks" }
  "${Name}: $($script:passed) passed, $($script:failed.Count) failed, $missing never ran"
  if ($script:failed.Count -or $missing) { exit 1 }
}

# runs the checks; a stop halfway is told, and the checks after it count as never run
# -Keep leaves $S for pictures that someone still has to look at
function Test-App([int]$Checks, [scriptblock]$Body, [switch]$Keep) {
  try { . $Body } catch { $script:failed.Add("stopped at line $($_.InvocationInfo.ScriptLineNumber): $_"); Show-Log 'ERROR|WARN|xception' 5 } finally { Stop-Copy }
  $PSDefaultParameterValues.Remove('Send:NoWait'); $PSDefaultParameterValues.Remove('Wait-Quiet:Seconds')   # a script's own defaults end with it
  if ($Keep) { "Pictures to look at are in ${S}: delete it afterwards." } else { Clear-Test }
  Finish $Checks
}

function Wait-Until([scriptblock]$Ready, [string]$What, [double]$Seconds = 20, [switch]$Try) {
  $until = [DateTime]::UtcNow.AddSeconds($Seconds)
  while (!(& $Ready)) {
    if ([DateTime]::UtcNow -gt $until) { if ($Try) { return $false }; throw "Waited $Seconds s in vain for: $What" }
    Start-Sleep -Milliseconds 50
  }
  if ($Try) { $true }
}
# the copy has used no processor time and logged nothing for a moment
# shortcut: gives up after 3 s (a playing video is never quiet) and can't see a timer still to come: wait for the result itself with Wait-Until where it matters
function Wait-Quiet {
  [CmdletBinding()] param([int]$Ms = 300, [double]$Seconds = 3)
  $until = [DateTime]::UtcNow.AddSeconds($Seconds); $calm = 0; $was = $null
  while ($calm -lt $Ms -and [DateTime]::UtcNow -lt $until) {
    $p = Get-Process -Id $script:app.Id -ErrorAction SilentlyContinue; if (!$p) { return }
    $now = "$([int]($p.TotalProcessorTime.TotalMilliseconds / 32)) $(Get-ChildItem "$D\logs" -Filter *.log -ErrorAction SilentlyContinue | ForEach-Object Length)"
    if ($now -eq $was) { $calm += 50 } else { $calm = 0; $was = $now }
    Start-Sleep -Milliseconds 50
  }
}

# What the test deleted or undid lies in the Recycle Bin: only items whose own record says they came from the throwaway folder go
function Clear-TestBin {
  $bin = "$([IO.Path]::GetPathRoot($S))`$Recycle.Bin\$([Security.Principal.WindowsIdentity]::GetCurrent().User.Value)"
  foreach ($i in Get-ChildItem -LiteralPath $bin -Force -File -Filter '$I*' -ErrorAction SilentlyContinue) {
    try { $b = [IO.File]::ReadAllBytes($i.FullName); $at = if ([BitConverter]::ToInt64($b, 0) -eq 2) { 28 } else { 24 }; $from = [Text.Encoding]::Unicode.GetString($b, $at, $b.Length - $at).Split([char]0)[0] } catch { continue }
    if (!$from.StartsWith("$S\", 'OrdinalIgnoreCase')) { continue }
    $data = Join-Path $bin ('$R' + $i.Name.Substring(2))
    if ([IO.Directory]::Exists($data)) { cmd /c "rd /s /q `"$data`"" } elseif ([IO.File]::Exists($data)) { [IO.File]::SetAttributes($data, 'Normal'); [IO.File]::Delete($data) }   # rd doesn't go through links
    if (!(Test-Path -LiteralPath $data)) { [IO.File]::Delete($i.FullName) }
  }
}
# deletes the throwaway folder, and refuses anything that isn't one
function Clear-Test {
  if (!$S.StartsWith([IO.Path]::GetTempPath(), 'OrdinalIgnoreCase') -and $S -notmatch '^[A-Z]:\\Claude-Tests\\.') { throw "Not a throwaway folder: $S" }
  if ((Get-Location).ProviderPath.StartsWith($S, 'OrdinalIgnoreCase')) { Set-Location ([IO.Path]::GetTempPath()) }   # a folder someone stands in can't go
  # a file can stay locked for a moment after the copy closed
  $gone = { if (Test-Path -LiteralPath $S) { Remove-Item -LiteralPath $S -Recurse -Force -ErrorAction SilentlyContinue }; !(Test-Path -LiteralPath $S) }
  if (!(Wait-Until $gone 'the folder to go' 10 -Try)) { "LEFT BEHIND, delete it: $S" }
  Clear-TestBin
}
# the copy's settings: only $T is indexed, no hotkeys. $More adds or replaces, one level deep: @{ Explorer = @{ HistoryLength = 50 } }
function New-Data([hashtable]$More = @{}) {
  if (Test-Path $D) { Remove-Item -LiteralPath $D -Recurse -Force }
  [void][IO.Directory]::CreateDirectory($D); [void][IO.Directory]::CreateDirectory($T)
  $j = @{ Index = @{ IndexAllFixedDrives = $false; Roots = @($T); ContentIndexing = $false }; General = @{ HubHotkey = '' }; StartMenu = @{ ReplaceWinKey = $false; ReplaceWinE = $false }; Explorer = @{} }
  foreach ($k in $More.Keys) { if (!$j[$k]) { $j[$k] = @{} }; foreach ($n in $More[$k].Keys) { $j[$k][$n] = $More[$k][$n] } }
  [IO.File]::WriteAllText("$D\settings.json", ($j | ConvertTo-Json -Depth 5))
}
function Log { Get-ChildItem "$D\logs" -Filter *.log -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | ForEach-Object {
  $f = [IO.File]::Open($_.FullName, 'Open', 'Read', 'ReadWrite,Delete'); $r = New-Object IO.StreamReader $f; try { $r.ReadToEnd() -split "`r?`n" } finally { $r.Dispose() } } }
function Show-Log([string]$Pattern, [int]$Last = 40) { Log | Select-String $Pattern | Select-Object -Last $Last | ForEach-Object Line }

# one of two turns on this PC, whichever project's or agent's script asks; Windows gives it back if the script dies
function Enter-Turn([double]$Minutes = 10) {
  if ($script:turn) { return }
  $all = 1, 2 | ForEach-Object { New-Object Threading.Mutex $false, "Local\ClaudeAppTest$_" }
  try { $i = [Threading.WaitHandle]::WaitAny($all, [TimeSpan]::FromMinutes($Minutes)) }
  catch { $e = $_.Exception.GetBaseException(); if ($e -isnot [Threading.AbandonedMutexException]) { throw }; $i = $e.MutexIndex }
  if ($i -eq [Threading.WaitHandle]::WaitTimeout) { throw "Two other app tests kept running for $Minutes minutes: this one never ran." }
  $script:turn = $all[$i]
}
function Exit-Turn { if ($script:turn) { $script:turn.ReleaseMutex(); $script:turn = $null } }

function Start-Copy([string[]]$More) {
  Enter-Turn
  $n = @(Log | Select-String 'Startup to idle' -SimpleMatch).Count
  $script:app = Get-Process -Id ([TestDesk]::Run($Exe, "--test --tray $($More -join ' ')", (Get-Location).ProviderPath, 0))
  [void]$script:app.Handle
  try {
    Wait-Until { $script:app.HasExited -or @(Log | Select-String 'Startup to idle' -SimpleMatch).Count -gt $n } 'FileHub to start' 60
    if ($script:app.HasExited) { throw "FileHub closed while starting ($($script:app.ExitCode))" }
    Wait-Quiet
  }
  catch { Stop-Copy; throw }
}
# $What: the command line, quoted where it needs it (an array is joined with spaces). -NoWait: go on at once, to act while a job runs
function Send {
  [CmdletBinding()] param([Parameter(Position = 0)]$What, [Parameter(Position = 1)][string]$Log, [double]$Seconds = 30, [switch]$NoWait)   # so a script can set its own default
  $what = @($What) -join ' '
  if ($Log) { $n = @(Log | Select-String $Log -SimpleMatch).Count }
  $id = [TestDesk]::Run($Exe, "--test $what", (Get-Location).ProviderPath, 15000)
  if ($id -lt 0) { Stop-Process -Id (-$id) -Force -ErrorAction SilentlyContinue; throw "No answer in 15 s to: $what" }
  if (!$Log) { if (!$NoWait) { Wait-Quiet }; return }
  if (Wait-Until { @(Log | Select-String $Log -SimpleMatch).Count -gt $n } $Log $Seconds -Try) { @(Log | Select-String $Log -SimpleMatch)[-1].Line -replace '^.*?(?=Test )', '' }
  else { Check $false "answer to: $what" "nothing logged like '$Log' in $Seconds s" }
}
function Stop-Copy {
  try {
    if (!$script:app -or $script:app.HasExited) { return }
    try { [void][TestDesk]::Run($Exe, '--test --exit', '', 15000) }
    finally { if (!$script:app.WaitForExit(15000)) { Stop-Process -Id $script:app.Id -Force; Check $false 'FileHub closes when told to' "stopped our own copy, $($script:app.Id)" } }
  }
  finally {
    Exit-Turn
    # Log.OffUiThread writes this when the copy broke a rule of the project
    Log | Select-String 'RULE BROKEN' -SimpleMatch | Select-Object -First 1 | ForEach-Object { Check $false 'no rule of the project broken while running' $_.Line }
  }
}
