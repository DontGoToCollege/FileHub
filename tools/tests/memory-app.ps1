# Memory comes back after a flood of files and after drives are listed again and again (0.3.248 grew from 0.45 to 3.5 GB in a night of builds).
# A re-listing used to leave every old entry in the index as a dead place: "index N entries in M places" in the log's memory line shows it.
param([int]$Seconds = 15, [int]$Relists = 60, [int]$Files = 20000)
. "$PSScriptRoot\lib.ps1" -Name memory
# one flood at a time on this PC: beside another, the window of 0.3.249 froze too (433 ms), so the timing would say nothing
$oneFlood = New-Object Threading.Mutex $false, "Local\ClaudeFloodTest"; try { if (!$oneFlood.WaitOne(240000)) { throw "Another flood test kept running: this one never ran." } } catch [Threading.AbandonedMutexException] { }   # Windows gives it back when the script ends
Clear-Test
New-Data @{ Index = @{ ContentIndexing = $true; ThumbnailCaching = $true; PictureText = $true } }
Add-Type @'
using System; using System.IO; using System.Linq; using System.Threading;
public static class MemFlood {
  public static long Made;
  public static void Steady(string root, int files) { for (int d = 0; d < files / 500; d++) { var dir = Path.Combine(root, "home 0", "steady", "part " + d); Directory.CreateDirectory(dir); for (int i = 0; i < 500; i++) File.Create(Path.Combine(dir, "an ordinary file " + i + ".bin")).Dispose(); } }
  // the whole steady tree to another folder and on again: each time all its old places are dead
  public static void Move(string root, int times) {
    for (int n = 0; n < times; n++) { Directory.CreateDirectory(Path.Combine(root, "home " + (n + 1)));
      for (int again = 0; ; again++) try { Directory.Move(Path.Combine(root, "home " + n, "steady"), Path.Combine(root, "home " + (n + 1), "steady")); break; } catch (IOException) { if (again > 100) throw; Thread.Sleep(50); }
      Thread.Sleep(700); } }
  // as builds do: whole trees made, filled, renamed and deleted again, the same names coming back
  public static void Run(string root, int seconds) {
    var until = DateTime.UtcNow.AddSeconds(seconds);
    var all = Enumerable.Range(0, 4).Select(k => { var t = new Thread(() => {
      while (DateTime.UtcNow < until) try {
        string dir = Path.Combine(root, "build " + k, "obj"), done = Path.Combine(root, "build " + k, "bin"); Directory.CreateDirectory(dir);
        for (int i = 0; i < 400; i++) { if (i % 80 == 79) Directory.CreateDirectory(dir = Path.Combine(dir, "a folder in it")); File.WriteAllText(Path.Combine(dir, "a compiled piece " + i + (i % 8 == 0 ? ".txt" : ".o")), "made " + i); Interlocked.Increment(ref Made); }
        Directory.Move(Path.Combine(root, "build " + k, "obj"), done); Directory.Delete(done, true);
      } catch (IOException) { Thread.Sleep(20); } catch (UnauthorizedAccessException) { Thread.Sleep(20); }
    }) { IsBackground = true }; t.Start(); return t; }).ToArray();
    foreach (var t in all) t.Join(); }
}
'@
# lists everything again that often, then gives what is held once that has settled: private MB, entries, places
function Measure-Memory([int]$Times) {
  $null = Send "--test-relist $Times" -Log "after listing again $Times times" -Seconds 60
  Wait-Quiet -Ms 1000 -Seconds 15
  $null = Send '--test-relist 0' -Log 'after listing again 0 times'
  $m = @(Log | Select-String 'again 0 times: private .* ([\d,]+) MB, GC.* index ([\d,]+) entries in ([\d,]+) places')[-1].Matches[0].Groups
  [pscustomobject]@{ MB = [int]($m[1].Value -replace ','); Live = [int]($m[2].Value -replace ','); Places = [int]($m[3].Value -replace ',') }
}
Test-App 7 {
  [MemFlood]::Steady($T, $Files)
  Start-Copy
  $start = Measure-Memory 1
  "  at the start: $($start.MB) MB, $($start.Live) entries in $($start.Places) places"
  # one event each, so no overflow lists anything: only the change thread can clear these out
  [MemFlood]::Move($T, 6)
  Check (Wait-Until { @(Log | Select-String 'Index made again without deleted entries').Count } 'the clearing out' 10 -Try) 'many deleted entries are cleared out by themselves'
  [MemFlood]::Run($T, $Seconds)
  $flood = Measure-Memory 0
  "  after $([MemFlood]::Made) files made and deleted, and $Files moved 6 times: $($flood.MB) MB, $($flood.Live) entries in $($flood.Places) places"
  Check ($flood.Places -le $flood.Live * 1.25 + 50100) 'the flood leaves few dead places' "$($flood.Places) places for $($flood.Live) entries"
  $listed = @(Log | Select-String 'Listed .* again').Count
  $end = Measure-Memory $Relists
  $listed = @(Log | Select-String 'Listed .* again').Count - $listed
  Check ($listed -ge $Relists) 'it really was listed again every time' "$listed of $Relists"
  "  after $Relists listings: $($end.MB) MB, $($end.Live) entries in $($end.Places) places"
  $disk = [IO.Directory]::GetFileSystemEntries($T, '*', 'AllDirectories').Count + 1   # and the folder itself
  Check ($end.Live -eq $disk) 'the index holds what is on the disk' "$($end.Live) entries, $disk on the disk"
  Check ($end.Places -le $end.Live * 1.3 + 100) 'no dead places left by the listings' "$($end.Places) places for $($end.Live) entries"
  Check ($end.MB -le $start.MB + 60) 'memory is back near where it started' "$($start.MB) MB before, $($end.MB) after"
  Check (!$script:app.HasExited -and $script:app.Responding) 'the copy is still well'
  "MEMORY: $($script:failed.Count) bad, $($start.MB) MB before the flood, $($end.MB) MB after"
}
