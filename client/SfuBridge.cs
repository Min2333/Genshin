using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
#if !BRIDGE_TEST
using Microsoft.Web.WebView2.Core;
#endif
sealed class SfuBusyException:IOException {}
#if !BRIDGE_TEST
partial class Side {
 sealed class JoinRequest {
  public string name {get;set;}
  public object requestId {get;set;}
 }
 async void JoinSfu(CoreWebView2 core,string raw){
  if(raw.Length>2048)return;
  JoinRequest request;
  try{request=json.Deserialize<JoinRequest>(raw);}catch{return;}
  if(request==null||!(request.requestId is int||request.requestId is long||request.requestId is string))return;
  string token="",error="";
  var bridge=connection.Sfu;var loginLease=bridge.Lease;
  try{
   token=await Task.Run(()=>bridge.Join(request.name));
  }catch(AuthenticationException){error="N3";}
   catch(InvalidOperationException){error="N7";}
   catch(UnauthorizedAccessException){error="N4";}
   catch(SfuBusyException){error="N8";}
   catch(Exception){error="N2";}
  if(!alive||web==null||web.CoreWebView2!=core)return;
  try{
   if(loginLease!=bridge.Lease){token="";error="N7";}
   if(error!="")connection.Report();
   // Snapshot the current native counters just before this attempt creates its own room.
   var payload=new{requestId=request.requestId,url=bridge.Url,serverIp=SfuEndpoint.Host,token=token,error=error,mediaBaseline=connection.MediaBaseline()};
   await core.ExecuteScriptAsync("window.receiveSfu && window.receiveSfu("+json.Serialize(payload)+");");
  }catch{}
 }
}
#endif

