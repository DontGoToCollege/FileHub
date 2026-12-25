# On the test PC's desktop (emptybin-testpc.ps1 starts it), never on this PC: "Empty Recycle Bin" with two drives.
# linked: C:'s bin folder is a link, D: (NTFS) has items. fat: D: is FAT32, so its bin is Windows' to empty.
# What it finds goes to C:\Share\<Phase>.txt.
param([ValidateSet('linked', 'fat')][string]$Phase)
if (!(Test-Path C:\Share\sandbox-lib.ps1)) { throw 'Test PC only' }   # a failed dot-source would carry on, on this PC
$said = "C:\Share\$Phase.txt"
# written once, at the end: the host reading the file while lines are added loses some
$lines = & {
  . C:\Share\sandbox-lib.ps1
  Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
  $c = 'C:\T\e'; $BinD = "D:\`$Recycle.Bin\$Sid"
  function Windows-Titled([string]$title) {
    $name = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $title)
    foreach ($w in [Windows.Automation.AutomationElement]::RootElement.FindAll('Children', [Windows.Automation.Condition]::TrueCondition)) {
      if ($w.Current.Name -eq $title) { return $w }
      $o = $w.FindFirst('Children', $name); if ($o -and $o.Current.ControlType -eq [Windows.Automation.ControlType]::Window) { return $o }
    }
  }
  function Ask-Empty { Send '--pane-command', 'emptybin'; for ($i = 0; $i -lt 150; $i++) { $w = Windows-Titled 'Empty Recycle Bin'; if ($w) { Start-Sleep -Milliseconds 700; return $w }; Start-Sleep -Milliseconds 100 } }
  function Text-Of($w) { if ($w) { @($w.FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition) | ForEach-Object {
      $v = $null; if ($_.Current.AutomationId -eq 'ReportText' -and $_.TryGetCurrentPattern([Windows.Automation.ValuePattern]::Pattern, [ref]$v)) { $v.Current.Value } else { $_.Current.Name } } | Where-Object { $_ }) -join ' | ' } }
  function Items([string]$bin) { @(Get-ChildItem -LiteralPath $bin -Force -ErrorAction SilentlyContinue | Where-Object Name -match '^\$[RI]').Count }
  function Recycle([string]$dir, [int]$n) { [void][IO.Directory]::CreateDirectory($dir); $f = 1..$n | ForEach-Object { $p = "$dir\r$_-$(Get-Random).txt"; Set-Content -LiteralPath $p 'x'; $p }; [void][Sh]::Do(3, $f, $null, 0x654) }
  function Empty-All { [void][Sh]::SHEmptyRecycleBinW([IntPtr]::Zero, $null, 7) }
  function Answer([string]$button) { Send '--click', "Empty Recycle Bin:$button"; Start-Sleep 2 }

  Stop-App; Empty-All; Wipe $c
  "D: is $(([IO.DriveInfo]'D:').DriveFormat)"
  if ($Phase -eq 'linked') {
    $out = "$c\outside"; [void][IO.Directory]::CreateDirectory("$out\sub"); Set-Content "$out\keep.txt" 'kept'; Set-Content "$out\sub\keep2.txt" 'kept'
    Recycle "$c\c" 5; Recycle 'D:\e' 7
    # the target holds files under the very names of C:'s items: followed, they would be deleted
    foreach ($i in Get-ChildItem -LiteralPath $Bin -Force | Where-Object Name -match '^\$[RI]') { Set-Content -LiteralPath "$out\$($i.Name)" 'theirs' }
    $target = State $out
    Rename-Item -LiteralPath $Bin "$Sid.real"; cmd /c mklink /J "$Bin" "$out" | Out-Null
    try {
      Check ((Get-Item -LiteralPath $Bin -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) "C:'s bin folder is a link"
      Start-App; Send '::RecycleBin'; Start-Sleep 3
      $w = Ask-Empty; $t = Text-Of $w; "asked: $t"
      Check ($w -and $t -match 'delete 7 items') 'the question comes up and counts D: only'
      Answer 'DeleteNo'
      Check ((Items $BinD) -eq 14 -and (State $out) -eq $target) 'No: nothing goes'
      [void](Ask-Empty); Answer 'DeleteYes'
      for ($i = 0; $i -lt 100 -and (Items $BinD); $i++) { Start-Sleep -Milliseconds 200 }
      $rep = Windows-Titled 'Empty Recycle Bin'; $t = Text-Of $rep; "report: $t"
      Check ($t -match 'C:\\ is a link') 'the linked bin is reported'
      if ($rep) { Answer 'ReportClose' }
      Check ((Items $BinD) -eq 0) "D:'s items are gone ($(Items $BinD) left)"
      Check ((State $out) -eq $target) "the link's target is whole"
      Check ((Items "$Bin.real") -eq 10) "C:'s real items are whole"
    } finally {
      Stop-App
      if (Test-Path -LiteralPath "$Bin.real") { if (Test-Path -LiteralPath $Bin) { cmd /c rmdir "$Bin" | Out-Null }; Rename-Item -LiteralPath "$Bin.real" $Sid }
      Empty-All
    }
  }
  else {
    Set-Content 'D:\keepme.txt' 'kept'; [void][IO.Directory]::CreateDirectory('D:\e'); Set-Content 'D:\e\stay.txt' 'kept'
    Recycle "$c\c" 5; Recycle 'D:\e' 7
    Check ([Sh]::BinItems('D:\') -eq 7 -and (Items $Bin) -eq 10) "set up: Windows counts $([Sh]::BinItems('D:\')) in D:'s bin, C:'s folder holds $(Items $Bin) entries"
    Start-App; Send '::RecycleBin'; Start-Sleep 3
    $w = Ask-Empty; $t = Text-Of $w; "asked: $t"
    Check ($w -and $t -match 'delete 12 items') 'the question counts both drives'
    Answer 'DeleteNo'
    Check ([Sh]::BinItems('D:\') -eq 7 -and (Items $Bin) -eq 10) 'No: nothing goes'
    [void](Ask-Empty); Answer 'DeleteYes'
    for ($i = 0; $i -lt 100 -and ([Sh]::BinItems('D:\') -or (Items $Bin)); $i++) { Start-Sleep -Milliseconds 200 }
    Start-Sleep 2
    Check ([Sh]::BinItems('D:\') -eq 0 -and (Items $Bin) -eq 0) "both bins emptied (D: $([Sh]::BinItems('D:\')), C: $(Items $Bin))"
    Check (!(Windows-Titled 'Empty Recycle Bin') -and !(Windows-Titled 'Delete Multiple Items') -and !(Windows-Titled 'Delete File')) 'no second question or report'
    Recycle 'D:\e' 3
    $w = Ask-Empty; $t = Text-Of $w; "asked: $t"
    Check ($t -match 'delete 3 items') "D: alone: asked"
    Answer 'DeleteYes'
    for ($i = 0; $i -lt 100 -and [Sh]::BinItems('D:\'); $i++) { Start-Sleep -Milliseconds 200 }
    Check ([Sh]::BinItems('D:\') -eq 0) 'D: alone: emptied'
    Check ((Get-Content 'D:\keepme.txt') -eq 'kept' -and (Get-Content 'D:\e\stay.txt') -eq 'kept') 'what was never recycled stays'
    Stop-App
  }
  @(Get-ChildItem C:\T\data\logs\*.log | Get-Content | Select-String 'Recycle Bin|ERROR' | ForEach-Object Line) | ForEach-Object { "  log: $_" }
} 2>&1 | ForEach-Object { "$_" }
Set-Content $said (@($lines) + 'end')
