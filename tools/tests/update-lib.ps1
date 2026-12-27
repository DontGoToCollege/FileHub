# Helpers for the scripts about FileHub's updates, on top of lib.ps1: two small real builds of this source (900.0.1 and 900.0.2), a pretend GitHub
# on this PC, the program folder in any state an update leaves it, and kills at a stage of the swap. Dot-source it, then Test-Update 5 { ... }.
# The two builds stay in dist\update-test (git ignores it) and are made again when the source is newer (a folder's date counts too, for a deleted file): they take three minutes, and three scripts use them.
param([string]$Name = 'update', [string]$Library = "$PSScriptRoot\..\..\FileHub-Library")
. "$PSScriptRoot\lib.ps1" -Name $Name -Library $Library -Exe "$env:TEMP\filehub-tests\$Name-$PID\app\FileHub.exe"
$A = "$S\app"; $web = "$S\web"; $OldV = '900.0.1'; $NewV = '900.0.2'; $NoStart = '900.0.3'; $NoRun = '900.0.4'
$script:runs = 0
function Hash($f) { (Get-FileHash -LiteralPath $f).Hash }
function Mine { Get-Process FileHub* -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$A\*" } }
function Kill-All { Mine | Stop-Process -Force -ErrorAction SilentlyContinue; Wait-Until { !(Mine) } 'our copies to end' }
function Note { if (Test-Path "$A\FileHub.update") { [IO.File]::ReadAllText("$A\FileHub.update") } else { '' } }
function Left { (Get-ChildItem $A -File | Where-Object Name -ne 'FileHub.exe' | ForEach-Object Name | Sort-Object) -join ' ' }
function Count($line) { @(Log | Select-String $line -SimpleMatch).Count }
function Running { ((Log | Select-String 'FileHub (\S+) starting' | Select-Object -Last 1).Matches.Groups[1].Value) }

# the program folder as a state of the update leaves it
function New-Case([string]$Exe1 = $OldV, [string]$New, [string]$Previous, [string]$Is) {
  Kill-All; Remove-Item "$A\*" -Force -ErrorAction SilentlyContinue; New-Data @{ Index = @{ GetLibrary = $false } }
  Copy-Item "$S\v\$Exe1.exe" "$A\FileHub.exe"
  if ($New) { Copy-Item "$S\v\$New.exe" "$A\FileHub.new.exe" }
  if ($Previous) { Copy-Item "$S\v\$Previous.exe" "$A\FileHub.previous.exe" }
  if ($Is) { [IO.File]::WriteAllText("$A\FileHub.update", $Is) }
  $env:FILEHUB_UPDATE_KILL = $null; $script:runs++
}
function Set-Release([string]$Version, [string]$File = $Version, [string]$Digest = 'right', [switch]$Cut) {
  $asset = @{ name = 'FileHub.exe'; browser_download_url = "$from/file/$File.exe" }
  if ($Digest -eq 'right') { $asset.digest = 'sha256:' + (Hash "$S\v\$File.exe").ToLower() } elseif ($Digest) { $asset.digest = 'sha256:' + $Digest }
  [IO.File]::WriteAllText("$web\releases.json", (ConvertTo-Json -Depth 5 -InputObject @(@{ tag_name = "v$Version"; prerelease = $false; draft = $false; assets = @($asset) })))
  $server.Cut = [bool]$Cut
}
# starts FileHub.exe and waits until a FileHub.exe is up: not always the process that was started
function Launch([string]$How = '--tray') {
  Enter-Turn; $n = Count 'Startup to idle'
  [void][TestDesk]::Run($Exe, "--test $How", $A, 0)
  Wait-Up $n
}
function Wait-Up([int]$Than) {
  Wait-Until { (Count 'Startup to idle') -gt $Than } 'a FileHub to be up' 60
  $script:app = Mine | Where-Object Path -eq $Exe | Select-Object -First 1; [void]$script:app.Handle
}
function Launch-Killed([string]$Stage) {
  Enter-Turn; $env:FILEHUB_UPDATE_KILL = $Stage
  [void][TestDesk]::Run($Exe, '--test --tray', $A, 0); $env:FILEHUB_UPDATE_KILL = $null
  $hit = Wait-Until { Test-Path "$A\FileHub.update.killed" } $Stage 60 -Try
  Kill-All; Remove-Item "$A\FileHub.update.killed" -ErrorAction SilentlyContinue
  $h = if (Test-Path $Exe) { Hash $Exe } else { 'gone' }
  Check ($hit -and $h -in $sum[$OldV], $sum[$NewV]) "killed at '$Stage': FileHub.exe is a whole program" "reached: $hit, exe: $h, $(Left)"
}
function Check-Clean([string]$Version, [string]$What) {
  $ok = Wait-Until { !(Left) -or ((Left) -eq 'FileHub.update' -and (Note) -like 'bad*') } 'leftovers to go' 30 -Try
  Check ($ok -and (Running) -eq $Version -and (Hash $Exe) -eq $sum[$Version]) $What "running $(Running), left: $(Left), note: $(Note)"
}

$make = {
  foreach ($dir in $A, $web, "$S\v") { [void][IO.Directory]::CreateDirectory($dir) }
  $root = (Resolve-Path "$PSScriptRoot\..\..").ProviderPath; $kept = "$root\dist\update-test"; $source = Get-ChildItem "$root\src" -Recurse | Where-Object FullName -notmatch '\\(bin|obj)(\\|$)' | Sort-Object LastWriteTimeUtc | Select-Object -Last 1
  $one = New-Object Threading.Mutex $false, 'Local\FileHubUpdateBuilds'; try { [void]$one.WaitOne() } catch [Threading.AbandonedMutexException] { }
  try { foreach ($v in $OldV, $NewV) {
    $at = [DateTime]::UtcNow; $file = Get-Item "$kept\$v.exe" -ErrorAction SilentlyContinue
    if (!$file -or $file.LastWriteTimeUtc -lt $source.LastWriteTimeUtc) {
      & "$env:ProgramFiles\dotnet\dotnet.exe" publish "$root\src\FileHub\FileHub.csproj" -c Release -r win-x64 -p:SelfContained=false -p:PublishSingleFile=true -p:PublishReadyToRun=false "-p:Version=$v" --artifacts-path "$S\b" -o "$S\out" -v q -nologo | Out-Null
      if ($LASTEXITCODE) { throw "the build of $v failed" }
      [void][IO.Directory]::CreateDirectory($kept); Copy-Item "$S\out\FileHub.exe" "$kept\$v.exe"; [IO.File]::SetLastWriteTimeUtc("$kept\$v.exe", $at)   # as old as its source: a change made while building counts
    }
    Copy-Item "$kept\$v.exe" "$S\v"
  } } finally { $one.ReleaseMutex() }
  # a version that runs when asked (the probe) and closes at once as FileHub, and one that doesn't run at all
  foreach ($v in $NoStart, $NoRun) {
    $src = "[assembly: System.Reflection.AssemblyFileVersion(`"$v.0`")] class P$($v[-1]) { static int Main(string[] a) { return a.Length == 1 && a[0] == `"--update-probe`" && $(($v -eq $NoStart).ToString().ToLower()) ? 0 : 5; } }"
    Add-Type -TypeDefinition $src -OutputAssembly "$S\v\$v.exe" -OutputType WindowsApplication
  }
  $script:sum = @{}; Get-ChildItem "$S\v" | ForEach-Object { $script:sum[$_.BaseName] = Hash $_.FullName }
}

