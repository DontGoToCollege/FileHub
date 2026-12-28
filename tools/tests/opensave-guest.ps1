# input-check:ok  Runs ONLY inside Windows Sandbox (opensave-sandbox.ps1 starts it): the strip under Open and Save windows.
# With -Dialog it is the program that shows one Save, Open or folder window; without, it's the test.
param([string]$Dialog, [string]$Dir)
if ($env:USERNAME -ne 'WDAGUtilityAccount') { throw 'Sandbox only' }
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, UIAutomationClient, UIAutomationTypes

if ($Dialog -eq 'folder') {
Add-Type @'
using System; using System.Runtime.InteropServices;
[ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")] class FOD {}
[ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IFileDialog { [PreserveSig] int Show(IntPtr h); void SetFileTypes(); void SetFileTypeIndex(); void GetFileTypeIndex(); void Advise(); void Unadvise(); void SetOptions(uint o); void GetOptions(); void SetDefaultFolder(IntPtr p); void SetFolder(IntPtr p); }
public static class Folder {
 [DllImport("shell32.dll", CharSet=CharSet.Unicode, PreserveSig=false)] static extern void SHCreateItemFromParsingName(string n, IntPtr ctx, [MarshalAs(UnmanagedType.LPStruct)] Guid iid, out IntPtr item);
 public static int Show(string dir){ var d=(IFileDialog)new FOD(); d.SetOptions(0x20); IntPtr it; SHCreateItemFromParsingName(dir,IntPtr.Zero,new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"),out it); d.SetFolder(it); return d.Show(IntPtr.Zero); } }
'@
  "folder $([Folder]::Show($Dir))" | Add-Content C:\Test\dlg.txt; return
}
if ($Dialog -eq 'owned') {
  $f = New-Object Windows.Forms.Form; $f.Text = 'Owner app'; $f.StartPosition = 'Manual'; $f.SetBounds(0, 0, 1000, 700)
  $f.Add_Shown({ $d = New-Object Windows.Forms.OpenFileDialog; $d.InitialDirectory = $Dir; [void]$d.ShowDialog($f); $f.Close() })
  [void]$f.ShowDialog(); return
}
if ($Dialog) {
  $d = if ($Dialog -eq 'save') { New-Object Windows.Forms.SaveFileDialog } else { New-Object Windows.Forms.OpenFileDialog }
  $d.InitialDirectory = $Dir; $d.RestoreDirectory = $true; if ($Dialog -eq 'save') { $d.FileName = 'my doc.txt' }; $d.Filter = 'All|*.*'
  $r = $d.ShowDialog(); "$Dialog $r $($d.FileName)" | Add-Content C:\Test\dlg.txt; return
}

Add-Type @'
using System; using System.Text; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class W { delegate bool P(IntPtr h, IntPtr l);
 [DllImport("user32.dll")] static extern bool EnumWindows(P p, IntPtr l); [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr w, P p, IntPtr l);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int n); [DllImport("user32.dll")] public static extern int GetDlgCtrlID(IntPtr h);
 [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h); [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h); [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr h);
 [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow(); [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr SendMessageTimeoutW(IntPtr h, uint m, IntPtr w, StringBuilder l, uint f, uint t, out IntPtr r);
 [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y); [DllImport("user32.dll")] static extern void mouse_event(uint f,int x,int y,uint d,IntPtr e);
 [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
 [StructLayout(LayoutKind.Sequential)] public struct Pt{public int x,y;} [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Pt p); [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h,uint f);
 public static IntPtr At(int x,int y){ return GetAncestor(WindowFromPoint(new Pt{x=x,y=y}),2); }
 public struct R{public int l,t,r,b;} [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h,out R r);
 public static void Click(int x,int y){ SetCursorPos(x,y); System.Threading.Thread.Sleep(80); mouse_event(2,0,0,0,IntPtr.Zero); mouse_event(4,0,0,0,IntPtr.Zero); }
 public static string Cls(IntPtr h){ var s=new StringBuilder(200); GetClassNameW(h,s,200); return s.ToString(); }
 public static List<IntPtr> Tops(){ var a=new List<IntPtr>(); EnumWindows((h,l)=>{ if(IsWindowVisible(h)) a.Add(h); return true;},IntPtr.Zero); return a; }
 public static List<IntPtr> Kids(IntPtr w){ var a=new List<IntPtr>(); EnumChildWindows(w,(h,l)=>{a.Add(h); return true;},IntPtr.Zero); return a; }
 public static string Text(IntPtr h){ var s=new StringBuilder(2000); IntPtr r; SendMessageTimeoutW(h,0x0D,(IntPtr)2000,s,2,1000,out r); return s.ToString(); } }
'@
[void][W]::SetProcessDPIAware()
function Dlg { foreach ($h in [W]::Tops()) { if ([W]::Cls($h) -eq '#32770' -and ([W]::Kids($h) | ? { [W]::Cls($_) -eq 'DUIViewWndClassName' })) { return $h } }; [IntPtr]::Zero }
function Strips { @([W]::Tops() | ? { [W]::Text($_) -eq 'FileHub Open and Save' }) }
function Crumb($d) { [W]::Text(([W]::Kids($d) | ? { [W]::Cls($_) -eq 'ToolbarWindow32' -and [W]::Cls([W]::GetParent($_)) -eq 'Breadcrumb Parent' } | Select-Object -First 1)) }
function NameText($d) { [W]::Text(([W]::Kids($d) | ? { [W]::Cls($_) -eq 'Edit' -and [W]::GetDlgCtrlID($_) -in 1001,1148,1152 -and [W]::IsWindowVisible($_) } | Select-Object -First 1)) }
function El($hwnd, $id) { [Windows.Automation.AutomationElement]::FromHandle($hwnd).FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::AutomationIdProperty, $id))) }
function ClickEl($hwnd, $id) { $e = El $hwnd $id; if (!$e) { Say "no element $id"; return }; $r = $e.Current.BoundingRectangle; [W]::Click([int]($r.X + $r.Width/2), [int]($r.Y + $r.Height/2)) }
function WaitFor($sb, $ms = 8000) { $sw = [Diagnostics.Stopwatch]::StartNew(); do { $v = & $sb; if ($v) { return $v }; Start-Sleep -Milliseconds 100 } while ($sw.ElapsedMilliseconds -lt $ms); $v }
function Say($t) { $t | Add-Content C:\Share\result.txt }
function Check($what, $ok) { Say "$(if ($ok) { 'PASS' } else { 'FAIL' }) $what" }
function Fh($a, $wait = 3) { Start-Process C:\Test\FileHub.exe "--test $a"; Start-Sleep $wait }
function FhWindows { [W]::Tops() | ? { [W]::Cls($_) -like 'HwndWrapper*' -and [W]::Text($_) -and [W]::Text($_) -ne 'FileHub Open and Save' } }
function Start-Dlg($kind, $dir = 'C:\Test\from') {
  $script:prog = Start-Process powershell.exe "-STA -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File $PSCommandPath -Dialog $kind -Dir `"$dir`"" -PassThru
  $d = WaitFor { $h = Dlg; if ($h -ne [IntPtr]::Zero) { $h } } 15000; Start-Sleep 2; $d
}
function Close-Dlg($d) { [void][W]::PostMessageW($d, 0x10, 0, 0); Start-Sleep 2; if (!$prog.HasExited) { Stop-Process $prog.Id -Force } }

try {
  New-Item -ItemType Directory -Force C:\Test\from, C:\Test\to, C:\Test\pics, 'C:\Test\Holiday Albums', C:\Test\FileHub-Data | Out-Null
  'x' | Set-Content 'C:\Test\pics\photo 1.txt'
  Copy-Item C:\Share\app\FileHub.exe C:\Test\FileHub.exe
  $j = @{ Index = @{ IndexAllFixedDrives = $false; Roots = @('C:\Test'); ContentIndexing = $false; PictureText = $false; GetLibrary = $false }; General = @{ HubHotkey = '' }; StartMenu = @{ ReplaceWinKey = $false; ReplaceWinE = $false; ReplaceStartButton = $false }; Explorer = @{ QuickAccess = @('C:\Test\to') } }
  [IO.File]::WriteAllText('C:\Test\FileHub-Data\settings.json', ($j | ConvertTo-Json -Depth 5))
  Fh '--test-dialogs --tray' 8
  Fh '"C:\Test\pics"'

  $d = Start-Dlg save; $s = (Strips)[0]
  Check "save window: one strip, the window keeps the focus" ((Strips).Count -eq 1 -and [W]::GetForegroundWindow() -eq $d)
  ClickEl $s 'Chip0'; Start-Sleep 2; Check "button: at $(Crumb $d), name '$(NameText $d)'" ((Crumb $d) -like '*C:\Test\pics' -and (NameText $d) -like 'my doc*')
  Fh '--set-text StripSearch holi' 2; ClickEl $s 'Row0'; Start-Sleep 2; Check "search: at $(Crumb $d)" ((Crumb $d) -like '*C:\Test\Holiday Albums')
  ClickEl $s 'Chip0'; Start-Sleep 2
  FhWindows | % { [void][W]::PostMessageW($_, 0x10, 0, 0) }; Start-Sleep 3
  ClickEl $s 'PickButton'; Start-Sleep 4; Fh '--viewer select "photo 1.txt"'; Fh '--pane-command open' 4
  Check "pick: name '$(NameText $d)', pick window gone, nothing saved" ((NameText $d) -eq 'photo 1.txt' -and @(FhWindows).Count -eq 0 -and !(Test-Path C:\Test\dlg.txt))
  ClickEl $s 'PickButton'; Start-Sleep 4; $w = @(FhWindows)[0]; Fh '--click PickCancel' 3; Check 'pick cancelled' (![W]::IsWindow($w) -and (NameText $d) -eq 'photo 1.txt')
  ClickEl $s 'PickButton'; Start-Sleep 4; $w = @(FhWindows)[0]; Close-Dlg $d; Check 'window closed while picking: no strip, no bar' ((Strips).Count -eq 0 -and !(El $w 'PickCancel'))
  [void][W]::PostMessageW($w, 0x10, 0, 0); Start-Sleep 2

  # a folder Windows shows by name ("Documents"), typed into the window's own address bar
  'x' | Set-Content "$([Environment]::GetFolderPath('MyDocuments'))\in documents.txt"
  $d = Start-Dlg save; $s = (Strips)[0]
  [Windows.Forms.SendKeys]::SendWait('%d'); Start-Sleep -Milliseconds 500; [Windows.Forms.SendKeys]::SendWait('Documents{ENTER}'); Start-Sleep 3
  Say "address bar after typing Documents: $(Crumb $d)"
  ClickEl $s 'PickButton'; Start-Sleep 4; $title = [W]::Text(@(FhWindows)[0]); Fh '--viewer select "in documents.txt"'; Fh '--pane-command open' 4
  Check "pick from there: window '$title', name '$(NameText $d)', at $(Crumb $d)" ($title -eq 'Documents' -and (NameText $d) -eq 'in documents.txt')
  Close-Dlg $d
  FhWindows | % { [void][W]::PostMessageW($_, 0x10, 0, 0) }; Start-Sleep 3

  $d = Start-Dlg folder; $s = (Strips)[0]
  Check 'folder window: strip without Pick' ((Strips).Count -eq 1 -and !(El $s 'PickButton'))
  ClickEl $s 'Chip0'; Start-Sleep 2; Check "folder window: at $(Crumb $d)" ((Crumb $d) -notlike '*\from'); Close-Dlg $d

  # a click on the greyed program window raises it over the strip, with no word from Windows
  $d = Start-Dlg owned; $s = (Strips)[0]; [W]::Click(950, 500); Start-Sleep 1
  $r = New-Object W+R; [void][W]::GetWindowRect($s, [ref]$r)
  Check 'click on the greyed owner: the strip stays over it' ([W]::At([int](($r.l + $r.r) / 2), [int](($r.t + $r.b) / 2)) -eq $s); Close-Dlg $d

  foreach ($app in @(@('mspaint', ''), @('C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe', '--no-first-run --user-data-dir=C:\Test\edge about:blank'))) {
    $name = [IO.Path]::GetFileNameWithoutExtension($app[0])
    if (!(Get-Command $app[0] -ea 0)) { Say "SKIP $name`: not in this Sandbox"; continue }
    $p = if ($app[1]) { Start-Process $app[0] $app[1] -PassThru } else { Start-Process $app[0] -PassThru }; Start-Sleep 8
    $main = [W]::Tops() | ? { [W]::Cls($_) -match 'MSPaintApp|Chrome_WidgetWin' -and [W]::Text($_) } | Select-Object -First 1
    $r = New-Object W+R; [void][W]::GetWindowRect($main, [ref]$r); [W]::Click([int](($r.l + $r.r) / 2), $r.t + 12); Start-Sleep 1; [Windows.Forms.SendKeys]::SendWait('^o')
    $d = WaitFor { $h = Dlg; if ($h -ne [IntPtr]::Zero) { $h } }; Start-Sleep 2
    if (!$d) { Say "SKIP $name`: its Open window didn't come up" } else {
      $s = (Strips)[0]; ClickEl $s 'MoreButton'; Start-Sleep 1; ClickEl $s 'Row0'; Start-Sleep 2; Check "$name Open window: strip, at $(Crumb $d)" ((Strips).Count -eq 1 -and (Crumb $d) -like '*C:\Test\*'); [void][W]::PostMessageW($d, 0x10, 0, 0); Start-Sleep 1 }
    Get-Process $name -ea 0 | Stop-Process -Force
  }

  $d = Start-Dlg open
  Fh '--page general'; $hub = FhWindows | ? { El $_ 'OpenSaveStrip' } | Select-Object -First 1
  (El $hub 'OpenSaveStrip').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle(); Fh '--page help'
  Check 'switch off: the strip goes' ((Strips).Count -eq 0)
  Fh '--page general'; (El $hub 'OpenSaveStrip').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle(); Fh '--page help'
  Close-Dlg $d; $d = Start-Dlg open; Check 'switch on again: the strip is back' ((Strips).Count -eq 1)

  Get-Process FileHub | Stop-Process -Force; Start-Sleep 2
  $sw = [Diagnostics.Stopwatch]::StartNew(); $t = [W]::Text($d); Check "FileHub killed: no strip, the window answers ($($sw.ElapsedMilliseconds) ms)" ((Strips).Count -eq 0 -and $t -eq 'Open' -and $sw.ElapsedMilliseconds -lt 500); Close-Dlg $d
  $errors = Get-ChildItem C:\Test\FileHub-Data\logs -Filter *.log | Get-Content | Select-String '\[ERROR\]|Unhandled'
  Check "no errors in the log $($errors | Select-Object -First 3)" (!$errors)
} catch { Say "FAIL script: $_ at $($_.InvocationInfo.ScriptLineNumber)" }
Say 'END'
