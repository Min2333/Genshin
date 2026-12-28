using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

// Control signals are local to this Windows login. No socket, command text,
// media, user identity or executable path is ever passed through the events.
sealed class PanelSignals : IDisposable {
 [DllImport("user32.dll")]static extern bool AllowSetForegroundWindow(int processId);
 readonly EventWaitHandle show,update,refused;
 readonly RegisteredWaitHandle onShow,onUpdate;
 static string Key(int pid,string action){
  return @"Local\TongPing.Panel.14."+pid+"."+action;
 }
 static RegisteredWaitHandle Listen(EventWaitHandle handle, Action callback){
  return ThreadPool.RegisterWaitForSingleObject(handle,(o,t)=>{if(!t)callback();},null,Timeout.Infinite,false);
 }
 public PanelSignals(Action open,Action retire){
  int pid;
  using(var current=Process.GetCurrentProcess())pid=current.Id;
  show=new EventWaitHandle(false,EventResetMode.AutoReset,Key(pid,"show"));
  update=new EventWaitHandle(false,EventResetMode.AutoReset,Key(pid,"update"));
  refused=new EventWaitHandle(false,EventResetMode.ManualReset,Key(pid,"busy"));
  onShow=Listen(show,open);onUpdate=Listen(update,retire);
 }
 public static bool BringBack(Process owner){
  try{
   using(var self=Process.GetCurrentProcess()){
    if(self.Id==owner.Id||owner.SessionId!=self.SessionId||
     !string.Equals(self.MainModule.FileName,owner.MainModule.FileName,StringComparison.OrdinalIgnoreCase))return false;
   }
   using(var e=EventWaitHandle.OpenExisting(Key(owner.Id,"show"))){
    if(owner.HasExited)return false;
    AllowSetForegroundWindow(owner.Id);return e.Set();
   }
  }catch{return false;}
 }
 // The installer already checked the process path, session, and managed copy.
 // Return false only for pre-tray versions. Never force-close a busy instance.
 public static bool RequestUpdate(Process process){
  try{
   using(var busy=EventWaitHandle.OpenExisting(Key(process.Id,"busy")))
   using(var request=EventWaitHandle.OpenExisting(Key(process.Id,"update"))){
    busy.Reset();request.Set();
    var t=Stopwatch.StartNew();
    while(t.ElapsedMilliseconds<6000){
     if(process.WaitForExit(100))return true;
     if(busy.WaitOne(0))throw new IOException("同屏正在使用中。请结束共享、观看或转发，关掉弹窗后再更新。");
    }
    throw new IOException("同屏暂未响应。请右键托盘中的同屏图标，选择「退出同屏」后重试。");
   }
  }catch(WaitHandleCannotBeOpenedException){return false;}
 }
 public void Busy(){try{refused.Set();}catch(ObjectDisposedException){}}
 public void Dispose(){
  onShow.Unregister(null);onUpdate.Unregister(null);
  show.Dispose();update.Dispose();refused.Dispose();
 }
}

