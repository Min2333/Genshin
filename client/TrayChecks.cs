#if VERIFY
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
partial class Side {
 static void Expect(bool passed,string name) {
  File.AppendAllText("tray-check.log",(passed?"PASS ":"FAIL ")+name+"\n");
  if(!passed)throw new InvalidOperationException(name);
 }
 public static void VerifyCaller(string[] args){
  int id;
  if(!TrayTest||args.Length!=3||!int.TryParse(args[1],out id)){Environment.ExitCode=10;return;}
  using(var target=Process.GetProcessById(id))
  using(var self=Process.GetCurrentProcess()){
   if(target.Id==self.Id||target.SessionId!=self.SessionId||
       !string.Equals(target.MainModule.FileName,self.MainModule.FileName,StringComparison.OrdinalIgnoreCase)){Environment.ExitCode=11;return;}
   if(args[2]=="show"){Environment.ExitCode=PanelSignals.BringBack(target)?0:12;return;}
   try{Environment.ExitCode=PanelSignals.RequestUpdate(target)?0:13;}
   catch(IOException){Environment.ExitCode=14;}
  }
 }
 Process Probe(string verb){
  using(var self=Process.GetCurrentProcess()){
   return Process.Start(new ProcessStartInfo(Application.ExecutablePath,"test-panel "+self.Id+" "+verb){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden});
  }
 }
 async Task<int> Ask(string op){
  using(var p=Probe(op)){
   if(!await Task.Run(()=>p.WaitForExit(8500)))return 15;
   return p.ExitCode;
  }
 }
 async Task TrayChecks(CoreWebView2 core){
  try{
   File.WriteAllText("tray-check.log","");
   Expect(tray!=null&&tray.Visible&&tray.Icon==normalMark&&signals!=null&&Visible,"initial tray, icons and event handles");
   var previous=core.BrowserProcessId;
   Expect(await Ask("show")==0,"open request on initial hidden launch");
   await Task.Delay(200);
   Expect(Visible&&WindowSupport.IsWindowVisible(Handle)&&!inTray&&core.BrowserProcessId==previous,"first open from hidden startup actually shows the window");
   Expect(!TopMost && Application.OpenForms.Count==1,"normal independent top-level window only");
   Expect(await core.ExecuteScriptAsync("!document.querySelector('#dock,#rowButtons,#voiceState')")== "true","no docking command or roster control");
   var customSpot=new System.Drawing.Point(72,86);
   Location=customSpot;
   await core.ExecuteScriptAsync("chrome.webview.postMessage('dock');chrome.webview.postMessage('rows-on')");
   await Task.Delay(1050);
   Expect(Location==customSpot&&!TopMost&&Application.OpenForms.Count==1,"outdated messages cannot create a floating control or reposition the panel");
   Close();await Task.Delay(200);
   Expect(inTray&&!Visible&&alive&&tray.Visible&&!quitting&&IsHandleCreated,"WM_CLOSE hides visible panel without disposal");
   Expect(await core.ExecuteScriptAsync("panelAway && !busy() && !ui.signalMotion.hasAttribute('src')")=="true","hidden page retained without decorative motion");
   Expect(await Ask("show")==0,"wake sent by second process using same executable");
   await Task.Delay(200);
   Expect(!inTray&&Visible&&WindowSupport.IsWindowVisible(Handle)&&core.BrowserProcessId==previous,"restore uses the same renderer");
   Expect(Location==customSpot&&!TopMost,"tray restore preserves the manually chosen location");
   Close();await Task.Delay(150);
   returnPanel.PerformClick();await Task.Delay(150);
   Expect(Visible&&!inTray,"tray open item restores");
   await core.ExecuteScriptAsync("change('watch')");
   Close();await Task.Delay(120);
   Expect(trayMenu.Items[1].Text=="我的共享","direct share page tray command");
   trayMenu.Items[1].PerformClick();await Task.Delay(280);
   Expect(Visible&&WindowSupport.IsWindowVisible(Handle)&&!inTray&&core.BrowserProcessId==previous&&
          await core.ExecuteScriptAsync("mode==='share'&&!publishing&&!busy()")== "true",
          "open own panel without capturing or replacing WebView");
   TrayMessage("tray|2|1|0");
   Expect(stopWatch.Available&&stopLending.Available&&!stopShare.Available&&exitProgram.Text.Contains("断开"),"menu clearly distinguishes watching, volunteering and exit");
   Close();
   Expect(await Ask("update")==14&&alive&&!Visible,"updater refused while hidden and active");
   TrayMessage("tray|0|0|0");
   await core.ExecuteScriptAsync("ui.guide.showModal()");
   Expect(await Ask("update")==14&&alive,"unresolved user dialog prevents update");
   await core.ExecuteScriptAsync("ui.guide.close()");
   await Task.Delay(150);
   Expect(!volunteering&&viewing==0&&!stopLine.Available&&tray.Visible,"idle icon remains after all sessions stop");
   if(Environment.GetCommandLineArgs().Contains("quit-tray")){
    File.AppendAllText("tray-check.log","CHECK invoking explicit exit while hidden\n");
    exitProgram.PerformClick();
   }else{
    var process=Probe("update");
    File.AppendAllText("tray-check.log","CHECK idle update pid "+process.Id+"\n");process.Dispose();
   }
   await Task.Delay(9000);
   if(alive)Expect(false,"expected exit");
  }catch(Exception e){
   File.AppendAllText("tray-check.log",e.ToString());Environment.ExitCode=8;ExitPanel();
  }
 }
}
#endif
