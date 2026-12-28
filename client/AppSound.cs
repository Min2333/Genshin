using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

// The browser never supplies process IDs or window handles. A window-specific
// audio option is offered only for an unambiguous selected application. The
// user sees the executable name and must explicitly pick application audio.
internal sealed class AppSound {
 delegate bool Visit(IntPtr window,IntPtr ignored);
 [DllImport("user32.dll")]static extern bool EnumWindows(Visit callback,IntPtr arg);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetWindowText(IntPtr wnd,StringBuilder text,int capacity);
 [DllImport("user32.dll")]static extern IntPtr GetShellWindow();
 static readonly Regex Protected=new Regex(@"^(oopz.*|tongping.*|同屏.*|msedgewebview2|applicationframehost|explorer|shellexperiencehost|systemsettings|searchhost|startmenuexperiencehost|windowsterminal|cmd|powershell|pwsh|conhost|dwm|winlogon)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
 readonly IntPtr hwnd;
 readonly int pid;
 readonly long created;
 internal readonly string Name;
 AppSound(IntPtr h,Process p){
  hwnd=h;pid=p.Id;created=p.StartTime.ToUniversalTime().Ticks;Name=p.ProcessName;
 }
 public static AppSound Selected(IntPtr hwnd,int id){
  try{
   if(hwnd==IntPtr.Zero||id<=4||WindowSupport.ProcessId(hwnd)!=id||!WindowSupport.IsWindowVisible(hwnd))return null;
   using(var p=Process.GetProcessById(id))using(var me=Process.GetCurrentProcess()){
    if(id==me.Id||p.SessionId!=me.SessionId||p.HasExited||Protected.IsMatch(p.ProcessName)||p.ProcessName.Length>72)return null;
    return new AppSound(hwnd,p);
   }
  }catch{return null;}
 }
 public static AppSound Match(string title){
  if(string.IsNullOrWhiteSpace(title)||title.Length>700)return null;
  try{
   IntPtr found=IntPtr.Zero;int hits=0;
   var label=new StringBuilder(704);
   EnumWindows(delegate(IntPtr h,IntPtr unused){
    if(!WindowSupport.IsWindowVisible(h)||h==GetShellWindow())return true;
    label.Clear();
    if(GetWindowText(h,label,label.Capacity)!=title.Length||title!=label.ToString())return true;
    hits++;found=h;return hits<2;
   },IntPtr.Zero);
   if(hits!=1)return null;
   int id=WindowSupport.ProcessId(found);
   using(var p=Process.GetProcessById(id))
   using(var me=Process.GetCurrentProcess()){
    if(id<5||id==me.Id||p.SessionId!=me.SessionId||p.HasExited||Protected.IsMatch(p.ProcessName)||p.ProcessName.Length>72)return null;
    return new AppSound(found,p);
   }
  }catch{return null;}
 }
 static Dictionary<int,int> Parents(){
  var a=new Dictionary<int,int>();
  var options=new EnumerationOptions{ReturnImmediately=true,Rewindable=false,Timeout=TimeSpan.FromMilliseconds(850)};
  using(var q=new ManagementObjectSearcher(@"root\cimv2","SELECT ProcessId,ParentProcessId FROM Win32_Process",options))
  using(var records=q.Get()){
   foreach(ManagementObject r in records)using(r){
    a[Convert.ToInt32(r["ProcessId"])]=Convert.ToInt32(r["ParentProcessId"]);
   }
  }
  return a;
 }
 static bool InTree(Dictionary<int,int> a,int child,int root){
  for(int i=0;child>0&&i<48;i++){
   if(child==root)return true;
   if(!a.TryGetValue(child,out child))break;
  }
  return false;
 }
 public int Check(int voice){
  try{
   using(var me=Process.GetCurrentProcess())
   using(var p=Process.GetProcessById(pid)){
    if(!WindowSupport.IsWindowVisible(hwnd)||WindowSupport.ProcessId(hwnd)!=pid||p.HasExited||
      created!=p.StartTime.ToUniversalTime().Ticks||p.ProcessName!=Name)return 0;
    var a=Parents();
    if(!a.ContainsKey(voice)||!a.ContainsKey(me.Id)||!a.ContainsKey(pid))return 0;
    if(InTree(a,pid,voice)||InTree(a,voice,pid)||InTree(a,me.Id,pid)||InTree(a,pid,me.Id))return 0;
    return pid;
   }
  }catch{return 0;}
 }
 // Excluding just one parent can omit both Oopz and our own player only
 // when Windows actually shows both as children of this running instance.
 public static bool CommonRoot(int voice,int browserId,int[] webIds){
  if(voice<=0||voice!=VoiceLifetime.StartedPID||browserId<1||webIds==null||webIds.Length==0)return false;
  try{
   using(var me=Process.GetCurrentProcess()){
    var a=Parents();
    if(!a.ContainsKey(voice)||a[voice]!=me.Id||!InTree(a,browserId,me.Id))return false;
    foreach(int id in webIds)if(!InTree(a,id,me.Id))return false;
    return true;
   }
  }catch{return false;}
 }
}
