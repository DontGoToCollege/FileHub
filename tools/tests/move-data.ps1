# FileHub's own data folder, for real: move, copy, use, copy here and back to the default; a target with files, a copy that doesn't match, a Cancel
# and a kill mid-copy leave the data as it was; paths stored into the folder (Start menu pins into Pins\, tags) follow it; a moved folder is in the bin.
# Cleaning up a half copy never goes through a link in it. A location file naming a folder that isn't there: FileHub quits, and uses or makes no other.
# Runs a throwaway copy of the build with its own instance name and made-up data, on a hidden desktop.
param([string]$Exe = "$PSScriptRoot\..\..\src\FileHub\bin\Debug\net10.0-windows\win-x64\FileHub.exe")
. "$PSScriptRoot\lib.ps1" -Name move-data -Exe (Resolve-Path -LiteralPath $Exe).ProviderPath
Remove-Item Env:\FILEHUB_DATA   # it would switch the whole thing off
$app = "$S\app"; $base = "$app\FileHub-Data"; $where = "$app\FileHub-Data.location"
$made = 'Pins\a.lnk', 'Themes\t.json', 'drives\d.bin', 'big.bin'   # files a copy has to carry over byte for byte

function Run([string]$What) { [void][TestDesk]::Run("$app\FileHub.exe", "--test $What", $S, 0) }
function Said([string]$Data, [string]$Text, [string]$Since) {
  foreach ($f in @(Get-ChildItem -LiteralPath "$Data\logs" -Filter *.log -ErrorAction SilentlyContinue)) {
    $open = [IO.File]::Open($f.FullName, 'Open', 'Read', 'ReadWrite,Delete'); $r = New-Object IO.StreamReader $open
    try { foreach ($line in $r.ReadToEnd() -split "`r?`n") { if ($line.Length -gt 12 -and $line.Contains($Text) -and [string]::CompareOrdinal($line.Substring(0, 12), $Since) -gt 0) { return $true } } }
    finally { $r.Dispose() }
  }
  $false
}
function Now { (Get-Date).ToString('HH:mm:ss.fff') }
# sends it, waits for the line in the data folder FileHub should then use, and for the restarted copy to be ready
function Change([string]$What, [string]$Data, [string]$Line) {
  $since = Now; Run $What
  Wait-Until { (Said $Data $Line $since) -and (Said $Data '] Ready ' $since) } "'$Line' after $What" 30
}
function Hashes([string]$Data) { ($made | ForEach-Object { (Get-FileHash -LiteralPath "$Data\$_" -ErrorAction SilentlyContinue).Hash }) -join ' ' }
function Follows([string]$Data) {
  $pin = (Get-Content -LiteralPath "$Data\settings.json" -Raw | ConvertFrom-Json).StartMenu.Pinned[0].Path
  $tag = @((Get-Content -LiteralPath "$Data\tags.json" -Raw | ConvertFrom-Json).PSObject.Properties.Name)[0]
  $pin -eq "$Data\Pins\a.lnk" -and $tag -eq "$Data\Pins\a.lnk"
}
function Intact([string]$Data) { (Hashes $Data) -eq $seed -and (Follows $Data) }
function InUseIs([string]$Data) { if ($Data -eq $base) { !(Test-Path -LiteralPath $where) } else { (Get-Content -LiteralPath $where -ErrorAction SilentlyContinue) -eq $Data } }
function Binned([string]$From) {
  $bin = "$([IO.Path]::GetPathRoot($S))`$Recycle.Bin\$([Security.Principal.WindowsIdentity]::GetCurrent().User.Value)"
  foreach ($i in Get-ChildItem -LiteralPath $bin -Force -File -Filter '$I*' -ErrorAction SilentlyContinue) {
    try { $b = [IO.File]::ReadAllBytes($i.FullName); $at = if ([BitConverter]::ToInt64($b, 0) -eq 2) { 28 } else { 24 }; $was = [Text.Encoding]::Unicode.GetString($b, $at, $b.Length - $at).Split([char]0)[0] } catch { continue }
    if ($was -eq $From) { return $true }
  }
  $false
}
function Own { @(Get-Process FileHub -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$S\*" }) }
function Partials([string]$Folder) { @(Get-ChildItem -LiteralPath $Folder -Filter '*.filehub-partial' -Directory -ErrorAction SilentlyContinue) }

try {
  Enter-Turn
  [void][IO.Directory]::CreateDirectory("$S\folder")
  Copy-Item -LiteralPath (Split-Path $Exe) $app -Recurse -Exclude 'FileHub-Data*'
  if (Test-Path "$app\FileHub-Data*") { Remove-Item "$app\FileHub-Data*" -Recurse -Force }
  # the folder beside the exe exists before the first start: without it FileHub would look in AppData
  foreach ($sub in 'Pins', 'Themes', 'drives') { [void][IO.Directory]::CreateDirectory("$base\$sub") }
  [IO.File]::WriteAllText("$base\Pins\a.lnk", 'made up'); [IO.File]::WriteAllText("$base\Themes\t.json", '{}')
  $noise = New-Object byte[] (8MB); (New-Object Random 7).NextBytes($noise)
  [IO.File]::WriteAllBytes("$base\big.bin", $noise); [IO.File]::WriteAllBytes("$base\drives\d.bin", $noise[0..999])
  $settings = @{ Index = @{ IndexAllFixedDrives = $false; Roots = @("$S\folder"); ContentIndexing = $false; GetLibrary = $false }; General = @{ HubHotkey = '' }
    StartMenu = @{ ReplaceWinKey = $false; ReplaceWinE = $false; Pinned = @(@{ Label = 'a'; Path = "$base\Pins\a.lnk" }) } }
  [IO.File]::WriteAllText("$base\settings.json", ($settings | ConvertTo-Json -Depth 5))
  [IO.File]::WriteAllText("$base\tags.json", (@{ "$base\Pins\a.lnk" = 'Red' } | ConvertTo-Json))
  $seed = Hashes $base
  $since = Now; Run '--tray'; Wait-Until { Said $base '] Ready ' $since } 'the first start' 60

  # a target that has files
  [void][IO.Directory]::CreateDirectory("$S\full\FileHub-Data"); [IO.File]::WriteAllText("$S\full\FileHub-Data\mine.txt", 'mine')
  $since = Now; Run "--move-data `"$S\full`""; Wait-Until { Said $base 'already has files' $since } 'the refusal' 30
  Check ((@(Get-ChildItem "$S\full\FileHub-Data").Name -join ' ') -eq 'mine.txt' -and (InUseIs $base) -and !(Test-Path "$app\FileHub-Data.move")) 'a folder with files is never written into'

  Change "--copy-data `"$S\backup`"" $base 'Data Copy:'
  $backup = "$S\backup\FileHub-Data"
  Check ((InUseIs $base) -and (Intact $base) -and (Intact $backup)) 'copy: every file is there, its stored paths point into the copy, the data stays in use'

  # a copy that doesn't match, then Cancel: nothing changes, nothing is left
  foreach ($how in @{ Name = 'corrupt'; Says = "didn't match" }, @{ Name = 'cancel'; Says = 'happen: Cancelled.' }) {
    [IO.File]::WriteAllText("$app\FileHub-Data.test", $how.Name)
    Change "--move-data `"$S\$($how.Name)`"" $base $how.Says
    Check ((InUseIs $base) -and (Intact $base) -and !(Test-Path "$S\$($how.Name)\FileHub-Data") -and !(Partials "$S\$($how.Name)")) "$($how.Name): the data stays as it was, no half copy left"
  }

  # killed mid-copy: the next start uses the old data and drops the unfinished copy
  [IO.File]::WriteAllText("$app\FileHub-Data.test", 'hold')
  $since = Now; Run "--move-data `"$S\killed`""; Wait-Until { Said $base 'Test data: hold' $since } 'the copy to stand still' 30
  Own | Stop-Process -Force; Wait-Until { !(Own) } 'the kill' 20
  Check ((Partials "$S\killed") -and (InUseIs $base) -and (Intact $base)) 'kill: mid-copy the original is untouched'
  # a link that got into the half copy: what it points at is someone else's
  [void][IO.Directory]::CreateDirectory("$S\canary"); $canary = "$S\canary\keep.txt"
  [IO.File]::WriteAllText($canary, 'keep'); (Get-Item -LiteralPath $canary).IsReadOnly = $true
  cmd /c "mklink /J `"$((Partials "$S\killed")[0].FullName)\link`" `"$S\canary`"" | Out-Null
  Remove-Item -LiteralPath "$app\FileHub-Data.test"
  $since = Now; Run '--tray'; Wait-Until { Said $base '] Ready ' $since } 'the start after the kill' 60
  Check ((Said $base 'was cut off' $since) -and !(Partials "$S\killed") -and !(Test-Path "$S\killed\FileHub-Data") -and !(Test-Path "$app\FileHub-Data.copying") -and (InUseIs $base) -and (Intact $base)) 'kill: the next start drops the half copy and uses the data'
  Check ((Test-Path -LiteralPath $canary) -and (Get-Item -LiteralPath $canary).IsReadOnly) 'kill: what a link in the half copy points at is left as it was'

  $away = "$S\away\FileHub-Data"
  Change "--move-data `"$S\away`"" $away 'Data Move:'
  Check ((InUseIs $away) -and (Intact $away)) 'move: in use at the new place, every file, stored paths follow'
  Check (!(Test-Path -LiteralPath $base) -and (Binned $base)) 'move: the old folder is in the Recycle Bin'

  Change "--move-data `"$app`"" $base 'Data Move:'
  Check ((InUseIs $base) -and (Intact $base) -and !(Test-Path -LiteralPath $away) -and (Binned $away)) 'back to the default: beside the exe again, the other in the bin'

  # data from somewhere else (its stored paths still name the old place) used where it is
  Rename-Item -LiteralPath "$S\backup" 'usb'; $usb = "$S\usb\FileHub-Data"
  Change "--use-data `"$S\usb`"" $usb 'Data Use:'
  Check ((InUseIs $usb) -and (Intact $usb) -and (Intact $base)) 'use: the other data is in use, its paths follow, the old data is left'

  # copied next to the exe: the folder there is taken, so it gets its own; the source isn't touched
  Copy-Item -LiteralPath "$S\usb" "$S\other" -Recurse
  $source = (Get-FileHash "$S\other\FileHub-Data\settings.json").Hash
  $here = "$base (2)"
  Change "--bring-data `"$S\other`"" $here 'Data Bring:'
  Check ((InUseIs $here) -and (Intact $here) -and (Intact $base) -and (Get-FileHash "$S\other\FileHub-Data\settings.json").Hash -eq $source -and (Test-Path -LiteralPath $usb)) 'copy here: beside the exe, nothing else changed'

  # a folder that isn't FileHub's own is never binned
  Rename-Item -LiteralPath "$S\other\FileHub-Data" 'my stuff'; $stuff = "$S\other\my stuff"
  Change "--use-data `"$stuff`"" $stuff 'Data Use:'
  $last = "$S\last\FileHub-Data"
  Change "--move-data `"$S\last`"" $last 'Data Move:'
  Check ((InUseIs $last) -and (Intact $last) -and (Test-Path -LiteralPath "$stuff\big.bin") -and (Said $last 'was kept' '')) 'a folder with another name is kept, and FileHub says so'
  Run '--exit'; Wait-Until { !(Own) } 'the copy to close' 20

  # the location file names a folder that isn't there. AppData is the throwaway folder's for these starts, with data FileHub could wrongly fall back on
  $profileWas = $env:USERPROFILE; $env:USERPROFILE = "$S\profile"; $legacy = "$S\profile\AppData\Local\FileHub"
  [void][IO.Directory]::CreateDirectory($legacy); Copy-Item -LiteralPath "$last\settings.json" $legacy
  $letter = 'QRSTUVWXYZ'.ToCharArray() | Where-Object { !(Test-Path "${_}:\") } | Select-Object -Last 1
  [void][IO.Directory]::CreateDirectory("$S\bare\FileHub-Data")
  foreach ($case in @{ Name = 'a missing drive'; At = "${letter}:\FileHub-Data" }, @{ Name = 'a missing folder'; At = "$S\gone\FileHub-Data" }, @{ Name = 'a folder with no settings.json'; At = "$S\bare\FileHub-Data" }) {
    [IO.File]::WriteAllText($where, $case.At)
    $said = "$app\FileHub-Data.missing.log"; if (Test-Path -LiteralPath $said) { Remove-Item -LiteralPath $said }
    $id = [TestDesk]::Run("$app\FileHub.exe", "--test --tray", $S, 30000)   # negative: still running after 30 s
    $ok = $id -gt 0 -and (Test-Path -LiteralPath $said) -and (Get-Content -LiteralPath $said -Raw).Contains($case.At) -and (InUseIs $case.At) -and
      !(Test-Path -LiteralPath "$legacy\logs") -and !(Test-Path -LiteralPath "$S\gone") -and !(Get-ChildItem -LiteralPath "$S\bare\FileHub-Data" -Force)
    Check $ok "$($case.Name): FileHub quits, the location file stays, nothing is made or used instead"
    if (!$ok) { break }   # the next starts would run on made-up defaults
  }
  $env:USERPROFILE = $profileWas
  Own | Stop-Process -Force
  [IO.File]::WriteAllText($where, $last); $since = Now; Run '--tray'; Wait-Until { Said $last '] Ready ' $since } 'the start once the folder is there' 60
  Check ((Intact $last) -and (InUseIs $last)) 'the folder is there again: FileHub starts on it'
}
catch { $script:failed.Add("stopped at line $($_.InvocationInfo.ScriptLineNumber): $_") }
finally {
  try { if (Own) { Run '--exit' } } catch { }
  if (!(Wait-Until { !(Own) } 'the copy to close' 20 -Try)) { Own | Stop-Process -Force; Start-Sleep -Milliseconds 500 }   # only copies run from the throwaway folder
  Clear-Test; Exit-Turn
}
$script:failed | ForEach-Object { "FAILED: $_" }
"MOVE DATA: $($script:failed.Count) bad ($($script:passed) passed)"
if ($script:failed.Count) { exit 1 }
