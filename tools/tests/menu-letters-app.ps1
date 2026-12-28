# Menu letters and second keys in the running app: the real right-click menus (with this PC's Windows entries) opened and
# dumped with --menu, then letters, the actions' own shortcuts and second keys pressed with --press (background test mode).
param([string]$Exe)
. "$PSScriptRoot\lib.ps1" -Name menus -Exe $Exe

function K([string]$chord, [string]$want, [string]$what) {
  $line = Send "--press $chord" -Log "Test press ${chord}:" -Seconds 8
  if ($line -and $line -notlike 'FAIL*') { Check ($line -match $want) $what $line }
}
function Focus($part) { Send "--focus $part" -Log "Test focus $part" -Seconds 8 | Out-Null }
function Sel($name) { Send "--viewer select $name" -Log 'Test viewer select:' -Seconds 8 | Out-Null }
function Menu([string]$with = '') { Send "--menu open $with" -Log 'Test menu open:' -Seconds 15 | Out-Null }
# every level of the open menu: no letter twice, every entry an id, the usual letters where they belong
function Dump($name, [hashtable]$usual) {
  $line = Send "--menu dump `"$S\$name.txt`"" -Log 'Test menu dump:' -Seconds 15
  "  $name menu: $line"
  $rows = @(Get-Content "$S\$name.txt" -Encoding UTF8 | ForEach-Object { $f = $_ -split "`t"; [pscustomobject]@{ Level = $f[0]; Id = $f[1]; Letter = $f[2]; On = $f[3]; Label = $f[4] } })
  $twice = @($rows | Where-Object Letter | Group-Object Level, Letter | Where-Object Count -gt 1 | ForEach-Object Name)
  Check ($rows.Count -gt 5 -and !$twice) "$name menu: no letter twice in a level" "$twice"
  Check (!($rows | Where-Object { !$_.Id })) "$name menu: every entry has an id"
  $wrong = @(foreach ($id in $usual.Keys) { $r = $rows | Where-Object { $_.Level -eq 'top' -and $_.Id -eq $id } | Select-Object -First 1
    if (!$r -or $r.Letter -cne $usual[$id]) { "$id=$($r.Letter) not $($usual[$id])" } })
  Check (!$wrong) "$name menu: the usual letters" "$wrong"
  $script:rows = $rows
}
function Close-Menu { Send '--menu close' -Log 'Test menu close:' -Seconds 8 | Out-Null; Focus list }

Test-App 28 {
  New-Data @{ Index = @{ GetLibrary = $false }; ContextMenu = @{ FavoriteFolders = @(1..7 | ForEach-Object { "$T\fav$_" }); Items = @(1..3 | ForEach-Object { @{ Label = "Mine $_"; Command = 'cmd.exe'; Arguments = '/c exit'; ForBackground = $true } }) }
             Explorer = @{ TerminalCommand = 'cmd.exe /c exit' } }   # a stray T must start nothing that stays
  $P = "$T\pics"
  foreach ($f in $P, "$P\sub") { [void][IO.Directory]::CreateDirectory($f) }
  foreach ($f in 'a.txt', 'b.txt', 'c.txt', 'd.txt') { [IO.File]::WriteAllText("$P\$f", $f) }
  Start-Copy; Send "`"$P`""

  Sel a.txt; Focus list; Menu
  Dump file @{ open = 'E'; openwith = 'W'; cut = 'X'; copy = 'C'; rename = 'R'; delete = 'D'; copysend = 'S'; compress = 'Z'; copypath = 'Shift+C'; showinexplorer = 'A'; pin = 'Shift+S'; colourtag = 'G'; properties = 'Q'; contextmenu = 'Shift+X' }
  "  Windows entries: $(@($rows | Where-Object { $_.Id -like 'win:*' }).Count); without a letter: $(@($rows | Where-Object { !$_.Letter -and $_.On -eq '1' }).Count)"
  K R 'used \|.*keys=TextBox' 'R in the menu renames'
  K Esc 'used \|' 'Esc leaves the name'
  Focus list; Sel a.txt; Menu
  K F2 'used \|.*keys=TextBox' 'F2, the rename key, works in the menu'
  K Esc 'used \|' 'Esc leaves the name'
  Focus list; Sel a.txt; Menu
  K D 'used \|' 'D in the menu'
  Check (Wait-Until { !(Test-Path "$P\a.txt") } 'a.txt gone' 8 -Try) 'D recycled the file'
  Focus list; Sel b.txt; Menu
  K Ctrl+D 'used \|' 'Ctrl+D in the menu'
  Check (Wait-Until { !(Test-Path "$P\b.txt") } 'b.txt gone' 8 -Try) 'Ctrl+D, the second delete key, works in the menu'
  Focus list; Sel c.txt
  K Ctrl+D 'used \|' 'Ctrl+D in the list'
  Check (Wait-Until { !(Test-Path "$P\c.txt") } 'c.txt gone' 8 -Try) 'Ctrl+D recycles in the list too'

  Sel sub; Menu
  Dump folder @{ open = 'E'; newtab = 'Shift+E'; newwindow = 'W'; viewtree = 'Shift+V'; sorttree = 'Shift+A'; grouptree = 'Shift+G'; openhub = 'F'; delete = 'D'; properties = 'Q' }
  K E 'used \|.*at=sub' 'E in the menu opens the folder'
  Focus list
  K Alt+W 'used \|.*at=pics' 'Alt+W goes up'
  K Alt+A 'used \|.*at=sub' 'Alt+A goes back'
  K Alt+S 'used \|.*at=pics' 'Alt+S goes forward'

  Focus list; Menu background
  Dump background @{ view = 'E'; sortby = 'A'; refresh = 'R'; 'win:new' = 'W'; paste = 'V'; copypath = 'Shift+C'; copysend = 'S'; openhub = 'F'; properties = 'Q' }
  "  New: $(($rows | Where-Object Level -eq 'top/win:new' | ForEach-Object { "$($_.Label)[$($_.Id)]=$($_.Letter)" }) -join '; ')"
  # Folder is in New on every PC (FileHub's own or Windows'). Pressing F there is hands.ps1's, with a real menu: on the hidden
  # desktop WPF leaves menu mode as the submenu opens, so the key would run the top level's F.
  Check ($rows | Where-Object { $_.Level -eq 'top/win:new' -and $_.Letter -ceq 'F' -and $_.Label -like '*Folder*' }) 'F is Folder in New'
  K W 'used \|' 'W opens New'
  Close-Menu; Menu background
  K Ctrl+Shift+N 'used \|' 'Ctrl+Shift+N in the menu'
  Check (Wait-Until { @(Get-ChildItem "$P" -Directory).Count -eq 2 } 'the folder' 8 -Try) 'Ctrl+Shift+N made a folder from the menu (its entry is under New)' "$((Get-ChildItem $P).Name)"
  Check $true 'ran to the end'
}
"MENU LETTERS: $($script:failed.Count) bad"
