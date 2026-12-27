# Runs INSIDE the test PC, for update-signin.ps1. FileHub's home there is C:\Fh; the published build under test is C:\Test\FileHub.exe.
#   make   an older FileHub out of that build (the version numbers in it turned to zeros, C:\Test\old.exe) and one that passes the probe but closes
#          at once (C:\Test\bad.exe)
#   full   (on the desktop) a test copy on a small drive N: that is full before the download ends, then one that is full right after it.
#          C:\Test\full.txt gets a line each
param([string]$Step)
$ErrorActionPreference = 'Stop'; $exe = 'C:\Test\FileHub.exe'

if ($Step -eq 'make') {
  Add-Type @'
using System; using System.IO;
public static class Patch { public static int All(byte[] b, byte[] from, byte[] to) { int n = 0;
  for (int i = 0; i <= b.Length - from.Length; i++) { if (b[i] != from[0]) continue; int k = 1; while (k < from.Length && b[i + k] == from[k]) k++; if (k == from.Length) { Buffer.BlockCopy(to, 0, b, i, to.Length); n++; } } return n; } }
'@
  $v = [version](Get-Item $exe).VersionInfo.FileVersion; $text = $v.ToString(3); $b = [IO.File]::ReadAllBytes($exe)
  # the resource Windows reads (UTF-16) and the assembly's own row (hash algorithm 0x8004, then four 16-bit numbers)
  $row = { param($a, $c, $d) [byte[]](4, 0x80, 0, 0) + [BitConverter]::GetBytes([uint16]$a) + [BitConverter]::GetBytes([uint16]$c) + [BitConverter]::GetBytes([uint16]$d) + [byte[]](0, 0) }
  $n = [Patch]::All($b, [Text.Encoding]::Unicode.GetBytes($text), [Text.Encoding]::Unicode.GetBytes(($text -replace '\d', '0'))), [Patch]::All($b, (& $row $v.Major $v.Minor $v.Build), (& $row 0 0 0))
  if ($n -contains 0) { throw "found the version $n times: no older FileHub made" }
  [IO.File]::WriteAllBytes('C:\Test\old.exe', $b)
  Add-Type -OutputAssembly C:\Test\bad.exe -OutputType WindowsApplication -TypeDefinition '[assembly: System.Reflection.AssemblyFileVersion("900.0.3.0")] class P { static int Main(string[] a) { return a.Length == 1 && a[0] == "--update-probe" ? 0 : 5; } }'
  "made: $((Get-Item C:\Test\old.exe).VersionInfo.FileVersion) out of $text, and $((Get-Item C:\Test\bad.exe).VersionInfo.FileVersion)"
}

if ($Step -eq 'full') {
  $say = { param($line) [IO.File]::AppendAllText('C:\Test\full.txt', "$line`r`n") }
  try {
    $hash = (Get-FileHash C:\Test\old.exe).Hash; $size = (Get-Item $exe).Length; $port = 48217
    $releases = ConvertTo-Json -Depth 5 -InputObject @(@{ tag_name = 'v' + ([version](Get-Item $exe).VersionInfo.FileVersion).ToString(3); prerelease = $false; draft = $false
      assets = @(@{ name = 'FileHub.exe'; browser_download_url = "http://localhost:$port/file"; digest = 'sha256:' + (Get-FileHash $exe).Hash.ToLower() }) })
    $web = New-Object Net.HttpListener; $web.Prefixes.Add("http://localhost:$port/"); $web.Start()
    $ps = [PowerShell]::Create().AddScript({ param($web, $releases, $exe) while ($web.IsListening) { try { $c = $web.GetContext(); $r = $c.Response
      $b = if ($c.Request.Url.AbsolutePath -eq '/file') { [IO.File]::ReadAllBytes($exe) } else { [Text.Encoding]::UTF8.GetBytes($releases) }; $r.ContentLength64 = $b.Length; $r.OutputStream.Write($b, 0, $b.Length); $r.Close() } catch { } } }).AddArgument($web).AddArgument($releases).AddArgument($exe)
    [void]$ps.BeginInvoke()
    $env:FILEHUB_INSTANCE = 'fulldrive'; $env:FILEHUB_UPDATE_FROM = "http://localhost:$port"
    [void][IO.Directory]::CreateDirectory('N:\app'); Copy-Item C:\Test\old.exe N:\app\FileHub.exe
    foreach ($case in @('during the download', [long]($size / 2)), @('right after the download', [long]($size + $size / 2))) {
      $env:FILEHUB_DATA = "C:\Test\full-$($case[1])"; [void][IO.Directory]::CreateDirectory($env:FILEHUB_DATA)
      '{"Index":{"IndexAllFixedDrives":false,"Roots":["C:\\Work"],"ContentIndexing":false,"GetLibrary":false},"General":{"HubHotkey":""}}' | Set-Content "$env:FILEHUB_DATA\settings.json" -Encoding ascii
      Remove-Item N:\fill.tmp -ErrorAction SilentlyContinue
      $f = [IO.File]::Create('N:\fill.tmp'); $f.SetLength((New-Object IO.DriveInfo 'N').AvailableFreeSpace - $case[1]); $f.Dispose()
      $app = Start-Process N:\app\FileHub.exe -ArgumentList '--test', '--tray' -PassThru; [void]$app.Handle
      $log = { Get-ChildItem "$env:FILEHUB_DATA\logs" -Filter *.log -ErrorAction SilentlyContinue | Get-Content -Encoding UTF8 -ErrorAction SilentlyContinue }
      $t = [Diagnostics.Stopwatch]::StartNew(); while ($t.Elapsed.TotalSeconds -lt 180 -and !((& $log) -match "Update: The update wasn't installed|Update: .* is ready")) { Start-Sleep -Milliseconds 200 }
      $why = "$(@((& $log) -match 'Update: ')[-1])" -replace '^.*?Update: ', ''
      $left = { @(Get-ChildItem N:\app -Force | ForEach-Object Name | Where-Object { $_ -ne 'FileHub.exe' }) }
      for ($i = 0; $i -lt 50 -and (& $left); $i++) { Start-Sleep -Milliseconds 100 }
      $ok = $why -match "wasn't installed" -and !$app.HasExited -and !(& $left) -and (Get-FileHash N:\app\FileHub.exe).Hash -eq $hash
      & $say "$(if ($ok) { 'ok  ' } else { 'FAIL' }) full $($case[0]): nothing changed, nothing left behind | runs: $(!$app.HasExited), left: $((& $left) -join ' ') | $why"
      Start-Process N:\app\FileHub.exe -ArgumentList '--test', '--exit' -Wait; if (!$app.WaitForExit(30000)) { $app.Kill() }
      foreach ($p in Get-ChildItem N:\app -Force | Where-Object Name -ne 'FileHub.exe') { Remove-Item $p.FullName -Force }
    }
    $web.Stop()
  }
  catch { & $say "FAIL stopped: $_" }
  & $say 'finished'
}
