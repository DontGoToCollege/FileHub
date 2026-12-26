# What FileHub waited for at the last sign-in, from the trace Windows keeps of every boot (needs an elevated shell; reads only).
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\tests\boot-trace.ps1
# Shows FileHub's process start, the libraries it loaded and when, and the disk reads of its exe per 200 ms with their wait. Takes about a minute.
param([string]$Etl = "$env:windir\System32\WDI\LogFiles\BootPerfDiagLogger.etl")
Add-Type -ReferencedAssemblies System.Core @"
using System; using System.IO; using System.Linq; using System.Text; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class Boot {
 [DllImport("advapi32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern ulong OpenTraceW(IntPtr l);
 [DllImport("advapi32.dll")] static extern int ProcessTrace(ulong[] h, uint n, IntPtr a, IntPtr b);
 [DllImport("advapi32.dll")] static extern int CloseTrace(ulong h);
 delegate void CB(IntPtr r);
 class IO { public long t; public int size, tid; public string dev; public ulong fo; public double ms; public bool w; }
 class HF { public long t, t0, off; public ulong fo; public int tid, bytes; }
 static Dictionary<string,int> hist=new Dictionary<string,int>(); static Dictionary<ulong,string> names=new Dictionary<ulong,string>();
 static List<IO> io=new List<IO>(); static List<HF> hf=new List<HF>(); static Dictionary<int,int> tp=new Dictionary<int,int>(); static Dictionary<int,string> pn=new Dictionary<int,string>();
 static List<Tuple<long,string>> imgs=new List<Tuple<long,string>>(); static long start=0, first=long.MaxValue, last=0; static int fpid=0; static List<Tuple<long,int,int>> cpu=new List<Tuple<long,int,int>>();
 static void On(IntPtr r) { try {
  long t=Marshal.ReadInt64(r,16); if (t<first) first=t; if (t>last) last=t;
  byte op=Marshal.ReadByte(r,45), ver=Marshal.ReadByte(r,42); uint g=(uint)Marshal.ReadInt32(r,24); int len=(ushort)Marshal.ReadInt16(r,86); IntPtr d=Marshal.ReadIntPtr(r,96); int tidH=Marshal.ReadInt32(r,8);
  string k=g.ToString("x8")+" op"+op; int c; hist.TryGetValue(k,out c); hist[k]=c+1;
  if (g==0x3d6fa8d0 && (op==1||op==3)) { int pid=Marshal.ReadInt32(d,8); int o=8+4*4+8+(ver>=4?4:0);
    int sidRev=Marshal.ReadInt32(d,o); if (sidRev!=0) { o+=16; o+=8+4*Marshal.ReadByte(d,o+1); } else o+=4; string n=Marshal.PtrToStringAnsi(d+o); pn[pid]=n; if (op==1 && n.StartsWith("FileHub") && start==0) { start=t; fpid=pid; Console.WriteLine("FileHub process start "+DateTime.FromFileTime(t).ToString("HH:mm:ss.fff")+" pid "+pid); } }
  else if (g==0x3d6fa8d1 && (op==1||op==3)) tp[Marshal.ReadInt32(d,4)]=Marshal.ReadInt32(d,0);
  else if (g==0x3d6fa8d3 && op==32) hf.Add(new HF{t=t,t0=Marshal.ReadInt64(d,0),off=Marshal.ReadInt64(d,8),fo=(ulong)Marshal.ReadInt64(d,24),tid=Marshal.ReadInt32(d,32),bytes=Marshal.ReadInt32(d,36)});
  else if (g==0x3d6fa8d4 && (op==10||op==11)) io.Add(new IO{t=t,w=op==11,dev=Marshal.ReadInt32(d,0).ToString(),size=Marshal.ReadInt32(d,8),fo=(ulong)Marshal.ReadInt64(d,24),ms=Marshal.ReadInt64(d,40)/1e4,tid=len>=52?Marshal.ReadInt32(d,48):0});
  else if (g==0x90cbdc39 && (op==0||op==32||op==35||op==36)) names[(ulong)Marshal.ReadInt64(d,0)]=Marshal.PtrToStringUni(d+8);
  else if (g==0x2cb15d1d && op==10) { if (Marshal.ReadInt32(d,16)==fpid && fpid!=0) imgs.Add(Tuple.Create(t,Marshal.PtrToStringUni(d+56))); }
 } catch (Exception e) { int c; hist.TryGetValue("err "+e.GetType().Name,out c); hist["err "+e.GetType().Name]=c+1; } }
 static string N(ulong fo) { string n; return names.TryGetValue(fo,out n)?n:"?"; }
 static string P(int tid) { int p; if (!tp.TryGetValue(tid,out p)) return "tid"+tid; string n; return (pn.TryGetValue(p,out n)?n:"?")+"("+p+")"; }
 public static void Go(string f) {
  var m=Marshal.AllocHGlobal(448); for(int i=0;i<448;i++) Marshal.WriteByte(m,i,0); CB cb=On;
  Marshal.WriteIntPtr(m,0,Marshal.StringToHGlobalUni(f)); Marshal.WriteInt32(m,28,0x10000000); Marshal.WriteIntPtr(m,424,Marshal.GetFunctionPointerForDelegate(cb));
  ulong h=OpenTraceW(m); if (h==ulong.MaxValue) throw new System.ComponentModel.Win32Exception(); int e=ProcessTrace(new[]{h},1,IntPtr.Zero,IntPtr.Zero); CloseTrace(h); GC.KeepAlive(cb);
  Console.WriteLine("result {0}, {1} .. {2}", e, DateTime.FromFileTime(first).ToString("HH:mm:ss.fff"), DateTime.FromFileTime(last).ToString("HH:mm:ss.fff"));
  foreach (var k in hist.OrderByDescending(x=>x.Value).Take(25)) Console.Write(k.Key+"="+k.Value+"; "); Console.WriteLine();
  if (start==0) return;
  Console.WriteLine("images:"); foreach (var i in imgs.Take(70)) Console.Write(" +{0:F0} {1};", (i.Item1-start)/1e4, Path.GetFileName(i.Item2)); Console.WriteLine();
  Console.WriteLine("disk, by 200 ms from the start: all MB/reads | FileHub.exe MB/reads avg ms | hard faults of FileHub's threads, ms waited");
  for (int b=-2;b<32;b++) { long a=start+b*2000000L, z=a+2000000L; var w=io.Where(x=>x.t>=a&&x.t<z).ToList(); var x2=w.Where(x=>N(x.fo).EndsWith("FileHub.exe",StringComparison.OrdinalIgnoreCase)).ToList(); var q=hf.Where(x=>x.t>=a&&x.t<z).Where(x=>{int p; return tp.TryGetValue(x.tid,out p)&&p==fpid;}).ToList();
   Console.WriteLine("{0,6} {1,7:F1} {2,5} {3,7:F1}ms | {4,7:F1} {5,5} {6,6:F2} | {7,5} {8,7:F0}", b*200, w.Sum(x=>x.size)/1048576.0, w.Count, w.Count>0?w.Average(x=>x.ms):0, x2.Sum(x=>x.size)/1048576.0, x2.Count, x2.Count>0?x2.Average(x=>x.ms):0, q.Count, q.Sum(x=>(x.t-x.t0)/1e4)); }
  long end=start+32000000L; var ww=io.Where(x=>x.t>=start&&x.t<end).ToList();
  Console.WriteLine("who read, first 3.2 s:"); foreach (var g in ww.GroupBy(x=>P(x.tid)).OrderByDescending(g=>g.Sum(x=>x.size)).Take(12)) Console.WriteLine("  {0,8:F1} MB {1,6} io  {2}", g.Sum(x=>x.size)/1048576.0, g.Count(), g.Key);
  Console.WriteLine("FileHub.exe read by:"); foreach (var g in ww.Where(x=>N(x.fo).EndsWith("FileHub.exe",StringComparison.OrdinalIgnoreCase)).GroupBy(x=>P(x.tid)+" "+x.size/1024+"K").OrderByDescending(g=>g.Count()).Take(12)) Console.WriteLine("  {0,8:F1} MB {1,6} io  {2}  +{3:F0}..+{4:F0}", g.Sum(x=>x.size)/1048576.0, g.Count(), g.Key,(g.Min(x=>x.t)-start)/1e4,(g.Max(x=>x.t)-start)/1e4);
  Console.WriteLine("files FileHub's threads read:"); foreach (var g in ww.Where(x=>P(x.tid).StartsWith("FileHub")).GroupBy(x=>N(x.fo)).OrderByDescending(g=>g.Sum(x=>x.ms)).Take(25)) Console.WriteLine("  {0,8:F1} MB {1,6} io {2,7:F0} ms  {3}", g.Sum(x=>x.size)/1048576.0, g.Count(), g.Sum(x=>x.ms), g.Key);
 }
}
"@
[Boot]::Go($Etl)
