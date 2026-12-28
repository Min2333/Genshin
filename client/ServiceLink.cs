using System;
using System.Linq;
using System.IO;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;

// Local process ownership and lifetime of the pinned SFU route.
internal sealed partial class ServiceLink:IDisposable {
 [DllImport("iphlpapi.dll")]static extern uint GetExtendedTcpTable(IntPtr buf,ref int length,bool sort,int family,int cls,int zero);
 [DllImport("iphlpapi.dll")]static extern uint GetExtendedUdpTable(IntPtr buf,ref int length,bool sort,int family,int cls,int zero);
 public volatile int[] Owners=new int[0];
 public bool Owns(int port,bool tcp,int remote=0,int worker=0){
  int n=0;
  if(tcp)GetExtendedTcpTable(IntPtr.Zero,ref n,false,2,5,0);
  else GetExtendedUdpTable(IntPtr.Zero,ref n,false,2,1,0);
  if(n<=0||n>8*1024*1024)return false;
  n+=4096;IntPtr memory=Marshal.AllocHGlobal(n);
  try{
   uint rc=tcp?GetExtendedTcpTable(memory,ref n,false,2,5,0):GetExtendedUdpTable(memory,ref n,false,2,1,0);
   if(rc!=0)return false;int stride=tcp?24:12;
   int count=Marshal.ReadInt32(memory);if(count<0||count>(n-4)/stride)return false;
   int encoded=(ushort)IPAddress.HostToNetworkOrder(unchecked((short)port));
   int dst=(ushort)IPAddress.HostToNetworkOrder(unchecked((short)remote));
   for(int i=0;i<count;i++){
    int offset=4+i*stride;
    if((Marshal.ReadInt32(memory,offset+(tcp?8:4))&65535)!=encoded)continue;
    if(tcp&&(Marshal.ReadInt32(memory,offset+16)&65535)!=dst)continue;
    int pid=Marshal.ReadInt32(memory,offset+(tcp?20:8));
    if(worker>0?pid==worker:Owners.Contains(pid))return true;
   }
  }finally{Marshal.FreeHGlobal(memory);}
  return false;
 }
 internal sealed class RouteLease {
  public readonly PortRoute Card;
  public readonly bool V6,Forced;
  public readonly CancellationTokenSource Cancel=new CancellationTokenSource();
  public int Signaling,Config,Invalid,Rejected;
  public volatile int MediaPID;
  public volatile string MediaTicket;
  public int MediaAttempts,MediaActive,MediaAccepted,MediaFailed;
  public long Tx,Rx,MediaTx,MediaRx;
  public string Error="";
  public RouteLease(PortRoute card,bool v6,bool forced){Card=card;V6=v6;Forced=forced;}
  public void End(){
   Cancel.Cancel();
  }
 }
 readonly TcpListener endpoint=new TcpListener(IPAddress.Loopback,0);
 int live;volatile bool disposed=false;
 public volatile RouteLease Lease;
 internal Action<RouteLease> MediaChanged {get;set;}
 internal void NotifyMedia(RouteLease lease){
  try{var callback=MediaChanged;if(callback!=null&&lease==Lease&&!disposed)callback(lease);}catch{}
 }
 public readonly int Port;
 public ServiceLink(){
  endpoint.ExclusiveAddressUse=true;endpoint.Start(32);
  Port=((IPEndPoint)endpoint.LocalEndpoint).Port;
  Task.Run((Func<Task>)Accept);
 }
 public void Reset(RouteState state,bool v6,bool allowSystem=false){
  var old=Lease;
  // No service route is opened for an unidentified adapter unless the user
  // explicitly accepted the current network. A failed physical bind never
  // generates a system-route retry.
  Lease=state==null||state.Missing||(state.Card==null&&(state.Strict||!allowSystem))?null:new RouteLease(state.Card,v6,state.Bound);
  if(old!=null)old.End();
 }
 async Task Accept(){
  while(!disposed)try{
   var c=await endpoint.AcceptTcpClientAsync();
   var active=Lease;
   if(active==null||Interlocked.CompareExchange(ref live,0,0)>=48){c.Close();continue;}
   Interlocked.Increment(ref live);
   StartService(c,active);
  }catch{if(!disposed)Thread.Sleep(120);}
 }
 public void Dispose(){disposed=true;endpoint.Stop();Reset(null,false);}
}
