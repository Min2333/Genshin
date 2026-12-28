using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

// Private WebRTC media worker. Its standard input is held by the app only.
// No passwords, group identifiers or media keys are placed on the command line.
internal sealed class CardLink:IDisposable {
 internal sealed class LocalServer {
  public string Kind{get;set;}
  public int Port{get;set;}
  public string Username{get;set;}
  public string Credential{get;set;}
 }
 sealed class Result {
  public LocalServer[] Paths{get;set;}
  public long Traffic{get;set;}
  public long TCPFlows{get;set;}
  public long Flows{get;set;}
  public long RouteBlocks{get;set;}
  public long IceSent{get;set;}
  public long IceReceived{get;set;}
  public long DtlsSent{get;set;}
  public long DtlsReceived{get;set;}
  public long DtlsMaxSent{get;set;}
  public long DtlsMaxReceived{get;set;}
  public long DtlsAlertSent{get;set;}
  public long DtlsAlertReceived{get;set;}
  public long DtlsHandshakeSent{get;set;}
  public long DtlsHandshakeReceived{get;set;}
  public long DtlsAppSent{get;set;}
  public long DtlsAppReceived{get;set;}
  public long IceTimeouts{get;set;}
  public long IceRetried{get;set;}
  public long RtcDropped{get;set;}
 }
 Process worker;
 readonly JavaScriptSerializer encoder=new JavaScriptSerializer{MaxJsonLength=8192,RecursionLimit=6};
 readonly object writeLock=new object();
 readonly TaskCompletionSource<LocalServer[]> ready=new TaskCompletionSource<LocalServer[]>();
 public bool Started{get;private set;}
 public bool Working{get{return Started&&!ended&&!closed;}}
 volatile bool ended,closed;
 public long Traffic,Flows,TCPFlows,RouteBlocks;
 public long IceSent,IceReceived,DtlsSent,DtlsReceived,IceTimeouts,IceRetried,RtcDropped;
 public long DtlsMaxSent,DtlsMaxReceived,DtlsAlertSent,DtlsAlertReceived,DtlsHandshakeSent,DtlsHandshakeReceived,DtlsAppSent,DtlsAppReceived;
 ServiceLink.RouteLease mediaLease;
 string ticket;
 public async Task<LocalServer[]> Begin(PortRoute card,int[] pids,ServiceLink bridge){
  if(!Started){
   if(ended||closed||card==null||pids==null||pids.Length==0)return null;
   Started=true;
   try{
    string path=Path.Combine(App.Assets,"TongPing.Media.exe");
    using(var hold=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
     var bytes=App.FileData("TongPing.Media.exe");
     if(hold.Length!=bytes.Length)throw new IOException("invalid file");
     using(var mem=new MemoryStream()){
      hold.CopyTo(mem);
      if(!mem.ToArray().SequenceEqual(bytes))throw new IOException("invalid component");
     }
     worker=Process.Start(new ProcessStartInfo(path,"--internal-webrtc"){
      UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
      RedirectStandardInput=true,RedirectStandardOutput=true,WorkingDirectory=App.Assets
     });
    }
    if(worker==null)throw new IOException("missing media component");
    mediaLease=bridge.Lease;
    if(mediaLease==null||mediaLease.Card==null||mediaLease.Cancel.IsCancellationRequested)throw new IOException();
    ticket=Guid.NewGuid().ToString("N")+Guid.NewGuid().ToString("N");
    mediaLease.MediaTicket=ticket;
    mediaLease.MediaPID=worker.Id;
    worker.StandardInput.AutoFlush=true;
    Receive();
    Write(new{Card=card.Index,V4=card.V4==null?"":card.V4.ToString(),Owners=pids,Strict=card.Strict,Server=SfuEndpoint.Host,Bridge=bridge.Port,Ticket=ticket});
   }catch{Dispose();return null;}
  }
  if(await Task.WhenAny(ready.Task,Task.Delay(7000))!=ready.Task||!Working){Dispose();return null;}
  return ready.Task.Result;
 }
 // localTLS is a PID-restricted loopback endpoint. TURN-specific credentials
 // remain mandatory for all three TURN paths.
 internal static LocalServer[] ValidPaths(LocalServer[] paths){
  return paths.Where(p=>p!=null&&p.Port>1023&&p.Port<=65535&&(p.Kind=="localTLS"||
   (p.Username!=null&&p.Credential!=null&&p.Username.Length>12&&p.Credential.Length>32&&
   (p.Kind=="nat"||p.Kind=="secure"||p.Kind=="secureTCP"))))
   .GroupBy(p=>p.Kind).Select(group=>group.First()).Take(4).ToArray();
 }
 async void Receive(){
  try{
   var reader=new JavaScriptSerializer{MaxJsonLength=8192,RecursionLimit=6};
   while(!closed){
    var line=await worker.StandardOutput.ReadLineAsync().ConfigureAwait(false);
    if(line==null||line.Length>8192)break;
    var r=reader.Deserialize<Result>(line);
    if(r.Paths!=null){
     ready.TrySetResult(ValidPaths(r.Paths));
    }else{
     Interlocked.Exchange(ref Traffic,r.Traffic);Interlocked.Exchange(ref Flows,r.Flows);
     Interlocked.Exchange(ref TCPFlows,r.TCPFlows);Interlocked.Exchange(ref RouteBlocks,r.RouteBlocks);
     Interlocked.Exchange(ref IceSent,r.IceSent);
     Interlocked.Exchange(ref IceReceived,r.IceReceived);
     Interlocked.Exchange(ref DtlsSent,r.DtlsSent);
     Interlocked.Exchange(ref DtlsReceived,r.DtlsReceived);
     Interlocked.Exchange(ref DtlsMaxSent,r.DtlsMaxSent);
     Interlocked.Exchange(ref DtlsMaxReceived,r.DtlsMaxReceived);
     Interlocked.Exchange(ref DtlsAlertSent,r.DtlsAlertSent);
     Interlocked.Exchange(ref DtlsAlertReceived,r.DtlsAlertReceived);
     Interlocked.Exchange(ref DtlsHandshakeSent,r.DtlsHandshakeSent);
     Interlocked.Exchange(ref DtlsHandshakeReceived,r.DtlsHandshakeReceived);
     Interlocked.Exchange(ref DtlsAppSent,r.DtlsAppSent);
     Interlocked.Exchange(ref DtlsAppReceived,r.DtlsAppReceived);
     Interlocked.Exchange(ref IceTimeouts,r.IceTimeouts);
     Interlocked.Exchange(ref IceRetried,r.IceRetried);
     Interlocked.Exchange(ref RtcDropped,r.RtcDropped);
    }
   }
  }catch{}finally{ended=true;ready.TrySetResult(null);}
 }
 void Write(object o){
  lock(writeLock)try{if(Working&&worker!=null)worker.StandardInput.WriteLine(encoder.Serialize(o));}catch{ended=true;}
 }
 public void Refresh(int[] pids){
  if(Working&&pids!=null&&pids.Length>0)Write(new{Owners=pids});
 }
 public void Dispose(){
  lock(writeLock){
   if(closed)return;closed=true;ready.TrySetResult(null);
   if(mediaLease!=null&&mediaLease.MediaTicket==ticket){mediaLease.MediaPID=0;mediaLease.MediaTicket=null;}
   if(worker!=null){
    try{worker.StandardInput.Close();}catch{}
    var p=worker;
    Task.Run(()=>{try{p.WaitForExit(3000);}catch{}finally{p.Dispose();}});
   }
  }
 }
}
