using System;
using System.Drawing;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// DXGI Desktop Duplication is used exclusively after the owner confirms a
// specific display in SourcePicker. It cannot be used to pick another screen
// on failure. Reconfiguration, session switches and lost access stop the share.
sealed class MonitorShare:IDisposable {
 [DllImport("dxgi.dll")]static extern int CreateDXGIFactory1(ref Guid iid,out IntPtr p);
 [DllImport("user32.dll")]static extern IntPtr MonitorFromPoint(Point point,uint flags);
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]struct OutputInfo{
  [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Name;
  public int Left,Top,Right,Bottom,Attached,Rotation;
  public IntPtr Monitor;
 }
 [StructLayout(LayoutKind.Sequential)]struct FrameInfo{
  public long DesktopTime,CursorTime;
  public uint Frames;
  public int Coalesced,Masked;
  public int X,Y,Visible;
  public uint Metadata,ShapeSize;
 }
 [StructLayout(LayoutKind.Sequential)]struct PointerInfo{
  public int Type,Width,Height,Pitch,HotX,HotY;
 }
 [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate int EnumItem(IntPtr p,uint index,out IntPtr result);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate int Describe(IntPtr p,out OutputInfo info);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate int Duplicate(IntPtr p,IntPtr device,out IntPtr stream);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate int Acquire(IntPtr p,uint ms,out FrameInfo info,out IntPtr surface);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate int Done(IntPtr p);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate int PointerData(IntPtr p,int size,[Out]byte[] data,out int used,out PointerInfo desc);
 static T Method<T>(IntPtr p,int index)where T:class{
  return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(p),index*IntPtr.Size),typeof(T));
 }
 static void Release(ref IntPtr p){if(p!=IntPtr.Zero){Marshal.Release(p);p=IntPtr.Zero;}}
 const int NotFound=unchecked((int)0x887A0002),WaitTimeout=unchecked((int)0x887A0027);
 static readonly Guid FactoryId=new Guid("770AAE78-F26F-4DBA-A829-253C83D1B387");
 static readonly Guid Output1Id=new Guid("00CDDEA8-939B-4B83-A340-A685226666CC");
 static readonly Guid TexId=new Guid("6F15AAF2-D208-4E89-9AB4-489535D34F9C");
 IntPtr stream;
 D3DReadback reader;
 Acquire acquire;Done done;PointerData pointerData;
 byte[] shape=new byte[0],line=new byte[0];
 int cursorX,cursorY;bool visible;
 PointerInfo pointer;
 public int Width{get;private set;}public int Height{get;private set;}
 public int Angle{get;private set;}
 public string DeviceName{get;private set;}
 Rectangle rectangle;
 IntPtr handle;
 readonly ManualResetEvent stop=new ManualResetEvent(false);
 readonly AutoResetEvent wake=new AutoResetEvent(false);
 public void Wake(){if(!disposed)wake.Set();}
 bool disposed;
 Thread thread;
 public volatile bool Paused;
 public MonitorShare(string name,IntPtr selected,Rectangle bounds){
  // Use the same current Win32 enumeration as the picker. A cached WinForms
  // screen list can be stale after a display mode change or a previous share.
  if(!SourcePicker.SameMonitor(name,selected,bounds))throw new InvalidOperationException("Display changed");
  DeviceName=name;rectangle=bounds;handle=selected;
  IntPtr factory=IntPtr.Zero;
  try{
   Guid iid=FactoryId;
   Marshal.ThrowExceptionForHR(CreateDXGIFactory1(ref iid,out factory));
   var enumerate=Method<EnumItem>(factory,12);
   for(uint i=0;i<32;++i){
    IntPtr adapter=IntPtr.Zero;
    try{
     int hr=enumerate(factory,i,out adapter);
     if(hr==NotFound)break;
     Marshal.ThrowExceptionForHR(hr);
     var outputs=Method<EnumItem>(adapter,7);
     for(uint j=0;j<32;++j){
      IntPtr output=IntPtr.Zero;
      try{
       hr=outputs(adapter,j,out output);if(hr==NotFound)break;
       Marshal.ThrowExceptionForHR(hr);
       OutputInfo desc;
       if(Method<Describe>(output,7)(output,out desc)<0||desc.Attached==0||desc.Monitor!=handle||
        !string.Equals(DeviceName,desc.Name,StringComparison.OrdinalIgnoreCase)||
        Rectangle.FromLTRB(desc.Left,desc.Top,desc.Right,desc.Bottom)!=rectangle)continue;
       Angle=desc.Rotation==2?90:desc.Rotation==3?180:desc.Rotation==4?270:0;
       Width=Angle%180==0?rectangle.Width:rectangle.Height;
       Height=Angle%180==0?rectangle.Height:rectangle.Width;
       if(Width<2||Height<2||Width>8192||Height>8192||(long)Width*Height>17100000)throw new NotSupportedException();
       Open(output,adapter);return;
      }finally{Release(ref output);}
     }
    }finally{Release(ref adapter);}
   }
   throw new NotSupportedException("Display unavailable");
  }catch{Dispose();throw;}
  finally{Release(ref factory);}
 }
 void Open(IntPtr output,IntPtr adapter){
  IntPtr p=IntPtr.Zero;
  try{
   var guid=Output1Id;
   Marshal.ThrowExceptionForHR(Marshal.QueryInterface(output,ref guid,out p));
   reader=new D3DReadback(adapter);
   Marshal.ThrowExceptionForHR(Method<Duplicate>(p,22)(p,reader.NativeDevice,out stream));
   acquire=Method<Acquire>(stream,8);done=Method<Done>(stream,14);pointerData=Method<PointerData>(stream,11);
  }finally{Release(ref p);}
 }
 public void Begin(int fps,Action<MonitorShare,IntPtr> frame,Action<Exception> error){
  Begin(new FrameCadence(fps),frame,error);
 }
 public void Begin(FrameCadence cadence,Action<MonitorShare,IntPtr> frame,Action<Exception> error){
  if(thread!=null||disposed)throw new InvalidOperationException();
  thread=new Thread(delegate(){
   try{
    long next=0,checkedAt=0;
    var signals=new WaitHandle[]{stop,wake};
    while(!stop.WaitOne(0)){
     if(Paused){if(WaitHandle.WaitAny(signals,100)==0)break;next=0;continue;}
     long time=Stopwatch.GetTimestamp();
     if(time>=checkedAt){
      if(handle!=MonitorFromPoint(new Point(rectangle.X+2,rectangle.Y+2),0))throw new InvalidOperationException("Display changed");
      checkedAt=time+Stopwatch.Frequency/2;
     }
     long wait=next-time;
     if(wait>0){
      int ms=(int)(wait*1000/Stopwatch.Frequency);
      if(ms>0){
       int state=WaitHandle.WaitAny(signals,ms);
       if(state==0)break;
       if(state==1){next=0;continue;}
      }
     }
     IntPtr surf=IntPtr.Zero,tex=IntPtr.Zero;
     FrameInfo info;
     int hr=acquire(stream,75,out info,out surf);
     if(hr==WaitTimeout)continue;
     Marshal.ThrowExceptionForHR(hr);
     try{
      if(stop.WaitOne(0)||Paused)continue;
      if(surf==IntPtr.Zero)throw new InvalidOperationException();
      if(info.CursorTime>0){visible=info.Visible!=0;cursorX=info.X;cursorY=info.Y;}
      if(info.ShapeSize>0){
       if(info.ShapeSize>1048576){shape=new byte[0];visible=false;}
       else{
        int used;shape=new byte[(int)info.ShapeSize];
        if(pointerData(stream,shape.Length,shape,out used,out pointer)<0||used>shape.Length||used<=0)shape=new byte[0];
       }
      }
      var iid=TexId;Marshal.ThrowExceptionForHR(Marshal.QueryInterface(surf,ref iid,out tex));
      long now=Stopwatch.GetTimestamp(),step=cadence.Step;
      next=step>=Stopwatch.Frequency/2?now+step:Math.Max(now+step*2/3,next+step);
      frame(this,tex);
     }finally{Release(ref tex);Release(ref surf);Marshal.ThrowExceptionForHR(done(stream));}
    }
   }catch(Exception e){if(!stop.WaitOne(0))error(e);}
  });
  thread.Name="同屏 · 桌面采集";thread.IsBackground=true;thread.SetApartmentState(ApartmentState.MTA);thread.Start();
 }
 public void Read(IntPtr texture,IntPtr destination){
  if(!reader.Read(texture,Width,Height,destination))throw new InvalidOperationException("Display mode changed");
  if(visible&&shape.Length!=0&&Angle==0)AddPointer(destination);
 }
 void AddPointer(IntPtr image){
  int x=cursorX,y=cursorY,w=pointer.Width,h=pointer.Height,pitch=pointer.Pitch,t=pointer.Type;
  if((t!=1&&t!=2&&t!=4)||w<=0||h<=0||w>1024||h>2048||pitch<=0||pitch>16384||
   (long)h*pitch>shape.Length||pitch<(t==1?(w+7)/8:w*4))return;
  if(t==1)h/=2;
  if(x<=-w||y<=-h||x>=Width||y>=Height)return;
  int x0=Math.Max(0,-x),end=Math.Min(w,Width-x),size=(end-x0)*4;
  if(size<=0)return;
  if(line.Length<size)line=new byte[size];
  for(int row=Math.Max(0,-y);row<Math.Min(h,Height-y);row++){
   var offset=IntPtr.Add(image,((y+row)*Width+x+x0)*4);
   Marshal.Copy(offset,line,0,size);
   for(int col=x0;col<end;col++){
    int left=4*(col-x0),src=row*pitch;
    if(t==1){
     int at=src+(col>>3),mask=128>>(col&7),and=(shape[at]&mask)!=0?255:0,xor=(shape[at+h*pitch]&mask)!=0?255:0;
     for(int c=0;c<3;c++)line[left+c]=(byte)((line[left+c]&and)^xor);
    }else{
     src+=col*4;int a=shape[src+3];
     for(int c=0;c<3;c++){
      int from=shape[src+c],to=line[left+c];
      line[left+c]=(byte)(t==4?(a==0?from:(from^to)):((from*a+to*(255-a)+127)/255));
     }
    }
    line[left+3]=255;
   }
   Marshal.Copy(line,0,offset,size);
  }
 }
 public void Dispose(){
  if(disposed)return;
  disposed=true;stop.Set();wake.Set();
  if(thread!=null&&thread.IsAlive&&thread!=Thread.CurrentThread)thread.Join();
  try{Release(ref stream);}
  finally{
   try{if(reader!=null)reader.Dispose();}
   finally{reader=null;wake.Dispose();stop.Dispose();}
  }
 }
}
