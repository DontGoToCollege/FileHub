# The window's thread stays free while thousands of files are made, changed and deleted in the folder shown and elsewhere, and the list keeps up.
# Twice: as the PC is, then with FileHub on two cores that are already full, as on a PC busy building or installing: that's when it froze.
# FileHub's own watchdog does the measuring: it logs every freeze of the window's thread over 300 ms.
param([int]$Seconds = 15)
. "$PSScriptRoot\lib.ps1" -Name flood
# one flood at a time on this PC: beside another, the window of 0.3.249 froze too (433 ms), so the timing would say nothing
$oneFlood = New-Object Threading.Mutex $false, "Local\ClaudeFloodTest"; try { if (!$oneFlood.WaitOne(240000)) { throw "Another flood test kept running: this one never ran." } } catch [Threading.AbandonedMutexException] { }   # Windows gives it back when the script ends
Clear-Test
New-Data @{ Index = @{ ContentIndexing = $true; ThumbnailCaching = $true; PictureText = $false } }
$shown = "$T\shown"; $else = "$T\else"
[void][IO.Directory]::CreateDirectory($shown); 1..2000 | ForEach-Object { [IO.File]::WriteAllText("$shown\old$_.txt", "old file $_") }
Add-Type @'
using System; using System.IO; using System.Linq; using System.Runtime.InteropServices; using System.Threading;
public static class Flood {
  [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
  [DllImport("kernel32.dll")] static extern UIntPtr SetThreadAffinityMask(IntPtr thread, UIntPtr cores);
  static volatile bool busy;
  // a thread of ours that never rests on each of these cores, at the usual priority: the other cores stay the owner's
  public static void Fill(int cores) { busy = true; for (int i = 0; i < 31; i++) { if ((cores >> i & 1) == 0) continue; var mask = (UIntPtr)(1u << i);
    new Thread(() => { SetThreadAffinityMask(GetCurrentThread(), mask); while (busy) { } }) { IsBackground = true }.Start(); } }
  public static void Free() { busy = false; }
  public static long Changes;
  static void Safe(Action a) { try { a(); Interlocked.Increment(ref Changes); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
  // rounds of 300 files made, changed and (two of three) deleted, on each thread, for so long
  public static Thread[] Start(string shown, string other, string part, int seconds) {
    var until = DateTime.UtcNow.AddSeconds(seconds);
    return Enumerable.Range(0, 3).Select(k => { var t = new Thread(() => {
      for (int round = 0; DateTime.UtcNow < until; round++) {
        string dir = k == 0 ? shown : Path.Combine(other, part + k, "r" + round); Directory.CreateDirectory(dir);
        var files = Enumerable.Range(0, 300).Select(i => Path.Combine(dir, part + round + "_" + i + ".txt")).ToArray();
        foreach (var f in files) Safe(() => File.WriteAllText(f, "made " + f));
        foreach (var f in files) Safe(() => File.AppendAllText(f, "changed"));
        for (int i = 0; i < files.Length; i++) if (i % 3 != 0) { var f = files[i]; Safe(() => File.Delete(f)); }
        if (k == 0) Thread.Sleep(100);
      } }); t.IsBackground = true; t.Start(); return t; }).ToArray(); }
}
'@
function Loads { @(Log | Select-String 'folder load: (\d+) ms for ([\d,]+) items .*\\shown$' | ForEach-Object { [int]($_.Matches[0].Groups[2].Value -replace ',') }) }
function Freezes { @(Log | Select-String 'UI thread busy (\d+ ms.*)' | ForEach-Object { $_.Matches[0].Groups[1].Value }) }
$script:longest = 0
function Test-Flood([string]$When, [string]$Part) {
  $before = (Freezes).Count; $loads = (Loads).Count; $changes = [Flood]::Changes
  $flood = [Flood]::Start($shown, $else, $Part, $Seconds); $flood | ForEach-Object { $_.Join() }
  $during = (Loads).Count - $loads; $left = [IO.Directory]::GetFiles($shown).Count
  Check (Wait-Until { (Loads)[-1] -eq $left } 'the last files' 10 -Try) "the list ends up right, $When" "shows $((Loads)[-1]) of $left"
  Check ($during -ge $Seconds / 3) "the list keeps up during the flood, $When" "$during reloads in $Seconds s"
  Wait-Quiet -Seconds 10
  $froze = @(Freezes | Select-Object -Skip $before)
  "  ${When}: $([Flood]::Changes - $changes) changes, $during reloads during them, $($froze.Count) freezes over 300 ms"
  foreach ($f in $froze) { "    $f"; $script:longest = [Math]::Max($script:longest, [int]($f -replace ' .*')) }
  Check (!$froze) "the window never freezes for over 300 ms, $When"
}
Test-App 7 {
  Start-Copy
  $null = Send "`"$shown`"" -Log '\shown'
  Wait-Quiet
  Test-Flood 'on a free PC' 'a'
  $script:app.ProcessorAffinity = [IntPtr]0xC; [Flood]::Fill(0xC)
  try { Test-Flood 'on full cores' 'b' } finally { [Flood]::Free() }
  Check ($script:app.Responding -and !$script:app.HasExited) 'the copy is still well'
  "FLOOD: $($script:failed.Count) bad, longest freeze $(if ($script:longest) { "$($script:longest) ms" } else { 'under 300 ms' })"
}
