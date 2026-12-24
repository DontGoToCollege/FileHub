# Runs ONLY inside Windows Sandbox (sandbox.ps1 starts it): runs each script put in C:\Share\cmd, one at a time,
# and writes what it says to <name>.out. A script named stop.ps1 ends it.
if ($env:USERNAME -ne 'WDAGUtilityAccount') { throw 'Sandbox only' }
New-Item -ItemType Directory -Force C:\Share\cmd | Out-Null
'ready' | Set-Content C:\Share\cmd\agent.ready
while ($true) {
  $f = Get-ChildItem C:\Share\cmd\*.ps1 -ErrorAction SilentlyContinue | Sort-Object Name | Select-Object -First 1
  if (!$f) { Start-Sleep -Milliseconds 300; continue }
  if ($f.BaseName -eq 'stop') { break }
  & powershell -NoProfile -ExecutionPolicy Bypass -File $f.FullName *> "C:\Share\cmd\$($f.BaseName).log"
  Rename-Item $f.FullName "$($f.Name).done"
  'done' | Set-Content "C:\Share\cmd\$($f.BaseName).done"
}
