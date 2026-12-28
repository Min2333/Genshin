using System;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;

// This thread owns only a non-topmost child of the verified Oopz window. No global mouse,
// keyboard, shell or window events are registered. Desktop coordinates are never read.
sealed class HeaderThread:IDisposable {
 readonly int owner;
 readonly Action open,unavailable;
 readonly Thread worker;
 volatile bool stopping;
 public volatile int State;
 IntPtr main,view,initialDpi;
 HeaderChild child;
 int errors;
 bool busy;
 public HeaderThread(int id,Action show,Action onUnavailable){
  owner=id;open=show;unavailable=onUnavailable;
  worker=new Thread(Run){IsBackground=true,Name="同屏顶栏"};
  worker.SetApartmentState(ApartmentState.STA);
 }
 public void Start(){worker.Start();}
 void CloseButton(){
  if(child!=null){var old=child;child=null;old.Dispose();}
  if(initialDpi!=IntPtr.Zero){Win.SetThreadDpiAwarenessContext(initialDpi);initialDpi=IntPtr.Zero;}
  view=IntPtr.Zero;
 }
 void Refresh(Process client){
  if(!Win.BelongsTo(main,owner)||!Win.Kind(main,"XX_INFICITY_RUNNER_WIN32_WINDOW")){
   CloseButton();
   client.Refresh();main=client.MainWindowHandle;
   if(!Win.BelongsTo(main,owner)||!Win.Kind(main,"XX_INFICITY_RUNNER_WIN32_WINDOW"))return;
  }
  if(child!=null&&(!child.Valid()||Win.GetParent(view)!=main))CloseButton();
  if(child==null){
   view=Win.FindWindowEx(main,IntPtr.Zero,"FLUTTERVIEW",null);
   if(!Win.BelongsTo(view,owner)||!Win.IsWindowVisible(view))return;
   initialDpi=Win.SetThreadDpiAwarenessContext(Win.GetWindowDpiAwarenessContext(view));
   if(initialDpi==IntPtr.Zero)throw new InvalidOperationException("DPI");
   child=new HeaderChild(view,owner,open);
  }
  if(!child.Layout(State))throw new InvalidOperationException("layout");
  errors=0;
 }
 void Run(){
  try{
   using(var client=Process.GetProcessById(owner))
   using(var timer=new System.Windows.Forms.Timer{Interval=450}){
    if(!HeaderPolicy.CanShow(client)){if(!stopping)unavailable();return;}
    timer.Tick+=(s,e)=>{
     if(busy)return;
     busy=true;
     try{
      if(stopping||client.HasExited){timer.Stop();Application.ExitThread();return;}
      Refresh(client);
     }catch{
      CloseButton();
      if(++errors>=3){timer.Stop();if(!stopping)unavailable();Application.ExitThread();}
     }finally{busy=false;}
    };
    timer.Start();Application.Run();
   }
  }catch{if(!stopping)unavailable();}
  finally{CloseButton();}
 }
 public void Dispose(){
  stopping=true;
  if(worker.IsAlive&&Thread.CurrentThread!=worker)worker.Join(950);
 }
}
