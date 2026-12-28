using System;
using System.IO;
using System.Security.Cryptography;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Linq;
using System.Web.Script.Serialization;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

[assembly:AssemblyTitle("同屏")]
[assembly:AssemblyProduct("同屏 · 游戏共享")]
[assembly:AssemblyDescription("用于固定队友的游戏屏幕共享工具")]
static class App {
 [DllImport("user32.dll")]static extern bool IsIconic(IntPtr h);
 [DllImport("user32.dll")]static extern bool ShowWindow(IntPtr h,int cmd);
 [DllImport("user32.dll")]static extern bool ShowWindowAsync(IntPtr h,int cmd);
 [DllImport("user32.dll")]static extern bool SetForegroundWindow(IntPtr h);
 internal static void RestoreOwnForm(IntPtr panel){
  if(IsIconic(panel))ShowWindow(panel,9);
 }
 // A second click on the ordinary desktop shortcut brings the voice client back.
 static bool ShowVoice(){
  try{
   using(var p=VoiceLifetime.Active()){
    if(p==null)return false;
    var h=p.MainWindowHandle;
    if(h==IntPtr.Zero||!Win.Kind(h,"XX_INFICITY_RUNNER_WIN32_WINDOW"))
     h=Win.FindWindowEx(IntPtr.Zero,IntPtr.Zero,"XX_INFICITY_RUNNER_WIN32_WINDOW","Oopz");
    if(!Win.BelongsTo(h,p.Id))return false;
    if(IsIconic(h))ShowWindowAsync(h,9);else if(!Win.IsWindowVisible(h))ShowWindowAsync(h,5);
    SetForegroundWindow(h);return true;
   }
  }catch{return false;}
 }
 static void FocusPanel(){
  using(var self=System.Diagnostics.Process.GetCurrentProcess()){
   for(int i=0;i<12;i++){
    foreach(var p in System.Diagnostics.Process.GetProcessesByName(self.ProcessName))using(p){
     if(p.Id==self.Id)continue;
     if(PanelSignals.BringBack(p))return;
     try{
      if(p.SessionId!=self.SessionId||!string.Equals(p.MainModule.FileName,Application.ExecutablePath,StringComparison.OrdinalIgnoreCase)
        ||p.MainWindowHandle==IntPtr.Zero||!p.MainWindowTitle.StartsWith("同屏 · "))continue;
      var h=p.MainWindowHandle;if(IsIconic(h))ShowWindowAsync(h,9);SetForegroundWindow(h);return;
     }catch{}
    }
    if(!OpenPanel())return;
    Thread.Sleep(75);
   }
  }
 }
 public static string Dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TongPing");
 public static string Assets,Key,UiBuild;
 public static byte[] FileData(string key){
  using(var st=Assembly.GetExecutingAssembly().GetManifestResourceStream(key))
  using(var mem=new MemoryStream()){st.CopyTo(mem);return mem.ToArray();}
 }
 static void Unpack(string name,string sub){
  byte[] data=FileData(name);string f=Path.Combine(Assets,sub,name);
  if(File.Exists(f)&&File.ReadAllBytes(f).SequenceEqual(data))return;
  File.WriteAllBytes(f,data);
 }
 const string DesktopMutex=@"Local\TongPingDesktopUnified11";
 public static bool OpenPanel(){
  try{using(var m=Mutex.OpenExisting(DesktopMutex))return true;}catch{return false;}
 }
 public static bool Together,FromLink,Login,FromDesktop;
 public static bool TrayOnStart{get{return Login||FromDesktop;}}
 [STAThread]public static void Main(){
  var args=Environment.GetCommandLineArgs().Skip(1).ToArray();
  string action=args.Length>0?args[0]:"";
  FromLink=action=="--panel";FromDesktop=action=="--with-oopz";Together=FromDesktop||action=="--show-panel";
  Login=action=="--follow-login";
  if(FromLink&&!VoiceLifetime.Present())return;
  bool setup=action=="--setup"||(!Entry.InstalledCopy&&action=="");
#if VERIFY
  if(action=="test-panel"){Side.VerifyCaller(args);return;}
  setup=args.Contains("setup");
  if(args.Contains("fixture")&&action=="lifetime")Together=true;
#endif
  bool apply=action=="--install";
  if(Login){
   for(int k=0;k<60&&!VoiceLifetime.Present();k++){if(OpenPanel())return;Thread.Sleep(1000);}
   if(!VoiceLifetime.Present()||OpenPanel())return;
   Together=true;
  }
  bool first;
  #if VERIFY
  string lockName=@"Local\TongPingVerify"+System.Diagnostics.Process.GetCurrentProcess().Id;
#else
  string lockName=setup||apply?@"Local\TongPingSetup11":DesktopMutex;
#endif
  using(var mutex=new Mutex(true,lockName,out first)){
   if(!first){
    if(apply){Environment.ExitCode=4;return;}
    if(!setup&&!Login&&!(FromDesktop&&ShowVoice()))FocusPanel();
    return;
   }
   if(Together&&!Login){
    try{
     if(!VoiceLifetime.StartOopz())throw new Exception("找不到 Oopz。请用同屏安装包重新选择安装位置。");
     if(FromDesktop&&VoiceLifetime.StartedPID==0)ShowVoice();
    }catch(Exception e){
#if VERIFY
     File.WriteAllText("start-failed.txt",e.Message);
#else
     MessageBox.Show("无法打开 Oopz。"+e.Message,"同屏");
#endif
     Environment.ExitCode=5;return;
    }
   }
   try{
    AppDomain.CurrentDomain.AssemblyResolve+=(o,e)=>{
     string name=new AssemblyName(e.Name).Name;
     if(name=="Microsoft.Web.WebView2.Core"||name=="Microsoft.Web.WebView2.WinForms")return Assembly.Load(FileData(name+".dll"));
     return null;
    };
    Key=Convert.ToBase64String(FileData("group"));
    string buildFolder;
    using(var sha=SHA256.Create())using(var exe=File.OpenRead(Application.ExecutablePath))
      buildFolder="app-4-"+BitConverter.ToString(sha.ComputeHash(exe),0,8).Replace("-","");
    Assets=Path.Combine(Dir,buildFolder);
#if VERIFY
    Dir=Path.Combine(Environment.CurrentDirectory,"localtest2"+(Environment.GetCommandLineArgs().Contains("watcher")?"-watch":""));
    Key=Environment.GetEnvironmentVariable("TP_LAB_GROUP")??Convert.ToBase64String(Guid.NewGuid().ToByteArray().Concat(Guid.NewGuid().ToByteArray()).ToArray());Assets=Path.Combine(Dir,"app-4-verify");
#endif
    // Keep the origin (including preferences) but make the full resource URL
    // unique to this package, even if WebView retains an older cached page.
    UiBuild=buildFolder;
    string uiPath=Path.Combine("ui",UiBuild);
    Directory.CreateDirectory(Path.Combine(Assets,uiPath));
    foreach(var name in Assembly.GetExecutingAssembly().GetManifestResourceNames())
     if(Regex.IsMatch(name,@"^[a-zA-Z0-9_-][a-zA-Z0-9._-]*\.(?:js|html|css|gif|png|webp)$")&&name!="OopzButton.html")Unpack(name,uiPath);
    foreach(var f in new[]{"WebView2Loader.dll","WebView2-LICENSE.txt","WebView2-NOTICE.txt","SDK-LICENSE.txt","Media-licenses.txt"})Unpack(f,"");
    try{Unpack("TongPing.Media.exe","");}catch{}
    WindowSupport.SetProcessDpiAwarenessContext((IntPtr)(-4));
    Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
#if VERIFY
    if(action=="install-lab"){InstallTests.Go();return;}
  #endif
    if(apply){
     try{
      if(!Entry.SameVersion()&&OpenPanel()&&Entry.UpdateBlock()=="")Installer.RequestIdleClose();
      Entry.Install(args.Contains("--follow-at-login")?(bool?)true:null,args.Contains("--direct")?(bool?)true:null);Environment.ExitCode=0;}
     catch(Exception err){File.WriteAllText(Path.Combine(Dir,"install-error.txt"),err.Message);Environment.ExitCode=3;}
     return;
    }
    if(setup)Application.Run(new Installer());else Application.Run(new Side());
   }catch(Exception e){
    Environment.ExitCode=1;
#if VERIFY
    File.WriteAllText("exception.log",e.ToString());
#else
    MessageBox.Show("启动失败，请检查 Microsoft Edge WebView2 运行时。\n"+e.Message,"同屏");
#endif
   }
  }
 }
}
partial class Side:Form{
 [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(IntPtr hwnd,int key,ref int val,int size);
 readonly JavaScriptSerializer json=new JavaScriptSerializer();
 readonly System.Windows.Forms.Timer profileTimer=new System.Windows.Forms.Timer{Interval=4000};
 readonly VoiceLifetime voice;
 HeaderThread header;
 bool headerUnavailable=false;
 string entryNote="",publicName="",lastName=null;
 bool profileChecking;
 DateTime profileDeadline=DateTime.MinValue;
 void AnnounceIdentity(){
  if(!ready)return;
  if(publicName==lastName)return;
  lastName=publicName;
  Send(new{selfName=publicName});
 }
 async void CheckName(){
  if(profileChecking||!ready||DateTime.UtcNow<profileDeadline)return;
  profileChecking=true;profileDeadline=DateTime.UtcNow.AddMilliseconds(3200);
  try{
#if VERIFY
   string result=await Task.FromResult(Environment.GetCommandLineArgs().Contains("watcher")?"测试乙":"测试甲");
#else
   string result=await Task.Run(()=>PlayerName.Read());
#endif
   if(!alive)return;
   publicName=result;
   AnnounceIdentity();
  }catch{}finally{profileChecking=false;}
 }
 bool full=false,cpu=false,loading=false,alive=true,ready=false;
 WebView2 web;Loopback loop;int pending;NativeScreen display;readonly RouteControl connection;
 public Side(){
  AutoScaleMode=AutoScaleMode.None;Text="同屏 · 游戏共享";StartPosition=FormStartPosition.Manual;
  Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);BackColor=Color.FromArgb(9,14,23);ForeColor=Color.White;
  MinimumSize=new Size(375,545);
  // Independent top-level window. It never uses the Oopz rectangle, avatar
  // list, foreground focus or a peer window to decide its location.
  var area=Screen.PrimaryScreen.WorkingArea;
  Location=area.Location;
  double sc=Math.Max(1,WindowSupport.GetDpiForWindow(Handle)/96.0);
  Size=new Size(Math.Min(area.Width,(int)(478*sc)),Math.Min(area.Height,(int)(721*sc)));
  Location=new Point(area.Left+Math.Max(0,(area.Width-Width)/2),area.Top+Math.Max(0,(area.Height-Height)/2));
  connection=new RouteControl(App.Dir,Send,RunUI);
  voice=new VoiceLifetime(ExitPanel,OnVoice,RunUI,App.Together);
  profileTimer.Tick+=(o,e)=>CheckName();
  cpu=File.Exists(Path.Combine(App.Dir,"cpu.txt"));
#if VERIFY
  if(!Environment.GetCommandLineArgs().Contains("picker")){Opacity=0;ShowInTaskbar=false;}
#else
  if(App.TrayOnStart)WindowState=FormWindowState.Minimized;
#endif
  int on=1;DwmSetWindowAttribute(Handle,20,ref on,4);
  bool lastMinimized=false;
  Resize+=(o,e)=>{bool minimized=WindowState==FormWindowState.Minimized;if(lastMinimized!=minimized){lastMinimized=minimized;ApplyVisibility();}};
  FormClosing+=OnPanelClosing;
  Shown+=async(o,e)=>{
#if VERIFY
   if(Environment.GetCommandLineArgs().Contains("only-pattern")){
    try{
     if(Environment.GetEnvironmentVariable("TP_LAB_NATIVE")!="1")throw new Exception("synthetic test mode required");
     CoreWebView2Environment.SetLoaderDllFolderPath(App.Assets);await LoadPage();
    }catch(Exception ex){if(alive)Failure(ex);}
    return;
   }
#endif
   try{SetupTray();voice.Start();if(!alive)return;if(App.TrayOnStart)MoveToTray();CoreWebView2Environment.SetLoaderDllFolderPath(App.Assets);connection.Poll();await LoadPage();}catch(Exception ex){if(alive)Failure(ex);}
  };
 }
 void UpdateLink(){
  Send(new{paired=voice.Linked,entryNote=entryNote,external=App.FromLink,minimized=inTray||WindowState==FormWindowState.Minimized,tray=inTray});
 }
 async void OnVoice(){
  UpdateLink();
#if !VERIFY
  if(header==null&&voice.Linked&&Entry.InstalledCopy){
   try{
    int owner=voice.ClientId;
    header=new HeaderThread(owner,
      ()=>RunUI(()=>{if(voice.ClientId==owner&&!quitting)RestorePanel();}),
      ()=>RunUI(()=>{headerUnavailable=true;RefreshTray();}));
    header.Start();RefreshTray();
   }catch{headerUnavailable=true;RefreshTray();}
  }
#endif
  try{
   await Task.Delay(2400);if(!alive)return;
   entryNote=await Task.Run(()=>Entry.CheckAfterUpdate());if(alive)UpdateLink();
  }catch{}
 }
#if VERIFY
 protected override bool ShowWithoutActivation{get{return !Environment.GetCommandLineArgs().Contains("picker");}}
#endif
 void Failure(Exception ex){
#if VERIFY
  File.WriteAllText("exception.log",ex.ToString());ExitPanel();
#else
  MessageBox.Show("无法打开面板，请确认已安装 Microsoft Edge WebView2 运行时。\n"+ex.Message,"同屏");ExitPanel();
#endif
 }
 void RunUI(Action action){
  if(!alive||IsDisposed||!IsHandleCreated)return;
  try{BeginInvoke((Action)(()=>{if(alive&&!IsDisposed)action();}));}catch{}
 }
 void Send(object payload){
  if(!ready||web==null||web.CoreWebView2==null)return;
  try{web.CoreWebView2.PostWebMessageAsJson(json.Serialize(payload));}catch{}
 }
 void StopCapture(){
  var before=display;display=null;pausedShare=false;
  try{if(before!=null)before.Dispose();}finally{try{Silent();}finally{RefreshTray();}}
 }
 void CaptureEnded(NativeScreen who,string reason){
  if(display!=who)return;
  StopCapture();
  Send(new{capture=reason,id=who.Id});
 }
 async void StartCapture(string id,int fps,bool monitorFirst){
  if(display!=null){Send(new{capture="busy",id=id});return;}
  try{
   var capture=display=new NativeScreen(web.CoreWebView2,id,fps,RunUI,Send,CaptureEnded);
   await Task.Yield();
   if(alive&&display==capture)await capture.Begin(Handle,monitorFirst);
   if(alive&&display==capture&&capture.Running)RefreshTray();
  }catch{StopCapture();Send(new{capture="failed",id=id});}
 }
 bool ScreenMessage(string s){
  if(s==null||s.Length>48)return false;
  if(s.StartsWith("capture|")){
   if(Regex.IsMatch(s,@"^capture\|[a-f0-9]{8}\|(30|60)(\|display)?$"))StartCapture(s.Substring(8,8),s.Substring(17,2)=="60"?60:30,s.EndsWith("|display"));
   return true;
  }
  if(display==null)return false;
  string loadPrefix="load|"+display.Id+"|";
  if(s.StartsWith(loadPrefix,StringComparison.Ordinal)){
   int seq;
   if(display.Running&&int.TryParse(s.Substring(loadPrefix.Length),out seq)&&seq>0)
    Send(new{loadId=display.Id,loadSeq=seq,cpuHot=display.ReadLoad()});
   return true;
  }
  string prefix="capfps|"+display.Id+"|";
  if(s.StartsWith(prefix,StringComparison.Ordinal)){
   int fps;
   if(display.Running&&int.TryParse(s.Substring(prefix.Length),out fps))display.Limit(fps);
   return true;
  }
  if(s.StartsWith("seen|"+display.Id+"|")){
   int number;if(int.TryParse(s.Substring(14),out number))display.Seen(number);
   return true;
  }
  if(s=="release|"+display.Id){StopCapture();return true;}
  if(s=="pause|"+display.Id){display.Pause(true);return true;}
  if(s=="resume|"+display.Id){display.Pause(false);return true;}
#if VERIFY
  if(s=="test-resize"){display.TestResize();return true;}
#endif
  return false;
 }
 int audioCycle;
 void Silent(){audioCycle++;if(loop!=null){loop.Stop();loop=null;}}
#if VERIFY
 async void ArtificialAudio(string sid,int current){
  var rng=new Random(13);
  byte[] bytes=new byte[3840];
  for(int i=0;i<bytes.Length;i+=2){
   short v=(short)rng.Next(-700,701);bytes[i]=(byte)v;bytes[i+1]=(byte)(v>>8);
  }
  Send(new{audio="ok",sid=sid});
  string block="P"+sid+"|"+Convert.ToBase64String(bytes);
  while(alive&&current==audioCycle&&ready){
   try{web.CoreWebView2.PostWebMessageAsString(block);}catch{return;}
   await Task.Delay(20);
  }
 }
#endif
 bool probingAudio;
 void TestAudio(){
  if(probingAudio)return;
  probingAudio=true;
  var probe=new Loopback();
  probe.Test(ok=>RunUI(()=>{probingAudio=false;Send(new{audioProbe=ok});}));
 }
 async void Sound(string sid,bool applicationOnly=false){
  Silent();
  if(display==null||!display.Running){Send(new{audio="fail",sid=sid});return;}
#if VERIFY
  if(Environment.GetEnvironmentVariable("TP_LAB_AUDIO")=="1"){ArtificialAudio(sid,audioCycle);return;}
#endif
  
  var ps=System.Diagnostics.Process.GetProcessesByName("oopz");int id=ps.Length==1?ps[0].Id:0;foreach(var p in ps)p.Dispose();
  if(id==0||id!=voice.ClientId){Send(new{audio="fail",sid=sid});return;}
  int cycle=audioCycle,source=id;
  bool duplex=false;
  try{
   if(applicationOnly){
    var candidate=display.SoundSource;
    source=candidate==null?0:await Task.Run(()=>candidate.Check(id));
    duplex=source>0;
   }else if(VoiceLifetime.StartedPID==id){
    var browser=(int)web.CoreWebView2.BrowserProcessId;
    var webIds=web.CoreWebView2.Environment.GetProcessInfos().Select(p=>p.ProcessId).ToArray();
    duplex=await Task.Run(()=>AppSound.CommonRoot(id,browser,webIds));
    if(duplex)using(var me=System.Diagnostics.Process.GetCurrentProcess())source=me.Id;
   }
  }catch{duplex=false;source=applicationOnly?0:id;}
  if(cycle!=audioCycle||display==null||!display.Running)return;
  if(source==0){Send(new{audio="fail",sid=sid});return;}
  var cap=loop=new Loopback();
  cap.Begin(source,state=>RunUI(()=>{if(loop==cap)Send(new{audio=state,sid=sid,duplex=duplex});}),
   packet=>{
    if(loop!=cap)return;if(Interlocked.Increment(ref pending)>8){Interlocked.Decrement(ref pending);return;}
    RunUI(()=>{Interlocked.Decrement(ref pending);if(loop==cap&&ready)try{web.CoreWebView2.PostWebMessageAsString("P"+sid+"|"+packet);}catch{}});
   },applicationOnly);
 }
 // Save only a preset and a source category. No window title, handle or monitor ID.
 string ShareFile {get{return Path.Combine(App.Dir,"share-choice.txt");}}
 string SavedChoice(){
  try{
   var v=File.ReadAllText(ShareFile);
   if(Regex.IsMatch(v,@"\A[0-3][wdu]\z"))return v;
  }catch(IOException){}catch(UnauthorizedAccessException){}
  return "1u";
 }
 void SaveChoice(string value){
  if(!Regex.IsMatch(value,@"\A[0-3][wdu]\z"))return;
  string tmp=ShareFile+".tmp";
  try{
   File.WriteAllText(tmp,value);
   if(File.Exists(ShareFile))File.Replace(tmp,ShareFile,null);else File.Move(tmp,ShareFile);
  }catch(IOException){Send(new{choiceError=true});}
   catch(UnauthorizedAccessException){Send(new{choiceError=true});}
 }
 async Task LoadPage(){
  if(loading)return;loading=true;ready=false;StopCapture();
  if(web!=null){Controls.Remove(web);web.Dispose();}
  web=new WebView2{Dock=DockStyle.Fill,DefaultBackgroundColor=BackColor,AllowExternalDrop=false};
  Controls.Add(web);
  string args=connection.BrowserFlags+" --disable-background-timer-throttling --disable-renderer-backgrounding"+(cpu?" --disable-accelerated-video-decode":"");
#if VERIFY
  if(Environment.GetEnvironmentVariable("TP_LAB_AUDIO")=="1")args+=" --autoplay-policy=no-user-gesture-required";
#endif
  var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(App.Dir,cpu?"runtime-2-cpu":"runtime-2"),new CoreWebView2EnvironmentOptions(args));
  await web.EnsureCoreWebView2Async(env);
  var core=web.CoreWebView2;
  await core.AddScriptToExecuteOnDocumentCreatedAsync("window.tpSavedChoice="+json.Serialize(SavedChoice())+";");
#if VERIFY
  core.IsMuted=true;
  var testRoute=Environment.GetEnvironmentVariable("TP_LAB_ROUTE");
  if(testRoute=="secure"||testRoute=="secureTCP"||testRoute=="localTLS")await core.AddScriptToExecuteOnDocumentCreatedAsync("document.addEventListener('DOMContentLoaded',()=>{const old=pathing.prepare;pathing.prepare=async()=>{await old();pathing.prepare=old;for(let i=0;i<4&&pathing.route!=='"+testRoute+"';i++)pathing.nextRoute()}})");
  bool localPattern=Environment.GetCommandLineArgs().Contains("only-pattern");
  bool choiceLab=Environment.GetCommandLineArgs().Contains("choice-lab");
  if(choiceLab||localPattern||Environment.GetCommandLineArgs().Contains("tray-lab"))await core.AddScriptToExecuteOnDocumentCreatedAsync("window.fetch=()=>Promise.reject(Error('offline'));window.WebSocket=class{constructor(){throw Error('offline')}};");
  else
#endif
  connection.Attach(env);
  core.Settings.AreDefaultContextMenusEnabled=false;core.Settings.IsStatusBarEnabled=false;
  core.Settings.AreDevToolsEnabled=false;core.Settings.IsZoomControlEnabled=false;
  core.Settings.AreBrowserAcceleratorKeysEnabled=false;core.Settings.AreHostObjectsAllowed=false;
  core.Settings.IsWebMessageEnabled=true;
  core.SetVirtualHostNameToFolderMapping("panel.tongping.invalid",Path.Combine(App.Assets,"ui"),CoreWebView2HostResourceAccessKind.Deny);
  string page="https://panel.tongping.invalid/"+App.UiBuild+"/index.html";
  core.NavigationStarting+=(o,e)=>{if(e.Uri!=page)e.Cancel=true;else {StopCapture();}};
  core.NewWindowRequested+=(o,e)=>e.Handled=true;core.DownloadStarting+=(o,e)=>e.Cancel=true;
  core.PermissionRequested+=(o,e)=>e.State=CoreWebView2PermissionState.Deny;
  core.ScreenCaptureStarting+=(o,e)=>{e.Cancel=true;};
  core.ProcessFailed+=(o,e)=>{StopCapture();};
  core.DocumentTitleChanged+=(o,e)=>Text=core.DocumentTitle;
  core.ContainsFullScreenElementChanged+=(o,e)=>{
   if(core.ContainsFullScreenElement){
    full=true;saveBounds=Bounds;saveState=WindowState;WindowState=FormWindowState.Normal;
    var scr=Screen.FromControl(this);FormBorderStyle=FormBorderStyle.None;Bounds=scr.Bounds;
   }else if(full){
    FormBorderStyle=FormBorderStyle.Sizable;Bounds=saveBounds;WindowState=saveState;full=false;
   }
  };
  core.WebMessageReceived+=(o,e)=>{
   if(e.Source!=page)return;
   string s;try{s=e.TryGetWebMessageAsString();}catch{return;}
#if VERIFY
   if(localPattern){if(s=="ident"||s=="ready")ready=true;else ScreenMessage(s);return;}
   if(TrayTest&&s=="verify-tray-hide"){if(Environment.GetEnvironmentVariable("TP_LAB_VISIBLE")=="1")Send(new{minimized=true,tray=true});else RunUI(()=>Close());return;}
   if(TrayTest&&s=="verify-tray-show"){if(Environment.GetEnvironmentVariable("TP_LAB_VISIBLE")=="1")Send(new{minimized=false,tray=false});else RunUI(RestorePanel);return;}
#endif
   if(s==null)return;
   if(s=="pin-panel"||s=="unpin-panel"){
    try{TopMost=s=="pin-panel";}catch(System.ComponentModel.Win32Exception){}
    Send(new{panelPinned=TopMost});return;
   }
   if(s.StartsWith("choice|",StringComparison.Ordinal)){SaveChoice(s.Substring(7));return;}
   if(s.StartsWith("sfu|",StringComparison.Ordinal)){JoinSfu(core,s.Substring(4));return;}
#if VERIFY
   if(choiceLab){if(s=="ready")ready=true;return;}
#endif
   if(TrayMessage(s)||ScreenMessage(s)||connection.Message(s))return;
   if(s=="health-voice"){TestAudio();return;}
   if(s=="ident"||s=="ready"){
    ready=true;UpdateLink();Send(new{group="sfu",cpu=cpu,panelPinned=TopMost});connection.Report();
    lastName=null;AnnounceIdentity();CheckName();
   }
   else if(s=="silent"||s=="audio-off"){Silent();}
   else if(Regex.IsMatch(s,@"^sound:[0-9a-f]{8}$"))Sound(s.Substring(6));
   else if(Regex.IsMatch(s,@"^app-sound:[0-9a-f]{8}$"))Sound(s.Substring(10),true);
   else if(s=="decoder:cpu"||s=="decoder:auto"){
    cpu=s=="decoder:cpu";
    string f=Path.Combine(App.Dir,"cpu.txt");if(cpu)File.WriteAllText(f,"1");else if(File.Exists(f))File.Delete(f);
    RunUI(async()=>{try{await LoadPage();}catch(Exception ex){Failure(ex);}});
   }
  };
  connection.Check();
  core.Navigate(page);loading=false;
#if VERIFY
  if(Environment.GetCommandLineArgs().Contains("picker")){
   Text="同屏 · 选屏验证";Activate();web.Focus();
   for(int n=0;n<350&&WindowSupport.GetForegroundWindow()!=Handle;n++){await Task.Delay(100);Text="同屏 · 选屏验证";}
  }
  await Task.Delay(1900);
  string part=Environment.GetCommandLineArgs().Contains("watcher")?"viewer-":"";
  File.WriteAllText(part+"verification.log",await core.ExecuteScriptAsync(@"JSON.stringify({title:document.title,tool:typeof team,sdk:typeof LivekitClient,picker:typeof NativeVideo,frames:typeof VideoFrame,generator:typeof MediaStreamTrackGenerator,codec:RTCRtpReceiver.getCapabilities('video').codecs.map(x=>x.mimeType),height:document.body.scrollHeight,innerHeight,net:document.getElementById('net')?.innerText})"));
  using(var stream=File.Create(part+"appshot.png"))await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,stream);
  if(choiceLab){
   string snapshot=await core.ExecuteScriptAsync("({profile:selected,source:ui.shareChoices.dataset.previous,busy:busy(),top:ui.pinPanel.getAttribute('aria-pressed'),width:innerWidth,fit:ui.startMonitor.scrollWidth<=ui.startMonitor.clientWidth&&ui.help.getBoundingClientRect().right<=innerWidth})");
   File.WriteAllText("choice.log",snapshot);
   await core.ExecuteScriptAsync("ui.pinPanel.click()");
   await Task.Delay(250);
   File.AppendAllText("choice.log","|pin="+TopMost);
   await core.ExecuteScriptAsync("ui.pinPanel.click();document.querySelector('[data-profile=\"3\"]').click();rememberChoice('d')");
   await Task.Delay(300);
   File.AppendAllText("choice.log","|off="+!TopMost+"|saved="+SavedChoice());ExitPanel();return;
  }
  if(TrayTest&&Environment.GetCommandLineArgs().Contains("tray-lab")){await TrayChecks(core);return;}
  if(Environment.GetCommandLineArgs().Contains("fixture")){
   if(TrayTest){Close();File.WriteAllText("tray-linked.log",(!Visible&&inTray&&alive&&tray.Visible)?"linked-in-tray":"not-hidden");}
   File.WriteAllText("fixture-ready.log",voice.Linked?"linked":"missing");return;
  }
  if(Environment.GetCommandLineArgs().Contains("live")||Environment.GetCommandLineArgs().Contains("capture")||Environment.GetCommandLineArgs().Contains("picker")){
   string script=Environment.GetCommandLineArgs().Contains("picker")?"PickerTest.js":Environment.GetCommandLineArgs().Contains("capture")?"NativeTest.js":Environment.GetCommandLineArgs().Contains("duo")?"PairTest.js":"WebCheck.js";
   await core.ExecuteScriptAsync("window.scaleTrial="+(Environment.GetEnvironmentVariable("TP_LAB_SCALE")=="1"?"true":"false")+";window.visibleTrial="+(Environment.GetEnvironmentVariable("TP_LAB_VISIBLE")=="1"?"true":"false")+";window.longTray="+(Environment.GetEnvironmentVariable("TP_LAB_LONG")=="1"?"true":"false")+";window.trayScenario="+(TrayTest?"true":"false")+";window.isWatcher="+(part!=""?"true":"false")+";window.onlyTLS="+(Environment.GetEnvironmentVariable("TP_TEST_TLS")=="1"?"true":"false")+";window.expanded="+(Environment.GetEnvironmentVariable("TP_HD")=="1"?"true":"false")+";window.soundCheck="+(Environment.GetEnvironmentVariable("TP_LAB_AUDIO")=="1"?"true":"false")+";window.pickCard="+(Environment.GetEnvironmentVariable("TP_CHOOSE")=="1"?"true":"false")+";"+File.ReadAllText("TestOptions.js")+File.ReadAllText(script));
   for(int count=0;count<80;count++){
    await Task.Delay(750);
    var report=await core.ExecuteScriptAsync("window.tpTest||null");
    if(report!="null"){File.WriteAllText(part+"run-net.json",report);break;}
   }
   using(var stream=File.Create(part+"netshot.png"))await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,stream);
  }
  ExitPanel();
#else
  if(!profileTimer.Enabled)profileTimer.Start();
#endif
 }
 Rectangle saveBounds;FormWindowState saveState;
}

