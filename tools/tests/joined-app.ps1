# Zips, pasting as a file and Redo together in the running app (background test mode): every step undone and redone, contents compared.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
. "$PSScriptRoot\lib.ps1" -Name joined
Clear-Test
$box="$T\box"; [void][IO.Directory]::CreateDirectory("$box\in\sub"); New-Data @{ Explorer=@{HistoryLength=50} }
foreach ($n in 'one','two','three') { [IO.File]::WriteAllText("$box\in\$n.txt","text $n") }; [IO.File]::WriteAllText("$box\in\sub\deep.txt",'deep'); [IO.File]::WriteAllText("$S\clip.txt",'pasted words')
$z=[IO.Compression.ZipFile]::Open("$box\z.zip",'Create'); foreach ($n in 'a.txt','f/b.txt') { $e=$z.CreateEntry($n).Open(); $b=[Text.Encoding]::UTF8.GetBytes("zip $n"); $e.Write($b,0,$b.Length); $e.Dispose() }; $z.Dispose()
function Snap { $o=foreach ($f in Get-ChildItem $box -Recurse -Force | Sort-Object FullName) { $f.FullName.Substring($box.Length) + ' ' + $(if ($f.PSIsContainer) { '/' } elseif ($f.Extension -eq '.zip') { $z=[IO.Compression.ZipFile]::OpenRead($f.FullName); ($z.Entries | Sort-Object FullName | ForEach-Object { $r=New-Object IO.StreamReader $_.Open(); "$($_.FullName)=$($r.ReadToEnd())"; $r.Dispose() }) -join ';'; $z.Dispose() } else { (Get-FileHash $f.FullName).Hash }) }; $o -join "`n" }
$script:states=New-Object Collections.ArrayList
function Step([string]$name,[string]$a,[string]$wait) { $before=Snap; $r=Send $a $wait; [void](Wait-Until { try { !(Get-ChildItem $box -Recurse -Force -Filter *.fhpart) -and (Snap) -ne $before } catch { $false } } $name 5 -Try); $after=Snap; $same=$before -eq $after; if (!$same) { [void]$states.Add($before) }; Check (!$same) $name $r }
Test-App 36 {
  Start-Copy
  Send "`"$box`""
  Send "--test-clipboard `"$S\clip.txt`""
  Send "--address `"$box\z.zip\f`""   # (the zip's own path would open the owner's zip program)
  Send '--pane-command up'
  $was=Snap; Send '--pane-command paste'; Check ((Snap) -eq $was) 'text pasted inside a zip does nothing'
  Step 'copy into the zip' "--pane-files copy `"$box\z.zip\f`" `"$box\in\one.txt`" `"$box\in\sub`"" 'Test pane files copy'
  Step 'move into the zip' "--pane-files move `"$box\z.zip`" `"$box\in\two.txt`"" 'Test pane files move'
  Step 'rename in the zip' "--pane-files rename `"$box\z.zip\a.txt`" renamed.txt" 'Test pane files rename'
  Step 'delete in the zip' "--pane-files delete `"$box\z.zip\renamed.txt`"" 'Test pane files delete'
  Step 'new folder in the zip' '--pane-command newfolder' 'Test rename box'
  Send "--address `"$box\in`""
  Step 'compress' "--pane-files compress `"$box\in\packed.zip`" `"$box\in\one.txt`" `"$box\in\sub`"" 'Test pane files compress'
  Step 'paste text' '--pane-command paste' 'Test rename box'
  $end=Snap; $n=$states.Count
  foreach ($round in 1,2) {
    for ($k=$n-1; $k -ge 0; $k--) { $r=Send '--undo' 'Test undo:'; Check ((Snap) -eq $states[$k]) "undo $k, round $round" "[$r]`n$(Snap)`n--- wanted`n$($states[$k])" }
    for ($k=1; $k -le $n; $k++) { $r=Send '--redo' 'Test redo:'; $w=if ($k -eq $n) { $end } else { $states[$k] }; Check ((Snap) -eq $w) "redo $k, round $round" "[$r]`n$(Snap)`n--- wanted`n$w" }
  }
  Log | Select-String 'ERROR|WARN' | Select-Object -Last 8 | ForEach-Object Line
}
