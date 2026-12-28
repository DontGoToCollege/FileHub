# The surfaces that never take the keyboard: FileHub's taskbar (its previews, clock and ^ pop-ups), the Open/Save strip,
# the tray icon's menu and the space map, lent the keys by the global "focus" action (--global, as the keyboard hook raises
# it) and driven by --press. Background test mode on a hidden desktop; nothing is started, pressed or raised outside it.
# -Bad takes "up" off Backspace, to show the checks notice a key that no longer does its thing.
param([string]$Library, [string]$Exe, [switch]$Bad)
if (!$Library) { $Library = "$(if ($env:TESTS_PROJECT) { $env:TESTS_PROJECT } else { "$PSScriptRoot\..\.." })\FileHub-Library" }
if (!(Test-Path $Library) -and $PSScriptRoot -match '^(.+?)\\\.claude\\worktrees\\') { $Library = "$($Matches[1])\FileHub-Library" }
. "$PSScriptRoot\lib.ps1" -Name keysg -Library $Library -Exe $Exe

# Every test copy shares one hidden desktop, so this bar would also list the window of a check running beside this one,
# grouped with its own under one button: take both of the PC's app-test turns and run alone.
$both = 1, 2 | ForEach-Object { New-Object Threading.Mutex $false, "Local\ClaudeAppTest$_" }
foreach ($m in $both) {
  try { if (!$m.WaitOne([TimeSpan]::FromMinutes(15))) { 'CANNOT TEST: other app tests kept running for 15 minutes'; exit 1 } }
  catch { if ($_.Exception.GetBaseException() -isnot [Threading.AbandonedMutexException]) { throw } }
}
$script:turn = $both[0]   # lib's Start-Copy sees it has a turn; the other is let go at the end

function Lines([string]$pattern) { @(Log | Select-String $pattern).Count }
# sends it and waits for a new line that matches; the check is that one came
function Says([string]$send, [string]$pattern, [string]$what) {
  $n = Lines $pattern
  Send $send -NoWait
  Check (Wait-Until { (Lines $pattern) -gt $n } $pattern 8 -Try) $what "nothing logged like '$pattern'"
}
function K([string]$chord, [string]$pattern, [string]$what) { Says "--press $chord" $pattern $what; Wait-Quiet 150 }
function Last([string]$pattern) { (Log | Select-String $pattern | Select-Object -Last 1).Line }

Test-App 31 {
  $general = @{ HubHotkey = '' }
  if ($Bad) { $general.Shortcuts = @{ uplist = 'Ctrl+J' } }
  New-Data @{ Index = @{ GetLibrary = $false }; General = $general; Taskbar = @{ Enabled = $true; Pins = @(); WindowsShown = 'AllMonitors'; TrayIcons = @{ 'FileHub-Network' = $false } } }
  $G = "$T\stuff"
  [void][IO.Directory]::CreateDirectory("$G\big")
  [IO.File]::WriteAllBytes("$G\big\a.bin", (New-Object byte[] 200000))
  [IO.File]::WriteAllBytes("$G\small.bin", (New-Object byte[] 40000))
  Start-Copy '--test-tray'
  Send "`"$G`""
  Send '--focus "stuff:window"' -Log 'Test focus stuff:window' -Seconds 8 | Out-Null
  Wait-Quiet

  # ------------------------------------------------------------ the taskbar
  Check ((Lines 'has the keys') -eq 0) 'the taskbar never takes the keys by itself'
  Says '--global focus' 'Taskbar on .*: has the keys' 'the focus action gives the taskbar the keys'
  if (!(Lines 'has the keys')) { throw 'no keys on the taskbar: the rest depends on it' }
  K Home 'Test taskbar on: StartButton' 'Home: Start'
  # the window list reaches the bar in its own time: on a busy PC the button can still be on its way
  [void](Wait-Until { Send '--press Home' -Log 'Test press Home:' -Seconds 8 | Out-Null; Send '--press Right' -Log 'Test press Right:' -Seconds 8 | Out-Null; (Lines 'Test taskbar on: stuff') -gt 0 } 'the window button' 20 -Try)
  Check ((Lines 'Test taskbar on: stuff') -gt 0) 'Right: the window button'
  if (!(Lines 'Test taskbar on: stuff')) { throw 'no window button on the bar: the rest depends on it' }
  K Up 'Test preview on 1 of 1: stuff' 'the arrow away from the edge opens its preview'
  K Esc 'Keys: Esc -> taskbar -> barleave' 'Esc leaves the preview'
  K Enter 'Test taskbar: switch to stuff' 'Enter switches to the window (the bar still has the keys)'
  Says '--press Apps' 'Keys: Apps -> taskbar -> barmenu' 'Apps: the button''s menu'
  Send "--menu dump `"$S\menu.txt`"" -Log 'Test menu dump:' | Out-Null
  Check ((Test-Path "$S\menu.txt") -and (Get-Content "$S\menu.txt" -Raw) -match 'Close window') 'the menu has Close window'
  Send '--menu close' -Log 'Test menu close' | Out-Null

  K End 'Test taskbar on: DesktopButton' 'End: the desktop strip'
  K Enter 'would press 5B\+44' 'Enter there: show the desktop (not really pressed)'
  K Left 'Test taskbar on: ClockButton' 'Left: the clock'
  K Enter 'Keys: Enter -> taskbar -> baropen' 'Enter opens the calendar'
  K PageDown 'Test calendar:' 'the calendar has the keys: PageDown pages the month'
  K Esc 'Keys: Esc -> flyout -> flyoutclose' 'Esc closes it'
  K Home 'Test taskbar on: StartButton' 'and the keys are back on the bar'

  K Right 'Test taskbar on: stuff' 'on again'
  K Right 'Test taskbar on: ChevronGlyph|Test taskbar on: TrayChevron' 'then ^'
  K Enter 'Keys: Enter -> taskbar -> baropen' 'Enter opens the hidden icons'
  K Right 'Test tray pop-up on 1 of \d+' 'an arrow marks a hidden icon'
  K Apps 'Test tray right-click:' 'Apps right-clicks it'
  K Esc 'Keys: Esc -> flyout -> flyoutclose' 'Esc closes the pop-up'
  K Esc 'Test keys given back to stuff' 'Esc on the bar: the keys go back where they were'

  # ------------------------------------------------------------ the Open/Save strip (a test one, under no window)
  Send '--open-save-strip'
  Says '--global focus' 'Open/Save strip: has the keys' 'the focus action goes to the strip first'
  K Down 'Keys: Down -> strip -> stripdown' 'Down opens its folder list'
  K Esc 'Test keys given back to stuff' 'Esc: back where the keys were'

  # ------------------------------------------------------------ the tray menu and the space map
  Says '--global traymenu' 'Test tray menu: Open Explorer \| Open File Hub' 'the tray menu opens by its action'
  Send '--global traymenu'
  Says "--spacemap `"$G`"" 'Test space map: ' 'a space map'
  Send '--focus "Space map:window"' -Log 'Test focus Space map:window' -Seconds 8 | Out-Null
  K Right 'Test space map on: big' 'an arrow marks the largest block'
  K Enter 'Test space map: .*\\big' 'Enter goes into it'
  K Backspace 'Keys: Backspace -> spacemap -> spaceup' 'Backspace goes up'
}
$both[1].ReleaseMutex()
"GLOBAL KEYS: 0 bad"