partial class Side {
 NotifyIcon tray;
 ContextMenuStrip trayMenu;
 ToolStripItem returnPanel,stopShare,stopWatch,stopLending,exitProgram;
 ToolStripSeparator stopLine;
 Icon normalMark,activeMark;
 PanelSignals signals;
 bool quitting,retiring,inTray,volunteering,pausedShare;
 int viewing;
 static Icon ReadMark(string key){
  using(var bytes=new MemoryStream(App.FileData(key)))
  using(var image=new Icon(bytes,SystemInformation.SmallIconSize))return (Icon)image.Clone();
 }
 void SetupTray(){
  signals=new PanelSignals(()=>RunUI(RestorePanel),()=>RunUI(RequestIdleExit));
#if VERIFY
  if(!TrayTest)return;
#endif
  normalMark=ReadMark("neon.ico");activeMark=ReadMark("neon-live.ico");
  trayMenu=new ContextMenuStrip{ShowImageMargin=false};
  returnPanel=trayMenu.Items.Add("打开同屏面板",null,(o,e)=>RestorePanel());
  trayMenu.Items.Add("我的共享",null,(o,e)=>{
   if(!alive||retiring||quitting)return;
   RestorePanel();
   if(Enabled&&ready)Send(new{action="own",id=""});
  });
  stopLine=new ToolStripSeparator();trayMenu.Items.Add(stopLine);
  stopShare=trayMenu.Items.Add("停止共享",null,(o,e)=>{var d=display;if(d!=null)CaptureEnded(d,"stopped");});
  stopWatch=trayMenu.Items.Add("停止观看",null,(o,e)=>Send(new{trayAction="watch-stop"}));
  stopLending=trayMenu.Items.Add("停止转发并退出相关观看",null,(o,e)=>Send(new{trayAction="lend-stop"}));
  trayMenu.Items.Add(new ToolStripSeparator());
  exitProgram=trayMenu.Items.Add("退出同屏",null,(o,e)=>RunUI(ExitPanel));
  tray=new NotifyIcon{Icon=normalMark,ContextMenuStrip=trayMenu};
  tray.MouseClick+=(o,e)=>{if(e.Button==MouseButtons.Left)RestorePanel();};
  tray.MouseDoubleClick+=(o,e)=>{if(e.Button==MouseButtons.Left)RestorePanel();};
  RefreshTray();tray.Visible=true;
 }
 void RefreshTray(){
  if(tray==null||!alive)return;
  bool sending=display!=null&&display.Running,watch=viewing>0,active=sending||watch||volunteering;
  if(header!=null)header.State=sending?(pausedShare?2:1):0;
  string info="同屏";
  if(sending)info+=pausedShare?" · 共享已暂停":display.Entire?" · 正在共享整屏":" · 正在共享窗口";
  if(watch)info+=" · 观看 "+viewing+" 人";
  if(volunteering)info+=" · 正在帮队友转发";
  info+=active?"\n左键打开面板，右键可停止":headerUnavailable?" · 当前顶栏不可用，左键打开面板":" · 左键打开面板，右键退出";
  var mark=sending?activeMark:normalMark;
  if(tray.Icon!=mark)tray.Icon=mark;
  if(tray.Text!=info)tray.Text=info;
  stopLine.Available=active;stopShare.Available=sending;
  stopWatch.Available=watch;stopLending.Available=volunteering;
  stopWatch.Text=viewing>1?"停止全部观看":"停止观看";
  exitProgram.Text=active?"退出同屏并断开连接":"退出同屏";
 }
 bool TrayMessage(string s){
  if(s==null||!s.StartsWith("tray|",StringComparison.Ordinal))return false;
  if(s.Length==10&&s[5]>='0'&&s[5]<='5'&&s[6]=='|'&&s[8]=='|'){
   viewing=s[5]-'0';volunteering=s[7]=='1';pausedShare=s[9]=='1';RefreshTray();
  }
  return true;
 }
 void ApplyVisibility(){
  Send(new{minimized=inTray||!Visible||WindowState==FormWindowState.Minimized,tray=inTray});
 }
 void MoveToTray(){
  if(!alive||quitting||tray==null||!tray.Visible)return;
  if(inTray)return;
  inTray=true;ApplyVisibility();Hide();
 }
 void RestorePanel(){
  if(!alive||quitting||retiring)return;
  if(!Enabled){
   foreach(Form f in Application.OpenForms)if(f is SourcePicker&&f.Visible){f.Activate();return;}
   return;
  }
  inTray=false;
  if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
  // A launcher may have supplied SW_HIDE on the very first ShowWindow.
  // Resynchronise WinForms only on an explicit open request.
  if(Visible&&IsHandleCreated&&!WindowSupport.IsWindowVisible(Handle))Hide();
  if(!Visible)Show();
  App.RestoreOwnForm(Handle);
  if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
  if(!full&&WindowState==FormWindowState.Normal&&!Screen.FromRectangle(Bounds).WorkingArea.IntersectsWith(Bounds))
   Location=Screen.PrimaryScreen.WorkingArea.Location;
#if !VERIFY
  Activate();
#endif
  ApplyVisibility();
 }
 bool LocalBusy(){
  return !alive||quitting||!ready||loading||display!=null||viewing>0||volunteering||
         !Enabled||full||Text!="同屏 · 游戏共享"||web==null||web.CoreWebView2==null;
 }
 async void RequestIdleExit(){
  if(retiring||LocalBusy()){if(signals!=null)signals.Busy();return;}
  retiring=true;bool permitted=false;
  try{
   string answer=await web.CoreWebView2.ExecuteScriptAsync("reserveIdleUpdate()");
   permitted=answer=="true"&&!LocalBusy();
  }catch{}
  if(!permitted){
   retiring=false;
   if(signals!=null)signals.Busy();
   if(alive)Send(new{trayAction="release-update"});
   return;
  }
  ExitPanel();
 }
 void ExitPanel(){
  if(!alive||quitting)return;
  quitting=true;
  Close();
 }
 void OnPanelClosing(object sender,FormClosingEventArgs e){
  if(!quitting&&e.CloseReason==CloseReason.UserClosing&&alive&&tray!=null&&tray.Visible){
   e.Cancel=true;MoveToTray();return;
  }
  if(!alive)return;
  alive=false;quitting=true;
  if(header!=null){header.Dispose();header=null;}
  if(signals!=null){signals.Dispose();signals=null;}
  if(tray!=null){tray.Visible=false;tray.Dispose();tray=null;}
  if(trayMenu!=null){trayMenu.Dispose();trayMenu=null;}
  if(normalMark!=null)normalMark.Dispose();
  if(activeMark!=null)activeMark.Dispose();
  StopCapture();profileTimer.Stop();profileTimer.Dispose();
  voice.Dispose();connection.Dispose();
  if(web!=null)web.Dispose();
 }
#if VERIFY
 static bool TrayTest{get{return Environment.GetEnvironmentVariable("TP_LAB_TRAY")=="1";}}
#endif
}

