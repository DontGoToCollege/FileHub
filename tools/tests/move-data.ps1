# Moving the data folder, for real, and back: paths settings.json and tags.json store into it follow (Start menu pins into Pins\).
# Runs a throwaway copy of the build in %TEMP% with its own instance name and made-up data; off-screen, never focused.
param([string]$Exe = "$PSScriptRoot\..\..\src\FileHub\bin\Debug\net10.0-windows\win-x64\FileHub.exe")
$ErrorActionPreference = 'Stop'
$name = "move-data-$PID"; $work = Join-Path ([IO.Path]::GetTempPath()) "filehub-$name"; $why = @()
$app = "$work\app"; $home_ = "$app\FileHub-Data"; $away = "$work\away\FileHub-Data"

function Start-Own([string]$What) {
  $i = New-Object Diagnostics.ProcessStartInfo "$app\FileHub.exe", "--test $What"
  $i.UseShellExecute = $false; $i.WorkingDirectory = $work
  $i.EnvironmentVariables['FILEHUB_INSTANCE'] = $name
  $i.EnvironmentVariables.Remove('FILEHUB_DATA')   # it would switch the move off
  [Diagnostics.Process]::Start($i)
}
function Wait-Log([string]$Data, [string]$Text) {
  for ($n = 0; $n -lt 600; $n++) {
    foreach ($f in @(Get-ChildItem "$Data\logs" -Filter *.log -ErrorAction SilentlyContinue)) {
      $s = [IO.File]::Open($f.FullName, 'Open', 'Read', 'ReadWrite,Delete'); $r = New-Object IO.StreamReader $s
      try { if ($r.ReadToEnd().Contains($Text)) { return } } finally { $r.Dispose() }
    }
    Start-Sleep -Milliseconds 100
  }
  throw "the log never said '$Text'"
}
function Test-Paths([string]$Data, [string]$After) {
  $s = Get-Content "$Data\settings.json" -Raw | ConvertFrom-Json
  $pin = $s.StartMenu.Pinned[0].Path
  if ($pin -ne "$Data\Pins\a.lnk") { $script:why += "after $After the pin points at $pin" }
  $tag = @((Get-Content "$Data\tags.json" -Raw | ConvertFrom-Json).PSObject.Properties.Name)[0]
  if ($tag -ne "$Data\Pins\a.lnk") { $script:why += "after $After the tag is on $tag" }
}

try {
  $Exe = (Resolve-Path -LiteralPath $Exe).ProviderPath
  [void][IO.Directory]::CreateDirectory("$work\folder")
  Copy-Item -LiteralPath (Split-Path $Exe) $app -Recurse -Exclude 'FileHub-Data*'
  if (Test-Path "$app\FileHub-Data*") { Remove-Item "$app\FileHub-Data*" -Recurse -Force }
  [void][IO.Directory]::CreateDirectory("$home_\Pins")
  [IO.File]::WriteAllText("$home_\Pins\a.lnk", 'made up')
  $settings = @{ Index = @{ IndexAllFixedDrives = $false; Roots = @("$work\folder"); ContentIndexing = $false; GetLibrary = $false }; General = @{ HubHotkey = '' }
    StartMenu = @{ ReplaceWinKey = $false; ReplaceWinE = $false; Pinned = @(@{ Label = 'a'; Path = "$home_\Pins\a.lnk" }) } }
  [IO.File]::WriteAllText("$home_\settings.json", ($settings | ConvertTo-Json -Depth 5))
  [IO.File]::WriteAllText("$home_\tags.json", (@{ "$home_\Pins\a.lnk" = 'Red' } | ConvertTo-Json))

  [void](Start-Own '--tray'); Wait-Log $home_ 'data folder'
  Start-Sleep 3   # the copy's pipe
  [void](Start-Own "--move-data `"$work\away`""); Wait-Log $away "Data moved from $home_ to $away"
  Test-Paths $away 'moving away'
  Start-Sleep 5
  [void](Start-Own "--move-data `"$app`""); Wait-Log $home_ "Data moved from $away to $home_"
  Test-Paths $home_ 'moving back'
}
catch { $why += "$($_.Exception.Message)" }
finally {
  try { [void](Start-Own '--exit').WaitForExit(20000) } catch { }
  for ($n = 0; $n -lt 150 -and ($left = @(Get-Process FileHub -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$work\*" })); $n++) { Start-Sleep -Milliseconds 200 }
  if ($left) { $left | Stop-Process -Force; Start-Sleep 1 }   # only copies run from the throwaway folder
  for ($n = 0; (Test-Path $work) -and $n -lt 50; $n++) { try { Remove-Item $work -Recurse -Force } catch { Start-Sleep -Milliseconds 200 } }
  if (Test-Path $work) { "move-data: couldn't delete $work" }
}
$why
"MOVE DATA: $($why.Count) bad"
if ($why) { exit 1 }
