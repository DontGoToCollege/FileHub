# FileHub updates itself: good and bad releases from a pretend GitHub on this PC, and everything killed at each stage of the swap.
#   .\update-app.ps1            about 3 minutes, and as much again when the two builds have to be made
# After a kill nothing of FileHub is left running, as after a power cut (but Windows still writes what it had in memory).
. "$PSScriptRoot\update-lib.ps1"

Test-Update 40 {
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
"UPDATE: $($script:runs) runs, 0 bad"