// The browser sees a short-lived room JWT. Team proof and the certificate pin
// are used only in the native path. No root cert, proxy or NIC settings change.
internal sealed partial class ServiceLink {
 const string Origin="https://panel.tongping.invalid";
 static string Host {get{return SfuEndpoint.Host+":8443";}}
 public string Url {get{return "ws://127.0.0.1:"+Port;}}
 static string Digest(byte[] data){
  using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(data)).Replace("-","").ToLowerInvariant();
 }
 static bool Verify(object sender,X509Certificate cert,X509Chain chain,SslPolicyErrors errors){
  if(cert==null||!String.Equals(Digest(cert.GetRawCertData()),SfuEndpoint.Pin,StringComparison.OrdinalIgnoreCase))return false;
  using(var c=new X509Certificate2(cert)){
   var now=DateTime.UtcNow;
   return now>=c.NotBefore.ToUniversalTime()&&now<=c.NotAfter.ToUniversalTime();
  }
 }
 static IPAddress Destination {get{return IPAddress.Parse(SfuEndpoint.Host);}}
 static bool Allowed(RouteLease lease){
  return !lease.Cancel.IsCancellationRequested&&(lease.Card==null||lease.Card.Allows(Destination));
 }
 static async Task<SslStream> OpenTls(RouteLease lease,CancellationToken limit){
  var ip=Destination;
  if(!Allowed(lease))throw new InvalidOperationException();
  Socket socket=lease.Card==null?new Socket(ip.AddressFamily,SocketType.Stream,ProtocolType.Tcp):lease.Card.Open(ip.AddressFamily,SocketType.Stream);
  try{
   using(limit.Register(()=>socket.Dispose())){
    socket.NoDelay=true;
    await Task.Factory.FromAsync(socket.BeginConnect,socket.EndConnect,new IPEndPoint(ip,8443),null).ConfigureAwait(false);
    var tls=new SslStream(new NetworkStream(socket,true),false,Verify);
    await tls.AuthenticateAsClientAsync(SfuEndpoint.Host,null,SslProtocols.Tls12,false).ConfigureAwait(false);
    if(!Allowed(lease)||limit.IsCancellationRequested)throw new IOException();
    return tls;
   }
  }catch{socket.Dispose();throw;}
 }
 static Task SendBytes(Stream output,string ascii){
  var data=Encoding.ASCII.GetBytes(ascii);
  return output.WriteAsync(data,0,data.Length);
 }
 // Never consume the first bytes of a WebSocket frame while reading a header.
 // Read the short TLS upgrade response without taking any following framed media.
 static async Task<string[]> Headers(Stream input,bool exact=false){
  var data=new byte[24576];
  int n=0;
  while(n<data.Length){
   int got=await input.ReadAsync(data,n,exact?1:data.Length-n).ConfigureAwait(false);
   if(got==0)throw new IOException();
   n+=got;
   if(n>=4&&data[n-4]==13&&data[n-3]==10&&data[n-2]==13&&data[n-1]==10){
    string text=Encoding.ASCII.GetString(data,0,n-4);
    if(!Regex.IsMatch(text,@"\A[ -~]+(?:\r\n[ -~]+)*\z"))throw new IOException();
    return text.Split(new[]{"\r\n"},StringSplitOptions.None);
   }
  }
  throw new IOException();
 }
 static string Header(string[] headers,string name){
  string prefix=name+":";
  var value=headers.Skip(1).SingleOrDefault(s=>s.StartsWith(prefix,StringComparison.OrdinalIgnoreCase));
  return value==null?"":value.Substring(prefix.Length).Trim();
 }
 static string TeamProof(){return Digest(Encoding.ASCII.GetBytes("tongping-sfu-v1:").Concat(Convert.FromBase64String(App.Key)).ToArray());}
 // Only this lease's worker can request a media connection. It cannot select
 // a remote endpoint, set request headers, or obtain the team's login proof.
 async Task ServeMedia(TcpClient client,RouteLease lease,int pid){
  var ticket=lease.MediaTicket;
  if(lease!=Lease||ticket==null||lease.Card==null||!Allowed(lease))return;
  var src=client.GetStream();
  using(var limit=CancellationTokenSource.CreateLinkedTokenSource(lease.Cancel.Token))
  using(var abort=limit.Token.Register(()=>client.Close())){
   limit.CancelAfter(6500);
   var data=new byte[64];int ofs=0;
   while(ofs<data.Length){int n=await src.ReadAsync(data,ofs,data.Length-ofs);if(n==0)return;ofs+=n;}
   if(lease!=Lease||pid!=lease.MediaPID||lease.MediaTicket!=ticket||Encoding.ASCII.GetString(data)!=ticket)return;
   Interlocked.Increment(ref lease.MediaAttempts);NotifyMedia(lease);
   bool accepted=false;
   try{
    using(var tls=await OpenTls(lease,limit.Token)){
     if(!Allowed(lease)||lease!=Lease||lease.MediaTicket!=ticket)return;
     await SendBytes(tls,"GET /media HTTP/1.1\r\nHost: "+Host+"\r\nConnection: Upgrade\r\nUpgrade: tp-rtc\r\nX-TP-Proof: "+TeamProof()+"\r\n\r\n");
     using(var stop=limit.Token.Register(()=>tls.Dispose())){
      var h=await Headers(tls,true);
      if(!h[0].StartsWith("HTTP/1.1 101 ")||Header(h,"Upgrade")!="tp-rtc"||!Allowed(lease)||lease!=Lease||lease.MediaTicket!=ticket||pid!=lease.MediaPID)throw new IOException();
      limit.CancelAfter(Timeout.Infinite);
      await SendBytes(src,"OK");
      Interlocked.Increment(ref lease.MediaAccepted);
      Interlocked.Increment(ref lease.MediaActive);
      accepted=true;NotifyMedia(lease);
      var a=Pump(src,tls,lease,true,true);var b=Pump(tls,src,lease,false,true);
      await Task.WhenAny(a,b);
      client.Close();tls.Dispose();
      try{await Task.WhenAll(a,b);}catch{}
     }
    }
   }finally{
    if(accepted)Interlocked.Decrement(ref lease.MediaActive);
    else Interlocked.Increment(ref lease.MediaFailed);
    NotifyMedia(lease);
   }
  }
 }
 public async Task<string> Join(string name){
  var lease=Lease;
  if(lease==null||disposed||!Allowed(lease))throw new InvalidOperationException();
  string label=String.IsNullOrWhiteSpace(name)?"队友":name.Trim();
  if(label.Length>50)label=label.Substring(0,50);
  string proof=TeamProof();
  var json=new JavaScriptSerializer{MaxJsonLength=16384,RecursionLimit=6};
  byte[] data=Encoding.UTF8.GetBytes(json.Serialize(new{name=label,proof=proof}));
  using(var budget=CancellationTokenSource.CreateLinkedTokenSource(lease.Cancel.Token)){
   budget.CancelAfter(9500);
   using(var tls=await OpenTls(lease,budget.Token).ConfigureAwait(false))
   using(budget.Token.Register(()=>tls.Dispose())){
    await SendBytes(tls,"POST /join HTTP/1.1\r\nHost: "+Host+"\r\nConnection: close\r\nContent-Type: application/json\r\nContent-Length: "+data.Length+"\r\n\r\n").ConfigureAwait(false);
    await tls.WriteAsync(data,0,data.Length).ConfigureAwait(false);
    // The private endpoint requires Content-Length and does not redirect.
    byte[] buf=new byte[24576];
    int count=0;
    while(count<buf.Length){
     int got=await tls.ReadAsync(buf,count,buf.Length-count).ConfigureAwait(false);
     if(got==0)break;
     count+=got;
     int split=Encoding.ASCII.GetString(buf,0,count).IndexOf("\r\n\r\n",StringComparison.Ordinal);
     if(split<0)continue;
     var lines=Encoding.ASCII.GetString(buf,0,split).Split(new[]{"\r\n"},StringSplitOptions.None);
     if(Regex.IsMatch(lines[0],@"^HTTP/1\.[01] (401|403) "))throw new UnauthorizedAccessException();
     if(Regex.IsMatch(lines[0],@"^HTTP/1\.[01] 429 "))throw new SfuBusyException();
     int size;
     if(!Regex.IsMatch(lines[0],@"^HTTP/1\.[01] 200 ")||!int.TryParse(Header(lines,"Content-Length"),out size)||size<1||size>16384||Header(lines,"Transfer-Encoding")!="")throw new IOException();
     if(count<split+4+size)continue;
     var response=json.Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(buf,split+4,size));
     string token=response["token"] as string;
     if(lease!=Lease||!Allowed(lease)||token==null||!Regex.IsMatch(token,@"\A[\w-]+\.[\w-]+\.[\w-]+\z"))throw new IOException();
     Interlocked.Increment(ref lease.Config);
     return token;
    }
   }
  }
  throw new IOException();
 }
 internal static string GatewayRequest(string[] request,int port){
  if(request.Length<2||Header(request,"Host")!="127.0.0.1:"+port||Header(request,"Origin")!=Origin)return null;
  if(Header(request,"Content-Length")!=""||Header(request,"Transfer-Encoding")!="")return null;
  var parts=request[0].Split(' ');
  if(parts.Length!=3||parts[2]!="HTTP/1.1"||!Regex.IsMatch(parts[1],@"\A/rtc(?:/v1)?(?:/validate)?(?:\?[!-~]*)?\z"))return null;
  if(parts[0]=="OPTIONS")return "";
  if(parts[0]!="GET")return null;
  var start=request[0]+"\r\nHost: "+Host+"\r\nOrigin: "+Origin+"\r\n";
  if(parts[1].Split('?')[0].EndsWith("/validate",StringComparison.Ordinal))
   return start+"Connection: close\r\n\r\n";
  var key=Header(request,"Sec-WebSocket-Key");
  if(!String.Equals(Header(request,"Upgrade"),"websocket",StringComparison.OrdinalIgnoreCase)||
     Header(request,"Sec-WebSocket-Version")!="13"||!Regex.IsMatch(key,@"\A[a-zA-Z0-9+/]{22}==\z"))return null;
  return start+"Connection: Upgrade\r\nUpgrade: websocket\r\nSec-WebSocket-Version: 13\r\nSec-WebSocket-Key: "+key+"\r\n\r\n";
 }
 static async Task Pump(Stream source,Stream dest,RouteLease lease,bool send,bool media=false){
  var buf=new byte[16384];int n;
  while((n=await source.ReadAsync(buf,0,buf.Length).ConfigureAwait(false))!=0){
   if(!Allowed(lease))throw new IOException();
   await dest.WriteAsync(buf,0,n).ConfigureAwait(false);
   if(send)Interlocked.Add(ref lease.Tx,n);else Interlocked.Add(ref lease.Rx,n);
   if(media){if(send)Interlocked.Add(ref lease.MediaTx,n);else Interlocked.Add(ref lease.MediaRx,n);}
  }
 }
 // A new loopback socket can briefly be missing from the Windows TCP table.
 // On each snapshot verify the current worker PID first, then the WebView allowlist.
 // Positive = worker PID, zero = WebView, negative = reject.
 internal static async Task<int> ResolveSender(RouteLease lease,Func<int,bool> owns){
  for(int i=0;i<=12;i++){
   if(i!=0)await Task.Delay(150,lease.Cancel.Token).ConfigureAwait(false);
   lease.Cancel.Token.ThrowIfCancellationRequested();
   int worker=lease.MediaPID;
   if(worker>0&&owns(worker)&&worker==lease.MediaPID)return worker;
   if(owns(0))return 0;
  }
  return -1;
 }
 async void StartService(TcpClient client,RouteLease lease){
  try{
   using(client)using(var ct=lease.Cancel.Token.Register(()=>client.Close())){
    client.NoDelay=true;
    int local=((IPEndPoint)client.Client.RemoteEndPoint).Port;
    int worker=await ResolveSender(lease,pid=>Owns(local,true,Port,pid)).ConfigureAwait(false);
    if(lease!=Lease||lease.Cancel.IsCancellationRequested)return;
    if(worker<0){Interlocked.Increment(ref lease.Rejected);NotifyMedia(lease);return;}
    if(worker>0){
     try{await ServeMedia(client,lease,worker);}catch{}
     return;
    }
    var src=client.GetStream();
    using(var limit=CancellationTokenSource.CreateLinkedTokenSource(lease.Cancel.Token))
    using(var abort=limit.Token.Register(()=>client.Close())){
     limit.CancelAfter(9500);
     string req=GatewayRequest(await Headers(src),Port);
     if(req==null||lease!=Lease)return;
     if(req==""){
      await SendBytes(src,"HTTP/1.1 204 No Content\r\nConnection: close\r\nAccess-Control-Allow-Origin: "+Origin+"\r\nAccess-Control-Allow-Methods: GET\r\nAccess-Control-Allow-Private-Network: true\r\n\r\n");return;
     }
     using(var dst=await OpenTls(lease,limit.Token)){
      if(lease!=Lease)return;
      await SendBytes(dst,req);
      bool ws=req.Contains("\r\nUpgrade: websocket\r\n");
      if(!ws){
       using(var buffer=new MemoryStream()){
        var chunk=new byte[4096];int n;
        while((n=await dst.ReadAsync(chunk,0,chunk.Length))!=0){
         if(buffer.Length+n>32768)throw new IOException();
         buffer.Write(chunk,0,n);
        }
        var bytes=buffer.ToArray();
        var ascii=Encoding.ASCII.GetString(bytes);
        int split=ascii.IndexOf("\r\n\r\n",StringComparison.Ordinal);
        if(split<0)throw new IOException();
        var fields=ascii.Substring(0,split).Split(new[]{"\r\n"},StringSplitOptions.None)
         .Where(s=>!s.StartsWith("Access-Control-",StringComparison.OrdinalIgnoreCase));
        await SendBytes(src,string.Join("\r\n",fields)+"\r\nAccess-Control-Allow-Origin: "+Origin+"\r\n\r\n");
        await src.WriteAsync(bytes,split+4,bytes.Length-split-4);
       }
       return;
      }
      Interlocked.Increment(ref lease.Signaling);
      lease.Error="";
      limit.CancelAfter(Timeout.Infinite);
      Task a=Pump(src,dst,lease,true),b=Pump(dst,src,lease,false);
      await Task.WhenAny(a,b);
      client.Close();dst.Dispose();
      try{await Task.WhenAll(a,b);}catch{}
     }
    }
   }
  }catch(Exception){if(lease==Lease){lease.Error="北京服务器通信中断";Interlocked.Increment(ref lease.Invalid);}}
  finally{Interlocked.Decrement(ref live);}
 }
}
