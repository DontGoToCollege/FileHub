# Zips, pasting as a file and Redo together in the running app (background test mode): every step undone and redone, contents compared.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$exe=(Get-ChildItem "$PSScriptRoot\..\..\src\FileHub\bin\Debug" -Recurse -Filter FileHub.exe | Select-Object -First 1).FullName
$root="$env:TEMP\filehub-tests-joined"; $data="$root\data"; $box="$root\box"
if (Test-Path $root) { Remove-Item $root -Recurse -Force }; [void][IO.Directory]::CreateDirectory("$box\in\sub"); [void][IO.Directory]::CreateDirectory($data)
$env:FILEHUB_INSTANCE='joinedapp'; $env:FILEHUB_DATA=$data; $env:FILEHUB_LIBRARY="$PSScriptRoot\..\..\FileHub-Library"
[IO.File]::WriteAllText("$data\settings.json", (@{ Index=@{IndexAllFixedDrives=$false;Roots=@($box);ContentIndexing=$false}; General=@{HubHotkey=''}; StartMenu=@{ReplaceWinKey=$false;ReplaceWinE=$false}; Explorer=@{HistoryLength=50} } | ConvertTo-Json -Depth 5))
foreach ($n in 'one','two','three') { [IO.File]::WriteAllText("$box\in\$n.txt","text $n") }; [IO.File]::WriteAllText("$box\in\sub\deep.txt",'deep'); [IO.File]::WriteAllText("$root\clip.txt",'pasted words')
$z=[IO.Compression.ZipFile]::Open("$box\z.zip",'Create'); foreach ($n in 'a.txt','f/b.txt') { $s=$z.CreateEntry($n).Open(); $b=[Text.Encoding]::UTF8.GetBytes("zip $n"); $s.Write($b,0,$b.Length); $s.Dispose() }; $z.Dispose()
function Log { Get-ChildItem "$data\logs" -Filter *.log -ErrorAction SilentlyContinue | ForEach-Object { $s=[IO.File]::Open($_.FullName,'Open','Read','ReadWrite'); $r=New-Object IO.StreamReader $s; $r.ReadToEnd() -split "`r?`n"; $r.Dispose() } }
function Send([string]$a,[string]$wait) { $n=@(Log | Select-String $wait -SimpleMatch).Count; Start-Process $exe "--test $a" -Wait -WindowStyle Hidden
  foreach ($i in 1..100) { $m=@(Log | Select-String $wait -SimpleMatch); if ($m.Count -gt $n) { Start-Sleep -Milliseconds 150; return $m[-1].Line -replace '^.*?(?=Test )','' }; Start-Sleep -Milliseconds 100 }; "TIMEOUT $a" }
function Snap { $o=foreach ($f in Get-ChildItem $box -Recurse -Force | Sort-Object FullName) { $f.FullName.Substring($box.Length) + ' ' + $(if ($f.PSIsContainer) { '/' } elseif ($f.Extension -eq '.zip') { $z=[IO.Compression.ZipFile]::OpenRead($f.FullName); ($z.Entries | Sort-Object FullName | ForEach-Object { $r=New-Object IO.StreamReader $_.Open(); "$($_.FullName)=$($r.ReadToEnd())"; $r.Dispose() }) -join ';'; $z.Dispose() } else { (Get-FileHash $f.FullName).Hash }) }; $o -join "`n" }
$script:bad=0; $script:states=New-Object Collections.ArrayList
function Step([string]$name,[string]$a,[string]$wait) { $before=Snap; $r=Send $a $wait; $after=Snap; $same=$before -eq $after; if ($same) { $script:bad++ } else { [void]$states.Add($before) }; "$(if ($same) { 'NOTHING DONE' } else { 'done' }) $name | $r" }
$p=Start-Process $exe '--test --tray' -PassThru -WindowStyle Hidden; Start-Sleep 5
try {
  Start-Process $exe "--test `"$box`"" -Wait -WindowStyle Hidden; Start-Sleep 2
  Start-Process $exe "--test --test-clipboard `"$root\clip.txt`"" -Wait -WindowStyle Hidden
  Start-Process $exe "--test --address `"$box\z.zip\f`"" -Wait -WindowStyle Hidden; Start-Sleep 1   # (the zip's own path would open the owner's zip program)
  Start-Process $exe '--test --pane-command up' -Wait -WindowStyle Hidden; Start-Sleep 2
  $s=Snap; Start-Process $exe '--test --pane-command paste' -Wait -WindowStyle Hidden; Start-Sleep 1; if ((Snap) -ne $s) { $bad++; 'FAIL: text pasted into a zip' } else { 'ok   text pasted inside a zip does nothing' }
  Step 'copy into the zip' "--pane-files copy `"$box\z.zip\f`" `"$box\in\one.txt`" `"$box\in\sub`"" 'Test pane files copy'; Start-Sleep 1
  Step 'move into the zip' "--pane-files move `"$box\z.zip`" `"$box\in\two.txt`"" 'Test pane files move'; Start-Sleep 1
  Step 'rename in the zip' "--pane-files rename `"$box\z.zip\a.txt`" renamed.txt" 'Test pane files rename'
  Step 'delete in the zip' "--pane-files delete `"$box\z.zip\renamed.txt`"" 'Test pane files delete'
  Step 'new folder in the zip' '--pane-command newfolder' 'Test rename box'
  Start-Process $exe "--test --address `"$box\in`"" -Wait -WindowStyle Hidden; Start-Sleep 2
  Step 'compress' "--pane-files compress `"$box\in\packed.zip`" `"$box\in\one.txt`" `"$box\in\sub`"" 'Test pane files compress'
  Step 'paste text' '--pane-command paste' 'Test rename box'
  $end=Snap; $n=$states.Count
  foreach ($round in 1,2) {
    for ($k=$n-1; $k -ge 0; $k--) { $r=Send '--undo' 'Test undo:'; if ((Snap) -ne $states[$k]) { $bad++; "UNDO $k differs [$r]"; Snap; '--- wanted'; $states[$k] } }
    for ($k=1; $k -le $n; $k++) { $r=Send '--redo' 'Test redo:'; $w=if ($k -eq $n) { $end } else { $states[$k] }; if ((Snap) -ne $w) { $bad++; "REDO $k differs [$r]"; Snap; '--- wanted'; $w } }
    "round ${round}: $n undone and redone"
  }
  Log | Select-String 'ERROR|WARN' | Select-Object -Last 8 | ForEach-Object Line
} finally { Start-Process $exe '--test --exit' -Wait -WindowStyle Hidden; if (!$p.WaitForExit(15000)) { "still running, stopping $($p.Id)"; $p.Kill() } }
Remove-Item $root -Recurse -Force
"JOINED: $bad bad"
