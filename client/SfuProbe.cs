// CLI tests, compiled separately with /define:BRIDGE_TEST. Never shipped.
using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Web.Script.Serialization;

static class App {
 public static string Key;
 const string origin="https://panel.tongping.invalid";
 static void Assert(bool value,string msg){if(!value)throw new Exception(msg);}
 static string[] Request(int port,string path){
  return new[]{"GET "+path+" HTTP/1.1","Host: 127.0.0.1:"+port,"Origin: "+origin,"Connection: Upgrade","Upgrade: websocket",
    "Sec-WebSocket-Version: 13","Sec-WebSocket-Key: "+Convert.ToBase64String(Guid.NewGuid().ToByteArray())};
 }
 static void Unit(){
  foreach(string path in new[]{"/rtc?token=example","/rtc/v1?token=x","/rtc/validate","/rtc/v1/validate"}){
   var valid=Request(88,path);
   Assert(ServiceLink.GatewayRequest(valid,88)!=null,"valid route rejected");
   Assert(ServiceLink.GatewayRequest(valid,99)==null,"invalid port accepted");
   valid[2]="Origin: https://example.org";
   Assert(ServiceLink.GatewayRequest(valid,88)==null,"unauthorized origin accepted");
  }
  foreach(string path in new[]{"/join","/rtc/../join","/rtc%2f","/","https://www.example.org/rtc"}){
   Assert(ServiceLink.GatewayRequest(Request(88,path),88)==null,"invalid path accepted");
  }
  Console.Error.WriteLine("ROUTE_TEST_OK");
  var lease=new ServiceLink.RouteLease(null,false,false){MediaPID=301};
  int attempts=0,views=0;
  int owner=ServiceLink.ResolveSender(lease,pid=>{
   if(pid==0){views++;return false;}
   Assert(pid==301,"unexpected PID");
   return ++attempts==3;
  }).GetAwaiter().GetResult();
  Assert(owner==301&&attempts==3&&views==2,"delayed worker not recovered");
  attempts=views=0;
  owner=ServiceLink.ResolveSender(lease,pid=>{
   if(pid!=0){attempts++;return false;}
   return ++views==2;
  }).GetAwaiter().GetResult();
  Assert(owner==0&&attempts==2&&views==2,"delayed WebView not recovered");
  owner=ServiceLink.ResolveSender(lease,pid=>{
   if(pid==301){lease.MediaPID=302;return true;}
   return pid==302;
  }).GetAwaiter().GetResult();
  Assert(owner==302,"stale PID accepted");
  attempts=views=0;
  owner=ServiceLink.ResolveSender(lease,pid=>{
   if(pid==0)views++;else attempts++;
   return false;
  }).GetAwaiter().GetResult();
  Assert(owner<0&&views==13&&attempts==13,"unknown client allowed or retry window changed");
  lease.MediaPID=0;
  owner=ServiceLink.ResolveSender(lease,pid=>{
   if(pid==0){lease.MediaPID=303;return false;}
   return pid==303;
  }).GetAwaiter().GetResult();
  Assert(owner==303,"delayed worker registration missed");
  bool cancelled=false;
  try{ServiceLink.ResolveSender(lease,pid=>{lease.End();return false;}).GetAwaiter().GetResult();}
  catch(OperationCanceledException){cancelled=true;}
  Assert(cancelled,"lease cancellation ignored");
  Console.Error.WriteLine("PASS delayed media and WebView ownership, PID rollover, unknown rejection, late registration and cancellation");
 }
 static int Main(string[] args){
  try{
   Unit();
   if(args.Length==0)return 0;
   Key=Convert.ToBase64String(File.ReadAllBytes(args[0]));
   var state=new RouteMonitor().Scan();
   Assert(state.Card!=null&&state.Card.V4!=null,"No physical IPv4");
   using(var endpoint=new ServiceLink()){
    endpoint.Reset(state,false);
    endpoint.Owners=new[]{Process.GetCurrentProcess().Id};
    var token=endpoint.Join("同屏自检").GetAwaiter().GetResult();
    Console.Error.WriteLine("AUTH_OK");
    if(args.Length>1&&args[1]=="--pipe"&&Console.IsOutputRedirected&&Console.IsInputRedirected){
     Console.WriteLine(new JavaScriptSerializer().Serialize(new{token=token,url=endpoint.Url,serverIp=SfuEndpoint.Host}));
     string line;while((line=Console.ReadLine())!=null&&line.Length>0)endpoint.Owners=line.Split(',').Select(int.Parse).ToArray();
     return 0;
    }
    using(var c=new TcpClient("127.0.0.1",endpoint.Port)){
     c.ReceiveTimeout=10000;
     var message=Request(endpoint.Port,"/rtc?access_token="+token+"&protocol=15&auto_subscribe=0&sdk=js&version=2.16.0");
     byte[] bytes=Encoding.ASCII.GetBytes(string.Join("\r\n",message)+"\r\n\r\n");
     c.GetStream().Write(bytes,0,bytes.Length);
     var reader=new StreamReader(c.GetStream());
     var status=reader.ReadLine();
     Assert(status!=null&&status.StartsWith("HTTP/1.1 101 "),"Upgrade failed: "+status);
     Console.Error.WriteLine("WS_OK");
    }
   }
   return 0;
  }catch(Exception e){Console.Error.WriteLine(e.GetType().Name+": "+e.Message);return 1;}
 }
}
