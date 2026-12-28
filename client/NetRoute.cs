using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Management;
using Microsoft.Win32;

internal sealed class PortRoute {
 public int Index;
 public string Name, Id;
 public IPAddress V4, V6;
 public bool ResolverRisk;
 public bool Strict;
 public long RouteBlocks;
 // GetBestInterfaceEx consults the local OS routing table without sending a probe.
 public bool Allows(IPAddress ip){
  if(!Strict)return true;
  if(ip!=null&&Index>0&&Has(ip.AddressFamily)&&RouteMonitor.Best(ip)==Index)return true;
  Interlocked.Increment(ref RouteBlocks);
  return false;
 }
 public string BindTest(){
  var rows=new List<string>();
  foreach(var f in new[]{AddressFamily.InterNetwork,AddressFamily.InterNetworkV6}){
   if(!Has(f))continue;
   var name=f==AddressFamily.InterNetwork?"IPv4":"IPv6";
   try{
    using(var udp=Open(f,SocketType.Dgram))
    using(var tcp=Open(f,SocketType.Stream))rows.Add(name+" 绑定成功");
   }catch{rows.Add(name+" 绑定失败");}
  }
  return rows.Count==0?"没有可用地址。":string.Join("，",rows)+"。仅本机测试，未向外发送数据。";
 }
 public string ResolverStamp="";
 public string Label {get{return Name;}}
 public string Token {get{return Id+"@"+Index+"@"+V4+"@"+V6+"@"+ResolverStamp;}}
 public bool Has(AddressFamily f){return f==AddressFamily.InterNetwork?V4!=null:f==AddressFamily.InterNetworkV6&&V6!=null;}
 public Socket Open(AddressFamily f,SocketType type){
  bool six=f==AddressFamily.InterNetworkV6;
  if(Index<1||!Has(f))throw new IOException("Missing IPv4/IPv6 on selected interface");
  var s=new Socket(f,type,type==SocketType.Stream?ProtocolType.Tcp:ProtocolType.Udp);
  try{
   var level=six?SocketOptionLevel.IPv6:SocketOptionLevel.IP;
   int selected=six?Index:IPAddress.HostToNetworkOrder(Index);
   // Winsock IP_UNICAST_IF uses network order, IPV6_UNICAST_IF uses host order.
   s.SetSocketOption(level,(SocketOptionName)31,selected);
   int actual=(int)s.GetSocketOption(level,(SocketOptionName)31);
   if(actual!=Index&&actual!=selected)throw new IOException("Interface not selected");
   if(six)s.SetSocketOption(SocketOptionLevel.IPv6,SocketOptionName.IPv6Only,1);
   var address=six?V6:V4;
   s.Bind(new IPEndPoint(address,0));
   if(!((IPEndPoint)s.LocalEndPoint).Address.Equals(address))throw new IOException("Cannot bind to requested address");
   if(type==SocketType.Stream)s.NoDelay=true;
   return s;
  }catch{s.Dispose();throw;}
 }
 public static bool InternetEndpoint(IPAddress a){
  if(a.IsIPv4MappedToIPv6)a=a.MapToIPv4();
  if(IPAddress.IsLoopback(a))return false;
  var b=a.GetAddressBytes();
  if(b.Length==16)return (b[0]&0xe0)==0x20&&!a.IsIPv6LinkLocal&&!a.IsIPv6Multicast;
  return b[0]!=0&&b[0]!=10&&b[0]!=127&&b[0]<224&&!(b[0]==192&&b[1]==168)&&
   !(b[0]==172&&b[1]>=16&&b[1]<32)&&!(b[0]==100&&b[1]>=64&&b[1]<128)&&
   !(b[0]==169&&b[1]==254)&&!(b[0]==198&&(b[1]==18||b[1]==19));
 }
}
internal class RouteState{
 public List<PortRoute> Cards=new List<PortRoute>();
 public PortRoute Card;
 public int Excluded;
 public bool Strict;
 public string RouteLabel(bool six){
  if(Card==null)return "未确认";
  if(six?Card.V6==null:Card.V4==null)return "无地址";
  int best=six?Best6:Best4;
  if((best>0&&best!=Card.Index)||(!six&&Other4>0&&Other4!=Card.Index))return "其他网卡";
  if(best<=0||(!six&&Other4<=0))return "未确认";
  return "一致";
 }
 public bool Proxy,WindowsProxy,EnvironmentProxy,Uu,UuService,UnknownDriver,Tunnel,TunAdapter,VirtualExit,NoRoute,Mixed,Manual,Missing,Forced,BadCheck;
 public readonly SortedSet<string> Programs=new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
 // All verified physical interfaces use the native transport, even on a single
 // adapter. A failed bind must never change the route policy.
 public bool Bound {get{return Card!=null;}}
 public int Best4=-1,Best6=-1,Other4=-1;
 public string Labels {get{return string.Join("、",Programs.OrderBy(v=>v=="PIEPRO"?0:1));}}
 public string Signature {get{return string.Join("|",new object[]{Card!=null?Card.Token:"none",Strict,Bound,Tunnel,TunAdapter,VirtualExit,NoRoute,Proxy,WindowsProxy,EnvironmentProxy,BadCheck,Missing,Uu,UuService,UnknownDriver,Labels,Best4,Best6,Other4,Mixed,Manual});}}
 public string Warning {
  get{
   var parts=new List<string>();
   if(Missing)parts.Add("指定网卡已断开");
   else if(Card==null)parts.Add("未找到可确认的物理网卡");
   if(BadCheck)parts.Add("网络检查未完成");
   if(Programs.Count!=0)parts.Add("检测到 "+Labels);
   if(VirtualExit)parts.Add("部分网络出口不在物理网卡上");
   if(TunAdapter)parts.Add("TUN 或 VPN 网卡在线");
   else if(Tunnel&&!VirtualExit&&!NoRoute)parts.Add("有虚拟网卡在线");
   if(NoRoute)parts.Add("无法确认默认出口");
   if(Card!=null&&Card.ResolverRisk)parts.Add("网卡使用本机代理 DNS");
   if(UnknownDriver)parts.Add("检测到加速器或 VPN 程序");
   if(Uu)parts.Add("UU 客户端正在运行");
   else if(UuService)parts.Add("UU 后台服务在运行，未发现 UU 客户端");
   if(Proxy&&parts.Count==0)parts.Add(WindowsProxy?"系统代理已开启":"存在应用代理设置");
   return string.Join("，",parts);
  }
 }
 public string HelpBlock {
  get{
   string why=Warning;
   if(why!="")return why;
   if(Mixed&&!Manual)return "有多个网络出口，请手动选择连接北京服务器的网卡";
   return "";
  }
 }
}
internal sealed class RouteMonitor {
 [DllImport("iphlpapi.dll",ExactSpelling=true)]static extern int GetBestInterfaceEx(byte[] addr,out int index);
 [StructLayout(LayoutKind.Sequential)]struct ProxyInfo{public int type;public IntPtr proxy,bypass;}
 [DllImport("winhttp.dll")]static extern bool WinHttpGetDefaultProxyConfiguration(out ProxyInfo info);
 [DllImport("kernel32.dll")]static extern IntPtr GlobalFree(IntPtr p);
 static readonly Regex accelerator=new Regex(@"(leigod|leishen|雷神|加速器|vpn|verykuai|proxifier|hiddify|tailscale|zerotier|wireguard|shadowsocks|qiyou|奇游|迅游|xunyou|biubiu|booster|gearup|watttoolkit|steam\+\+|netspeed|speedin|wintun|tun2socks|shadowrocket|flclash|hysteria|astrill|windscribe|exitlag|mudfish|薄荷|迅猛兔|鲜牛|奇妙加速|netch|socks5|warp-svc|gameaccelerator|dogfight|jiasu|flashcat|tap-windows|tap-win32|easyconnect|anyconnect|openconnect|surge)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
 static readonly Regex virtualName=new Regex(@"(?:Virtual|Tunnel|WireGuard|Wintun|TAP[- ]|TUN[- ]|^TUN$|VPN|Clash|Mihomo|PIEPRO|Hyper-V|VMware|VirtualBox|Tailscale|ZeroTier|加速器|虚拟|AnyConnect|EasyConnect|PPP)",RegexOptions.IgnoreCase);
 static readonly Regex tunnelName=new Regex(@"(?:Tunnel|WireGuard|Wintun|TAP[- ]|(?:^|[ _-])TUN(?:$|[ _-])|VPN|Clash|Mihomo|sing.box|PIEPRO|Tailscale|ZeroTier|AnyConnect|EasyConnect)",RegexOptions.IgnoreCase);
 static readonly Regex pie=new Regex(@"(?:^|[^a-z])pie[ _-]*pro(?:$|[^a-z]|service|helper)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
 static readonly Regex serviceUU=new Regex(@"(?:^|netease[ _-]*|网易[ _-]*)uu[ _-]*(?:service|svc|加速器服务|网游加速器服务)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
 static readonly Regex clientUU=new Regex(@"^(?:(?:netease|网易)[ _-]*)?uu(?:$|[ ._-]|加速器|网游加速器|gamebooster|booster|client|app|tray)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
 // Match product labels, never read command lines or tunnel configuration.
 internal static void Classify(RouteState r,string name,bool service=false){
  if(string.IsNullOrWhiteSpace(name))return;
  string n=name.Trim().ToLowerInvariant();
  if(serviceUU.IsMatch(n)){r.UuService=true;return;}
  if(clientUU.IsMatch(n)){if(service)r.UuService=true;else r.Uu=true;return;}
  bool identified=false;
  if(pie.IsMatch(n)){r.Programs.Add("PIEPRO");identified=true;}
  if(n.Contains("maxxcore")){r.Programs.Add("MaxxCore");identified=true;}
  if(n.Contains("clash")){r.Programs.Add("Clash");identified=true;}
  if(n.Contains("mihomo")){r.Programs.Add("Mihomo");identified=true;}
  if(n.Contains("v2ray")){r.Programs.Add("V2Ray");identified=true;}
  if(n.Contains("xray")){r.Programs.Add("Xray");identified=true;}
  if(n.Contains("sing-box")||n.Contains("sing_box")||n.Contains("singbox")){r.Programs.Add("sing-box");identified=true;}
  if(!identified&&accelerator.IsMatch(n))r.UnknownDriver=true;
 }
 public static int Best(IPAddress ip){
  try{var s=new IPEndPoint(ip,443).Serialize();var bytes=new byte[s.Size];for(int k=0;k<s.Size;k++)bytes[k]=s[k];
   int i;return GetBestInterfaceEx(bytes,out i)==0?i:-1;
  }catch{return -1;}
 }
 static bool ProxyConfigured(){
  bool proxy=false;
  using(var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings")){
   proxy=key==null||Convert.ToInt32(key.GetValue("ProxyEnable",0))!=0||!string.IsNullOrEmpty(Convert.ToString(key.GetValue("AutoConfigURL")));
  }
  ProxyInfo info;
  if(WinHttpGetDefaultProxyConfiguration(out info)){
   if(info.type==3)proxy=true;
   if(info.proxy!=IntPtr.Zero)GlobalFree(info.proxy);
   if(info.bypass!=IntPtr.Zero)GlobalFree(info.bypass);
  }
  return proxy;
 }
 DateTime lastAdapters=DateTime.MinValue,lastServices=DateTime.MinValue;
 readonly HashSet<string> hardware=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
 internal static bool HardwareBus(string instance){
  return !string.IsNullOrWhiteSpace(instance)&&Regex.IsMatch(instance,@"^(PCI|USB|ACPI|SD|PCMCIA|USB4|SDIO|PCIE)\\",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
 }
 internal static bool VirtualProduct(string text){
  return virtualName.IsMatch(text)||tunnelName.IsMatch(text)||
   Regex.IsMatch(text,@"(?<![a-z0-9])(?:uu(?:[ _-]*(?:game[ _-]*booster|game|p2p|booster|wintun|加速))?|steampp|v2ray|xray|leigod|qiyou|xunyou|radmin|hamachi|npcap|windivert|fortinet|softether|tap0901|exitlag|mudfish|sing[-._ ]?box|tap|maxxcore|nordlynx|warp|openconnect|vethernet)(?![a-z0-9])",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
 }
 string snapshot="";
 RouteState knownService=new RouteState();
 void UpdateAdapters(string current){
  if(snapshot==current&&(DateTime.UtcNow-lastAdapters).TotalSeconds<20)return;
  var found=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  var options=new EnumerationOptions{Timeout=TimeSpan.FromSeconds(3),ReturnImmediately=false};
  using(var q=new ManagementObjectSearcher(@"root\StandardCimv2","SELECT InterfaceIndex,InterfaceGuid,PnPDeviceID,HardwareInterface,Virtual,InterfaceType FROM MSFT_NetAdapter WHERE HardwareInterface=TRUE",options))
  using(var result=q.Get()){
   foreach(ManagementObject i in result)using(i){
    int kind=Convert.ToInt32(i["InterfaceType"]);
    Guid g;
    if((kind==6||kind==71)&&Convert.ToBoolean(i["HardwareInterface"])&&!Convert.ToBoolean(i["Virtual"])&&
       HardwareBus(Convert.ToString(i["PnPDeviceID"]))&&Guid.TryParse(Convert.ToString(i["InterfaceGuid"]),out g))
      found.Add(Convert.ToString(i["InterfaceIndex"])+"@"+g.ToString("D"));
   }
  }
  hardware.Clear();hardware.UnionWith(found);snapshot=current;lastAdapters=DateTime.UtcNow;
 }
 void UpdateServices(){
  if((DateTime.UtcNow-lastServices).TotalSeconds<5)return;
  var found=new RouteState();
  using(var q=new ManagementObjectSearcher("SELECT Name,DisplayName FROM Win32_Service WHERE State='Running'"))
  using(var result=q.Get()){
   foreach(ManagementObject i in result)using(i){
    Classify(found,Convert.ToString(i["Name"]),true);
    Classify(found,Convert.ToString(i["DisplayName"]),true);
   }
  }
  lastServices=DateTime.UtcNow;knownService=found;
 }
 static bool Valid4(IPAddress ip){var a=ip.GetAddressBytes();return a.Length==4&&a[0]!=0&&a[0]!=127&&a[0]<224&&!(a[0]==169&&a[1]==254);}
 static bool HardwareEligible(int ix,NetworkInterface nic,HashSet<string> physical){
  Guid g;
  return ix>0&&Guid.TryParse(nic.Id,out g)&&physical.Contains(ix+"@"+g.ToString("D"))&&!VirtualProduct(nic.Name)&&!VirtualProduct(nic.Description);
 }
 internal static bool ResolverRisk(IPAddress ip){
  if(IPAddress.IsLoopback(ip))return true;
  var b=ip.GetAddressBytes();
  return b.Length==4&&b[0]==198&&(b[1]==18||b[1]==19);
 }
 public static void SelectCard(RouteState r,string preferred,bool force,bool prefer6){
  var normal=r.Cards.FirstOrDefault(c=>c.Index==r.Best4&&c.V4!=null);
  r.Card=string.IsNullOrEmpty(preferred)?normal??r.Cards.Where(c=>c.V4!=null).OrderBy(c=>c.Index).FirstOrDefault():r.Cards.FirstOrDefault(c=>c.V4!=null&&string.Equals(c.Id,preferred,StringComparison.OrdinalIgnoreCase));
  r.Missing=!string.IsNullOrEmpty(preferred)&&r.Card==null;
  r.Forced=force;r.Manual=!string.IsNullOrEmpty(preferred);
  r.NoRoute=r.Best4<=0&&r.Best6<=0;
  int[] exits=new[]{r.Best4,r.Best6,r.Other4}.Where(i=>i>0).Distinct().ToArray();
  r.VirtualExit=exits.Any(ix=>!r.Cards.Any(c=>c.Index==ix));
  r.Tunnel|=r.VirtualExit||r.NoRoute||r.TunAdapter;
  if(r.Card==null)return;
  if(r.Cards.Count>1||exits.Any(ix=>ix!=r.Card.Index))r.Mixed=true;
 }
 public RouteState Scan(string preferred="",bool force=false,bool prefer6=false){
  var r=new RouteState();
  try{
   r.WindowsProxy=ProxyConfigured();
   r.EnvironmentProxy=new[]{"HTTPS_PROXY","ALL_PROXY","HTTP_PROXY"}.Any(s=>!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(s)));
   r.Proxy=r.WindowsProxy||r.EnvironmentProxy;
  }catch{r.BadCheck=true;}
  try{
   // GetBestInterfaceEx reads the OS routing table; these are not network probes.
   r.Best4=Best(IPAddress.Parse(SfuEndpoint.Host));r.Best6=Best(IPAddress.Parse("2606:4700:4700::1111"));
   r.Other4=Best(IPAddress.Parse("208.67.222.222"));
   var active=NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up&&n.NetworkInterfaceType!=NetworkInterfaceType.Loopback).ToArray();
   UpdateAdapters(string.Join("|",active.Select(n=>n.Id)));
   foreach(var nic in active)try{
    var pr=nic.GetIPProperties();
    var ips=pr.UnicastAddresses.Where(u=>u.DuplicateAddressDetectionState==DuplicateAddressDetectionState.Preferred).Select(u=>u.Address).ToArray();
    var v4=ips.FirstOrDefault(Valid4);
    var v6=ips.FirstOrDefault(ip=>ip.AddressFamily==AddressFamily.InterNetworkV6&&PortRoute.InternetEndpoint(ip));
    int ix4=nic.Supports(NetworkInterfaceComponent.IPv4)?pr.GetIPv4Properties().Index:-1;
    int ix6=nic.Supports(NetworkInterfaceComponent.IPv6)?pr.GetIPv6Properties().Index:-1;
    int ix=v4!=null&&ix4>0?ix4:ix6>0?ix6:ix4;
    if(!HardwareEligible(ix,nic,hardware)){
     r.Excluded++;
     if(nic.NetworkInterfaceType==NetworkInterfaceType.Tunnel||tunnelName.IsMatch(nic.Description)||tunnelName.IsMatch(nic.Name))r.TunAdapter=true;
     if(v4!=null||v6!=null||virtualName.IsMatch(nic.Description)||virtualName.IsMatch(nic.Name))r.Tunnel=true;
     continue;
    }
    // The transport has one interface index. Only attach addresses Windows
    // reports on that same adapter, including on IPv6-only systems.
    if(ix4!=ix)v4=null;
    if(ix6!=ix)v6=null;
    if(v4==null)continue;
    if(!pr.GatewayAddresses.Any()&&r.Best4!=ix&&r.Best6!=ix){r.Mixed=true;continue;}
    r.Cards.Add(new PortRoute{Index=ix,Name=nic.Name,Id=nic.Id.ToUpperInvariant(),V4=v4,V6=v6,ResolverRisk=pr.DnsAddresses.Any(ResolverRisk),
      ResolverStamp=string.Join(",",pr.DnsAddresses.Select(ip=>ip.ToString()).OrderBy(s=>s))});
   }catch{r.BadCheck=true;}
  }catch{r.BadCheck=true;}
  SelectCard(r,preferred,force,prefer6);
  try{
   foreach(var p in Process.GetProcesses())using(p){
    try{Classify(r,p.ProcessName);}catch(InvalidOperationException){}catch{r.BadCheck=true;}
   }
   UpdateServices();
   r.Programs.UnionWith(knownService.Programs);
   r.UuService|=knownService.UuService;r.UnknownDriver|=knownService.UnknownDriver;
  }catch{r.BadCheck=true;}
  return r;
 }
}
