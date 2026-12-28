using System;
using System.Linq;
using System.IO;
using System.Text.RegularExpressions;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

sealed class RouteControl:IDisposable {
 readonly RouteMonitor monitor=new RouteMonitor();
 readonly Action<object> send;
 readonly Action<Action> ui;
 readonly string prefs;
 readonly ServiceLink link=new ServiceLink();
 CoreWebView2Environment env;
 RouteState state;
 CardLink direct;
 void CloseMedia(){if(direct!=null){direct.Dispose();direct=null;}}
 string preferred="",settingsWarning="";
 bool prefer6,force=false,disposed,running,rerun,strict,testing,optIn;
 int version,control;
 DateTime updated=DateTime.MinValue;
 public RouteControl(string dir,Action<object> send,Action<Action> callback){
  this.send=send;ui=callback;prefs=Path.Combine(dir,"adapter.conf");
  link.MediaChanged=lease=>ui(()=>{if(!disposed&&lease==link.Lease)Report();});
  try{
   if(File.Exists(prefs)){
    string[] tokens=File.ReadAllLines(prefs);
    Guid gid;
    if(tokens.Length>=1&&Guid.TryParse(tokens[0],out gid))preferred=gid.ToString("B").ToUpperInvariant();
    // The Beijing endpoint requires IPv4 even if an older profile preferred IPv6.
    if(tokens.Length>2)strict=tokens[2]=="1";
    optIn=strict&&tokens.Length>3&&tokens[3]=="consent-strict-1";
   }
  }catch{settingsWarning="未能读取网卡设置，正在使用默认值。请检查文件占用或目录权限。";}
#if VERIFY
  force=Environment.GetCommandLineArgs().Contains("strict");
#endif
  NetworkChange.NetworkAddressChanged+=Change;
  NetworkChange.NetworkAvailabilityChanged+=Availability;
 }
 void Change(object sender,EventArgs args){ui(()=>Check());}
 void SaveSettings(){
  var tmp=prefs+"."+Guid.NewGuid().ToString("N")+".tmp";
  bool owned=false;
  try{
   using(var fs=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
    owned=true;
    using(var w=new StreamWriter(fs)){
     w.WriteLine(preferred);w.WriteLine(prefer6?"6":"4");w.WriteLine(strict?"1":"0");w.WriteLine(optIn&&strict?"consent-strict-1":"0");
     w.Flush();fs.Flush(true);
    }
   }
   // Never truncate the previous choice if writing or replacing fails.
   if(File.Exists(prefs))File.Replace(tmp,prefs,null);else File.Move(tmp,prefs);
   owned=false;settingsWarning="";
  }catch{settingsWarning="网卡设置仅本次生效，未能保存。请检查目录权限或文件占用后重新保存。";}
  finally{if(owned)try{File.Delete(tmp);}catch{}}
 }
 bool CurrentMedia(int epoch){
  if(disposed||state==null||epoch!=version)return false;
  if(DateTime.UtcNow-updated>TimeSpan.FromSeconds(5)){
   // A request can arrive after expiry but before the next poll.
   Invalidate();Check();return false;
  }
  return state.Bound&&!state.Missing&&link.Lease!=null&&link.Lease.Card!=null;
 }
 void Invalidate(){
  if(disposed)return;
  #if VERIFY
  File.AppendAllText("lab-route.log",DateTime.UtcNow.ToString("O")+" invalidated"+Environment.NewLine);
#endif
  control++;state=null;CloseMedia();link.Reset(null,false);version++;Report();
 }
 void Availability(object sender,NetworkAvailabilityEventArgs args){ui(()=>{if(!args.IsAvailable)Invalidate();Check();});}
 public string BrowserFlags {
  get{return "--disable-quic --disable-background-networking --no-proxy-server --force-webrtc-ip-handling-policy=default_public_and_private_interfaces";}
 }
 public void Attach(CoreWebView2Environment next){
  if(env!=null)env.ProcessInfosChanged-=Refresh;
  env=next;
  env.ProcessInfosChanged+=Refresh;Refresh(null,null);
 }
 void Refresh(object sender,object args){
  try{if(!disposed&&env!=null)link.Owners=env.GetProcessInfos().Select(p=>p.ProcessId).ToArray();}catch{}
 }
 public async void Poll(){
  while(!disposed){
   if(state!=null&&DateTime.UtcNow-updated>TimeSpan.FromSeconds(5))Invalidate();
   Check();await Task.Delay(1300);
  }
 }
 public async void Check(){
  if(disposed)return;
#if VERIFY
  if(Environment.GetCommandLineArgs().Contains("tray-lab"))return;
#endif
  if(running){rerun=true;return;}
  running=true;
  try{
   do{
    rerun=false;var choose=preferred;bool ipv6=prefer6;var v=control;
    var r=await Task.Run(()=>monitor.Scan(choose,force,ipv6));
    if(disposed)return;
#if VERIFY
    if(Environment.GetEnvironmentVariable("TP_LAB_NORMAL")=="1"||
      (Environment.GetEnvironmentVariable("TP_LAB_MIXED")=="1"&&Environment.GetCommandLineArgs().Contains("watcher"))){
      r.Proxy=r.WindowsProxy=r.EnvironmentProxy=r.Forced=r.Tunnel=r.Mixed=r.Manual=r.Uu=r.UuService=r.UnknownDriver=false;
      r.TunAdapter=r.VirtualExit=r.NoRoute=false;r.Programs.Clear();
    }
#endif
    if(v!=control){rerun=true;continue;}
    r.Strict=strict;
    if(r.Card!=null)r.Card.Strict=strict;
    if(state==null||state.Signature!=r.Signature){
#if VERIFY
     File.AppendAllText("lab-route.log",DateTime.UtcNow.ToString("O")+" changed, bad="+r.BadCheck+" missing="+r.Missing+" bound="+r.Bound+" elapsed="+(int)(DateTime.UtcNow-updated).TotalMilliseconds+Environment.NewLine);
#endif
     CloseMedia();link.Reset(r,prefer6);
     version++;
    }
    state=r;updated=DateTime.UtcNow;
    Refresh(null,null);if(direct!=null)direct.Refresh(link.Owners);Report();
   }while(rerun&&!disposed);
  }catch{
   state=null;CloseMedia();link.Reset(null,false);version++;Report();
  }finally{running=false;}
 }
 internal sealed class MediaStats {
  public int accepted,sent,rejected;
  public long mediaTx,mediaRx,routeBlocks,flows,iceSent,iceReceived,dtlsSent,dtlsReceived,iceTimeouts,iceRetried,rtcDropped;
  public long dtlsMaxSent,dtlsMaxReceived,dtlsAlertSent,dtlsAlertReceived,dtlsHandshakeSent,dtlsHandshakeReceived,dtlsAppSent,dtlsAppReceived;
 }
 internal MediaStats MediaBaseline(){
  var lease=link.Lease;var d=direct;
  return new MediaStats{
   sent=lease==null?0:Volatile.Read(ref lease.MediaAttempts),accepted=lease==null?0:Volatile.Read(ref lease.MediaAccepted),
   rejected=lease==null?0:Volatile.Read(ref lease.Rejected),
   mediaTx=lease==null?0:Interlocked.Read(ref lease.MediaTx),mediaRx=lease==null?0:Interlocked.Read(ref lease.MediaRx),
   routeBlocks=(lease==null||lease.Card==null?0:Interlocked.Read(ref lease.Card.RouteBlocks))+(d==null?0:Interlocked.Read(ref d.RouteBlocks)),
   flows=d==null?0:Interlocked.Read(ref d.Flows),
   iceSent=d==null?0:Interlocked.Read(ref d.IceSent),
   iceReceived=d==null?0:Interlocked.Read(ref d.IceReceived),
   dtlsSent=d==null?0:Interlocked.Read(ref d.DtlsSent),
   dtlsReceived=d==null?0:Interlocked.Read(ref d.DtlsReceived),
   dtlsMaxSent=d==null?0:Interlocked.Read(ref d.DtlsMaxSent),
   dtlsMaxReceived=d==null?0:Interlocked.Read(ref d.DtlsMaxReceived),
   dtlsAlertSent=d==null?0:Interlocked.Read(ref d.DtlsAlertSent),
   dtlsAlertReceived=d==null?0:Interlocked.Read(ref d.DtlsAlertReceived),
   dtlsHandshakeSent=d==null?0:Interlocked.Read(ref d.DtlsHandshakeSent),
   dtlsHandshakeReceived=d==null?0:Interlocked.Read(ref d.DtlsHandshakeReceived),
   dtlsAppSent=d==null?0:Interlocked.Read(ref d.DtlsAppSent),
   dtlsAppReceived=d==null?0:Interlocked.Read(ref d.DtlsAppReceived),
   iceTimeouts=d==null?0:Interlocked.Read(ref d.IceTimeouts),
   iceRetried=d==null?0:Interlocked.Read(ref d.IceRetried),
   rtcDropped=d==null?0:Interlocked.Read(ref d.RtcDropped)
  };
 }
 public void Report(){
  if(disposed)return;
  var r=state;var lease=link.Lease;
  if(r==null||DateTime.UtcNow-updated>TimeSpan.FromSeconds(5)){
   send(new{net=true,checking=true,epoch=version,risk="正在检查网卡",settingsWarning=settingsWarning});return;
  }
  var media=MediaBaseline();
  var cards=r.Cards.Select(c=>new{id=c.Id,name=c.Name,v4=c.V4!=null,v6=c.V6!=null}).ToArray();
  send(new{net=true,checking=false,checkFailed=r.BadCheck,epoch=version,card=r.Card==null?"":r.Card.Name,cards=cards,
   adapter=preferred,proxy=r.Proxy,systemProxy=r.WindowsProxy,envProxy=r.EnvironmentProxy,
   vpn=r.Tunnel,tun=r.TunAdapter,virtualExit=r.VirtualExit,mixed=r.Mixed,driver=r.Uu||r.UnknownDriver||r.Programs.Count>0,
   uuClient=r.Uu,uuService=r.UuService,programs=r.Labels,dnsRisk=r.Card!=null&&r.Card.ResolverRisk,
   strict=strict,optIn=optIn&&strict,checkedForward=optIn&&r.Strict&&r.Bound&&lease!=null&&lease.Card!=null&&lease.Card.Strict&&!r.Missing&&!r.BadCheck&&!r.NoRoute&&(!r.Mixed||r.Manual),settingsWarning=settingsWarning,route4=r.RouteLabel(false),route6=r.RouteLabel(true),excluded=r.Excluded,
   routeBlocks=media.routeBlocks,
   currentRouteApproval=!strict&&r.Card==null&&!r.Missing,
   bound=r.Bound,missing=r.Missing,risk=r.Warning,blocked=r.HelpBlock,
   v4=r.Card!=null&&r.Card.V4!=null,v6=r.Card!=null&&r.Card.V6!=null,
   signal=lease==null?0:lease.Signaling,config=lease==null?0:lease.Config,ports=direct!=null&&direct.Working?1:0,
   traffic=lease==null?0:Interlocked.Read(ref lease.Tx)+Interlocked.Read(ref lease.Rx),
   directAvailable=direct!=null&&direct.Working,
   mediaAttempts=media.sent,mediaAccepted=media.accepted,mediaTx=media.mediaTx,mediaRx=media.mediaRx,
   iceSent=media.iceSent,
   iceReceived=media.iceReceived,
   dtlsSent=media.dtlsSent,
   dtlsReceived=media.dtlsReceived,
   dtlsMaxSent=media.dtlsMaxSent,
   dtlsMaxReceived=media.dtlsMaxReceived,
   dtlsAlertSent=media.dtlsAlertSent,
   dtlsAlertReceived=media.dtlsAlertReceived,
   dtlsHandshakeSent=media.dtlsHandshakeSent,
   dtlsHandshakeReceived=media.dtlsHandshakeReceived,
   dtlsAppSent=media.dtlsAppSent,
   dtlsAppReceived=media.dtlsAppReceived,
   iceTimeouts=media.iceTimeouts,
   iceRetried=media.iceRetried,
   rtcDropped=media.rtcDropped,
   mediaActive=lease==null?0:lease.MediaActive,mediaFailed=lease==null?0:lease.MediaFailed,
   rejected=media.rejected,
   tcpFlows=direct==null?0:Interlocked.Read(ref direct.TCPFlows),
   directFlows=media.flows,
   directBytes=direct==null?0:Interlocked.Read(ref direct.Traffic),
   problem=lease==null?"":lease.Error
  });
 }
 async void TestBinding(int epoch){
  if(testing||disposed)return;
  var c=state==null?null:state.Card;
  if(epoch!=version||c==null||DateTime.UtcNow-updated>TimeSpan.FromSeconds(5)){
   send(new{bindTest="当前未确认物理网卡，请重新检查。",epoch=epoch});return;
  }
  testing=true;
  try{
   string result=await Task.Run(()=>c.BindTest());
   if(!disposed)send(new{bindTest=version==epoch?result:"线路已变化，请重试。",epoch=epoch});
  }finally{testing=false;}
 }
 public bool Message(string msg){
  if(msg=="net-snapshot"){Report();return true;}
  if(msg=="net-refresh"){Check();return true;}
  if(msg.StartsWith("bind-test|")&&msg.Length<31){
   int ep;if(int.TryParse(msg.Substring(10),out ep))TestBinding(ep);
   return true;
  }
  if(msg.StartsWith("current-route|")&&msg.Length<35){
   int requested;
   bool accepted=int.TryParse(msg.Substring(14),out requested)&&!strict&&requested==version&&state!=null&&state.Card==null&&!state.Missing&&DateTime.UtcNow-updated<=TimeSpan.FromSeconds(5);
   if(accepted&&link.Lease==null)link.Reset(state,prefer6,true);
   send(new{routeAccepted=accepted,epoch=requested});return true;
  }
  if(msg.StartsWith("adapter|")&&msg.Length<80){
   var values=msg.Split('|');
   if((values.Length<3||values.Length>5)||state==null)return true;
   if(values.Length>=4&&values[3]!="1"&&values[3]!="0")return true;
   bool check=values.Length>=4?values[3]=="1":strict;
   bool consent=check&&(values.Length==5?values[4]=="1":optIn);
   var id=values[1];
   if(id!=""&&id!=preferred&&!state.Cards.Any(c=>c.Id.Equals(id,StringComparison.OrdinalIgnoreCase)))return true;
   bool six=values[2]=="6";
   if(id==preferred&&six==prefer6&&check==strict&&consent==optIn){
    if(settingsWarning.Length>0)SaveSettings();
    Report();return true;
   }
   preferred=id;prefer6=six;strict=check;optIn=consent;
   SaveSettings();
   Invalidate();Check();return true;
  }
  if(msg.StartsWith("card-rtc|")&&msg.Length<70){
   var items=msg.Split('|');int token,epoch;
   if(items.Length==3&&int.TryParse(items[1],out epoch)&&int.TryParse(items[2],out token))MapDirect(epoch,token);
   return true;
  }
  if(msg=="card-end"){CloseMedia();return true;}
  return false;
 }
 async void MapDirect(int epoch,int token){
  CardLink.LocalServer[] entries=null;
#if VERIFY
  if(Environment.GetEnvironmentVariable("TP_TEST_TLS")=="1"||Environment.GetEnvironmentVariable("TP_NO_DIRECT")=="1"){send(new{directPorts=new CardLink.LocalServer[0],token=token,epoch=epoch});return;}
#endif
  try{
   if(CurrentMedia(epoch)){
    if(direct==null||!direct.Working){CloseMedia();direct=new CardLink();}
    var source=direct;
    entries=await source.Begin(state.Card,link.Owners,link);
#if VERIFY
    var restrict=Environment.GetEnvironmentVariable("TP_LAB_FAMILY");
    if(!string.IsNullOrEmpty(restrict)&&entries!=null)entries=entries.Where(p=>p.Kind==restrict).ToArray();
#endif
    if(source!=direct||!CurrentMedia(epoch))entries=null;
   }
  }catch{}
  if(!disposed)send(new{directPorts=entries??new CardLink.LocalServer[0],token=token,epoch=epoch});
 }
 internal ServiceLink Sfu { get { return link; } }
 public void Dispose(){
  if(disposed)return;disposed=true;
  NetworkChange.NetworkAddressChanged-=Change;
  NetworkChange.NetworkAvailabilityChanged-=Availability;
  if(env!=null)env.ProcessInfosChanged-=Refresh;
  link.MediaChanged=null;CloseMedia();link.Dispose();
 }
}
