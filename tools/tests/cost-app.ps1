# What FileHub's work in the background costs another program, on four processors that are nearly full. A measurement, not a check: it prints numbers.
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\tests\cost-app.ps1 [-Exe <a FileHub.exe in bin\Debug>] [-Do pass,zip] [-Workers 3] [-Seconds 25]
# The other program has workers that never rest and 60 frames a second to make. It plays alone, during a content pass (a folder window open on a
# changing folder) and while FileHub makes zips. Compare two builds in turn, three times each: other work on the PC moves every number by a tenth.
param([string]$Exe, [string[]]$Do = @('pass', 'zip'), [int]$Workers = 3, [int]$Seconds = 25)
$Do = $Do -split ','   # -File gives "pass,zip" as one
# not under %TEMP%: files there get no thumbnail
. "$PSScriptRoot\lib.ps1" -Name cost -Exe $Exe -Folder "$env:SystemDrive\Claude-Tests\cost-$PID"
$source = @'
using System; using System.Collections.Generic; using System.Diagnostics; using System.IO; using System.Linq; using System.Text; using System.Threading;
public static class Other {
  static volatile bool stop; static long units;
  static double Work(int n) { double x = 1.1; for (int i = 0; i < n; i++) x = Math.Sqrt(x + i); return x; }
  public static void Main(string[] args) {
    int secs = int.Parse(args[0]), workers = int.Parse(args[1]);
    var ts = Enumerable.Range(0, workers).Select(_ => { var t = new Thread(() => { while (!stop) { Work(200000); Interlocked.Increment(ref units); } }); t.Start(); return t; }).ToArray();
    var took = new List<double>(); var sw = Stopwatch.StartNew(); double next = 0;
    while (sw.Elapsed.TotalSeconds < secs) {
      double due = next; Work(600000); took.Add(sw.Elapsed.TotalMilliseconds - due); next = Math.Max(due + 1000.0 / 60, sw.Elapsed.TotalMilliseconds);
      int rest = (int)(next - sw.Elapsed.TotalMilliseconds); if (rest > 0) Thread.Sleep(rest);
    }
    double all = sw.Elapsed.TotalSeconds; stop = true; foreach (var t in ts) t.Join(); took.Sort();
    Console.WriteLine("work {0:F0}/s | frames {1:F1}/s, middle {2:F1} ms, 99% {3:F1}, worst {4:F1}, over 50 ms {5}", units / all, took.Count / all, took[took.Count / 2], took[(int)(took.Count * .99)], took[took.Count - 1], took.Count(x => x > 50));
  }
  // texts of made-up words, 80 KB each (times big)
  public static void Texts(string dir, int count, int big) {
    Directory.CreateDirectory(dir); var r = new Random(3);
    var words = Enumerable.Range(0, 4000).Select(_ => new string(Enumerable.Range(0, r.Next(3, 11)).Select(__ => (char)('a' + r.Next(26))).ToArray())).ToArray();
    for (int i = 0; i < count; i++) { var s = new StringBuilder(); while (s.Length < 80000 * big) s.Append(words[r.Next(4000)]).Append(' '); File.WriteAllText(Path.Combine(dir, "t" + i + ".txt"), s.ToString()); }
  }
}
'@
function Busy { @(Log | Select-String 'UI thread busy (\d+ ms.*)' | ForEach-Object { $_.Matches[0].Groups[1].Value }) }
function Content { "$(Log-Progress | Select-String 'Indexing content|Content index')" }
function Log-Progress { Get-Content "$D\logs\progress.txt" -Encoding UTF8 -ErrorAction SilentlyContinue }
Test-App 0 {
  New-Data @{ Index = @{ ContentIndexing = $true; ThumbnailCaching = $true; PictureText = $false; GetLibrary = $false } }
  $other = "$S\other.exe"; Add-Type -TypeDefinition $source; Add-Type -TypeDefinition $source -OutputAssembly $other -OutputType ConsoleApplication
  if ($Do -contains 'pass') { [Other]::Texts("$T\in", 6000, 1); [Other]::Texts("$T\open", 500, 0) }
  if ($Do -contains 'zip') { [Other]::Texts("$S\zip", 60, 60) }
  (Get-Process -Id $PID).ProcessorAffinity = [IntPtr]0xF0   # what's started from here has these four
  "alone: $(& $other $Seconds $Workers)"
  if ($Do -contains 'pass') {
    Start-Copy; $began = [DateTime]::UtcNow; $null = Send "`"$T\open`"" -Log '\open'
    Wait-Until { ([DateTime]::UtcNow - $began).TotalSeconds -gt 34 } 'the first 30 seconds, at a higher priority' 60
    $n = (Busy).Count; $cpu = (Get-Process -Id $script:app.Id).TotalProcessorTime
    $touch = Start-Job { param($dir, $s) $u = [DateTime]::UtcNow.AddSeconds($s); $i = 0; while ([DateTime]::UtcNow -lt $u) { $i++; [IO.File]::WriteAllText("$dir\n$i.txt", 'n'); Start-Sleep -Milliseconds 150 } } -ArgumentList "$T\open", ($Seconds + 2)
    "pass:  $(& $other $Seconds $Workers)"
    $used = (Get-Process -Id $script:app.Id).TotalProcessorTime - $cpu; $b = @(Busy | Select-Object -Skip $n)
    "       FileHub used $([int]$used.TotalMilliseconds) ms of processor, window busy over 300 ms: $($b.Count) $($b -join ' ; ') | $(Content)"
    Remove-Job $touch -Force; Stop-Copy
  }
  if ($Do -contains 'zip') {
    $o = Start-Process $other "$Seconds $Workers" -PassThru -WindowStyle Hidden -RedirectStandardOutput "$S\other.txt"; [void]$o.Handle; $zips = 0
    while (!$o.HasExited) { $zips++; [void][TestDesk]::Run($Exe, "--test --zip make `"$S\made$zips.zip`" `"$S\zip`"", $S, 100000) }
    "zip:   $(Get-Content "$S\other.txt") | zips begun: $zips"
  }
}
