using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using System.Security.Cryptography;
using Microsoft.Win32;

// One-way lifetime link to the selected installation in this login session.
sealed class VoiceLifetime:IDisposable {
 readonly Timer timer=new Timer{Interval=750};
 readonly Action quit;
 readonly Action changed;
 readonly Action<Action> ui;
 readonly bool together;
 readonly DateTime since=DateTime.UtcNow;
 Process voice;
 int attached;
 bool disposed,watching,started;
 public bool Linked{get{return !disposed&&attached>0;}}
 public int ClientId{get{return Linked?attached:0;}}
 public static string AppName{
  get{
#if VERIFY
   if(Environment.GetCommandLineArgs().Contains("fixture"))return "VoiceFixture";
#endif
   return "oopz";
  }
 }
 public static Process Active(){
  Process found=null;
  string root=Entry.Root();
  if(string.IsNullOrEmpty(root))return null;
  foreach(var p in Process.GetProcessesByName(AppName)){
   try{
    if(!HeaderPolicy.Matches(p,root)){p.Dispose();continue;}
    if(found==null){found=p;continue;}
    if(found.Id!=StartedPID&&(p.Id==StartedPID||found.MainWindowHandle==IntPtr.Zero&&p.MainWindowHandle!=IntPtr.Zero)){found.Dispose();found=p;continue;}
   }catch{}
   p.Dispose();
  }
  return found;
 }
 public static bool Present(){using(var p=Active())return p!=null;}
 public static bool OtherCopy(){
  var root=Entry.Root();int session;
  using(var self=Process.GetCurrentProcess())session=self.SessionId;
  bool other=false;
  foreach(var p in Process.GetProcessesByName(AppName))using(p)try{
   if(!p.HasExited&&p.SessionId==session&&!HeaderPolicy.Matches(p,root))other=true;
  }catch{}
  return other;
 }
 public static int StartedPID { get; private set; }
 public static bool StartOopz(){
  if(Present())return true;
  if(OtherCopy())throw new InvalidOperationException("另一份 Oopz 正在运行，请先完整退出那一份，再打开此处的 Oopz。");
  string path=Entry.LaunchPath();
  if(string.IsNullOrEmpty(path))return false;
  bool direct=string.Equals(Path.GetFileName(path),"oopz.exe",StringComparison.OrdinalIgnoreCase);
  using(var p=Process.Start(new ProcessStartInfo(path){UseShellExecute=!direct,WorkingDirectory=Path.GetDirectoryName(path)})){
   if(direct&&p!=null)StartedPID=p.Id;
  }
  return true;
 }
 public VoiceLifetime(Action quit,Action changed,Action<Action> ui,bool together){
  this.quit=quit;this.changed=changed;this.ui=ui;this.together=together;
  timer.Tick+=(o,e)=>Inspect();
 }
 public void Start(){
  if(started||disposed)return;
  started=true;
#if VERIFY
  if(!Environment.GetCommandLineArgs().Contains("fixture"))return;
#endif
  timer.Start();Inspect();
 }
 void Inspect(){
  if(disposed)return;
  try{
   if(attached>0){
    if(voice!=null&&voice.HasExited)StopPanel();
    else if(voice==null){
     var all=Process.GetProcessesByName(AppName);
     bool live=all.Any(p=>p.Id==attached&&HeaderPolicy.Matches(p,Entry.Root()));
     foreach(var p in all)p.Dispose();
     if(!live)StopPanel();
    }
    return;
   }
   var p0=Active();
   if(p0==null){
    if(App.FromLink||StartedPID>0&&DateTime.UtcNow-since>TimeSpan.FromSeconds(15)||
       together&&DateTime.UtcNow-since>TimeSpan.FromSeconds(100))StopPanel();
    return;
   }
   attached=p0.Id;voice=p0;
   try{
    voice.Exited+=Done;
    voice.EnableRaisingEvents=true;
    watching=true;
   }catch{voice.Dispose();voice=null;}
   changed();
  }catch{if(voice!=null&&!watching){voice.Dispose();voice=null;}}
 }
 void Done(object sender,EventArgs e){ui(()=>StopPanel());}
 void StopPanel(){if(disposed)return;Dispose();quit();}
 public void Dispose(){
  if(disposed)return;
  disposed=true;timer.Stop();timer.Dispose();
  if(voice!=null){if(watching)voice.Exited-=Done;voice.Dispose();voice=null;}
 }
}

