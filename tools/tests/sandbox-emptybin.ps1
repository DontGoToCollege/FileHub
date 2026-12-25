# In Windows Sandbox: "Empty Recycle Bin" in the running app, on the Sandbox's own real bin. The question and its No,
# what goes and what stays (second user's folder, link targets, files in use), timings against Windows' own call.
if (!(Test-Path C:\Share\sandbox-lib.ps1)) { throw 'Sandbox or test PC only' }   # a failed dot-source would carry on, on this PC
. C:\Share\sandbox-lib.ps1
Stop-App; [void][Sh]::SHEmptyRecycleBinW([IntPtr]::Zero, $null, 7); Wipe C:\T\e; [void][IO.Directory]::CreateDirectory('C:\T\e')
$c = 'C:\T\e'; $log = 'C:\T\data\logs'
function Fill([string]$shape, [int]$n = 1000) {
  Wipe "$c\$shape"
  if ($shape -eq 'loose') { Tree "$c\$shape" $n 8KB 0; [void][Sh]::Do(3, [IO.Directory]::GetFiles("$c\$shape"), $null, 0x654) }
  else { Tree "$c\$shape" $n 8KB 20; [void][Sh]::Do(3, @("$c\$shape"), $null, 0x654) }
}
function BinData { @(Get-ChildItem -LiteralPath $Bin -Force -ErrorAction SilentlyContinue | Where-Object Name -like '$R*') }
function BinRecords { @(Get-ChildItem -LiteralPath $Bin -Force -ErrorAction SilentlyContinue | Where-Object Name -like '$I*') }
function Said([string]$pattern) { @(Get-ChildItem $log -Filter *.log | Get-Content | Select-String $pattern | ForEach-Object Line) }
# the question up in the app, within 30 s; its window is found by UI Automation
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
function Windows-Titled([string]$title) {
  $name = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $title)
  foreach ($w in [Windows.Automation.AutomationElement]::RootElement.FindAll('Children', [Windows.Automation.Condition]::TrueCondition)) {
    if ($w.Current.Name -eq $title) { return $w }
    $o = $w.FindFirst('Children', $name); if ($o -and $o.Current.ControlType -eq [Windows.Automation.ControlType]::Window) { return $o }
  }
}
function Ask-Empty {
  Send '--pane-command', 'emptybin'
  for ($i = 0; $i -lt 100; $i++) { $w = Windows-Titled 'Empty Recycle Bin'; if ($w) { return $w }; Start-Sleep -Milliseconds 100 }
}
function Text-Of($w) { if ($w) { ($w.FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name }) -join ' | ' } }

