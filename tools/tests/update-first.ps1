# The first start of a new version, disturbed: FileHub closed before it's ready, opened several times in its first seconds, and a data folder
# that has to move at the same start. A good version must survive the first two; the move goes first and the update waits for the start after it.
#   .\update-first.ps1 [-Only closed|launches|move]
param([string]$Only)
. "$PSScriptRoot\update-lib.ps1" -Name updatefirst
$parts = @('closed', 'launches', 'move' | Where-Object { !$Only -or $_ -eq $Only })
function Start-Exe([string]$How) { Enter-Turn; [void][TestDesk]::Run($Exe, "--test $How", $A, 0) }

Test-Update (3 * $parts.Count) {
  if ($parts -contains 'closed') {
    # --exit written straight to its pipe as soon as there is one: a second launch would take longer than the start itself
    foreach ($try in 1..3) {
      New-Case -New $NewV -Previous $OldV -Is "ready $NewV 0"; Start-Exe '--tray'
      Wait-Until { (Count "FileHub $NewV starting") -gt 0 } 'the new version to start' 60
      $pipe = New-Object IO.Pipes.NamedPipeClientStream '.', "FileHub.Pipe.v1.$env:FILEHUB_INSTANCE", 'Out'
      try { $pipe.Connect(20000); $b = [Text.Encoding]::UTF8.GetBytes("--exit`n"); $pipe.Write($b, 0, $b.Length) } finally { $pipe.Dispose() }
      Wait-Until { (Count 'FileHub exited') -gt 0 } 'it to close' 30
      $early = !(Log | Select-String 'Ready \d+ ms after'); if ($early) { break }
    }
    Check $early 'closed before the new version was ready' 'three tries were all too late'
    # what watches over the new version makes up its mind: gone, or it started a FileHub again
    [void](Wait-Until { !(Mine) -or (Count 'Startup to idle') } 'the watcher to finish' 60 -Try); "    after closing: $(if (Mine) { "FileHub $(Running) was started again" } else { 'nothing runs' }), note: $(Note)"
    Check ((Hash $Exe) -eq $sum[$NewV] -and (Note) -notlike 'bad*') 'closed during its first start: the new version stays, and is not called bad' "note: $(Note)"
    if (Mine) { Wait-Up 0; Stop-Copy }
    Launch
    Check-Clean $NewV 'and the next start is the new version'
    Stop-Copy
  }

  if ($parts -contains 'launches') {
    New-Case -New $NewV -Previous $OldV -Is "ready $NewV 0"; Start-Exe '--tray'
    # folders opened by other programs while it starts
    Wait-Until { (Note) -like 'trying*' } 'the swap' 60
    $n = 0; while ($n -lt 8) { try { Start-Exe "`"$T`""; $n++ } catch { }; Start-Sleep -Milliseconds 60 }   # (while the exe is being replaced it can't be started)
    Wait-Up 0
    [void](Wait-Until { @(Mine).Count -eq 1 } 'the other launches to end' 60 -Try)
    $script:app = Mine | Select-Object -First 1; [void]$script:app.Handle
    Check (@(Mine).Count -eq 1) 'eight launches during the first start: one FileHub runs' "$(@(Mine).Count) run"
    Check (!(Log | Select-String "Update: $NewV didn't work")) 'and nobody gave up on the new version' "$(Show-Log 'Update:' 4)"
    Check-Clean $NewV 'and it is the new version, tidied up'
    Stop-Copy
  }

  if ($parts -contains 'move') {
    # the data beside the exe, as the owner has it (never without that folder there: FileHub would look in %LocalAppData%), to move to $D
    New-Case -New $NewV -Previous $OldV -Is "ready $NewV 0"
    [IO.File]::WriteAllText("$D\mine.txt", 'mine'); Remove-Item "$A\FileHub-Data" -Recurse -Force -ErrorAction SilentlyContinue; [IO.Directory]::Move($D, "$A\FileHub-Data")
    [IO.File]::WriteAllText("$A\FileHub-Data.move", $D)
    try {
      $env:FILEHUB_DATA = $null; Launch
      Check ((Hash $Exe) -eq $sum[$OldV] -and !(Count "FileHub $NewV starting") -and (Note) -like "ready $NewV*") 'a start that moves the data folder installs nothing' "running $(Running), note: $(Note)"
      Check ((Get-Content "$D\mine.txt" -ErrorAction SilentlyContinue) -eq 'mine' -and !(Test-Path "$A\FileHub-Data") -and !(Test-Path "$A\FileHub-Data.move")) 'and the data has moved' "$(Show-Log 'ata' 3)"
      Stop-Copy; Launch
      [void](Wait-Until { (Left) -eq 'FileHub-Data.location' } 'leftovers to go' 30 -Try)
      Check ((Running) -eq $NewV -and (Hash $Exe) -eq $sum[$NewV] -and (Left) -eq 'FileHub-Data.location' -and (Test-Path "$D\mine.txt")) 'the start after it does, and finds the data' "running $(Running), left: $(Left)"
      Stop-Copy
    }
    finally { $env:FILEHUB_DATA = $D }
  }
}
"UPDATE FIRST: 0 bad"
