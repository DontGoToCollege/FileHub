# inside the test PC: a FileHub that is really itself (no --test), with throwaway files to work on
[void][IO.Directory]::CreateDirectory('C:\Test\FileHub-Data')
'{"Index":{"IndexAllFixedDrives":false,"Roots":["C:\\Work"],"ContentIndexing":false,"MetadataIndexing":false,"ThumbnailCaching":false,"PictureText":false,"GetLibrary":false},"General":{"HubHotkey":"","StartWithWindows":false},"StartMenu":{"ReplaceWinKey":false,"ReplaceWinE":false,"ReplaceStartButton":false},"Taskbar":{"Enabled":false},"Explorer":{"OpenFoldersInFileHub":true}}' | Set-Content C:\Test\FileHub-Data\settings.json -Encoding ascii
$r = New-Object Random 11
foreach ($d in 'C:\Work\from\sub', 'C:\Work\to', 'C:\Work\zip', 'C:\Work\many', 'D:\Other') { [void][IO.Directory]::CreateDirectory($d) }
foreach ($i in 1..6) { [IO.File]::WriteAllText("C:\Work\from\doc $i.txt", "new $i"); if ($i -le 3) { [IO.File]::WriteAllText("C:\Work\to\doc $i.txt", "old $i") } }
[IO.File]::WriteAllText('C:\Work\from\sub\inner.txt', 'inner')
$b = New-Object byte[] 4000; foreach ($i in 1..12000) { $r.NextBytes($b); if ($i % 1000 -eq 1) { $f = "C:\Work\many\p$([int]($i / 1000))"; [void][IO.Directory]::CreateDirectory($f) }; [IO.File]::WriteAllBytes("$f\m$i.bin", $b) }
$c = New-Object byte[] 40MB; foreach ($i in 1..25) { $r.NextBytes($c); [void][IO.Directory]::CreateDirectory('C:\Work\large'); [IO.File]::WriteAllBytes("C:\Work\large\big $i.bin", $c) }
Compress-Archive C:\Work\from\* C:\Work\zip\pack.zip
