# FileHub updates itself: good and bad releases from a pretend GitHub on this PC, and everything killed at each stage of the swap.
#   .\update-app.ps1            two small real builds (900.0.1 and 900.0.2) of this source, about 6 minutes in all
# After a kill nothing of FileHub is left running, as after a power cut (but Windows still writes what it had in memory).
param([string]$Builds)   # a folder with 900.0.1.exe and 900.0.2.exe from an earlier run, to skip building them
. "$PSScriptRoot\lib.ps1" -Name update -Exe "$env:TEMP\filehub-tests\update-$PID\app\FileHub.exe"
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
  if ($Builds) { Copy-Item "$Builds\900.0.[12].exe" "$S\v" }
  else { foreach ($v in $OldV, $NewV) {
    & "$env:ProgramFiles\dotnet\dotnet.exe" publish "$PSScriptRoot\..\..\src\FileHub\FileHub.csproj" -c Release -r win-x64 -p:SelfContained=false -p:PublishSingleFile=true -p:PublishReadyToRun=false "-p:Version=$v" --artifacts-path "$S\b" -o "$S\out" -v q -nologo | Out-Null
    if ($LASTEXITCODE) { throw "the build of $v failed" }
    Copy-Item "$S\out\FileHub.exe" "$S\v\$v.exe"
  } }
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

try {
  Test-App 40 {
    . $make

    # a good update, at the next start
    New-Case; Set-Release $NewV; Launch
    Wait-Until { (Note) -like "ready $NewV*" } 'the update to be ready' 60
    Check ((Running) -eq $OldV -and (Hash $Exe) -eq $sum[$OldV] -and (Hash "$A\FileHub.new.exe") -eq $sum[$NewV]) 'a new version is fetched while the old one runs'
    Stop-Copy; Launch
    Check-Clean $NewV 'the next start installs it'
    Check ((Count 'FileHub 900.0.1 starting') -eq 1) 'and the old one never started again'
    Stop-Copy

    # a good update, at once, from the card in the Hub
    New-Case; Set-Release $NewV; Launch '--page general'
    Wait-Until { (Note) -like "ready $NewV*" } 'the update to be ready' 60
    Send '--snap Hub', "`"$S\card.png`""; Check (Test-Path "$S\card.png") 'the Hub shows its settings page'
    $n = Count 'Startup to idle'; Send '--click RestartToUpdate' -NoWait; Wait-Up $n
    Check-Clean $NewV 'Restart to update installs it'
    if ($env:UPDATE_SNAP) { Send '--snap Hub', "`"$S\card2.png`""; Copy-Item "$S\card*.png" $env:UPDATE_SNAP }
    Stop-Copy

    # the switch turned off: nothing by itself
    New-Case -New $NewV -Previous $OldV -Is "held $NewV 0"; Set-Release $NewV; Launch
    Check ((Running) -eq $OldV -and (Hash $Exe) -eq $sum[$OldV]) 'a version kept for the button is not installed by a start'
    Stop-Copy

    # releases that must change nothing
    function Refused([string]$What, [string]$Says) {
      $n = Count $Says; Launch
      $said = Wait-Until { (Count $Says) -gt $n } $Says 30 -Try
      Wait-Until { !(Test-Path "$A\FileHub.download") } 'the download to go' 10 -Try | Out-Null
      Check ($said -and (Hash $Exe) -eq $sum[$OldV] -and !(Test-Path "$A\FileHub.new.exe") -and !(Test-Path "$A\FileHub.download")) $What "$(Left); $(Show-Log 'Update:' 3)"
      Stop-Copy
    }
    New-Case; Set-Release $NewV -Digest ('0' * 64); Refused 'a wrong SHA-256 is refused' "didn't match GitHub's SHA-256"
    New-Case; Set-Release $NewV -Digest ''; Refused 'no SHA-256 is refused' 'gave no SHA-256'
    New-Case; Set-Release $NewV -Cut; Refused 'a download cut short is refused' "wasn't installed"
    New-Case; Set-Release $NoStart -File $NewV; Refused 'a file of another version is refused' 'says it is 900.0.2'
    New-Case; Set-Release $NoRun; Refused 'a program that does not run is refused before it replaces anything' "doesn't run on this PC"
    $asked = $server.Asked
    New-Case; Set-Release $OldV; Refused 'the same version is left alone' 'the newest is 900.0.1'
    New-Case; Set-Release '899.9.9' -File $OldV; Refused 'an older version is left alone' 'the newest is 899.9.9'
    Check ($server.Asked -eq $asked) 'and neither was downloaded'

    # it runs, but never gets ready
    New-Case; Set-Release $NoStart; Launch
    Wait-Until { (Note) -like "ready $NoStart*" } 'the update to be ready' 60
    Stop-Copy; Launch
    Check-Clean $OldV 'a version that does not start: the old one is back'
    $asked = $server.Asked; $n = Count 'the newest is 900.0.3'; Stop-Copy; Launch
    Wait-Until { (Count 'the newest is 900.0.3') -gt $n } 'the next look at the releases'; Wait-Quiet
    Check ($server.Asked -eq $asked -and (Note) -like "bad $NoStart*" -and (Running) -eq $OldV) 'and it is not tried again by itself' "$(Note)"
    Stop-Copy

    # everything killed, stage by stage; the next start must work and end up clean or ready
    foreach ($stage in 'downloading', 'checked', 'copied', 'ready') {
      New-Case; Set-Release $NewV; Launch-Killed $stage
      Set-Release $OldV; Launch   # nothing newer now: what's left is only what the kill left
      if ($stage -eq 'ready') { Check-Clean $NewV "killed at '$stage': the next start works" } else { Check-Clean $OldV "killed at '$stage': the next start works" }
      Stop-Copy
    }
    Set-Release $OldV
    foreach ($stage in 'marked', 'swapped', 'started', 'trial', 'settled') {
      New-Case -New $NewV -Previous $OldV -Is "ready $NewV 0"; Launch-Killed $stage; Launch
      Check-Clean $NewV "killed at '$stage': the next start works"
      Stop-Copy
    }
    foreach ($stage in 'bad', 'back copied', 'back') {
      New-Case $NewV -Previous $OldV -Is "trying $NewV 2"; Launch-Killed $stage; Launch
      Check-Clean $OldV "killed at '$stage': the next start works"
      Stop-Copy
    }
  }
}
finally { Kill-All; $server.Listener.Stop(); $ps.Dispose(); if (Test-Path $S) { Clear-Test } }
"UPDATE: $($script:runs) runs, 0 bad"
