using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using NewDesk.Platform;
static T Sta<T>(Func<T> f){T r=default!;Exception? x=null;var t=new Thread(()=>{try{r=f();}catch(Exception e){x=e;}});t.SetApartmentState(ApartmentState.STA);t.Start();t.Join();if(x!=null)Console.WriteLine(x);return r;}
if(args[0]=="count"){var l=Sta(AppsFolder.List);Console.WriteLine($"{l.Count} {l.Any(a=>a.Name==args[1])}");return;}
if(args[0]=="tip"){foreach(var p in args.Skip(1))Console.WriteLine(p+" =>\n"+Sta(()=>InfoTips.Read(p)));return;}
Console.WriteLine($"=== {args[0]}; explorers: {Process.GetProcessesByName("explorer").Length}");
bool pump=args[0].Contains("pump");
var q=new BlockingCollection<Action>();
var w=new Thread(()=>{ if(pump){ while(true){ if(q.TryTake(out var a,20))a(); System.Windows.Forms.Application.DoEvents(); } } foreach(var a in q.GetConsumingEnumerable())a(); }){IsBackground=true};w.SetApartmentState(ApartmentState.STA);w.Start();
T On<T>(Func<T> f){T r=default!;using var d=new ManualResetEventSlim();q.Add(()=>{try{r=f();}catch(Exception e){Console.WriteLine(e);}d.Set();});d.Wait();return r;}
var id="Probe"+Guid.NewGuid().ToString("N")[..8];
Console.WriteLine($"before {On(AppsFolder.List).Count}");
var exe=Path.Combine(Path.GetTempPath(),id+".exe");File.Copy(@"C:\Windows\System32\notepad.exe",exe);
var programs=Environment.GetFolderPath(Environment.SpecialFolder.Programs);
var dir=args[0].Contains("sub")?Path.Combine(programs,id+" Suite"):programs;
var lnk=Path.Combine(dir,id+".lnk");
void Ps(string c)=>Process.Start(new ProcessStartInfo("powershell",["-NoProfile","-Command",c]){UseShellExecute=false})!.WaitForExit();
Ps($"New-Item -ItemType Directory -Force '{dir}'|Out-Null;$s=(New-Object -ComObject WScript.Shell).CreateShortcut('{lnk}');$s.TargetPath='{exe}';$s.Save()");
void Show(string when,string name,bool want){
 bool Has(List<NewDesk.Core.StartApp> l)=>l.Any(a=>a.Name==name);
 Console.WriteLine($"{when}: worker={Has(On(AppsFolder.List))} newSta={Has(Sta(AppsFolder.List))} links={Sta(AppsFolder.StartLinks).Any(l=>l.Name==name)}  (want {want})");
 var p=Process.Start(new ProcessStartInfo(Environment.ProcessPath!,["count",name]){UseShellExecute=false,RedirectStandardOutput=true})!;Console.WriteLine("   child: "+p.StandardOutput.ReadToEnd().Trim());}
foreach(var s in new[]{0,3,8,15}){Thread.Sleep(s*1000);Show($"created +{s}s",id,true);}
Native.SHChangeNotify(0x1000,5|0x1000,dir,null);Native.SHChangeNotify(2,5|0x1000,lnk,null);
Thread.Sleep(3000);Show("after SHChangeNotify",id,true);
File.Delete(lnk);Thread.Sleep(5000);Show("deleted +5s",id,false);
static class Native{[DllImport("shell32.dll",CharSet=CharSet.Unicode)]public static extern void SHChangeNotify(int e,uint f,string a,string? b);}
