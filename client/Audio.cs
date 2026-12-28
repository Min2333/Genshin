using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Diagnostics;

[ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IActivateOp {
 [PreserveSig] int GetActivateResult(out int result, [MarshalAs(UnmanagedType.IUnknown)] out object client);
}
[ComVisible(true), Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ICompletion {
 [PreserveSig] int ActivateCompleted(IActivateOp op);
}
[ComVisible(true), Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAgileObject {}
[StructLayout(LayoutKind.Sequential,Pack=2)]
public struct Wav {
 public ushort format,channels;
 public uint rate,bytes;
 public ushort align,bits,size;
}
[ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAudioClient {
 void Initialize(int mode,uint flags,long duration,long periodicity,ref Wav format,IntPtr guid);
 void GetBufferSize(out uint frames);
 void GetStreamLatency(out long latency);
 void GetCurrentPadding(out uint frames);
 void IsFormatSupported(int mode,IntPtr fmt,IntPtr closest);
 void GetMixFormat(out IntPtr fmt);
 void GetDevicePeriod(out long normal,out long minimum);
 void Start();void Stop();void Reset();void SetEventHandle(IntPtr h);
 void GetService(ref Guid iid,[MarshalAs(UnmanagedType.IUnknown)] out object service);
}
[ComImport,Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ICaptureClient {
 [PreserveSig] int GetBuffer(out IntPtr data,out uint count,out uint flags,IntPtr dev,IntPtr stamp);
 void ReleaseBuffer(uint frames);
 void GetNextPacketSize(out uint frames);
}
[ComVisible(true),ClassInterface(ClassInterfaceType.None)]
public sealed class Loopback : ICompletion, IAgileObject {
 [StructLayout(LayoutKind.Explicit,Size=24)]
 struct Variant {
  [FieldOffset(0)]public ushort type;
  [FieldOffset(8)]public uint length;
  [FieldOffset(16)]public IntPtr ptr;
 }
 [DllImport("Mmdevapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
 static extern int ActivateAudioInterfaceAsync(string device,ref Guid iid,ref Variant param,ICompletion callback,out IActivateOp op);
 readonly AutoResetEvent activated=new AutoResetEvent(false);
 readonly ManualResetEvent finish=new ManualResetEvent(false);
 object audio;
 int hr;
 public int ActivateCompleted(IActivateOp op){
  try{int result;int call=op.GetActivateResult(out result,out audio);hr=call<0?call:result;}
  catch(Exception e){hr=Marshal.GetHRForException(e);}
  finally{activated.Set();}
  return 0;
 }
 public void Stop(){finish.Set();}
 bool includeOnly,probeOnly;
 // Only initialize the capture interface for this process. No Start or samples.
 public void Test(Action<bool> done){
  probeOnly=true;
  using(var me=Process.GetCurrentProcess())
   Begin(me.Id,state=>done(state=="initialized"),packet=>{},true);
 }
 public void Begin(int pid,Action<string> state,Action<string> pcm,bool justApp=false){
  includeOnly=justApp;
  Thread th=new Thread(delegate(){Run(pid,state,pcm);});th.IsBackground=true;th.SetApartmentState(ApartmentState.MTA);th.Start();
 }
 static void Check(int code){if(code<0)Marshal.ThrowExceptionForHR(code);}
 void Run(int pid,Action<string> state,Action<string> pcm){
  IAudioClient client=null;ICaptureClient cap=null;IActivateOp op=null;
  IntPtr p=Marshal.AllocCoTaskMem(12);bool started=false;
  try{
   if(pid<=0)throw new Exception("No process");
   using(Process target=Process.GetProcessById(pid))
   using(AutoResetEvent signal=new AutoResetEvent(false)){
    if(target.HasExited)throw new Exception("Exited");
    Marshal.WriteInt32(p,0,1);Marshal.WriteInt32(p,4,pid);
#if AUDIO_TEST
    // The isolated test only captures the tester's own process.
    Marshal.WriteInt32(p,8,0);
#else
    Marshal.WriteInt32(p,8,includeOnly?0:1);
#endif
    Variant v=new Variant{type=65,length=12,ptr=p};Guid iid=typeof(IAudioClient).GUID;
    Check(ActivateAudioInterfaceAsync(@"VAD\Process_Loopback",ref iid,ref v,this,out op));
    if(!activated.WaitOne(3200))throw new TimeoutException();
    Check(hr);client=(IAudioClient)audio;
    Wav f=new Wav{format=1,channels=2,rate=48000,bytes=192000,align=4,bits=16};
    client.Initialize(0,0x80060000u,0,0,ref f,IntPtr.Zero);
    object service;Guid cid=typeof(ICaptureClient).GUID;client.GetService(ref cid,out service);
    cap=(ICaptureClient)service;client.SetEventHandle(signal.SafeWaitHandle.DangerousGetHandle());
    if(finish.WaitOne(0))return;
    if(probeOnly){state("initialized");return;}
#if AUDIO_PROBE
    state("initialized");return;
#else
    client.Start();started=true;state("ok");
    byte[] chunk=new byte[3840];int filled=0;
    WaitHandle[] events={finish,signal};
    while(WaitHandle.WaitAny(events,120)!=0){
     if(target.HasExited)throw new Exception("Oopz stopped");
     uint count=0;cap.GetNextPacketSize(out count);
     while(count>0&&!finish.WaitOne(0)){
      uint frames,flags;IntPtr data;
      int got=cap.GetBuffer(out data,out frames,out flags,IntPtr.Zero,IntPtr.Zero);Check(got);
      if(frames==0)break;
      try{
       int total=checked((int)frames*4);
       for(int i=0;i<total;){
        int n=Math.Min(total-i,chunk.Length-filled);
        if((flags&2)!=0||data==IntPtr.Zero)Array.Clear(chunk,filled,n);else Marshal.Copy(IntPtr.Add(data,i),chunk,filled,n);
        filled+=n;i+=n;
        if(filled==chunk.Length){if(!finish.WaitOne(0))pcm(Convert.ToBase64String(chunk));filled=0;}
       }
      }finally{cap.ReleaseBuffer(frames);}
      cap.GetNextPacketSize(out count);
     }
    }
#endif
   }
  }catch(Exception e){if(!finish.WaitOne(0))state("error "+e.GetType().Name+" "+Marshal.GetHRForException(e).ToString("X8"));}
  finally{
   if(started)try{client.Stop();}catch{}
   if(cap!=null)Marshal.ReleaseComObject(cap);
   if(audio!=null)Marshal.ReleaseComObject(audio);
   if(op!=null)Marshal.ReleaseComObject(op);
   Marshal.FreeCoTaskMem(p);GC.KeepAlive(this);
  }
 }
}
