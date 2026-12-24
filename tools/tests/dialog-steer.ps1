# Steers Windows' own Save and Open windows from outside, through the address bar (docs/plans/open-save.md, way B). Runs INSIDE the test PC, on its desktop:
# opens each window in a program of its own, takes it from C:\Work\from to C:\Work\to, then presses its button as a user would.
[void][IO.Directory]::CreateDirectory('C:\Work\from'); [void][IO.Directory]::CreateDirectory('C:\Work\to'); 'x' | Set-Content 'C:\Work\to\doc 1.txt'
@'
param($kind) Add-Type -AssemblyName System.Windows.Forms
$d = if ($kind -eq 'save') { New-Object Windows.Forms.SaveFileDialog } else { New-Object Windows.Forms.OpenFileDialog }
$d.InitialDirectory='C:\Work\from'; if ($kind -eq 'save') { $d.FileName='my doc.txt' }; $d.Filter='Text|*.txt|All|*.*'
$r=$d.ShowDialog(); "$kind $r $($d.FileName)" | Add-Content C:\Test\dlg.txt
'@ | Set-Content C:\Test\dlg.ps1
Add-Type @'
using System; using System.Text; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class W { delegate bool P(IntPtr h, IntPtr l);
 [DllImport("user32.dll")] static extern bool EnumWindows(P p, IntPtr l); [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr w, P p, IntPtr l);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int n); [DllImport("user32.dll")] static extern int GetDlgCtrlID(IntPtr h); [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr SendMessageTimeoutW(IntPtr h, uint m, IntPtr w, StringBuilder l, uint f, uint t, out IntPtr r);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr SendMessageTimeoutW(IntPtr h, uint m, IntPtr w, string l, uint f, uint t, out IntPtr r);
 [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
 public static string Cls(IntPtr h){ var s=new StringBuilder(200); GetClassNameW(h,s,200); return s.ToString(); } public static int Id(IntPtr h){ return GetDlgCtrlID(h); }
 public static IntPtr Dialog(){ IntPtr f=IntPtr.Zero; EnumWindows((h,l)=>{ if(IsWindowVisible(h)&&Cls(h)=="#32770"&&Kids(h).Exists(k=>Cls(k)=="DUIViewWndClassName")) {f=h; return false;} return true; },IntPtr.Zero); return f; }
 public static List<IntPtr> Kids(IntPtr w){ var a=new List<IntPtr>(); EnumChildWindows(w,(h,l)=>{a.Add(h); return true;},IntPtr.Zero); return a; }
 [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h); public struct R{public int l,t,r,b;} [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h,out R r);
 public static int Width(IntPtr h){ R r; GetClientRect(h,out r); return r.r; } public static bool Up(IntPtr h,int id){ for(int i=0;i<4&&h!=IntPtr.Zero;i++){ h=GetParent(h); if(Id(h)==id) return true; } return false; }
 public static string Text(IntPtr h){ var s=new StringBuilder(2000); IntPtr r; SendMessageTimeoutW(h,0x0D,(IntPtr)2000,s,2,1000,out r); return s.ToString(); }
 public static void Set(IntPtr h,string t){ IntPtr r; SendMessageTimeoutW(h,0x0C,IntPtr.Zero,t,2,1000,out r); } }
'@
foreach ($kind in 'save','open') {
 Start-Process powershell.exe "-STA -NoProfile -ExecutionPolicy Bypass -File C:\Test\dlg.ps1 $kind"
 $d=[IntPtr]::Zero; for($i=0;$i -lt 150 -and $d -eq [IntPtr]::Zero;$i++){ Start-Sleep -Milliseconds 100; $d=[W]::Dialog() }; Start-Sleep 1
 $k=[W]::Kids($d); $e=$k | ? { [W]::Cls($_) -eq 'Edit' -and [W]::Id($_) -in 1001,1148 } | select -First 1; $ok=$k | ? { [W]::Cls($_) -eq 'Button' -and [W]::Id($_) -eq 1 } | select -First 1
 $bar={ ([W]::Kids($d) | ? { [W]::Cls($_) -eq 'ToolbarWindow32' } | % { [W]::Text($_) } | ? { $_ -match ':' }) -join '; ' }
 "$kind name box id $([W]::Id($e)), says '$([W]::Text($e))', at: $(& $bar)"
 $name=[W]::Text($e); $t=[Diagnostics.Stopwatch]::StartNew()
 $crumb=[W]::Kids($d) | ? { [W]::Cls($_) -eq 'ToolbarWindow32' -and [W]::Text($_) -match ':' } | select -First 1
 $w=[W]::Width($crumb); $at=[IntPtr](([int]10 -shl 16) -bor ($w-6)); [void][W]::PostMessageW($crumb,0x201,[IntPtr]1,$at); [void][W]::PostMessageW($crumb,0x202,[IntPtr]0,$at)
 $a=$null; while($t.ElapsedMilliseconds -lt 3000 -and !$a){ Start-Sleep -Milliseconds 10; $a=[W]::Kids($d) | ? { [W]::Cls($_) -eq 'Edit' -and [W]::Id($_) -notin 1001,1148 -and [W]::Up($_,41477) } | select -First 1 }
 "address box: $a after $($t.ElapsedMilliseconds) ms, says '$(if($a){[W]::Text($a)})'"
 if($a){ [W]::Set($a,'C:\Work\to'); [void][W]::PostMessageW($a,0x100,[IntPtr]13,[IntPtr]0x1C0001); [void][W]::PostMessageW($a,0x101,[IntPtr]13,[IntPtr]0xC01C0001L) }
 while($t.ElapsedMilliseconds -lt 5000 -and (& $bar) -notmatch 'Work\\to'){ Start-Sleep -Milliseconds 10 }
 "$kind after $($t.ElapsedMilliseconds) ms at: $(& $bar), name box '$([W]::Text($e))', still open $([W]::Dialog() -eq $d)"
 if($kind -eq 'open'){ [W]::Set($e,'C:\Work\to\doc 1.txt') }; [void][W]::PostMessageW($ok,0xF5,0,0); Start-Sleep 2 }
"what the program got: " + ((Get-Content C:\Test\dlg.txt) -join ' | ')
