using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Microsoft.Web.WebView2.Core;

// Screen or window capture starts only after a visible, explicit source choice.
// A borderless WGC session is requested only with OS consent. A visible live
// status and stop command are presented throughout the session.
sealed class NativeScreen : IDisposable {
 [ComImport,Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IDirect3DDxgiInterfaceAccess { void GetInterface(ref Guid iid,out IntPtr result); }

 readonly CoreWebView2 core;
 readonly Action<Action> run;
 readonly Action<object> send;
 readonly Action<NativeScreen,string> ended;
 readonly object gate=new object();
 readonly FrameCadence cadence;
 readonly GameLoad load=new GameLoad();
 public readonly string Id;
 GraphicsCaptureItem item;
 Direct3D11CaptureFramePool pool;
 GraphicsCaptureSession session;
 Windows.Foundation.IAsyncOperation<Windows.Security.Authorization.AppCapabilityAccess.AppCapabilityAccessStatus> permission;
 SourcePicker picker;
 MonitorShare monitor;
 bool consentGranted;
 string selectedDevice;
 IntPtr selectedMonitor;
 System.Drawing.Rectangle selectedBounds;
 bool watchingDisplay;
 volatile bool selectionChanged;
 public bool Entire{get{return selectedMonitor!=IntPtr.Zero;}}
 bool StillSelected(){return !closed&&!selectionChanged&&SourcePicker.SameMonitor(selectedDevice,selectedMonitor,selectedBounds);}
 D3DReadback reader;
 CoreWebView2SharedBuffer ring;
 IntPtr baseptr;
 int width,height,sequence;
 readonly int[] slot=new int[2];
 long next;
 bool resizing;
 volatile bool closed,paused;
 public AppSound SoundSource {get;private set;}
 public bool Running{get{return !closed&&(session!=null||monitor!=null);}}
 public NativeScreen(CoreWebView2 browser,string id,int fps,Action<Action> ui,Action<object> sender,Action<NativeScreen,string> stop){
  core=browser;cadence=new FrameCadence(fps);Id=id;run=ui;send=sender;ended=stop;
 }
 static GraphicsCaptureItem ForWindow(IntPtr hwnd){
  var f=(IGraphicsCaptureItemInterop)System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeMarshal.GetActivationFactory(typeof(GraphicsCaptureItem));
  var iid=new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");IntPtr value;
  f.CreateForWindow(hwnd,ref iid,out value);
  try{return (GraphicsCaptureItem)Marshal.GetObjectForIUnknown(value);}finally{Marshal.Release(value);}
 }
 static GraphicsCaptureItem ForDisplay(IntPtr handle){
  var f=(IGraphicsCaptureItemInterop)System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeMarshal.GetActivationFactory(typeof(GraphicsCaptureItem));
  var iid=new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");IntPtr value;
  f.CreateForMonitor(handle,ref iid,out value);
  try{return (GraphicsCaptureItem)Marshal.GetObjectForIUnknown(value);}finally{Marshal.Release(value);}
 }
 async Task<bool> CanHideBorder(){
  try{
   // The app never alters privacy settings. A denied/unavailable permission
   // leaves the native capture border in place.
   var cap=Windows.Security.Authorization.AppCapabilityAccess.AppCapability.Create("graphicsCaptureWithoutBorder");
   var status=cap.CheckAccess();
   if(status!=Windows.Security.Authorization.AppCapabilityAccess.AppCapabilityAccessStatus.Allowed
#if !VERIFY
    &&status!=Windows.Security.Authorization.AppCapabilityAccess.AppCapabilityAccessStatus.UserPromptRequired
#endif
   )return false;
   var t=new TaskCompletionSource<bool>();
   permission=GraphicsCaptureAccess.RequestAccessAsync(GraphicsCaptureAccessKind.Borderless);
   permission.Completed=(op,state)=>{
    try{t.TrySetResult(state==Windows.Foundation.AsyncStatus.Completed&&op.GetResults()==Windows.Security.Authorization.AppCapabilityAccess.AppCapabilityAccessStatus.Allowed);}
    catch{t.TrySetResult(false);}
   };
   bool allowed=await t.Task;permission=null;return allowed;
  }catch{return false;}
 }
 public async Task Begin(IntPtr owner,bool monitorFirst){
  try{
   IntPtr selected=IntPtr.Zero;int pid=0;
#if VERIFY
   if(Environment.GetEnvironmentVariable("TP_LAB_NATIVE")=="1")item=MakeTestWindow();
   else
#endif
   {
    string device="";
    using(var form=picker=new SourcePicker(monitorFirst)){
     var host=System.Windows.Forms.Form.FromHandle(owner);
     if(host==null||!host.Visible||host.IsDisposed){ended(this,"cancel");return;}
     var answer=form.ShowDialog(host);
     picker=null;
     if(closed)return;
     if(answer!=System.Windows.Forms.DialogResult.OK){ended(this,"cancel");return;}
     selected=form.SelectedWindow;pid=form.SelectedPid;device=form.SelectedDisplay;
     selectedDevice=device;selectedMonitor=form.SelectedMonitor;selectedBounds=form.SelectedBounds;
    }
    if(!string.IsNullOrEmpty(device)){
     if(selected!=IntPtr.Zero)throw new InvalidOperationException();
     if(await BeginMonitor(device))return;
     if(!StillSelected()){if(!closed)ended(this,"display-ended");return;}
     if(!GraphicsCaptureSession.IsSupported()){ended(this,"display-unsupported");return;}
     item=ForDisplay(selectedMonitor);
    }else{
     if(!GraphicsCaptureSession.IsSupported()){ended(this,"unsupported");return;}
     using(var me=System.Diagnostics.Process.GetCurrentProcess()){
      if(selected==IntPtr.Zero||pid<=0||pid==me.Id||!WindowSupport.IsWindowVisible(selected)||WindowSupport.ProcessId(selected)!=pid)
       throw new InvalidOperationException("Source closed");
     }
     item=ForWindow(selected);
    }
   }
   if(closed)return;
   consentGranted=await CanHideBorder();
   if(closed)return;
   if(Entire&&!StillSelected()){ended(this,"display-ended");return;}
   if(selected!=IntPtr.Zero&&(!WindowSupport.IsWindowVisible(selected)||WindowSupport.ProcessId(selected)!=pid)){ended(this,"closed");return;}
   if(item==null){ended(this,"cancel");return;}
   item.Closed+=ItemClosed;
   reader=new D3DReadback();
   Allocate(item.Size);
   pool=Direct3D11CaptureFramePool.CreateFreeThreaded(reader.Device,DirectXPixelFormat.B8G8R8A8UIntNormalized,2,item.Size);
   pool.FrameArrived+=FrameArrived;
   session=pool.CreateCaptureSession(item);
   if(!Entire)try{SoundSource=selected==IntPtr.Zero?AppSound.Match(item.DisplayName):AppSound.Selected(selected,pid);}catch{}
   bool hidden=false;
   if(consentGranted)try{session.IsBorderRequired=false;hidden=!session.IsBorderRequired;}catch{}
#if VERIFY
   if(sample!=null)System.IO.File.WriteAllText("title-check.log",(item.DisplayName==sample.Text?"Matched":"Different")+" consent="+consentGranted+" sessionBorderless="+hidden);
#endif
   session.StartCapture();
   send(new{capture="started",id=Id,entire=Entire,borderless=hidden,compatibility=Entire,appName=SoundSource==null?"":SoundSource.Name});
  }catch(Exception ex){Failure(ex);}
 }
 // A retry is allowed only before the first submitted frame, on the exact
 // output the user confirmed. Never move an active share to another output.
 async Task<bool> BeginMonitor(string device){
  watchingDisplay=true;
  Microsoft.Win32.SystemEvents.DisplaySettingsChanged+=Changed;
  Microsoft.Win32.SystemEvents.SessionSwitch+=Switch;
  for(int attempt=0;attempt<2;attempt++){
   if(attempt>0)await Task.Delay(320);
   if(!StillSelected())return false;
   var first=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
   try{
    var src=monitor=new MonitorShare(device,selectedMonitor,selectedBounds);
    Allocate(new SizeInt32{Width=src.Width,Height=src.Height});
    src.Begin(cadence,(m,tex)=>MonitorFrame(m,tex,first),e=>{
     if(!first.TrySetResult(false))run(()=>{if(!closed&&monitor==src&&sequence>0)ended(this,"display-ended");});
    });
    using(var timeout=new CancellationTokenSource(2200))
    using(timeout.Token.Register(()=>{lock(gate)first.TrySetResult(false);})){
     if(await first.Task)return true;
    }
   }catch(Exception ex){
#if VERIFY
    System.IO.File.AppendAllText("monitor-check.log","Open "+attempt+" "+ex.HResult.ToString("X8")+Environment.NewLine);
#else
    if(ex is OutOfMemoryException)throw;
#endif
   }
   if(closed)return true;
   var old=monitor;monitor=null;
   if(old!=null)old.Dispose();
   if(sequence!=0||selectionChanged){ended(this,"display-ended");return true;}
  }
  return false;
 }
 void InvalidateSelection(){selectionChanged=true;run(()=>{if(!closed)ended(this,"display-ended");});}
 void Changed(object sender,EventArgs e){InvalidateSelection();}
 void Switch(object sender,Microsoft.Win32.SessionSwitchEventArgs e){
  if(e.Reason==Microsoft.Win32.SessionSwitchReason.SessionLock||e.Reason==Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect||
     e.Reason==Microsoft.Win32.SessionSwitchReason.RemoteDisconnect)InvalidateSelection();
 }
 void MonitorFrame(MonitorShare src,IntPtr texture,TaskCompletionSource<bool> first){
  lock(gate){
   if(closed||paused||selectionChanged||monitor!=src||(sequence==0&&first.Task.IsCompleted))return;
   int i=slot[0]==0?0:slot[1]==0?1:-1;
   if(i<0)return;
   src.Read(texture,IntPtr.Add(baseptr,i*width*height*4));
   Submit(i);
   if(sequence==1)first.TrySetResult(true);
  }
 }
 void Submit(int index){
  int n=++sequence;
#if VERIFY
  if(sample!=null&&(n==24||n==180)){
   var target=IntPtr.Add(baseptr,(index*width*height+width*12+width/3)*4);
   System.IO.File.AppendAllText("pattern-color.log",n+" "+width+" "+Marshal.ReadInt32(target).ToString("X8")+Environment.NewLine);
  }
#endif
  slot[index]=n;
  run(()=>{if(!closed&&!paused&&!selectionChanged&&slot[index]==n){
    if(n==1&&monitor!=null)send(new{capture="started",id=Id,entire=true,borderless=true,appName=""});
    send(new{capture="frame",id=Id,index=index,n=n});
   }
   else if(slot[index]==n)Seen(n);});
 }
 void Failure(Exception e){
#if VERIFY
  System.IO.File.AppendAllText("capture-exception.log",e.ToString()+Environment.NewLine);
#endif
  if(!closed)ended(this,e is NotSupportedException?"size":Entire?"display-failed":"failed");
 }
 void ItemClosed(GraphicsCaptureItem sender,object e){run(()=>ended(this,"closed"));}
 void Allocate(SizeInt32 size){
  int w=size.Width,h=size.Height;
  if(w<2||h<2||w>8192||h>8192||(long)w*h>17100000)throw new NotSupportedException();
  if(ring!=null){ring.Dispose();ring=null;}
  width=w;height=h;
  ring=core.Environment.CreateSharedBuffer((ulong)(w*h*8));
  baseptr=ring.Buffer;
  slot[0]=slot[1]=0;
  // Only the locally mapped panel can read this double buffer.
  core.PostSharedBufferToScript(ring,CoreWebView2SharedBufferAccess.ReadOnly,
   "{\"id\":\""+Id+"\",\"w\":"+w+",\"h\":"+h+",\"angle\":"+(monitor==null?0:monitor.Angle)+"}");
 }
 void Resize(SizeInt32 size){
  if(closed)return;
  try{
   lock(gate){Allocate(size);}
   pool.Recreate(reader.Device,DirectXPixelFormat.B8G8R8A8UIntNormalized,2,size);
   lock(gate){resizing=false;next=0;}
  }catch(Exception e){Failure(e);}
 }
 public void Seen(int n){
  lock(gate){for(int i=0;i<2;++i)if(slot[i]==n)slot[i]=0;}
 }
 public void Pause(bool value){
  lock(gate){
   paused=value;load.Reset();next=0;
   if(monitor!=null){monitor.Paused=value;monitor.Wake();}
  }
 }
 public bool ReadLoad(){return Running&&!paused&&load.Sample();}
 public void Limit(int fps){
  lock(gate){
   if(!Running||paused||!cadence.Limit(fps))return;
   next=0;
   if(monitor!=null)monitor.Wake();
  }
 }
 void FrameArrived(Direct3D11CaptureFramePool sender,object e){
  try{
   lock(gate){
    if(closed||resizing||selectionChanged)return;
    using(var frame=sender.TryGetNextFrame()){
     if(frame==null||paused)return;
     SizeInt32 size=frame.ContentSize;
     if(size.Width<2||size.Height<2)return;
     if(width!=size.Width||height!=size.Height){if(Entire){InvalidateSelection();return;}resizing=true;run(()=>Resize(size));return;}
     int i=slot[0]==0?0:slot[1]==0?1:-1;
     long now=Stopwatch.GetTimestamp();
     if(i<0||!cadence.Due(now,ref next))return;
     IntPtr texture=IntPtr.Zero;
     try{
      var iid=typeofTexture;
      ((IDirect3DDxgiInterfaceAccess)(object)frame.Surface).GetInterface(ref iid,out texture);
      if(!reader.Read(texture,width,height,IntPtr.Add(baseptr,i*width*height*4)))return;
     }finally{if(texture!=IntPtr.Zero)Marshal.Release(texture);}
     Submit(i);
    }
   }
  }catch(Exception ex){if(!closed)run(()=>Failure(ex));}
 }
 static readonly Guid typeofTexture=new Guid("6F15AAF2-D208-4E89-9AB4-489535D34F9C");
 public void Dispose(){
  if(closed)return;
  closed=true;
  try{if(picker!=null&&!picker.IsDisposed)picker.Close();}catch{}
  try{if(permission!=null)permission.Cancel();}catch{}
  if(watchingDisplay){
   try{Microsoft.Win32.SystemEvents.DisplaySettingsChanged-=Changed;Microsoft.Win32.SystemEvents.SessionSwitch-=Switch;}catch{}
  }
  if(monitor!=null){
   try{monitor.Dispose();}catch{}monitor=null;
  }
  try{if(item!=null)item.Closed-=ItemClosed;}catch{}
  try{if(pool!=null)pool.FrameArrived-=FrameArrived;}catch{}
  lock(gate){baseptr=IntPtr.Zero;}
  try{if(session!=null)session.Dispose();}catch{}
  try{if(pool!=null)pool.Dispose();}catch{}
  try{if(reader!=null)reader.Dispose();}catch{}
  try{if(ring!=null)ring.Dispose();}catch{}
  item=null;session=null;pool=null;reader=null;ring=null;
#if VERIFY
  if(sampleTimer!=null)sampleTimer.Dispose();
  if(sample!=null)sample.Dispose();
#endif
 }
 [ComImport,Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IGraphicsCaptureItemInterop {
  void CreateForWindow(IntPtr h,ref Guid iid,out IntPtr o);
  void CreateForMonitor(IntPtr h,ref Guid iid,out IntPtr o);
 }
#if VERIFY
 System.Windows.Forms.Form sample;
 System.Windows.Forms.Timer sampleTimer;
 sealed class LabWindow:System.Windows.Forms.Form{
  protected override bool ShowWithoutActivation{get{return true;}}
  public LabWindow(){DoubleBuffered=true;}
 }
 [DllImport("user32.dll")]static extern bool SetWindowPos(IntPtr h,IntPtr z,int x,int y,int w,int height,uint flags);
 GraphicsCaptureItem MakeTestWindow(){
  // Lab builds can only create a capture item from this test pattern's own HWND.
  sample=new LabWindow{Text="同屏 · 本机测试图案",ShowInTaskbar=false,FormBorderStyle=System.Windows.Forms.FormBorderStyle.None,
   StartPosition=System.Windows.Forms.FormStartPosition.Manual,Location=new System.Drawing.Point(-25000,-25000),
   Size=new System.Drawing.Size(1920,1080),BackColor=System.Drawing.Color.FromArgb(13,36,90)};
  int pos=0;
  sample.Paint+=(o,e)=>{
   e.Graphics.FillRectangle(System.Drawing.Brushes.MediumSpringGreen,pos,80,200,sample.Height-160);
   e.Graphics.FillRectangle(System.Drawing.Brushes.Orange,0,0,sample.Width,64);
   e.Graphics.FillRectangle(System.Drawing.Brushes.LightSkyBlue,0,sample.Height-64,sample.Width,64);
  };
  sample.Show();
  var bounds=System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
  if(Array.IndexOf(Environment.GetCommandLineArgs(),"only-pattern")<0||Environment.GetEnvironmentVariable("TP_LAB_BACK")=="1"){
   SetWindowPos(sample.Handle,new IntPtr(1),bounds.X+8,bounds.Y+8,1920,1080,0x0010);
  }else{
   foreach(var scr in System.Windows.Forms.Screen.AllScreens)if(scr.Bounds.Right>bounds.Right)bounds=scr.Bounds;
   SetWindowPos(sample.Handle,new IntPtr(1),bounds.Right-2,bounds.Bottom-2,1920,1080,0x0010);
  }
  sampleTimer=new System.Windows.Forms.Timer{Interval=8};
  sampleTimer.Tick+=(o,e)=>{pos=(pos+10)%sample.Width;sample.Invalidate();};sampleTimer.Start();
  return ForWindow(sample.Handle);
 }
 public void TestResize(){if(sample!=null)sample.Size=new System.Drawing.Size(1366,769);}
#endif
}


// Small COM bindings for our own D3D11 device and staging texture. Use the
// documented ID3D11Device, ID3D11Texture2D and ID3D11DeviceContext method order.
sealed class D3DReadback:IDisposable {
 [DllImport("d3d11.dll")]static extern int D3D11CreateDevice(IntPtr adapter,int type,IntPtr module,uint flags,IntPtr levels,uint count,uint sdk,out IntPtr dev,out uint feature,out IntPtr context);
 [DllImport("d3d11.dll")]static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi,out IntPtr device);
 [DllImport("kernel32.dll",EntryPoint="RtlMoveMemory")]static extern void CopyMemory(IntPtr dst,IntPtr src,UIntPtr size);
 [StructLayout(LayoutKind.Sequential)]struct Desc{
  public uint Width,Height,Mips,ArraySize,Format,Samples,Quality,Usage,Bind,CPU,Misc;
 }
 [StructLayout(LayoutKind.Sequential)]struct Mapped{public IntPtr ptr;public int pitch,depth;}
 [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate int CreateTexture(IntPtr dev,ref Desc desc,IntPtr data,out IntPtr tex);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate void Describe(IntPtr tex,out Desc desc);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate void Copy(IntPtr context,IntPtr dst,IntPtr src);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate int Map(IntPtr context,IntPtr tex,uint sub,uint kind,uint flags,out Mapped mapped);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate void Unmap(IntPtr context,IntPtr tex,uint sub);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate void ContextAction(IntPtr context);
 static T Method<T>(IntPtr p,int index)where T:class{
  return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(p),index*IntPtr.Size),typeof(T));
 }
 IntPtr dev,ctx,stage;
 int w,h;
 public IDirect3DDevice Device;
 CreateTexture create;Copy copy;Map map;Unmap unmap;
 public IntPtr NativeDevice{get{return dev;}}
 public D3DReadback():this(IntPtr.Zero){}
 public D3DReadback(IntPtr adapter){
  IntPtr dxgi=IntPtr.Zero,interop=IntPtr.Zero;
  try{
   uint level;
   if(adapter!=IntPtr.Zero)
    Marshal.ThrowExceptionForHR(D3D11CreateDevice(adapter,0,IntPtr.Zero,32,IntPtr.Zero,0,7,out dev,out level,out ctx));
   else if(D3D11CreateDevice(IntPtr.Zero,1,IntPtr.Zero,32,IntPtr.Zero,0,7,out dev,out level,out ctx)<0)
    Marshal.ThrowExceptionForHR(D3D11CreateDevice(IntPtr.Zero,5,IntPtr.Zero,32,IntPtr.Zero,0,7,out dev,out level,out ctx));
   if(adapter==IntPtr.Zero){
   var iid=new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
   Marshal.ThrowExceptionForHR(Marshal.QueryInterface(dev,ref iid,out dxgi));
   Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi,out interop));
   Device=(IDirect3DDevice)Marshal.GetObjectForIUnknown(interop);
   }
   create=Method<CreateTexture>(dev,5);copy=Method<Copy>(ctx,47);map=Method<Map>(ctx,14);unmap=Method<Unmap>(ctx,15);
  }catch{Dispose();throw;}
  finally{Release(ref dxgi);Release(ref interop);}
 }
 public bool Read(IntPtr source,int width,int height,IntPtr dst){
  Desc desc;Method<Describe>(source,10)(source,out desc);
  if(desc.Width!=width||desc.Height!=height||desc.Format!=87||desc.Samples!=1||desc.Mips!=1||desc.ArraySize!=1)return false;
  if(stage==IntPtr.Zero||w!=width||h!=height){
   Release(ref stage);desc.Usage=3;desc.Bind=0;desc.CPU=0x20000;desc.Misc=0;
   Marshal.ThrowExceptionForHR(create(dev,ref desc,IntPtr.Zero,out stage));w=width;h=height;
  }
  copy(ctx,stage,source);
  Mapped m;Marshal.ThrowExceptionForHR(map(ctx,stage,0,1,0,out m));
  try{
   int line=w*4;
   if(m.ptr==IntPtr.Zero||m.pitch<line)return false;
   if(m.pitch==line)CopyMemory(dst,m.ptr,(UIntPtr)(line*h));
   else for(int i=0;i<h;i++)CopyMemory(IntPtr.Add(dst,i*line),IntPtr.Add(m.ptr,i*m.pitch),(UIntPtr)line);
   return true;
  }finally{unmap(ctx,stage,0);}
 }
 static void Release(ref IntPtr v){if(v!=IntPtr.Zero){Marshal.Release(v);v=IntPtr.Zero;}}
 public void Dispose(){
  Release(ref stage);
  // Flush only on desktop-duplication teardown, never in the frame loop.
  if(Device==null&&ctx!=IntPtr.Zero){
   Method<ContextAction>(ctx,110)(ctx); // ClearState
   Method<ContextAction>(ctx,111)(ctx); // Flush
  }
  if(Device!=null)try{Device.Dispose();}catch{}
  Device=null;Release(ref ctx);Release(ref dev);
 }
}

