# A setting changed right before Exit is on disk (settings.json is written in the background, so Exit has to wait for it).
# -Locked holds settings.json so it can't be replaced: the check has to say the setting is missing (its "bad" proof).
param([string]$Exe, [switch]$Locked)
$library = @{}; if (!(Test-Path "$PSScriptRoot\..\..\FileHub-Library") -and $env:TESTS_PROJECT) { $library.Library = "$env:TESTS_PROJECT\FileHub-Library" }
. "$PSScriptRoot\lib.ps1" -Name settings-exit -Exe $Exe @library

Test-App 2 {
  New-Data @{ Index = @{ RealTimeIndexing = $true } }
  Start-Copy
  Send "`"$T`"" -Log 'Launched by another program'
  $hold = $null
  if ($Locked) { $hold = [IO.File]::Open("$D\settings.json", 'Open', 'Read', 'Read') }   # readable, never replaceable
  try {
    # the toggle and Exit back to back: nothing waits for the write in between
    Send '--click RealTimeToggle' -NoWait
    Send '--exit' -NoWait
    Wait-Until { $script:app.HasExited } 'FileHub to close' 30
  }
  finally { if ($hold) { $hold.Dispose() } }
  $on = (Get-Content "$D\settings.json" -Raw | ConvertFrom-Json).Index.RealTimeIndexing
  Check ($on -eq $false) 'the setting changed right before Exit is on disk' "RealTimeIndexing is $on"
  Check (@(Log | Select-String '--click: no visible button' -SimpleMatch).Count -eq 0) 'the button was there'
}
