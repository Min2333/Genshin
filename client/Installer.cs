using System;
using System.Drawing;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

sealed class Installer:Form{
 [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(IntPtr h,int key,ref int v,int n);
 readonly WebView2 web=new WebView2();
 readonly string home="https://setup.tongping.invalid/"+App.UiBuild+"/setup.html";
 bool busy=false;
 public Installer(){
  Text="同屏 · 安装到 Oopz";
  FormBorderStyle=FormBorderStyle.FixedSingle;
  StartPosition=FormStartPosition.CenterScreen;AutoScaleMode=AutoScaleMode.None;MaximizeBox=false;
  Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
  int on=1;DwmSetWindowAttribute(Handle,20,ref on,4);
  var sc=Math.Max(1,WindowSupport.GetDpiForWindow(Handle)/96.0);
  var box=Screen.FromControl(this).WorkingArea;
  ClientSize=new Size(Math.Min(box.Width-22,(int)(492*sc)),Math.Min(box.Height-55,(int)(624*sc)));
  BackColor=web.DefaultBackgroundColor=Color.FromArgb(9,14,23);
  web.Dock=DockStyle.Fill;web.AllowExternalDrop=false;Controls.Add(web);
#if VERIFY
  Opacity=0;ShowInTaskbar=false;
#endif
  FormClosing+=(o,e)=>{if(busy)e.Cancel=true;};
  Shown+=async(o,e)=>{try{await Open();}catch(Exception ex){
#if VERIFY
   File.WriteAllText("setup-error.log",ex.ToString());
#else
   MessageBox.Show("无法启动安装页，请确认已安装 Microsoft Edge WebView2。\n"+ex.Message,"同屏");
#endif
   Close();
  }};
 }
#if VERIFY
 protected override bool ShowWithoutActivation{get{return true;}}
#endif
 void ShowStatus(string note="",bool good=false){
  if(IsDisposed)return;
  string root=Entry.Root();
  string existing=Entry.ExistingVersion();
  bool installed=existing!=""||Entry.IsOurs();
  var data=new{root=root,installed=installed,same=Entry.SameVersion(),header=HeaderPolicy.Supports(root),page=Entry.SupportsPage(),state=Entry.Status(),existing=existing,block=Entry.UpdateBlock(),
   note=note,ok=good,login=Entry.WantsLogin(),direct=!installed||Entry.Direct,running=App.OpenPanel(),ready=File.Exists(Entry.Target)};
  web.CoreWebView2.PostWebMessageAsJson(new JavaScriptSerializer().Serialize(data));
 }
 async Task Open(){
  CoreWebView2Environment.SetLoaderDllFolderPath(App.Assets);
  var opts=new CoreWebView2EnvironmentOptions("--disable-quic --disable-background-networking --disable-component-update");
  var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(App.Dir,"setup-1"),opts);
  await web.EnsureCoreWebView2Async(env);if(IsDisposed)return;
  var core=web.CoreWebView2;
  core.Settings.AreDevToolsEnabled=false;core.Settings.AreBrowserAcceleratorKeysEnabled=false;
  core.Settings.AreDefaultContextMenusEnabled=false;core.Settings.IsZoomControlEnabled=false;
  core.Settings.IsStatusBarEnabled=false;core.Settings.AreHostObjectsAllowed=false;
  core.SetVirtualHostNameToFolderMapping("setup.tongping.invalid",Path.Combine(App.Assets,"ui"),CoreWebView2HostResourceAccessKind.Deny);
  core.NavigationStarting+=(o,e)=>{if(e.Uri!=home)e.Cancel=true;};
  core.NewWindowRequested+=(o,e)=>e.Handled=true;core.DownloadStarting+=(o,e)=>e.Cancel=true;
  core.PermissionRequested+=(o,e)=>e.State=CoreWebView2PermissionState.Deny;
  core.WebMessageReceived+=async(o,e)=>{
   if(e.Source!=home||busy)return;
   try{await HandleMessage(e.TryGetWebMessageAsString());}
   catch(Exception ex){busy=false;ShowStatus(ex is UnauthorizedAccessException?"无法写入这个 Oopz 文件夹，请检查安装位置和当前账号的写入权限。":ex.Message);}
  };
  core.Navigate(home);
#if VERIFY
  await Task.Delay(1300);
  using(var f=File.Create("installer.png"))await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,f);
  File.WriteAllText("installer-check.log",await core.ExecuteScriptAsync("({ready:!!document.querySelector('#path').textContent,height:document.body.scrollHeight,win:innerHeight,install:!document.querySelector('#apply').disabled})"));
  Close();
#endif
 }

 internal static bool CanClose(string expected,string candidate,string title,bool owned,bool sameSession){
  return owned&&sameSession&&!string.IsNullOrEmpty(expected)&&string.Equals(expected,candidate,StringComparison.OrdinalIgnoreCase)&&title=="同屏 · 游戏共享";
 }
 // Close only a verified, idle copy of our own panel. Never touch Oopz.
 internal static bool RequestIdleClose(){
  if(!App.OpenPanel())return false;
  string expected=Entry.Target;
  if(!Entry.ManagedCopy())throw new IOException("请先退出同屏，再安装更新。Oopz 可以保持运行。");
  int session;
  using(var self=Process.GetCurrentProcess())session=self.SessionId;
  foreach(var app in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(expected)))using(app){
   string file;
   try{
    if(app.SessionId!=session||app.HasExited)continue;
    file=app.MainModule.FileName;
    if(!string.Equals(file,expected,StringComparison.OrdinalIgnoreCase))continue;
   }catch{continue;}
   if(!Entry.ManagedCopy())throw new IOException("同屏安装记录已发生变化，未退出应用。");
   if(PanelSignals.RequestUpdate(app))return true;
   if(app.HasExited)return false;
   if(FileVersionInfo.GetVersionInfo(file).FileMajorPart>1||FileVersionInfo.GetVersionInfo(file).FileMinorPart>=4)
    throw new IOException("正在等待同屏就绪，请稍后重试，或右键托盘里的同屏图标选择「退出同屏」。");
   for(int i=0;i<2;i++){
    app.Refresh();if(app.HasExited)return false;
    if(!CanClose(expected,file,app.MainWindowTitle,Entry.ManagedCopy(),app.SessionId==session)||app.MainWindowHandle==IntPtr.Zero)
     throw new IOException("同屏正在使用中。请先结束共享、观看或转发，再点更新。Oopz 不用退出。");
    if(i==0)Thread.Sleep(240);
   }
   if(!app.CloseMainWindow()||!app.WaitForExit(5500))throw new IOException("同屏暂未退出。请先正常关闭同屏，再重试。");
   return true;
  }
  if(App.OpenPanel())throw new IOException("无法确认正在运行的同屏是否空闲，请先手动退出同屏。");
  return false;
 }
 static void Launch(string args){
  using(var p=Process.Start(new ProcessStartInfo(Entry.Target,args){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(Entry.Target)})){}
 }
 async Task HandleMessage(string s){
  if(s=="inspect"){ShowStatus();return;}
  if(s=="browse"){
   using(var d=new OpenFileDialog{Title="选择 Oopz 主程序或启动器",Filter="Oopz|oopz.exe;oopz-runner.exe",CheckFileExists=true}){
    if(d.ShowDialog(this)==DialogResult.OK&&!Entry.Choose(Path.GetDirectoryName(d.FileName)))throw new IOException("这个位置没有找到完整的 Oopz 安装目录。");
   }
   ShowStatus();return;
  }
  if(s=="remove"){
   if(App.OpenPanel()){ShowStatus("请先右键托盘中的同屏图标，选择「退出同屏」，再卸载。Oopz 可保持运行。");return;}
   busy=true;
   Entry.Remove();
   bool removed=Entry.UninstallCopy();
   busy=false;ShowStatus(removed?"已还原入口并删除同屏程序。个人设置和原页面备份保留。":"已还原入口。同屏文件仍被占用或有变更，已保留。",removed);return;
  }
  if(s!="launch"&&!System.Text.RegularExpressions.Regex.IsMatch(s,@"^install\|[01]\|[01]$"))return;
  if(VoiceLifetime.OtherCopy()&&!VoiceLifetime.Present()){
   ShowStatus("另一份 Oopz 正在运行。请退出它，或选择当前 Oopz 所在的文件夹。");return;
  }
  if(s.StartsWith("install|")){
   string block=Entry.UpdateBlock();
   if(block!=""){ShowStatus(block);return;}
   var parts=s.Split('|');
   busy=true;
   bool stopped=false;
   try{
    if(!Entry.SameVersion()&&App.OpenPanel())stopped=await Task.Run(()=>RequestIdleClose());
    Entry.Install(parts[2]=="1",parts[1]=="1");
   }catch{
    if(stopped&&Entry.ManagedCopy()&&VoiceLifetime.Present())try{Launch("--panel");}catch{}
    throw;
   }finally{busy=false;}
  }
  if(!Entry.SameVersion()||!Entry.ManagedCopy())throw new IOException("请先安装当前这份同屏。");
  Launch("--show-panel");
  Close();
 }
}