"--- Windows' own call, 1,000 files (timed)"
foreach ($shape in 'loose', 'folder') { foreach ($flags in 7, 1) {
  Fill $shape; $before = [Sh]::BinItems('C:\'); $sw = [Diagnostics.Stopwatch]::StartNew()
  $r = [Sh]::SHEmptyRecycleBinW([IntPtr]::Zero, $null, $flags)
  "windows $shape flags=$flags items=$before r=$r : $($sw.ElapsedMilliseconds) ms, left $((BinData).Count)"
} }

# another user's bin folder, and odd things in ours that aren't items
$other = 'C:\$Recycle.Bin\S-1-5-21-1111111111-2222222222-3333333333-1001'
[void][IO.Directory]::CreateDirectory($other); Set-Content "$other\`$RAAAAAA.txt" 'theirs'; Set-Content "$other\`$IAAAAAA.txt" 'theirs'
Set-Content "$Bin\notes.txt" 'not an item'
$deskIni = Test-Path -LiteralPath "$Bin\desktop.ini"

Start-App

Send '::RecycleBin'; Start-Sleep 3

"--- the question"
Fill 'loose'; $n = (BinData).Count
$w = Ask-Empty
"asked: $(Text-Of $w)"
Start-Sleep 2
Check ($w -and (BinData).Count -eq $n) 'nothing goes while the question is open'
Send '--snap', 'Empty Recycle Bin', 'C:\Share\question.png'; Start-Sleep 2
Send '--click', 'Empty Recycle Bin:DeleteNo'; Start-Sleep 2
Check (!(Windows-Titled 'Empty Recycle Bin') -and (BinData).Count -eq $n -and (BinRecords).Count -eq $n) 'No: nothing goes'
$w = Ask-Empty
if ($w) { $w.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close() }; Start-Sleep 2
Check ((BinData).Count -eq $n) 'closing the question: nothing goes'

"--- timed, through the app"
foreach ($shape in 'loose', 'loose', 'folder', 'folder') {
  if ((BinData).Count -ne 1000 -or $shape -ne 'loose') { [void][Sh]::SHEmptyRecycleBinW([IntPtr]::Zero, $null, 7); Fill $shape }
  $w = Ask-Empty; "$shape asked: $(Text-Of $w)"
  Send '--click', 'Empty Recycle Bin:DeleteYes'
  for ($i = 0; $i -lt 200 -and ((BinData).Count -or (BinRecords).Count); $i++) { Start-Sleep -Milliseconds 100 }
  Start-Sleep 1
  "$shape left: $((BinData).Count) data, $((BinRecords).Count) records, Windows counts $([Sh]::BinItems('C:\'))"
  (Said 'Recycle Bin emptied')[-1]
}
Check ((Test-Path -LiteralPath "$other\`$RAAAAAA.txt") -and (Test-Path -LiteralPath "$other\`$IAAAAAA.txt")) "another user's bin folder is left alone"
Check ((Test-Path -LiteralPath "$Bin\notes.txt") -and (Test-Path -LiteralPath "$Bin\desktop.ini") -ge $deskIni) "what isn't an item stays"

"--- links, read-only, long names, files in use"
$out = "$c\outside"; [void][IO.Directory]::CreateDirectory("$out\sub"); Set-Content "$out\keep.txt" 'kept'; Set-Content "$out\sub\keep2.txt" 'kept'
$src = "$c\hard"; [void][IO.Directory]::CreateDirectory("$src\in")
cmd /c mklink /J "$src\j" "$out" | Out-Null; cmd /c mklink /D "$src\d" "$out" | Out-Null; cmd /c mklink "$src\f.txt" "$out\keep.txt" | Out-Null
Set-Content "$src\in\ro.txt" 'r'; attrib +R +H +S "$src\in\ro.txt"; attrib +R "$src\in"
$deep = "$src\" + ((1..6 | ForEach-Object { 'd' * 60 }) -join '\'); [void][IO.Directory]::CreateDirectory("\\?\$deep"); [IO.File]::WriteAllText("\\?\$deep\long.txt", 'long')
$r1 = [Sh]::Do(3, @($src), $null, 0x654)
# a link and a file link recycled as items of their own
cmd /c mklink /J "$c\toplink" "$out" | Out-Null; cmd /c mklink "$c\topfile.txt" "$out\keep.txt" | Out-Null
[void][Sh]::Do(3, @("$c\toplink", "$c\topfile.txt"), $null, 0x654)
# a folder with a file held open, a link beside it (so Windows' engine is asked to finish it), and a free item
$h = "$c\held"; [void][IO.Directory]::CreateDirectory($h); Set-Content "$h\open.txt" 'open'; Set-Content "$h\free.txt" 'free'; cmd /c mklink /J "$h\j" "$out" | Out-Null
Set-Content "$c\ro-item.txt" 'x'; attrib +R "$c\ro-item.txt"
[void][Sh]::Do(3, @($h, "$c\ro-item.txt"), $null, 0x654)
$heldR = (BinData | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'open.txt') }).FullName
"items: $((BinData).Count) (recycled r=$r1)"
$lock = [IO.File]::Open("$heldR\open.txt", 'Open', 'Read', 'None')
try {
  $w = Ask-Empty; "asked: $(Text-Of $w)"
  Send '--click', 'Empty Recycle Bin:DeleteYes'
  for ($i = 0; $i -lt 100 -and !(Windows-Titled 'Empty Recycle Bin') -and (BinData).Count -gt 1; $i++) { Start-Sleep -Milliseconds 200 }
  Start-Sleep 3
  $left = BinData
  Check ($left.Count -eq 1 -and $left[0].FullName -eq $heldR -and (BinRecords).Count -eq 1) "in use: only that item stays, with its record (left: $($left.Name -join ', '); records $((BinRecords).Count))"
  Check (Test-Path -LiteralPath "$heldR\open.txt") 'the open file is there'
  $rep = Windows-Titled 'Empty Recycle Bin'; "report: $(Text-Of $rep)"
  if ($rep) { $v = $rep.FindFirst('Descendants', (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::AutomationIdProperty, 'ReportText'))); if ($v) { $v.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value } }
  Send '--click', 'Empty Recycle Bin:ReportClose'; Start-Sleep 1
} finally { $lock.Dispose() }
Check ((Get-Content "$out\keep.txt") -eq 'kept' -and (Get-Content "$out\sub\keep2.txt") -eq 'kept') 'what the links pointed to survives'
$w = Ask-Empty; Send '--click', 'Empty Recycle Bin:DeleteYes'; Start-Sleep 3
Check ((BinData).Count -eq 0 -and (BinRecords).Count -eq 0) 'the rest goes once it is free'

"--- the setting off: Windows' own call and question"
Send '--click', 'x'; Stop-App
$s = Get-Content 'C:\T\data\settings.json' -Raw | ConvertFrom-Json
$s | Add-Member -Force Explorer ([pscustomobject]@{ FastFileWork = $false }); $s | ConvertTo-Json -Depth 8 | Set-Content 'C:\T\data\settings.json'
Start-App; Send '::RecycleBin'; Start-Sleep 3
Set-Content "$c\w.txt" 'x'; [void][Sh]::Do(3, @("$c\w.txt"), $null, 0x654)
Start-Process $App -ArgumentList '--test', '--pane-command', 'emptybin'; Start-Sleep 5
$titles = [Windows.Automation.AutomationElement]::RootElement.FindAll('Children', [Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name } | Where-Object { $_ }
Check ((BinData).Count -eq 1 -and !((Windows-Titled 'Empty Recycle Bin'))) "setting off: not ours, nothing gone without an answer (windows: $($titles -join ' / '))"
Stop-App
$s.Explorer.FastFileWork = $true; $s | ConvertTo-Json -Depth 8 | Set-Content 'C:\T\data\settings.json'
[void][Sh]::SHEmptyRecycleBinW([IntPtr]::Zero, $null, 7)
Remove-Item -LiteralPath $other -Recurse -Force; Remove-Item -LiteralPath "$Bin\notes.txt" -Force
