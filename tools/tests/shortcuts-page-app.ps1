# Hub > Shortcuts: listed by place, search, "press a key to see what it does", rebinding, reset per action and per place.
# Background test mode (hidden desktop); keys go through the page's real handlers with --press. No keyboard hook is
# installed in a test copy, so recording through the hook (Win keys) is not covered. -Snap keeps a picture of the page.
param([string]$Exe, [switch]$Snap)
. "$PSScriptRoot\lib.ps1" -Name shortcuts -Exe $Exe

function Bound([string]$id) { (Get-Content "$D\settings.json" -Raw | ConvertFrom-Json).General.Shortcuts.$id }
function Sorts { (Get-Content "$D\settings.json" -Raw | ConvertFrom-Json).Explorer.SortHotkeys }
function Click([string]$name) { Send "--click `"File Hub:$name`"" }
# click a key button or the probe (it starts listening), then press
function Listen([string]$name) { Send "--focus `"File Hub:$name`"" -Log "Test focus File Hub:$name" -Seconds 8 | Out-Null; Click $name }
function Press([string]$chord) { Send "--press $chord" -Log "Test press ${chord}:" -Seconds 8 | Out-Null }
function Rebind([string]$id, [string]$chord) { Listen "Keys_$id"; Press $chord }
function Reset([string]$name, [string]$what) { Send "--click `"File Hub:$name`"" -Log "Shortcuts: reset $what (" -Seconds 8 | Out-Null }
function Probe([string]$chord) { Send "--press $chord" -Log "Shortcuts probe ${chord}:" -Seconds 8 | Out-Null; "$(Log | Select-String "Shortcuts probe ${chord}:" -SimpleMatch | Select-Object -Last 1)" }
function Search([string]$text) { Send "--set-text `"File Hub:ShortcutSearch`" `"$text`"" -Log "Shortcuts search '$text':" -Seconds 8 | Out-Null; "$(Log | Select-String "Shortcuts search '$text':" -SimpleMatch | Select-Object -Last 1)" }

Test-App 20 -Keep:$Snap {
  # newtab has a second key saved, as the menu-letters work saves them
  New-Data @{ Index = @{ GetLibrary = $false }; General = @{ HubHotkey = ''; Shortcuts = @{ 'newtab~2' = 'Ctrl+Shift+J' } } }
  Start-Copy
  Send '--page shortcuts' -Log 'Shortcuts page:' -Seconds 8 | Out-Null
  $page = "$(Log | Select-String 'Shortcuts page:' -SimpleMatch | Select-Object -Last 1)"
  if ($page -notmatch 'Shortcuts page: (\d+) actions in (\d+) places, ready in (\d+) ms: (.*)$') { throw 'The page never said it was built (the old one?)' }
  $actions = [int]$Matches[1]; $places = [int]$Matches[2]; $ms = [int]$Matches[3]; $ids = $Matches[4] -split ' '
  "page: $actions actions, $places places, $ms ms"
  Check ($actions -ge 110 -and $places -ge 6 -and !('newtab', 'viewerfit', 'openfolder', 'sort.Name', 'hub', 'keytips', 'focus', 'traymenu' | Where-Object { $_ -notin $ids })) 'every action is listed, by place' $page
  Check ($ms -lt 300) 'the page opens at once' "$ms ms"
  Check ('newtab~2' -in $ids -and 'closetab~2' -notin $ids) 'a second key shows where there is one'
  if ($Snap) { Send "--snap `"File Hub`" `"$S\page.png`""; [void](Wait-Until { Test-Path "$S\page.png" } 'the picture' 10 -Try) }

  $r = Search 'video volume'
  Check ($r -match ': 2 of \d+: viewervolup viewervoldown\.$') 'search finds by name' $r
  $r = Search 'ctrl+shift+j'
  Check ($r -match ': 1 of \d+: newtab\.$') 'search finds by a second key' $r
  Send '--set-text "File Hub:ShortcutSearch" ""'

  Listen 'ShortcutProbe'
  $r = Probe 'Ctrl+T'; Check ($r -match 'Ctrl\+T:.* newtab\b') 'the probe names what a key does' $r
  $r = Probe 'Ctrl+F'; Check ($r -match 'Ctrl\+F:.* search\b') 'Ctrl+F is read, not run' $r
  $r = Probe 'Esc'; Check ($r -match 'Esc:.* closepick\b' -and $r -match 'Esc:.* viewerleave\b') 'and Esc, with every place it works in' $r
  $r = Probe 'Ctrl+Shift+J'; Check ($r -match 'Ctrl\+Shift\+J:.* newtab\b') 'a second key too' $r
  $r = Probe 'Alt+A'; Check ($r -match 'Alt\+A:.* back\b') 'and one an action comes with' $r
  Click 'ShortcutProbe'

  Rebind 'back_2' 'Ctrl+Shift+J'
  Check ((Bound 'back~2') -eq 'Ctrl+Shift+J' -and !!(Log | Select-String 'Shortcuts: back~2 = Ctrl+Shift+J | Also used by: New tab' -SimpleMatch)) 'a second key is rebound, and clashes are warned about' (Show-Log 'Shortcuts: back' 2)
  Rebind 'newtab' 'Ctrl+J'
  Check ((Bound 'newtab') -eq 'Ctrl+J') 'a pressed key is saved' "newtab=$(Bound 'newtab')"
  Rebind 'closetab' 'Ctrl+J'
  Check (!!(Log | Select-String 'Shortcuts: closetab = Ctrl+J | Also used by: New tab' -SimpleMatch)) 'two actions on one key in one place are warned about' (Show-Log 'Shortcuts: closetab' 2)
  Rebind 'viewerfit' 'G'
  Rebind 'closetab' 'Esc'
  Check ((Bound 'closetab') -eq 'Ctrl+J') 'Esc cancels'
  Rebind 'hub' 'J'
  Check (!(Get-Content "$D\settings.json" -Raw | ConvertFrom-Json).General.HubHotkey) 'a plain key is refused for a shortcut that works anywhere'
  Rebind 'sort_Name' 'Ctrl+J'
  Check ((Sorts).Name -eq 'Ctrl+J') 'a sort hotkey is rebound here too' "Name=$((Sorts).Name)"

  Reset 'Reset_newtab' 'newtab'
  Check (!(Bound 'newtab') -and !(Bound 'newtab~2') -and (Bound 'closetab') -eq 'Ctrl+J') 'reset of one action leaves the others' "newtab=$(Bound 'newtab') closetab=$(Bound 'closetab')"
  Reset 'ResetPlace_explorer' 'explorer'
  Check (!(Bound 'closetab') -and !(Bound 'back~2') -and (Sorts).Name -eq 'Ctrl+Alt+1' -and (Bound 'viewerfit') -eq 'G') 'reset of one place leaves the other places' "closetab=$(Bound 'closetab') sort=$((Sorts).Name) viewerfit=$(Bound 'viewerfit')"
  Reset 'ResetPlace_viewer' 'viewer'
  Check (!(Bound 'viewerfit')) 'and that place resets too'
  Check (!(Log | Select-String 'ERROR|xception')) 'nothing went wrong in the log' (Show-Log 'ERROR|xception' 3)
}
"SHORTCUTS PAGE: $($script:failed.Count) bad"
