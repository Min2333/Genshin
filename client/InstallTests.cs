#if VERIFY
using System;
using System.Linq;
using System.IO;
using System.Text;
using System.Diagnostics;
using System.Windows.Forms;
static class InstallTests {
 static int passed;
 static void Check(bool ok,string note){
  File.AppendAllText("entry-tests.log",(ok?"OK ":"FAIL ")+note+"\n");
  if(!ok)throw new IOException(note);
  passed++;
 }

 static bool Fails(Action f){try{f();return false;}catch(IOException){return true;}}
 static byte[] BuildSample(string version){
  var path=Path.GetFullPath(Path.Combine("fixture","version-"+version+".exe"));
  using(var c=new Microsoft.CSharp.CSharpCodeProvider()){
   var settings=new System.CodeDom.Compiler.CompilerParameters();
   settings.GenerateExecutable=true;settings.GenerateInMemory=false;settings.OutputAssembly=path;
   var result=c.CompileAssemblyFromSource(settings,"[assembly:System.Reflection.AssemblyFileVersion(\""+version+"\")] class Sample { static void Main(){} }");
   if(result.Errors.HasErrors)throw new IOException("Test fixture could not be built.");
  }
  return File.ReadAllBytes(path);
 }
 static string Digest(byte[] bytes){
  using(var h=System.Security.Cryptography.SHA256.Create())return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-","");
 }
 static void Simulate(byte[] bytes){
  File.WriteAllBytes(Entry.Target,bytes);
  File.WriteAllText(Path.Combine(Path.GetDirectoryName(Entry.Target),"install.info"),"TongPing.Entry.1 "+Digest(bytes));
 }
 static void Upgrade(string lab,string html,string link,byte[] original){
  var login=Path.Combine(lab,"login","同屏（跟随 Oopz）.lnk");
  var menu=Path.Combine(lab,"menu","Oopz 同屏.lnk");
  if(!Entry.RegPath.StartsWith(@"Software\Classes\tongping-oopz-verify-")||!Entry.Target.StartsWith(lab+Path.DirectorySeparatorChar))throw new IOException("bad fixture");
  Entry.Install(true,true);
  string previous=Environment.GetCommandLineArgs().Contains("early")?"1.6.2":"1.7.4";
  // Generate a harmless versioned fixture instead of embedding a prior team package.
  var old=BuildSample(previous+".0");
  var newer=BuildSample("99.0.0.0");
  Simulate(old);
  Check(!Entry.SameVersion()&&Entry.ExistingVersion()==previous,"original "+previous+" package identified");
  using(var busy=new FileStream(Entry.Target,FileMode.Open,FileAccess.Read,FileShare.Read)){
   Check(Fails(()=>Entry.Install())&&Entry.ManagedCopy()&&File.ReadAllBytes(Entry.Target).SequenceEqual(old),"locked target not replaced or damaged");
  }
  using(var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Entry.RegPath+@"\shell\open\command",true))key.DeleteValue("");
  File.WriteAllBytes(html,original);
  using(var busy=new FileStream(html,FileMode.Open,FileAccess.Read,FileShare.Read)){
   Check(Fails(()=>Entry.Install(false,false)),"locked page rejected after install staging");
  }
  Check(Entry.ManagedCopy()&&File.ReadAllBytes(Entry.Target).SequenceEqual(old)&&Entry.LoginEnabled()&&Entry.Direct,"rollback restores old copy and both options");
  using(var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Entry.RegPath+@"\shell\open\command")){
   Check(key.GetValue("")==null&&File.ReadAllBytes(html).SequenceEqual(original),"rollback restores prior registry and page");
  }
  File.Delete(link);File.Delete(menu);File.Delete(login);
  Entry.Install();
  Check(Entry.SameVersion()&&Entry.ManagedCopy()&&Entry.Direct&&Entry.LoginEnabled(),"upgraded old patch preserving saved options");
  Check(File.Exists(link)&&File.Exists(menu)&&File.Exists(login),"restored deleted desktop, menu and login links");
  Check(File.ReadAllBytes(Path.Combine(App.Dir,"restore","packages",Digest(old)+".previous")).SequenceEqual(old),"previous executable backup validated");
  using(var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Entry.RegPath+@"\shell\open\command",true)){
   string value=Convert.ToString(key.GetValue(""));
   Check(value=="\""+Entry.Target+"\" --panel","restored missing URL command");
   key.SetValue("","unrelated test command");
   Check(Fails(()=>Entry.Install())&&Convert.ToString(key.GetValue(""))=="unrelated test command","does not overwrite another URL command");
   key.SetValue("",value);
  }
  Simulate(newer);
  Check(Fails(()=>Entry.Install())&&File.ReadAllBytes(Entry.Target).SequenceEqual(newer),"downgrade refused");
  File.WriteAllBytes(Entry.Target,old);
  Check(Fails(()=>Entry.Install())&&File.ReadAllBytes(Entry.Target).SequenceEqual(old),"unverified file preserved");
  Simulate(old);Entry.Install(false,false);Entry.Install();
  Check(Entry.SameVersion()&&!Entry.LoginEnabled()&&!Entry.Direct,"repeat repair preserves explicit choice");
  string idle="同屏 · 游戏共享";
  Check(Installer.CanClose(Entry.Target,Entry.Target,idle,true,true)&&!Installer.CanClose(Entry.Target,Entry.Runner(),idle,true,true)&&
   !Installer.CanClose(Entry.Target,Entry.Target,idle,false,true)&&!Installer.CanClose(Entry.Target,Entry.Target,idle,true,false)&&
   new[]{"共享中","观看 2 人","准备开屏","互助中","已暂停","共享中 · 观看 3 人"}.All(v=>!Installer.CanClose(Entry.Target,Entry.Target,"同屏 · "+v,true,true)),
   "only exact managed local idle panel eligible for close");
 }

 public static void Go(){
  if(!Environment.GetCommandLineArgs().Contains("fixture"))throw new Exception("not test environment");
  File.WriteAllText("entry-tests.log","");
  var lab=Path.GetFullPath("fixture");
  if(!Entry.Root().StartsWith(lab+Path.DirectorySeparatorChar))throw new Exception("wrong test folder");
  var html=Path.Combine(Entry.Root(),"screenShare","page","index.html");
  // Only the three markers needed to exercise reversible insertion are present.
  var original=Encoding.UTF8.GetBytes("<!doctype html><title>Oopz</title><video id=\"remote-video\"></video><div id=\"cover-top\"><div id=\"pin\"></div></div>");
  Directory.CreateDirectory(Path.GetDirectoryName(html));File.WriteAllBytes(html,original);
  var link=Path.Combine(lab,"desktop",Entry.ShortcutName);
  var home=Path.Combine(lab,"desktop",Entry.PanelShortcut);
  var alt=Path.Combine(lab,"desktop","Oopz 同屏面板.lnk");
  Directory.CreateDirectory(Path.GetDirectoryName(link));
  dynamic w=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
  dynamic l=w.CreateShortcut(link);l.TargetPath=Entry.Runner();l.Arguments="";l.Description="prior test link";l.Save();
  var backup=File.ReadAllBytes(link);
  var old=File.ReadAllText(html);
  Check(Entry.SupportsPage(),"compatible screen viewer");
  var txt=Entry.Install(true);
  Check(Entry.IsOurs()&&Entry.SameVersion()&&Entry.LoginEnabled(),"installed all test components");
  Check(string.Equals(w.CreateShortcut(link).TargetPath,Entry.Target,StringComparison.OrdinalIgnoreCase)&&w.CreateShortcut(link).Arguments=="--with-oopz","launcher and desktop link target");
  Check(File.Exists(Path.Combine(lab,"menu","Oopz 同屏.lnk")),"start menu entry");
  dynamic panel=w.CreateShortcut(home);
  Check(File.Exists(home)&&string.Equals(panel.TargetPath,Entry.Target,StringComparison.OrdinalIgnoreCase)&&panel.Arguments=="--show-panel"&&
        panel.Description==Entry.PanelDescription&&panel.IconLocation.StartsWith(Entry.Target),"direct panel shortcut with distinct icon");
  var before=File.ReadAllBytes(home);
  var first=File.ReadAllText(html);
  File.WriteAllText("patched-test.htm",first,new UTF8Encoding(false));
  Check(first.Contains("tongping-oopz://panel")&&first.IndexOf("id=\"tp-oopz-open\"")<first.IndexOf("id=\"pin\""),"button on left of pin");
  Check(Entry.Patch(first,false)==old,"exactly reversible marker");
  Entry.Install(false);
  Check(first==File.ReadAllText(html)&&!Entry.LoginEnabled(),"idempotent repair and login opt out");
  Check(File.ReadAllBytes(home).SequenceEqual(before)&&!File.Exists(alt),"reinstall does not duplicate panel shortcut");
  var legacy=w.CreateShortcut(home);legacy.Arguments="--with-oopz";legacy.Save();
  Entry.Install(false);
  Check(w.CreateShortcut(home).Arguments=="--show-panel"&&!File.Exists(alt),"old panel shortcut upgraded in place");
  Check(!HeaderPolicy.Supports(Entry.Root()),"unknown version cannot enable a native button");
  File.Delete(home);
  Entry.Install(false);
  Check(File.Exists(home)&&w.CreateShortcut(home).Description==Entry.PanelDescription,"restore missing panel entry");
  Upgrade(lab,html,link,original);
  var update=old.Replace("<title>Oopz</title>","<title>updated test</title>");
  File.WriteAllText(html,update,new UTF8Encoding(false));
  Entry.CheckAfterUpdate();
  Check(File.ReadAllText(html)==Entry.Patch(update,true),"compatible newer page repaired");
  File.WriteAllText(html,"<html>incompatible page</html>");
  Entry.CheckAfterUpdate();
  Check(File.ReadAllText(html)=="<html>incompatible page</html>"&&!Entry.SupportsPage(),"incompatible page preserved");
  File.WriteAllText(html,first,new UTF8Encoding(false));
  Entry.Remove();
  Check(!File.Exists(home)&&!File.Exists(alt),"remove companion panel link");
  Check(!Entry.IsOurs()&&File.ReadAllBytes(html).SequenceEqual(original),"original page restored byte-for-byte");
  Check(File.ReadAllBytes(link).SequenceEqual(backup)&&!File.Exists(Path.Combine(lab,"menu","Oopz 同屏.lnk")),"original shortcut restored byte-for-byte");
  // A Flutter-native button should continue working without the web viewer.
  File.Delete(html);
  Entry.Install(false);
  string localCommand=Entry.RegPath+@"\shell\open\command";
  using(var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(localCommand)){
   Check(!File.Exists(html)&&key!=null&&Convert.ToString(key.GetValue(""))=="\""+Entry.Target+"\" --panel","native link without web page, fixed command with no URL parameter");
  }
  File.WriteAllText(html,"<html>future viewer</html>");
  Entry.Install(false);
  Check(File.ReadAllText(html)=="<html>future viewer</html>"&&Entry.SameVersion(),"preserve incompatible viewer on repair");
  Entry.Remove();
  using(var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Entry.RegPath)){
   Check(key==null&&File.ReadAllText(html)=="<html>future viewer</html>","remove native entry independently of viewer");
  }
  using(var key=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Entry.RegPath)){
   key.SetValue("","test collision");
   try{
    Entry.Install(false);
    Entry.Remove();
    Check(Convert.ToString(key.GetValue(""))=="test collision"&&key.ValueCount==1&&key.SubKeyCount==0,"do not claim foreign protocol or alter future viewer");
   }finally{key.DeleteValue("",false);}
  }
  Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(Entry.RegPath,false);
  File.WriteAllBytes(html,original);
  var foreign=w.CreateShortcut(home);foreign.TargetPath=Entry.Runner();foreign.Arguments="";foreign.Description="preserve user shortcut";foreign.Save();
  var oldLink=File.ReadAllBytes(home);
  Entry.Install(false);
  Check(File.Exists(alt)&&File.ReadAllBytes(home).SequenceEqual(oldLink),"collision creates fallback panel link without replacing original");
  Entry.Remove();
  Check(!File.Exists(alt)&&File.ReadAllBytes(home).SequenceEqual(oldLink),"preserve unrelated shortcut on uninstall");
  File.Delete(home);
  Check(Entry.UninstallCopy()&&!File.Exists(Entry.Target),"test copy uninstalled");
  File.AppendAllText("entry-tests.log",passed+" tests passed\n");
 }
}
#endif