internal static class Entry {
 public const string ShortcutName="Oopz.lnk";
 public const string PanelShortcut="同屏面板.lnk";
 public const string Scheme="tongping-oopz";
#if VERIFY
 internal static readonly string RegPath=@"Software\Classes\tongping-oopz-verify-"+Hash(Encoding.UTF8.GetBytes(Path.GetFullPath(Environment.CurrentDirectory))).Substring(0,16);
#else
 const string RegPath=@"Software\Classes\"+Scheme;
#endif
 const string Owner="TongPing.Entry.1";
 const string Begin="<!-- TongPing local panel 1 -->",End="<!-- /TongPing local panel 1 -->";
 static readonly UTF8Encoding Raw=new UTF8Encoding(false,true);
 static string selected="";
 public static bool ValidRoot(string dir){
  try{
   return !string.IsNullOrEmpty(dir)&&Path.IsPathRooted(dir)&&File.Exists(Path.Combine(dir,"oopz.exe"))&&
   (File.Exists(Path.Combine(dir,"oopz-runner.exe"))||File.Exists(Path.Combine(dir,"data","app.so")));
  }catch{return false;}
 }
 public static bool Choose(string path){
  if(!ValidRoot(path))return false;
  selected=Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
  return true;
 }
 public static string Root(){
#if VERIFY
  if(Environment.GetCommandLineArgs().Contains("fixture"))return Path.Combine(Environment.CurrentDirectory,"fixture","Voice");
#endif
  if(ValidRoot(selected))return selected;
  var myself=Path.GetDirectoryName(Application.ExecutablePath);
  if(string.Equals(Path.GetFileName(myself),"TongPing",StringComparison.OrdinalIgnoreCase)){
   var parent=Path.GetDirectoryName(myself);
   if(ValidRoot(parent))return parent;
  }
  try{
   using(var k=Registry.CurrentUser.OpenSubKey(RegPath)){
    if(k!=null&&(string)k.GetValue("TongPingOwner","")==Owner){
     var last=Convert.ToString(k.GetValue("OopzFolder",""));
     if(ValidRoot(last))return last;
    }
   }
  }catch{}
  foreach(var baseDir in new[]{
   Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
   Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
   Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)}){
    var path=Path.Combine(baseDir,"oopz");
    if(!string.IsNullOrEmpty(baseDir)&&ValidRoot(path))return path;
  }
  return "";
 }
 static string DirectFile{get{return Path.Combine(App.Dir,"start-local.conf");}}
 public static bool Direct{get{return File.Exists(DirectFile);}}
 public static void SaveMode(bool direct){
  if(direct)File.WriteAllText(DirectFile,"Launch Oopz without the launcher");
  else if(File.Exists(DirectFile))File.Delete(DirectFile);
 }
 public static string LaunchPath(){
#if VERIFY
  if(Environment.GetCommandLineArgs().Contains("fixture"))return Runner();
#endif
  if(Direct&&Root()!="")return Path.Combine(Root(),"oopz.exe");
  return Runner();
 }
 public static string Runner(){
#if VERIFY
  if(Environment.GetCommandLineArgs().Contains("fixture"))return Path.Combine(Root(),"VoiceFixture.exe");
#endif
  var root=Root();if(root=="")return "";
  var runner=Path.Combine(root,"oopz-runner.exe");
  return File.Exists(runner)?runner:Path.Combine(root,"oopz.exe");
 }
 public static string Target{get{return Path.Combine(Root(),"TongPing","同屏.exe");}}
 static string Html{get{return Path.Combine(Root(),"screenShare","page","index.html");}}
 static string Place(string which){
#if VERIFY
  if(Environment.GetCommandLineArgs().Contains("fixture"))return Path.Combine(Environment.CurrentDirectory,"fixture",which);
#endif
  return Environment.GetFolderPath(which=="desktop"?Environment.SpecialFolder.DesktopDirectory:which=="menu"?Environment.SpecialFolder.Programs:Environment.SpecialFolder.Startup);
 }
 static string Hash(byte[] data){
  using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(data)).Replace("-","");
 }
 static string Handler{get{return "\""+Target+"\" --panel";}}
 static bool CanUseKey(){
  using(var k=Registry.CurrentUser.OpenSubKey(RegPath)){
   if(k==null)return true;
   if(Convert.ToString(k.GetValue("TongPingOwner",""))!=Owner)return false;
   if(!string.Equals(Handler,Convert.ToString(k.GetValue("TongPingHandler",Handler)),StringComparison.OrdinalIgnoreCase))return false;
   using(var command=k.OpenSubKey(@"shell\open\command"))
    return command==null||string.Equals(Handler,Convert.ToString(command.GetValue("",Handler)),StringComparison.OrdinalIgnoreCase);
  }
 }
 static bool IsRegistered(){
  using(var k=Registry.CurrentUser.OpenSubKey(RegPath+@"\shell\open\command"))
   return k!=null&&Handler==Convert.ToString(k.GetValue(""));
 }
 [DllImport("shell32.dll")]static extern void SHChangeNotify(uint what,uint flags,IntPtr item1,IntPtr item2);
 static void Notify(){SHChangeNotify(0x08000000,0,IntPtr.Zero,IntPtr.Zero);}
 static void Register(){
  if(!CanUseKey())throw new InvalidOperationException("同名的链接入口已被其他程序占用。");
  using(var k=Registry.CurrentUser.CreateSubKey(RegPath)){
   k.SetValue("","URL:同屏 • 打开面板");k.SetValue("URL Protocol","");
   k.SetValue("TongPingOwner",Owner);k.SetValue("OopzFolder",Root());k.SetValue("TongPingHandler",Handler);
   using(var icon=k.CreateSubKey("DefaultIcon"))icon.SetValue("","\""+Target+"\",0");
   // Never append %1 or any page-controlled data. This handler can only show a panel.
   using(var cmd=k.CreateSubKey(@"shell\open\command"))cmd.SetValue("",Handler);
  }
  Notify();
 }
 static void Unregister(){
  if(!CanUseKey())return;
  foreach(var sub in new[]{@"\shell\open\command",@"\shell\open",@"\shell",@"\DefaultIcon",""}){
   string key=RegPath+sub;
   using(var k=Registry.CurrentUser.OpenSubKey(key,true)){
    if(k==null)continue;
    if(sub=="")foreach(var n in new[]{"","URL Protocol","TongPingOwner","OopzFolder","TongPingHandler"})k.DeleteValue(n,false);
    else if(sub==@"\shell\open\command"||sub==@"\DefaultIcon")k.DeleteValue("",false);
   }
   DeleteEmpty(key);
  }
  Notify();
 }
 static bool HandleShortcut(string action,string which="desktop",Journal tx=null){
  bool login=which=="login",panel=which=="panel";
  string argument=login?"--follow-login":panel?"--show-panel":"--with-oopz";
  var place=Place(panel?"desktop":which);
  if(string.IsNullOrEmpty(place))return false;
  if(action=="create")Directory.CreateDirectory(place);
  dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
  try{
   var options=panel?new[]{PanelShortcut,"Oopz 同屏面板.lnk"}:login?new[]{"同屏（跟随 Oopz）.lnk"}:which=="menu"?new[]{"Oopz 同屏.lnk","Oopz 同启.lnk"}:new[]{ShortcutName,"Oopz 同启.lnk"};
   if(panel&&action=="create"&&HandleShortcut("current","panel"))return true;
   foreach(string name in options){
    var path=Path.Combine(place,name);bool exists=File.Exists(path);
    if(Directory.Exists(path)||(exists&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0))continue;
    if(!exists&&action!="create")continue;
    dynamic link=shell.CreateShortcut(path);
    try{
     string dest=(string)link.TargetPath;
     bool ours=exists&&string.Equals(dest,Target,StringComparison.OrdinalIgnoreCase)&&
      (!panel||(string)link.Description==PanelDescription);
     bool legacy=ours&&panel&&(string)link.Arguments=="--with-oopz";
     bool own=ours&&((string)link.Arguments==argument||legacy);
     bool stock=!login&&!panel&&exists&&string.IsNullOrWhiteSpace((string)link.Arguments)&&
      (string.Equals(dest,Runner(),StringComparison.OrdinalIgnoreCase)||string.Equals(dest,Path.Combine(Root(),"oopz.exe"),StringComparison.OrdinalIgnoreCase));
     if(action=="check"){if(own)return true;continue;}
     if(action=="current"){if(own&&!legacy)return true;continue;}
     string dir=Path.Combine(App.Dir,"restore","links");
     string backup=Path.Combine(dir,Hash(Raw.GetBytes(path))+".before");
     if(action=="remove"){
      if(!own)continue;
      if(File.Exists(backup)){
       if(tx==null){File.Copy(backup,path,true);File.Delete(backup);}
       else{tx.Set(path,Read(backup));tx.Set(backup,null);}
      }else if(tx!=null)tx.Set(path,null);else File.Delete(path);
      return true;
     }
     if(exists&&!own&&!stock)continue;
     if(own&&!legacy)return true;
     if(stock){
      Directory.CreateDirectory(dir);
      if(File.Exists(backup)&&!File.ReadAllBytes(backup).SequenceEqual(File.ReadAllBytes(path)))continue;
      if(!File.Exists(backup)){if(tx!=null)tx.Set(backup,Read(path));else File.Copy(path,backup);}
     }
     link.TargetPath=Target;link.WorkingDirectory=Path.GetDirectoryName(Target);link.Arguments=argument;
     link.IconLocation=(login||panel?Target:Runner())+",0";
     link.Description=panel?PanelDescription:login?"仅在登录时等待 Oopz，超时自动退出":"打开 Oopz 和同屏，退出 Oopz 时同屏一起退出";
     if(tx!=null)tx.Change(path,()=>link.Save());else link.Save();
     if(File.Exists(path))return true;
    }finally{Marshal.FinalReleaseComObject(link);}
   }
   return false;
  }finally{Marshal.FinalReleaseComObject(shell);}
 }
 public const string PanelDescription="打开同屏面板。未运行 Oopz 时同时启动 Oopz，不会自动共享。";
 public static bool LoginEnabled(){try{return HandleShortcut("check","login");}catch{return false;}}
 public static bool OopzLoginEnabled(){
  try{
   using(var run=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
   using(var approved=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run")){
    if(run==null)return false;
    foreach(var name in new[]{"xxChat","Oopz"}){
     var value=Convert.ToString(run.GetValue(name,""));
     if(value.IndexOf(@"\oopz\oopz",StringComparison.OrdinalIgnoreCase)<0)continue;
     var status=approved==null?null:approved.GetValue(name) as byte[];
     if(status==null||status.Length==0||status[0]==2||status[0]==6)return true;
    }
   }
  }catch{}
  return false;
 }
 internal static string Patch(string html,bool add){
  int start=html.IndexOf(Begin,StringComparison.Ordinal);
  int finish=html.IndexOf(End,StringComparison.Ordinal);
  if(start>=0||finish>=0){
   if(start<0||finish<start||start!=html.LastIndexOf(Begin,StringComparison.Ordinal)||finish!=html.LastIndexOf(End,StringComparison.Ordinal))
    throw new InvalidOperationException("页面入口已发生变化，已保留现有文件。");
   html=html.Remove(start,finish+End.Length-start);
  }
  if(!add)return html;
  if(!html.Contains("id=\"remote-video\"")||!html.Contains("id=\"cover-top\"")||html.Contains("id=\"tp-oopz-open\""))
   throw new InvalidOperationException("当前观看页面布局不同，无法添加入口。");
  var pins=System.Text.RegularExpressions.Regex.Matches(html,"<div\\s+[^>]{0,240}\\bid=\"pin\"[^>]{0,210}>");
  if(pins.Count!=1)throw new InvalidOperationException("未找到唯一的置顶按钮，已保留原页面。");
  var content=Begin+Raw.GetString(App.FileData("OopzButton.html")).Trim()+End;
  return html.Insert(pins[0].Index,content);
 }
 static void UpdatePage(bool enable){
  if(!File.Exists(Html)){if(enable)throw new FileNotFoundException("未找到 Oopz 观看页面。");return;}
  var current=File.ReadAllBytes(Html);
  string source=Raw.GetString(current);
  string result=Patch(source,enable);
  if(result==source)return;
  if(enable&&Patch(result,false)!=Patch(source,false))throw new IOException("入口检查未通过。");
  if(enable){
   var folder=Path.Combine(App.Dir,"restore");
   Directory.CreateDirectory(folder);
   var original=Raw.GetBytes(Patch(source,false));
   string backup=Path.Combine(folder,Hash(original)+".original.html");
   if(!File.Exists(backup))File.WriteAllBytes(backup,original);
   if(!File.ReadAllBytes(backup).SequenceEqual(original))throw new IOException("无法确认原页面备份。");
  }
  string stage=Path.Combine(Path.GetDirectoryName(Html),"tp-panel-"+Guid.NewGuid().ToString("N")+".tmp");
  try{
   File.WriteAllBytes(stage,Raw.GetBytes(result));
   if(!current.SequenceEqual(File.ReadAllBytes(Html)))throw new IOException("Oopz 正在更新，请稍后再试。");
   File.Replace(stage,Html,null);
  }finally{if(File.Exists(stage))File.Delete(stage);}
 }

 // Journal just the files and registration values this installer actually changes.
 // Restore in reverse order on failure. Never overwrite another app's later edit.
 sealed class Journal {
  readonly System.Collections.Generic.Stack<Action> undo=new System.Collections.Generic.Stack<Action>();
  public void Change(string path,Action change){
   byte[] before=Read(path);
   try{change();}finally{
    byte[] after=Read(path);
    if(!Same(before,after))undo.Push(()=>{
     if(!Same(Read(path),after))throw new IOException("安装时文件已变化。");
     Atomic(path,before,after);
    });
   }
  }
  public void Set(string path,byte[] data){
   byte[] old=Read(path);
   if(!Same(old,data))Change(path,()=>Atomic(path,data,old));
  }
  public void RememberKey(string sub,params string[] names){
   string path=RegPath+sub;bool existed;
   var values=new System.Collections.Generic.Dictionary<string,object>();
   using(var key=Registry.CurrentUser.OpenSubKey(path)){
    existed=key!=null;
    if(existed)foreach(var name in names)values[name]=key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
   }
   undo.Push(()=>{
    using(var key=Registry.CurrentUser.OpenSubKey(path,true)){
     if(key!=null)foreach(var name in names){
      if(existed&&values[name]!=null)key.SetValue(name,values[name]);
      else key.DeleteValue(name,false);
     }
    }
    if(!existed)DeleteEmpty(path);
   });
  }
  public bool Restore(){
   bool ok=true;
   while(undo.Count>0)try{undo.Pop()();}catch{ok=false;}
   Notify();return ok;
  }
 }
 static byte[] Read(string path){
  if(!File.Exists(path))return null;
  if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("安装位置包含重定向文件，已保留现有文件。");
  return File.ReadAllBytes(path);
 }
 static bool Same(byte[] a,byte[] b){return a==b||(a!=null&&b!=null&&a.SequenceEqual(b));}
 static void Atomic(string path,byte[] data,byte[] expect){
  var dir=Path.GetDirectoryName(path);
  Directory.CreateDirectory(dir);
  var stage=Path.Combine(dir,"tp-"+Guid.NewGuid().ToString("N")+".tmp");
  try{
   if(data!=null){
    File.WriteAllBytes(stage,data);
    if(!Same(data,File.ReadAllBytes(stage)))throw new IOException("安装文件校验失败。");
   }
   if(!Same(expect,Read(path)))throw new IOException("文件正在变化，请稍后重试。");
   if(data==null){if(expect!=null)File.Delete(path);}
   else if(expect==null)File.Move(stage,path);
   else File.Replace(stage,path,null);
  }finally{if(File.Exists(stage))File.Delete(stage);}
 }
 static void DeleteEmpty(string path){
  using(var k=Registry.CurrentUser.OpenSubKey(path)){
   if(k==null||k.SubKeyCount!=0||k.ValueCount!=0)return;
  }
  Registry.CurrentUser.DeleteSubKey(path,false);
 }
 static string Info{get{return Path.Combine(Path.GetDirectoryName(Target),"install.info");}}
 static string FollowFile{get{return Path.Combine(Path.GetDirectoryName(Target),"login.info");}}
 static bool HasRecord(byte[] data){return data!=null&&System.Text.RegularExpressions.Regex.IsMatch(Raw.GetString(data),@"^TongPing\.Entry\.1 [0-9A-F]{64}\z");}
 static bool Managed(byte[] bytes,byte[] info){return bytes!=null&&Same(info,Raw.GetBytes(Owner+" "+Hash(bytes)));}
 public static bool ManagedCopy(){
  try{return Root()!=""&&Managed(Read(Target),Read(Info));}catch{return false;}
 }
 public static bool WantsLogin(){
  try{return LoginEnabled()||Same(Read(FollowFile),Raw.GetBytes(Owner+" follow"));}catch{return LoginEnabled();}
 }
 static Version VersionOf(string path){
  var v=FileVersionInfo.GetVersionInfo(path);
  return new Version(v.FileMajorPart,v.FileMinorPart,v.FileBuildPart,v.FilePrivatePart);
 }
 public static string ExistingVersion(){
  try{return ManagedCopy()?VersionOf(Target).ToString(3):"";}catch{return "";}
 }
 static void CheckCopy(byte[] old,byte[] stamp){
  var dir=Path.GetDirectoryName(Target);
  if(Directory.Exists(dir)&&(File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)
   throw new IOException("同屏目录被重定向，已停止安装。");
  if((old!=null&&!Managed(old,stamp))||(old==null&&stamp!=null&&!HasRecord(stamp)))
   throw new IOException("同屏文件或安装记录与原有记录不符，已保留现有文件。");
  if(old!=null&&VersionOf(Target)>VersionOf(Application.ExecutablePath))
   throw new IOException("电脑上的同屏版本更高。请使用相同或更新的安装包。");
  if(File.Exists(FollowFile)&&!Same(Read(FollowFile),Raw.GetBytes(Owner+" follow")))
   throw new IOException("登录设置文件被其他程序占用。");
 }
 public static string UpdateBlock(){
  try{
   if(Root()=="")return "";
   CheckCopy(Read(Target),Read(Info));
   if(SupportsPage()&&!CanUseKey())return "同名的本机链接已被其他程序占用，已保留现有设置。";
   return "";
  }catch(IOException ex){return ex.Message;}
  catch{return "同屏文件正被占用，请稍后重试。";}
 }
 static void InstallCopy(Journal tx){
  byte[] old=Read(Target),stamp=Read(Info);
  CheckCopy(old,stamp);
  byte[] bytes=File.ReadAllBytes(Application.ExecutablePath);
  if(Same(bytes,old))return;
  if(old!=null){
   var archive=Path.Combine(App.Dir,"restore","packages",Hash(old)+".previous");
   if(!File.Exists(archive))Atomic(archive,old,null);
   if(!Same(old,Read(archive)))throw new IOException("未能验证上一个版本的备份。");
  }
  tx.Change(Target,()=>Atomic(Target,bytes,old));
  tx.Change(Info,()=>Atomic(Info,Raw.GetBytes(Owner+" "+Hash(bytes)),stamp));
  if(!ManagedCopy()||!SameVersion())throw new IOException("新版本校验失败。");
 }
 public static string Status(){
  try{
   if(Root()=="")return "请先安装 Oopz。";
   bool shortcut=HandleShortcut("check");
   bool button=File.Exists(Html)&&File.ReadAllText(Html).Contains(Begin)&&IsRegistered();
   if(shortcut&&button)return "Oopz 同启快捷方式和观看窗口按钮已安装。";
   if(button)return "观看窗口按钮已安装，可补装桌面同启入口。";
   if(shortcut)return "Oopz 同启快捷方式已安装，可补装观看窗口按钮。";
   return "可以添加同启快捷方式和观看窗口按钮。";
  }catch{return "未能检查入口。";}
 }
 public static bool IsOurs(){try{return Root()!=""&&((IsRegistered()&&CanUseKey())||HandleShortcut("check"));}catch{return false;}}
 public static bool InstalledCopy{get{return Root()!=""&&string.Equals(Target,Application.ExecutablePath,StringComparison.OrdinalIgnoreCase);}}
 public static bool SupportsPage(){
  try{return Root()!=""&&File.Exists(Html)&&Patch(Raw.GetString(File.ReadAllBytes(Html)),true).Contains(Begin);}catch{return false;}
 }
 public static string Install(bool? login=null,bool? direct=null){
  if(Root()=="")throw new InvalidOperationException("请先安装 Oopz，再尝试联动。");
  bool follow=login??WantsLogin(),local=direct??Direct,page=SupportsPage();
  string block=UpdateBlock();if(block!="")throw new IOException(block);
  var tx=new Journal();
  try{
   InstallCopy(tx);
   if(!HandleShortcut("create","desktop",tx)||!HandleShortcut("create","menu",tx))throw new IOException("同名快捷方式已被占用，未覆盖其他程序。");
   // Optional convenience entry. Never replace another shortcut or break
   // an upgrade when the desktop already has both of the reserved names.
   HandleShortcut("create","panel",tx);
   if(follow){if(!HandleShortcut("create","login",tx))throw new IOException("登录同启快捷方式无法创建。");}
   else if(LoginEnabled())HandleShortcut("remove","login",tx);
   tx.Set(FollowFile,follow?Raw.GetBytes(Owner+" follow"):null);
   if(local!=Direct)tx.Set(DirectFile,local?Raw.GetBytes("Launch Oopz without the launcher"):null);
   // The native client can still open the fixed local panel link when its
   // optional HTML viewer changes or disappears. Never take a foreign scheme.
   if(!CanUseKey()){
    if(!page)return "已安装同屏。已保留原有观看页面和同名链接，可用桌面入口。";
    throw new IOException("同名本机链接已被占用。");
   }
   tx.RememberKey("","","URL Protocol","TongPingOwner","OopzFolder","TongPingHandler");
   tx.RememberKey(@"\DefaultIcon","");tx.RememberKey(@"\shell");tx.RememberKey(@"\shell\open");tx.RememberKey(@"\shell\open\command","");
   Register();
   if(!IsRegistered())throw new IOException("未能验证同屏面板入口。");
   if(!page)return "已安装同屏。此版本的观看页面布局不同，已原样保留。";
   UpdatePage(true);
   return Status();
  }catch(Exception e){
   bool restored=tx.Restore();
   var reason=e is UnauthorizedAccessException?"无法写入文件，请检查当前账号的权限。":e.Message;
   throw new IOException((restored?"安装未完成，已保留原版本。":"安装未完成，部分文件被占用，请关闭同屏后重试。")+reason,e);
  }
 }
 public static string CheckAfterUpdate(){
  #if VERIFY
  if(!IsRegistered()||!Environment.GetCommandLineArgs().Contains("fixture"))return "";
#else
  if(!InstalledCopy||!IsRegistered())return "";
#endif
  try{
   if(!File.Exists(Html))return "未找到观看页面。仍可打开独立面板。";
   string page=Raw.GetString(File.ReadAllBytes(Html));
   if(page.Contains(Begin)&&Patch(page,true)==page)return "";
   if(!SupportsPage())return "Oopz 观看页面已变化，未改动新文件。可双击桌面的「同屏面板」。";
   UpdatePage(true);
   return "已在更新后的观看页恢复同屏按钮。";
  }catch{return "未能恢复观看窗口按钮。可双击桌面的「同屏面板」。";}
 }
 public static bool SameVersion(){
  try{return Root()!=""&&File.Exists(Target)&&(InstalledCopy||File.ReadAllBytes(Target).SequenceEqual(File.ReadAllBytes(Application.ExecutablePath)));}
  catch{return false;}
 }
 public static bool UninstallCopy(){
  if(Root()==""||!File.Exists(Target))return true;
  if(InstalledCopy)return false;
  string info=Path.Combine(Path.GetDirectoryName(Target),"install.info");
  if(!File.Exists(info)||File.ReadAllText(info)!=Owner+" "+Hash(File.ReadAllBytes(Target)))return false;
  try{
   File.Delete(Target);File.Delete(info);
   if(Same(Read(FollowFile),Raw.GetBytes(Owner+" follow")))File.Delete(FollowFile);
   var d=Path.GetDirectoryName(Target);
   if(!Directory.EnumerateFileSystemEntries(d).Any())Directory.Delete(d,false);
   return true;
  }catch{return false;}
 }
 public static string Remove(){
  if(Root()=="")throw new InvalidOperationException("未找到 Oopz 安装目录。");
  UpdatePage(false);Unregister();SaveMode(false);
  foreach(var place in new[]{"desktop","menu","login","panel"})if(HandleShortcut("check",place))HandleShortcut("remove",place);
  return "已移除页面按钮与桌面入口。";
 }
}
