. C:\Test\guest.ps1
$a = Get-Content C:\Test\args.txt -Encoding UTF8
[void](Run $a); 'done' | Set-Content C:\Test\finished.txt
