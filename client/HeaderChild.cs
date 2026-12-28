using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Reflection;
internal static class Win {
 [StructLayout(LayoutKind.Sequential)] internal struct Rect{public int l,t,r,b;}
 [StructLayout(LayoutKind.Sequential)] internal struct Tracking{public int cb;public uint flags;public IntPtr window;public uint time;}
 [StructLayout(LayoutKind.Sequential)] internal struct PaintStruct{
  public IntPtr dc;public int erase;public Rect rect;public int restore,update;
  [MarshalAs(UnmanagedType.ByValArray,SizeConst=32)]public byte[] reserved;
 }
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]internal static extern IntPtr FindWindowEx(IntPtr host,IntPtr after,string cls,string name);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]internal static extern int GetClassName(IntPtr host,StringBuilder output,int max);
 [DllImport("user32.dll")]internal static extern IntPtr GetParent(IntPtr window);
 [DllImport("user32.dll")]internal static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);
 [DllImport("user32.dll")]internal static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpi);
 [DllImport("user32.dll")]internal static extern uint GetDpiForWindow(IntPtr window);
 [DllImport("user32.dll")]internal static extern bool GetClientRect(IntPtr window,out Rect box);
 [DllImport("user32.dll")]internal static extern int GetWindowLong(IntPtr window,int field);
 [DllImport("user32.dll")]internal static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
 [DllImport("user32.dll")]internal static extern bool InvalidateRect(IntPtr h,IntPtr r,bool clear);
 [DllImport("user32.dll")]internal static extern IntPtr BeginPaint(IntPtr h,out PaintStruct paint);
 [DllImport("user32.dll")]internal static extern bool EndPaint(IntPtr h,ref PaintStruct paint);
 [DllImport("user32.dll")]internal static extern IntPtr LoadCursor(IntPtr inst,IntPtr id);
 [DllImport("user32.dll")]internal static extern IntPtr SetCursor(IntPtr cursor);
 [DllImport("user32.dll")]internal static extern bool TrackMouseEvent(ref Tracking info);
 [DllImport("user32.dll")]internal static extern bool IsWindow(IntPtr hwnd);
 [DllImport("user32.dll")]internal static extern bool IsWindowVisible(IntPtr hwnd);
 [DllImport("user32.dll")]internal static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
 [DllImport("user32.dll",SetLastError=true)]internal static extern bool SetLayeredWindowAttributes(IntPtr hwnd,uint key,byte alpha,uint flags);
 internal static bool BelongsTo(IntPtr window,int pid){uint id;return window!=IntPtr.Zero&&GetWindowThreadProcessId(window,out id)!=0&&id==pid;}
 internal static bool Kind(IntPtr window,string type){var b=new StringBuilder(100);return GetClassName(window,b,b.Capacity)>0&&b.ToString()==type;}
}
sealed class HeaderChild:NativeWindow,IDisposable {
 const int Child=0x40000000,ClipOthers=0x04000000,Layered=0x80000;
 const uint NoZOrder=4,NoActivate=16,Show=64,Hide=128;
 readonly int pid;
 readonly IntPtr host;
 readonly Action openPanel;
 Rectangle slot;
 long previous;
 bool hover,down,slotDirty=true;
 int width,height,state;
 internal HeaderChild(IntPtr view,int owner,Action open){
  host=view;pid=owner;openPanel=open;
  if(!Win.BelongsTo(host,pid)||!Win.Kind(host,"FLUTTERVIEW"))throw new InvalidOperationException();
  var cp=new CreateParams{Caption="同屏 · 打开面板",Parent=host,Style=Child|ClipOthers,ExStyle=4|Layered,Width=1,Height=1};
  CreateHandle(cp);
  if(!Valid()||!Win.SetLayeredWindowAttributes(Handle,0,255,2)){
   Dispose();throw new InvalidOperationException("无法创建同屏顶栏控件。");
  }
 }
 internal bool Valid(){
  var h=Handle;
  return Win.BelongsTo(host,pid)&&Win.Kind(host,"FLUTTERVIEW")&&Win.IsWindow(h)&&Win.GetParent(h)==host
   &&(Win.GetWindowLong(h,-16)&Child)!=0&&(Win.GetWindowLong(h,-20)&(Layered|8))==Layered;
 }
 internal bool Layout(int status){
  Win.Rect r;
  if(!Valid()||!Win.GetClientRect(host,out r))return false;
  var next=HeaderSlot.Compute(r.r-r.l,r.b-r.t,Win.GetDpiForWindow(host));
  var changed=state!=status;
  state=status;
  if(slotDirty||slot!=next){
   slotDirty=false;slot=next;hover=down=false;
   width=slot.Width;height=slot.Height;
   if(!Win.SetWindowPos(Handle,IntPtr.Zero,slot.X,slot.Y,width,height,NoZOrder|NoActivate|(slot.IsEmpty?Hide:Show)))return false;
   changed=true;
  }
  if(changed&&!slot.IsEmpty)Redraw();
  return true;
 }
 void Open(){
  var now=Stopwatch.GetTimestamp();
  if(previous!=0&&now-previous<Stopwatch.Frequency*.35)return;
  previous=now;
  if(!Valid()||slot.IsEmpty||!Win.IsWindowVisible(host))return;
  openPanel();
 }
 void Draw(Graphics dest){
  if(width<=0||height<=0)return;
  using(var bmp=new Bitmap(width,height)){
   using(var g=Graphics.FromImage(bmp)){
    g.Clear(Color.FromArgb(18,18,18));g.SmoothingMode=SmoothingMode.AntiAlias;
    Color fg=state==1?Color.FromArgb(255,167,172):state==2?Color.FromArgb(251,213,131):Color.FromArgb(119,242,241);
    Color stroke=hover?fg:state==1?Color.FromArgb(186,77,94):state==2?Color.FromArgb(158,118,56):Color.FromArgb(46,110,118);
    Color bg=state==1?Color.FromArgb(hover?99:73,32,43):state==2?Color.FromArgb(hover?91:68,50,26):down?Color.FromArgb(21,74,76):hover?Color.FromArgb(24,65,68):Color.FromArgb(18,43,47);
    using(var path=new GraphicsPath())
    using(var fill=new SolidBrush(bg))
    using(var edge=new Pen(stroke,Math.Max(1,height/30f)))
    using(var ink=new SolidBrush(fg))
    using(var pen=new Pen(fg,1.45f)){
     float half=height-2f;
     path.AddArc(1,1,half,half,90,180);path.AddArc(width-half-1,1,half,half,270,180);path.CloseFigure();
     g.FillPath(fill,path);g.DrawPath(edge,path);
     var scale=height/30f;var compact=width<height*1.8;
     g.ScaleTransform(scale,scale);
     float x=compact?8.5f:state>0?9.5f:12.5f;
     g.DrawRectangle(pen,x,9,15,10.5f);
     g.DrawLine(pen,x+4,22,x+11,22);
     if(state==1)g.FillEllipse(ink,x+5,11.75f,5,5);
     else if(state==2){g.DrawLine(pen,x+6,11.75f,x+6,16.75f);g.DrawLine(pen,x+9,11.75f,x+9,16.75f);}
     else {g.DrawLine(pen,x+7.5f,11,x+7.5f,17);g.DrawLine(pen,x+4.5f,14,x+10.5f,14);}
     g.ResetTransform();
     if(!compact)using(var font=new Font("Microsoft YaHei UI",13f*scale,FontStyle.Regular,GraphicsUnit.Pixel))
      TextRenderer.DrawText(g,state==1?"共享中":state==2?"已暂停":"同屏",font,new Rectangle((int)((state>0?27:31)*scale),0,(int)((state>0?46:36)*scale),height),fg,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding|TextFormatFlags.SingleLine);
    }
   }dest.DrawImageUnscaled(bmp,0,0);
  }
 }
 void Redraw(){if(Handle!=IntPtr.Zero)Win.InvalidateRect(Handle,IntPtr.Zero,false);}
 protected override void WndProc(ref Message m){
  switch(m.Msg){
   case 0x14:m.Result=(IntPtr)1;return;
   case 0x0f:
    Win.PaintStruct ps;var dc=Win.BeginPaint(m.HWnd,out ps);
    try{if(dc!=IntPtr.Zero)using(var g=Graphics.FromHdc(dc))Draw(g);}finally{Win.EndPaint(m.HWnd,ref ps);}return;
   case 0x20:Win.SetCursor(Win.LoadCursor(IntPtr.Zero,(IntPtr)32649));m.Result=(IntPtr)1;return;
   case 0x200:
    if(!hover){
     hover=true;var t=new Win.Tracking{cb=Marshal.SizeOf(typeof(Win.Tracking)),flags=2,window=m.HWnd};
     Win.TrackMouseEvent(ref t);Redraw();
    }return;
   case 0x2a3:hover=down=false;Redraw();return;
   case 0x201:down=true;Redraw();return;
   case 0x202:
    bool open=down;down=false;Redraw();if(open)Open();return;
   case 0x02E3: slotDirty=true;return;
   case 0x82:base.WndProc(ref m);return;
  }
  base.WndProc(ref m);
 }
 public void Dispose(){
  
  if(Handle!=IntPtr.Zero&&Win.IsWindow(Handle))DestroyHandle();
 }
}