$probe = New-Object Net.Sockets.TcpListener ([Net.IPAddress]::Loopback), 0; $probe.Start(); $port = $probe.LocalEndpoint.Port; $probe.Stop()
$from = "http://localhost:$port"; $env:FILEHUB_UPDATE_FROM = $from
$server = [hashtable]::Synchronized(@{ Cut = $false; Listener = New-Object Net.HttpListener; Web = $web; Files = "$S\v"; Asked = 0 })
$server.Listener.Prefixes.Add("$from/"); $server.Listener.Start()
$ps = [PowerShell]::Create().AddScript({ param($s)
  while ($s.Listener.IsListening) {
    try {
      $c = $s.Listener.GetContext(); $r = $c.Response
      if ($c.Request.Url.AbsolutePath -like '/repos/DontGoToCollege/FileHub/releases') { $b = [IO.File]::ReadAllBytes("$($s.Web)\releases.json"); $r.OutputStream.Write($b, 0, $b.Length); $r.Close(); continue }
      $s.Asked++; $b = [IO.File]::ReadAllBytes("$($s.Files)\$([IO.Path]::GetFileName($c.Request.Url.AbsolutePath))"); $r.ContentLength64 = $b.Length
      if ($s.Cut) { $r.OutputStream.Write($b, 0, $b.Length / 2); $r.OutputStream.Flush(); $r.Abort() } else { $r.OutputStream.Write($b, 0, $b.Length); $r.Close() }
    } catch { }
  } }).AddArgument($server)
[void]$ps.BeginInvoke()

# Test-App with the builds made first, and the server and every copy gone afterwards
function Test-Update([int]$Of, [scriptblock]$Steps) {
  try { Test-App $Of { . $make; . $Steps } }
  finally { Kill-All; $server.Listener.Stop(); $ps.Dispose(); if (Test-Path $S) { Clear-Test } }
}
