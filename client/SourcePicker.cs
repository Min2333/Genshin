using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

// A source selection dialog only. No screen capture, capture handles or network
// access here. DWM composes each visible window preview directly into this form.
internal sealed class SourcePicker:Form {
 public IntPtr SelectedWindow {get;private set;}
 public int SelectedPid {get;private set;}
 public string SelectedDisplay {get;private set;}
 public IntPtr SelectedMonitor {get;private set;}
 public Rectangle SelectedBounds {get;private set;}
 internal static bool SameMonitor(string device,IntPtr handle,Rectangle bounds){
  if(handle==IntPtr.Zero||string.IsNullOrEmpty(device)||bounds.IsEmpty)return false;
  return ReadDisplays().Any(m=>m.Device==device&&m.Bounds==bounds&&m.Class==handle.ToString());
 }

 sealed class Source {
  public IntPtr Hwnd;
  public int Pid,Number;
  public string Caption,App,Class,Device;
  public bool Primary,OnlyDisplay;
  public Rectangle Bounds;
  public string Title{get{return Device==null?Caption:OnlyDisplay?"整个屏幕  ·  单显示器":(Primary?"主屏":"副屏")+"  ·  显示器 "+Number;}}
  public string Detail{get{return Device==null?App:Bounds.Width+" × "+Bounds.Height+"  ·  "+(Bounds.Width>=Bounds.Height?"横向":"纵向");}}
 }
 sealed class Choice:Button {
  public Action<Graphics,Choice> Render;
  public Source Item;
  public bool Hover,Down,Available=true;
  public IntPtr Preview;
  public Size NativeSize;
  public Rectangle LastTarget,LastCrop;
  public Choice(){
   SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
   FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
   BackColor=Bg;ForeColor=Ink;UseVisualStyleBackColor=false;UseMnemonic=false;
   Cursor=Cursors.Hand;Margin=Padding.Empty;
  }
  protected override void OnPaint(PaintEventArgs e){
   var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
   if(Render!=null)Render(g,this);
  }
  protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);Hover=true;Invalidate();}
  protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);Hover=Down=false;Invalidate();}
  protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);Down=e.Button==MouseButtons.Left;Invalidate();}
  protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);Down=false;Invalidate();}
  protected override void OnGotFocus(EventArgs e){base.OnGotFocus(e);Invalidate();}
  protected override void OnLostFocus(EventArgs e){base.OnLostFocus(e);Invalidate();}
  public bool Outline{get{return Focused&&ShowFocusCues;}}
  public void Release(){
   var h=Preview;Preview=IntPtr.Zero;LastCrop=LastTarget=Rectangle.Empty;
   if(h!=IntPtr.Zero)try{DwmUnregisterThumbnail(h);}catch{}
  }
  protected override void Dispose(bool disposing){if(disposing)Release();base.Dispose(disposing);}
 }
 sealed class Grid:Panel{
  public Grid(){DoubleBuffered=true;AutoScroll=true;Margin=Padding.Empty;Padding=Padding.Empty;TabStop=false;}
  protected override void OnHandleCreated(EventArgs e){
   base.OnHandleCreated(e);try{SetWindowTheme(Handle,"DarkMode_Explorer",null);}catch{}
  }
 }
 static Color RGB(int rgb){return Color.FromArgb(unchecked((int)0xff000000)|rgb);}
 static readonly Color Bg=RGB(0x090e17),Ink=RGB(0xeaf6f7),Muted=RGB(0xa4b7c8),Blue=RGB(0x51eff0),
  BlueDark=RGB(0x09212a),Raised=RGB(0x141925),Line=RGB(0x2a394c),Hover=RGB(0x1b2e3c),Active=RGB(0x0e303e),
  Coral=RGB(0xff5362),Lime=RGB(0xefff47);
 readonly Grid list=new Grid();
 readonly List<Choice> cards=new List<Choice>();
 readonly System.Windows.Forms.Timer tick=new System.Windows.Forms.Timer{Interval=1250};
 readonly Choice monitors,windows,refresh,cancel,confirm;
 readonly Dictionary<int,Font> fonts=new Dictionary<int,Font>();
 bool displays,ready,laying,closing,queued,warning;
 bool mock=false;
 string message="";
 Choice selected;
 int footer,line,pad,columns;
 float scale=1;
 Rectangle allMonitors;
 int U(int n){return (int)Math.Round(n*scale);}
 int D(int n){return (int)Math.Round(n/scale);}
 Font Face(int px,bool bold){
  int k=(bold?-1:1)*U(px);
  Font font;
  if(!fonts.TryGetValue(k,out font))fonts[k]=font=new Font("Microsoft YaHei UI",Math.Max(1,Math.Abs(k)),bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);
  return font;
 }
 void ClearFonts(){foreach(var f in fonts.Values)f.Dispose();fonts.Clear();}
 Choice Add(string name,int index,Action<Graphics,Choice> paint,Action click){
  var b=new Choice{AccessibleName=name,TabIndex=index,Render=paint};
  b.Click+=(s,e)=>click(); Controls.Add(b); return b;
 }
 public SourcePicker(bool monitorFirst){
  displays=monitorFirst;
  AutoScaleMode=AutoScaleMode.None;Text="同屏 · 选择共享内容";AccessibleName=Text;
  BackColor=Bg;ForeColor=Ink;DoubleBuffered=true;ResizeRedraw=true;
  StartPosition=FormStartPosition.Manual;FormBorderStyle=FormBorderStyle.Sizable;
  MinimizeBox=false;MaximizeBox=true;ShowInTaskbar=false;ShowIcon=false;KeyPreview=true;
  ClientSize=new Size(844,646);
  monitors=Add("整个屏幕",0,DrawMode,()=>Switch(true));
  windows=Add("单个窗口",1,DrawMode,()=>Switch(false));
  refresh=Add("刷新列表",2,DrawRefresh,()=>Reload(""));
  list.BackColor=Bg;list.TabIndex=3;Controls.Add(list);
  list.Scroll+=(s,e)=>RequestPreviews();list.MouseWheel+=(s,e)=>RequestPreviews();
  cancel=Add("取消",4,DrawAction,()=>{DialogResult=DialogResult.Cancel;Close();});
  confirm=Add("确认共享",5,DrawAction,AcceptSource);confirm.Enabled=false;
  CancelButton=cancel; // Enter on a card selects it. Only the explicit button confirms it.
  tick.Tick+=(s,e)=>UpdatePreviews(true);
 }
 protected override void OnHandleCreated(EventArgs e){
  base.OnHandleCreated(e);
  try{int yes=1;DwmSetWindowAttribute(Handle,20,ref yes,4);}catch{}
 }
 protected override void OnLoad(EventArgs e){
  base.OnLoad(e);
  if(mock)return;
  IntPtr owner=GetWindow(Handle,4);
  var bounds=Screen.FromHandle(owner==IntPtr.Zero?Handle:owner).WorkingArea;
  SetScale(owner==IntPtr.Zero?Handle:owner);
  Size outside=SizeFromClientSize(new Size(U(844),U(646)));
  MinimumSize=Size.Empty;Width=Math.Min(bounds.Width,outside.Width);Height=Math.Min(bounds.Height,outside.Height);
  Location=new Point(bounds.Left+(bounds.Width-Width)/2,bounds.Top+(bounds.Height-Height)/2);
  SetMinimum(bounds);
  ready=true;Reload("");
 }
 void SetMinimum(Rectangle bounds){
  var minimum=SizeFromClientSize(new Size(U(400),U(435)));
  MinimumSize=new Size(Math.Min(bounds.Width,minimum.Width),Math.Min(bounds.Height,minimum.Height));
 }
 void SetScale(IntPtr h){
  try{scale=Math.Max(.8f,Math.Min(5f,GetDpiForWindow(h)/96f));}catch{scale=1;}
  ClearFonts();
 }
 protected override void OnShown(EventArgs e){
  base.OnShown(e);if(mock)return;
  (displays?monitors:windows).Focus();tick.Enabled=!displays;RequestPreviews();
 }
 protected override void OnResize(EventArgs e){base.OnResize(e);if(ready&&!closing){Arrange();RequestPreviews();}}
 protected override void OnVisibleChanged(EventArgs e){
  base.OnVisibleChanged(e);if(!ready||mock||closing)return;
  tick.Enabled=Visible&&!displays;
  if(!Visible)DropPreviews();else RequestPreviews();
 }
 protected override void OnFormClosed(FormClosedEventArgs e){closing=true;tick.Stop();DropPreviews();base.OnFormClosed(e);}
 protected override void OnHandleDestroyed(EventArgs e){DropPreviews();base.OnHandleDestroyed(e);}
 protected override void Dispose(bool disposing){
  if(disposing){closing=true;tick.Dispose();DropPreviews();ClearFonts();}
  base.Dispose(disposing);
 }
 protected override void WndProc(ref Message m){
  bool hotplug=m.Msg==0x007e; // WM_DISPLAYCHANGE
  bool dpi=m.Msg==0x02e0;
  base.WndProc(ref m);
  if(!ready||closing||mock||!IsHandleCreated)return;
  if(hotplug&&displays)Reload("屏幕已变动，请重新选择。");
  if(dpi){
   SetScale(Handle);SetMinimum(Screen.FromHandle(Handle).WorkingArea);
   Arrange();RequestPreviews();
  }
 }
 protected override bool ProcessCmdKey(ref Message msg,Keys key){
  if(key==Keys.Escape){cancel.PerformClick();return true;}
  if(key==Keys.F5){Reload("");return true;}
  if(list.ContainsFocus&&(key==Keys.Up||key==Keys.Down||key==Keys.Left||key==Keys.Right||key==Keys.Home||key==Keys.End)){
   int i=cards.FindIndex(x=>x.Focused);
   int n=key==Keys.Home?0:key==Keys.End?cards.Count-1:i+(key==Keys.Up?-columns:key==Keys.Down?columns:key==Keys.Left?-1:1);
   if(n>=0&&n<cards.Count){cards[n].Focus();list.ScrollControlIntoView(cards[n]);RequestPreviews();}
   return true;
  }
  return base.ProcessCmdKey(ref msg,key);
 }
 void Switch(bool screen){
  if(displays==screen)return;
  displays=screen;Reload("");
 }
 void DropPreviews(){foreach(var c in cards)c.Release();}
 void Reload(string reason){
  if(!ready||closing||mock)return;
  var items=displays?ReadDisplays():ReadWindows();
  Fill(items,reason);
 }
 void Fill(List<Source> items,string reason){
  laying=true;
  try{
   selected=null;message=reason;warning=reason.Length!=0;
   tick.Enabled=!mock&&Visible&&!displays;
   confirm.Enabled=false;confirm.AccessibleName=displays?"共享此屏幕":"共享此窗口";
   monitors.AccessibleDescription=displays?"已选择":"切换到整个屏幕";
   windows.AccessibleDescription=!displays?"已选择":"切换到单个窗口";
   list.AccessibleName=displays?"可共享的显示器":"可共享的窗口";
   list.SuspendLayout();DropPreviews();list.Controls.Clear();
   foreach(var c in cards)c.Dispose();
   cards.Clear();list.AutoScrollMinSize=Size.Empty;list.AutoScrollPosition=Point.Empty;
   allMonitors=Rectangle.Empty;
   foreach(var item in items){
    item.OnlyDisplay=displays&&items.Count==1;
    if(displays)allMonitors=allMonitors.IsEmpty?item.Bounds:Rectangle.Union(allMonitors,item.Bounds);
    var card=new Choice{TabIndex=cards.Count,Item=item,AccessibleName=item.Title+"，"+item.Detail,Render=DrawCard};
    card.Click+=(s,e)=>SelectCard(card);
    card.GotFocus+=(s,e)=>RequestPreviews();
    cards.Add(card);list.Controls.Add(card);
   }
  }finally{list.ResumeLayout(false);laying=false;}
  Arrange();Invalidate(true);RequestPreviews();
 }
 void SelectCard(Choice c){
  if(!c.Available||closing)return;
  if(selected!=null){selected.AccessibleDescription="";selected.Invalidate();}
  selected=c;selected.AccessibleDescription="已选中";selected.Invalidate();
  warning=false;message="";confirm.Enabled=true;confirm.Invalidate();Invalidate();
 }
 void AcceptSource(){
  if(mock||selected==null||!selected.Available||closing)return;
  var s=selected.Item;
  if(displays){
   var current=ReadDisplays();
   if(!SameLayout(current)||!current.Any(i=>i.Device==s.Device&&i.Bounds==s.Bounds)){
    Reload("屏幕已变动，请重新选择。");return;
   }
   SelectedDisplay=s.Device;SelectedBounds=s.Bounds;SelectedMonitor=new IntPtr(long.Parse(s.Class));
  }else{
   if(!StillAvailable(s)){Reload("窗口已关闭或不可用，请重新选择。");return;}
   SelectedWindow=s.Hwnd;SelectedPid=s.Pid;
  }
  closing=true;tick.Stop();DropPreviews();DialogResult=DialogResult.OK;Close();
 }
 bool SameLayout(List<Source> now){
  if(now.Count!=cards.Count)return false;
  foreach(var card in cards){
   var a=card.Item;
   if(!now.Any(b=>a.Device==b.Device&&a.Bounds==b.Bounds&&a.Primary==b.Primary&&a.Class==b.Class))return false;
  }
  return true;
 }

 void Arrange(){
  if(laying||!ready||closing||ClientSize.Width<20||ClientSize.Height<20)return;
  laying=true;
  try{
   int w=ClientSize.Width,h=ClientSize.Height;
   bool compact=D(h)<550,narrow=D(w)<570;
   pad=U(narrow?16:25);
   int head=U(compact?51:67),gap=U(narrow?10:14),modeH=U(compact?59:78);
   int half=(w-2*pad-gap)/2;
   monitors.SetBounds(pad,head,half,modeH);
   windows.SetBounds(pad+half+gap,head,w-2*pad-half-gap,modeH);
   refresh.SetBounds(w-pad-U(94),(head-U(32))/2,U(94),U(32));
   line=monitors.Bottom;
   int top=line+U(compact?41:53);
   int btn=U(compact?38:43),right=U(narrow?128:158),bottom=h-U(compact?12:19);
   confirm.SetBounds(w-pad-right,bottom-btn,right,btn);
   cancel.SetBounds(confirm.Left-gap-U(narrow?80:99),bottom-btn,U(narrow?80:99),btn);
   footer=confirm.Top-U(narrow||D(w)<725?48:19);
   list.SetBounds(pad,top,w-pad*2,Math.Max(1,footer-U(compact?7:13)-top));
   int oldScroll=-list.AutoScrollPosition.Y;
   list.SuspendLayout();
   try{
    int count=cards.Count,avail=list.Width,lh=list.Height;
    columns=Math.Max(1,Math.Min(Math.Max(1,count),Math.Min(5,(avail+gap)/(U(displays?222:198)+gap))));
    if(displays&&count==2&&D(avail)>=354)columns=2;
    if(displays&&count>=3&&D(avail)>=538)columns=Math.Max(3,columns);
    if(!displays&&count>=2&&D(avail)>=356)columns=Math.Max(2,columns);
    int rowCount=(count+columns-1)/columns;
    int cw=Math.Min(U(displays?442:378),(avail-(columns-1)*gap)/columns);
    int ch=CardHeight(cw,lh,rowCount);
    int needed=Math.Max(0,rowCount*(ch+gap)-gap);
    if(needed>lh){
     avail-=SystemInformation.VerticalScrollBarWidth+U(7);
     cw=Math.Min(cw,(avail-(columns-1)*gap)/columns);
     ch=CardHeight(cw,lh,rowCount);
     needed=Math.Max(0,rowCount*(ch+gap)-gap);
    }
    if(!displays&&rowCount>=2&&lh>=U(315)){
     // Keep the second row's title and selection visible at the default size.
     int two=(lh-gap)/2;
     if(ch>two&&ch-two<U(28)){ch=two;needed=rowCount*(ch+gap)-gap;}
    }
    int offset=Math.Min(U(25),Math.Max(0,(lh-needed)/2));
    int scroll=Math.Min(oldScroll,Math.Max(0,needed-lh));
    list.AutoScrollPosition=Point.Empty;
    for(int k=0;k<count;k++){
     int row=k/columns,col=k%columns;
     int left=(avail-(columns*cw+(columns-1)*gap))/2;
     if(rowCount==1)left=(avail-(count*cw+(count-1)*gap))/2;
     cards[k].SetBounds(left+col*(cw+gap),offset+row*(ch+gap),cw,ch);
    }
    list.AutoScrollMinSize=new Size(0,needed);
    list.AutoScrollPosition=new Point(0,scroll);
   }finally{list.ResumeLayout(true);}
   list.Visible=cards.Count>0;
   Invalidate(true);
  }finally{laying=false;}
 }
 int CardHeight(int w,int lh,int rows){
  int preferred=displays?Math.Max(U(160),Math.Min(U(315),w*5/9+U(88))):Math.Max(U(145),Math.Min(U(245),w*8/17+U(57)));
  return rows==1?Math.Max(U(134),Math.Min(preferred,lh)):preferred;
 }
 // All ornament is static vector geometry. No animation clock, shadow or image assets.
 static GraphicsPath Cut(Rectangle r,int cut){
  var p=new GraphicsPath();
  int k=Math.Max(0,Math.Min(cut,Math.Min(r.Width,r.Height)/3));
  if(k<=0)p.AddRectangle(r);
  else p.AddPolygon(new[]{new Point(r.Left,r.Top),new Point(r.Right-k,r.Top),
    new Point(r.Right,r.Top+k),new Point(r.Right,r.Bottom),
    new Point(r.Left+k,r.Bottom),new Point(r.Left,r.Bottom-k)});
  return p;
 }
 void Box(Graphics g,Rectangle r,int cut,Color fill,Color border,int weight){
  if(r.Width<=1||r.Height<=1)return;
  int outer=U(cut),thickness=weight>0?Math.Max(1,U(weight)):0;
  if(thickness>0){
   using(var frame=Cut(r,outer))using(var b=new SolidBrush(border))g.FillPath(b,frame);
   r.Inflate(-thickness,-thickness);
  }
  if(r.Width>0&&r.Height>0)using(var p=Cut(r,Math.Max(0,outer-thickness)))using(var b=new SolidBrush(fill))g.FillPath(b,p);
 }
 void Slashes(Graphics g,int x,int y,int height,int count,Color c){
  int thick=U(3),gap=U(6),dx=height/2;
  using(var b=new SolidBrush(c))for(int n=0;n<count;n++,x+=gap){
   g.FillPolygon(b,new[]{new Point(x,y+height),new Point(x+thick,y+height),new Point(x+dx+thick,y),new Point(x+dx,y)});
  }
 }
 void Brackets(Graphics g,Rectangle r,Color tone,int length){
  int l=r.Left,t=r.Top,b=r.Bottom-1,h=r.Right-1,k=Math.Min(U(length),Math.Min(r.Width,r.Height)/3);
  using(var p=new Pen(tone,Math.Max(1,U(1)))){
   g.DrawLines(p,new[]{new Point(l,t+k),new Point(l,t),new Point(l+k,t)});
   g.DrawLines(p,new[]{new Point(h-k,t),new Point(h,t),new Point(h,t+k)});
   g.DrawLines(p,new[]{new Point(l,b-k),new Point(l,b),new Point(l+k,b)});
   g.DrawLines(p,new[]{new Point(h-k,b),new Point(h,b),new Point(h,b-k)});
  }
 }
 void Rail(Graphics g,int left,int right,int y,Color marker){
  int available=right-left;if(available<U(34))return;
  int end=right-U(25);
  using(var p=new Pen(Line,Math.Max(1,U(1))))g.DrawLine(p,left,y,end,y);
  using(var b=new SolidBrush(marker))g.FillRectangle(b,left,y-U(1),Math.Min(U(37),available/8),U(2));
  Slashes(g,right-U(20),y-U(4),U(8),3,marker);
 }
 void Txt(Graphics g,string s,Rectangle rect,int size,Color color,bool strong=false,bool center=false){
  if(rect.Width<1||rect.Height<1||String.IsNullOrEmpty(s))return;
  TextRenderer.DrawText(g,s,Face(size,strong),rect,color,TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|
   TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.PreserveGraphicsClipping|
   (center?TextFormatFlags.HorizontalCenter:TextFormatFlags.Left));
 }
 void Glyph(Graphics g,int x,int y,int size,Color col,string kind){
  var saved=g.Save();g.TranslateTransform(x,y);g.ScaleTransform(size/24f,size/24f);
  using(var p=new Pen(col,1.75f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round}){
   if(kind=="refresh"){
    g.DrawArc(p,4,4,16,16,-28,309);g.DrawLines(p,new[]{new Point(19,3),new Point(19,9),new Point(13,9)});
   }else if(kind=="alert"){
    g.DrawPolygon(p,new[]{new Point(2,20),new Point(12,3),new Point(22,20)});g.DrawLine(p,12,9,12,13);g.DrawLine(p,12,16,12,16.2f);
   }else if(kind=="check"){
    g.DrawLines(p,new[]{new Point(5,12),new Point(10,17),new Point(19,7)});
   }else if(kind=="screen"||kind=="share"){
    using(var path=Cut(new Rectangle(2,4,20,14),3))g.DrawPath(p,path);
    g.DrawLine(p,12,18,12,21);g.DrawLine(p,8,21,16,21);
    if(kind=="share"){g.DrawLine(p,12,14,12,8);g.DrawLines(p,new[]{new Point(9,11),new Point(12,8),new Point(15,11)});}
   }else{
    using(var path=Cut(new Rectangle(2,3,20,18),3))g.DrawPath(p,path);
    g.DrawLine(p,2,9,22,9);g.DrawLine(p,5,6,5.2f,6);g.DrawLine(p,8,6,8.2f,6);
   }
  }
  g.Restore(saved);
 }
 void Radio(Graphics g,int x,int y,int size,bool on){
  var mark=new Rectangle(x,y,size,size);
  Box(g,mark,3,on?Blue:Bg,on?Blue:RGB(0x59697d),1);
  if(on)Glyph(g,x+size/10,y+size/10,size*4/5,BlueDark,"check");
 }
 protected override void OnPaint(PaintEventArgs e){
  base.OnPaint(e);
  if(!ready)return;
  var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
  int w=ClientSize.Width,h=ClientSize.Height,head=monitors.Top;
  bool compact=D(h)<550,narrow=D(w)<570;
  int icon=U(compact?24:27);
  Glyph(g,pad,(head-icon)/2,icon,Blue,"share");
  Txt(g,"选择共享内容",new Rectangle(pad+icon+U(9),0,refresh.Left-pad-icon-U(14),head),compact?18:21,Ink,true);
  Rail(g,pad+U(compact?156:180),refresh.Left-U(18),head/2,Coral);
  int headingH=list.Top-line;
  int leftW=U(narrow?144:193);
  Txt(g,displays?"选择显示器":"选择窗口",new Rectangle(pad,line,leftW,headingH),compact?14:16,Ink,true);
  int countX=pad+U(displays?(compact?81:92):(compact?69:76));
  Txt(g,cards.Count+(displays?" 台":" 个"),new Rectangle(countX,line,U(55),headingH),12,Blue);
  string info=displays?(cards.Count>1?"右下小图显示屏幕位置":"点击卡片选择屏幕"):(narrow?"最小化的窗口需先还原":"找不到窗口？还原最小化窗口后点刷新");
  var hint=new Rectangle(pad+leftW,line,w-2*pad-leftW,headingH);
  if(hint.Width>U(122))TextRenderer.DrawText(g,info,Face(12,false),hint,Muted,TextFormatFlags.NoPadding|TextFormatFlags.Right|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.VerticalCenter);
  if(cards.Count==0){
   int mid=(list.Top+footer)/2;
   Glyph(g,(w-U(32))/2,mid-U(43),U(32),Blue,displays?"screen":"window");
   Txt(g,displays?"暂时没有可共享的显示器":"没有可共享的窗口",new Rectangle(pad,mid-U(5),w-2*pad,U(24)),15,Ink,true,true);
   Txt(g,displays?"请检查显示器连接，然后刷新。":"请先打开或还原应用，再刷新列表。",new Rectangle(pad,mid+U(20),w-2*pad,U(24)),13,Muted,false,true);
  }
  bool stack=D(w)<725;
  int cy=stack?(footer+confirm.Top)/2:confirm.Top+confirm.Height/2;
  bool alert=warning||displays;
  Rail(g,pad,w-pad,footer,alert?Coral:RGB(0x388591));
  string note=message.Length>0?message:displays?(narrow?"整屏会分享所有内容，包括通知。":"整屏会分享这块屏幕上的所有内容，包括通知。"):(narrow?"只分享选中的窗口。":"只分享选中的窗口，请留意窗口内的隐私信息。");
  Glyph(g,pad,cy-U(9),U(18),alert?Coral:Blue,"alert");
  Txt(g,note,new Rectangle(pad+U(24),cy-U(14),(stack?w-pad:cancel.Left-U(12))-pad-U(24),U(28)),12,alert?RGB(0xffb4ba):Muted);
 }
 void DrawAction(Graphics g,Choice c){
  bool main=c==confirm,enabled=main&&c.Enabled;
  Color fill=main?(enabled?(c.Down?RGB(0xccdf3c):c.Hover?RGB(0xf7ff94):Lime):RGB(0x202d39)):c.Hover||c.Down?Hover:Raised;
  Box(g,c.ClientRectangle,9,fill,c.Outline?(enabled?Ink:Lime):Line,c.Outline?2:enabled?0:1);
  string title=main?(displays?"共享此屏幕":"共享此窗口"):"取消";
  var rect=c.ClientRectangle;
  if(enabled){
   if(c.Outline){
    var inner=c.ClientRectangle;inner.Inflate(-U(3),-U(3));
    using(var path=Cut(inner,U(6)))using(var p=new Pen(Bg,Math.Max(1,U(1))))g.DrawPath(p,path);
   }
   rect.Width-=U(15);
   int x=c.Width-U(D(c.Width)>140?29:22),y=c.Height/2;
   using(var p=new Pen(Bg,Math.Max(1,U(2))))g.DrawLines(p,new[]{new Point(x,y-U(5)),new Point(x+U(5),y),new Point(x,y+U(5))});
  }
  var old=g.TextRenderingHint;
  g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
  using(var brush=new SolidBrush(main?(enabled?Bg:RGB(0x92a4b7)):Ink))
  using(var fmt=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,FormatFlags=StringFormatFlags.NoWrap}){
   g.DrawString(title,Face(15,true),brush,rect,fmt);
  }
  g.TextRenderingHint=old;
 }
 void DrawRefresh(Graphics g,Choice c){
  Box(g,c.ClientRectangle,7,c.Hover?Hover:Bg,c.Outline?Lime:c.Hover?Blue:Line,c.Outline?2:1);
  Glyph(g,U(10),(c.Height-U(16))/2,U(16),Blue,"refresh");
  Txt(g,"刷新列表",new Rectangle(U(33),0,c.Width-U(36),c.Height),13,c.Hover?Blue:Ink);
 }
 void DrawMode(Graphics g,Choice c){
  bool screen=c==monitors,on=displays==screen,small=D(c.Width)<251;
  bool shortForm=D(c.Height)<68;
  Color edge=c.Outline?Lime:on?Blue:c.Hover?RGB(0x4b919a):Line;
  Box(g,c.ClientRectangle,12,on?Active:c.Hover?Hover:Raised,edge,on||c.Outline?2:1);
  int padX=U(small?12:17),size=U(small?24:31),x=padX+size+U(small?8:13),cy=c.Height/2;
  int check=U(small?16:18);
  if(on)using(var b=new SolidBrush(Blue))g.FillRectangle(b,U(2),U(2),U(3),c.Height/2);
  Glyph(g,padX,cy-size/2,size,on?Blue:Muted,screen?"screen":"window");
  Radio(g,c.Width-padX-check,cy-check/2,check,on);
  Txt(g,screen?"整个屏幕":"单个窗口",new Rectangle(x,small?0:cy-U(24),c.Width-x-padX-check-U(5),small?c.Height:U(27)),small?16:17,on?Blue:Ink,true);
  if(!small){
   string desc=screen?"展示一台显示器的全部内容":"只展示一个游戏或应用窗口";
   Txt(g,desc,new Rectangle(x,cy+U(shortForm?2:4),c.Width-x-padX-check-U(2),U(22)),12,on?RGB(0xb1dedf):Muted);
  }
 }

 Rectangle PreviewRect(Choice c){return new Rectangle(U(8),U(8),Math.Max(1,c.Width-U(16)),Math.Max(1,c.Height-U(69)));}
 static Rectangle Fit(Size natural,Rectangle rect){
  if(natural.Width<=0||natural.Height<=0||rect.Width<1||rect.Height<1)return Rectangle.Empty;
  var fit=Math.Min((double)rect.Width/natural.Width,(double)rect.Height/natural.Height);
  int w=Math.Max(1,(int)Math.Round(natural.Width*fit)),h=Math.Max(1,(int)Math.Round(natural.Height*fit));
  return new Rectangle(rect.X+(rect.Width-w)/2,rect.Y+(rect.Height-h)/2,w,h);
 }
 void DrawCard(Graphics g,Choice c){
  var s=c.Item;bool chosen=selected==c;
  Color edge=c.Outline?Lime:chosen?Blue:c.Hover?RGB(0x4b919a):Line;
  Box(g,c.ClientRectangle,11,chosen?Active:c.Hover?Hover:Raised,edge,chosen||c.Outline?2:1);
  var pr=PreviewRect(c);
  using(var b=new SolidBrush(s.Device==null?RGB(0x090f19):RGB(0x0a1420)))g.FillRectangle(b,pr);
  if(s.Device!=null)DrawDisplay(g,pr,s,chosen);
  else if(c.Preview==IntPtr.Zero){
   var app=s.App;
   int size=U(Math.Min(36,Math.Max(22,D(pr.Height)-34)));
   var logo=new Rectangle(pr.X+(pr.Width-size)/2,pr.Y+(pr.Height-size)/2-U(9),size,size);
   Box(g,logo,6,chosen?RGB(0x18414b):RGB(0x16232f),chosen?Blue:RGB(0x354b60),1);
   if(String.IsNullOrEmpty(app)||app=="应用窗口")Glyph(g,logo.X+size/6,logo.Y+size/6,size*2/3,Blue,"window");
   else Txt(g,System.Globalization.StringInfo.GetNextTextElement(app).ToUpperInvariant(),logo,Math.Max(13,D(size)/2),chosen?Blue:Ink,true,true);
   Txt(g,c.Available?"暂时没有预览":"窗口不可用",new Rectangle(pr.X,logo.Bottom+U(4),pr.Width,U(21)),12,c.Available?Muted:RGB(0xff9da5),false,true);
  }
  Brackets(g,pr,chosen?Blue:RGB(0x435467),chosen?11:8);
  int x=U(14),markSize=U(18),labelW=c.Width-U(28)-markSize-U(6);
  Txt(g,s.Title,new Rectangle(x,pr.Bottom+U(6),labelW,U(23)),14,chosen?Blue:c.Available?Ink:Muted,true);
  Txt(g,s.Detail,new Rectangle(x,pr.Bottom+U(29),c.Width-U(28),U(21)),12,Muted);
  Radio(g,c.Width-x-markSize,pr.Bottom+U(12),markSize,chosen);
 }
 // A compact static, vector cityscape retains the monitor's actual aspect ratio.
 // It is deliberately independent of the user's desktop, even in the preview.
 void City(Graphics g,int w,int h,bool on){
  int horizon=h*72/100;
  int span=Math.Min(w,h),sun=Math.Max(6,span*36/100);
  Color sky=on?RGB(0x112536):RGB(0x141d30);
  Color hot=on?Coral:RGB(0xa95068);
  Color back=on?RGB(0x24556b):RGB(0x293955);
  Color tone=on?Blue:RGB(0x6a9cae);
  using(var b=new SolidBrush(sky))g.FillRectangle(b,0,0,w,h);
  int sunX=w*77/100-sun/2,sunY=h*14/100;
  using(var b=new SolidBrush(hot))g.FillEllipse(b,sunX,sunY,sun,sun);
  using(var b=new SolidBrush(sky)){
   for(int i=0;i<5;i++){
    int y=sunY+sun*(38+i*12)/100;
    g.FillRectangle(b,sunX-1,y,sun+2,Math.Max(1,sun*(2+i)/100));
   }
  }
  using(var pen=new Pen(on?RGB(0x506b80):RGB(0x3a4c66),1)){
   for(int i=0;i<10;i++){
    int x=(i*67+9)%101,y=((i*29+4)%103)*h/290;
    x=x*w/101;
    g.DrawLine(pen,x,y,x+Math.Max(1,w/150),y);
   }
  }
  // The silhouette uses a fixed number of buildings and lines at any DPI.
  int[] skyline={37,43,49,34,25,52,40,32,45,28,48,24,26,21,44,31,26,14,29,21,18,32,15,26,17,23,14,20,13,41,39,20,31,48,36,51};
  var mode=g.SmoothingMode;g.SmoothingMode=SmoothingMode.None;
  using(var b=new SolidBrush(back)){
   for(int i=0;i<skyline.Length;i++){
    int left=w*i/skyline.Length,end=w*(i+1)/skyline.Length;
    int top=horizon-h*skyline[i]/100;
    g.FillRectangle(b,left,top,end-left+1,horizon-top);
   }
  }
  int[] bars={52,31,47,22,30,33,16,36,22,15,24,12,19,15,13,22,12,14,27,32,31,46};
  using(var building=new SolidBrush(RGB(0x0c1726)))
  using(var window=new SolidBrush(on?RGB(0x4398a4):RGB(0x425774)))
  using(var signal=new SolidBrush(hot)){
   for(int i=0;i<bars.Length;i++){
    int left=w*i/bars.Length,end=w*(i+1)/bars.Length;
    int top=horizon-h*bars[i]/100,strip=Math.Max(1,(end-left)/5);
    g.FillRectangle(building,left,top,end-left+1,horizon-top);
    if(i%4==0||i%5==2){
     int aerial=left+(end-left)/2;
     g.FillRectangle(building,aerial,top-h/12,Math.Max(1,w/220),h/12+1);
     g.FillRectangle(signal,aerial,top-h/12,Math.Max(1,w/220),Math.Max(1,h/80));
    }
    if(i%3==0)g.FillRectangle(window,left+strip,top+strip,Math.Max(1,w/280),Math.Max(1,h/10));
    if(span>U(77))for(int l=0;l<4;l++){
     int y=top+strip+l*Math.Max(3,h/35);
     if(y+2>=horizon)break;
     if((i+l)%3!=0)g.FillRectangle(i%7==0?signal:window,left+strip*2,y,strip*2,Math.Max(1,h/120));
    }
   }
  }
  using(var b=new SolidBrush(RGB(0x0b1726)))g.FillRectangle(b,0,horizon,w,h-horizon);
  using(var lines=new Pen(on?RGB(0x25566a):RGB(0x263a53),Math.Max(1,scale*.7f))){
   for(int i=-8;i<=8;i++)g.DrawLine(lines,w/2+i*w/23,horizon,w/2+i*w/7,h);
   for(int j=1;j<=5;j++){int yy=horizon+(h-horizon)*j*j/35;g.DrawLine(lines,0,yy,w,yy);}
  }
  using(var p=new Pen(tone,Math.Max(1,scale*.8f)))g.DrawLine(p,0,horizon,w,horizon);
  g.SmoothingMode=mode;
 }
 void DrawDisplay(Graphics g,Rectangle pr,Source s,bool on){
  bool small=D(pr.Height)<117||D(pr.Width)<206;
  var area=pr;int gap=U(small?8:15);
  area.Inflate(-gap,-gap);
  int stand=U(small?8:15);area.Height-=stand;
  var monitor=Fit(s.Bounds.Size,area);
  if(monitor.IsEmpty)return;
  int mid=monitor.X+monitor.Width/2;
  Color rim=on?Blue:RGB(0x6a849c);
  using(var b=new SolidBrush(rim)){
   g.FillRectangle(b,mid-U(6),monitor.Bottom-U(2),U(12),stand);
   g.FillRectangle(b,mid-U(small?16:24),monitor.Bottom+stand-U(3),U(small?32:48),U(3));
  }
  var state=g.Save();
  using(var path=Cut(monitor,U(4))){
   g.SetClip(path,CombineMode.Intersect);
   g.TranslateTransform(monitor.Left,monitor.Top);
   City(g,monitor.Width,monitor.Height,on);
  }
  g.Restore(state);
  using(var pen=new Pen(rim,Math.Max(1,1.55f*scale)))using(var shape=Cut(monitor,U(4)))g.DrawPath(pen,shape);
  int badgeSize=Math.Min(U(57),Math.Min(monitor.Width,monitor.Height)*44/100);
  int badgeW=Math.Min(monitor.Width-U(2),s.Number>9?badgeSize*3/2:badgeSize);
  var badge=new Rectangle(mid-badgeW/2,monitor.Top+monitor.Height*46/100-badgeSize/2,badgeW,badgeSize);
  Box(g,badge,small?4:8,RGB(0x09111d),rim,1);
  Txt(g,s.OnlyDisplay?"主":s.Number.ToString(),badge,Math.Max(11,Math.Min(33,D(badgeSize)*60/100)),Ink,true,true);
  if(cards.Count>=2){
   var map=new Rectangle(pr.Right-U(small?49:70),pr.Bottom-U(small?28:42),U(small?44:60),U(small?23:32));
   Box(g,map,3,RGB(0x09111d),RGB(0x3d5265),1);
   map.Inflate(-U(5),-U(5));
   if(allMonitors.Width<1||allMonitors.Height<1)return;
   var fit=Fit(allMonitors.Size,map);
   foreach(var tile in cards){
    var b=tile.Item.Bounds;
    var m=new Rectangle(fit.Left+(int)((double)(b.Left-allMonitors.Left)*fit.Width/allMonitors.Width),fit.Top+(int)((double)(b.Top-allMonitors.Top)*fit.Height/allMonitors.Height),
      Math.Max(2,(int)((double)b.Width*fit.Width/allMonitors.Width)-1),Math.Max(2,(int)((double)b.Height*fit.Height/allMonitors.Height)-1));
    using(var brush=new SolidBrush(tile.Item==s?Blue:RGB(0x45546a)))g.FillRectangle(brush,m);
   }
  }
 }

 // Poll identities, not pixels. Native previews only exist while their cards intersect
 // the scroll viewport. Explicit source cropping prevents them covering the controls.
 void RequestPreviews(){
  if(queued||laying||closing||!ready||mock||displays||!IsHandleCreated)return;
  queued=true;
  try{BeginInvoke((Action)(()=>{queued=false;UpdatePreviews(false);}));}catch{queued=false;}
 }
 void UpdatePreviews(bool identity){
  if(mock||!ready||closing||laying||!IsHandleCreated)return;
  // Display changes are event driven and revalidated on confirmation.
  if(displays)return;
  if(!Visible||WindowState==FormWindowState.Minimized){DropPreviews();return;}
  var viewport=new Rectangle(list.Location,list.ClientSize);
  foreach(var c in cards){
   if(!c.Available)continue;
   var s=c.Item;
   var real=PreviewRect(c);
   real.Offset(list.Left+c.Left,list.Top+c.Top);
   bool visible=viewport.IntersectsWith(real);
   if(!visible&&c!=selected){c.Release();continue;}
   if((identity||c.Preview==IntPtr.Zero)&&!StillAvailable(s)){
    c.Available=false;c.Release();c.Enabled=false;c.Invalidate();
    if(c==selected){selected=null;confirm.Enabled=false;warning=true;message="窗口已关闭或不可用，请重新选择。";Invalidate();}
    continue;
   }
   if(!visible){c.Release();continue;}
   try{
    if(c.Preview==IntPtr.Zero){
     IntPtr h;
     if(DwmRegisterThumbnail(Handle,s.Hwnd,out h)!=0||h==IntPtr.Zero)continue;
     c.Preview=h;
    }
    NativeSize dim;
    if(DwmQueryThumbnailSourceSize(c.Preview,out dim)!=0||dim.w<=0||dim.h<=0){c.Release();c.Invalidate();continue;}
    c.NativeSize=new Size(dim.w,dim.h);
    var dest=Fit(c.NativeSize,real);
    var clip=Rectangle.Intersect(dest,viewport);
    if(clip.Width<1||clip.Height<1){c.Release();continue;}
    double sx=(double)dim.w/dest.Width,sy=(double)dim.h/dest.Height;
    var crop=Rectangle.FromLTRB((int)Math.Floor((clip.Left-dest.Left)*sx),(int)Math.Floor((clip.Top-dest.Top)*sy),
      Math.Min(dim.w,(int)Math.Ceiling((clip.Right-dest.Left)*sx)),Math.Min(dim.h,(int)Math.Ceiling((clip.Bottom-dest.Top)*sy)));
    // DWM updates the pixels itself. Skip native writes and GDI redraws until
    // the destination or crop changes (scrolling, resize, source size change).
    if(c.LastTarget==clip&&c.LastCrop==crop)continue;
    bool first=c.LastTarget==Rectangle.Empty;
    var p=new Thumbnail{flags=1|2|4|8|16,dst=new NativeRect(clip),src=new NativeRect(crop),opacity=255,visible=1,onlyClient=0};
    if(DwmUpdateThumbnailProperties(c.Preview,ref p)!=0){c.Release();c.Invalidate();continue;}
    c.LastTarget=clip;c.LastCrop=crop;
    if(first)c.Invalidate();
   }catch{c.Release();c.Invalidate();}
  }
 }
 static List<Source> ReadDisplays(){
  var result=new List<Source>();
  try{
   EnumDisplayMonitors(IntPtr.Zero,IntPtr.Zero,(IntPtr handle,IntPtr dc,IntPtr rc,IntPtr data)=>{
    var info=new MonitorInfo{cb=Marshal.SizeOf(typeof(MonitorInfo))};
    if(GetMonitorInfo(handle,ref info)&&!String.IsNullOrEmpty(info.name)){
     var rect=info.screen.ToRectangle();
     if(rect.Width<1||rect.Height<1)return true;
     int n;string label=info.name;
     int k=label.Length;
     while(k>0&&Char.IsDigit(label[k-1]))k--;
     if(!Int32.TryParse(label.Substring(k),out n)||n<1)n=result.Count+1;
     result.Add(new Source{Device=label,Primary=(info.flags&1)!=0,Bounds=rect,Number=n,Class=handle.ToString()});
    }
    return true;
   },IntPtr.Zero);
  }catch{return new List<Source>();}
  return result.OrderBy(t=>t.Bounds.Left).ThenBy(t=>t.Bounds.Top).ThenBy(t=>t.Number).ToList();
 }
 static List<Source> ReadWindows(){
  var result=new List<Source>();
  int own;using(var self=Process.GetCurrentProcess())own=self.Id;
  var names=new Dictionary<int,string>();
  try{
   EnumWindows((hwnd,data)=>{
    try{
     int pid;GetWindowThreadProcessId(hwnd,out pid);
     if(pid==0||pid==own)return true;
     var s=new Source{Hwnd=hwnd,Pid=pid,Class=ClassName(hwnd)};
     if(!StillAvailable(s))return true;
     var caption=new StringBuilder(512);
     if(GetWindowText(hwnd,caption,caption.Capacity)==0)return true;
     s.Caption=caption.ToString().Replace('\r',' ').Replace('\n',' ').Trim();
     if(s.Caption.Length==0)return true;
     string name;
     if(!names.TryGetValue(pid,out name)){
      name="应用窗口";
      try{using(var process=Process.GetProcessById(pid))name=process.ProcessName;}catch{}
      names[pid]=name;
     }
     s.App=name;
     result.Add(s);
    }catch{}
    return true;
   },IntPtr.Zero);
  }catch{return new List<Source>();}
  return result;
 }
 static string ClassName(IntPtr h){
  var value=new StringBuilder(256);GetClassName(h,value,value.Capacity);return value.ToString();
 }
 static bool StillAvailable(Source s){
  int pid;var h=s.Hwnd;
  if(!IsWindow(h)||!IsWindowVisible(h)||IsIconic(h)||h==GetShellWindow())return false;
  if(GetWindowThreadProcessId(h,out pid)==0||pid!=s.Pid||String.IsNullOrEmpty(s.Class)||s.Class!=ClassName(h))return false;
  if(s.Class=="Progman"||s.Class=="WorkerW"||s.Class=="Shell_TrayWnd"||s.Class=="Shell_SecondaryTrayWnd")return false;
  long ex=GetWindowLongPtr(h,-20).ToInt64();
  if((ex&0x08000080L)!=0||((ex&0x40000L)==0&&GetWindow(h,4)!=IntPtr.Zero))return false;
  int cloak;uint protection;
  if(DwmGetWindowAttribute(h,14,out cloak,4)==0&&cloak!=0)return false;
  if(GetWindowDisplayAffinity(h,out protection)&&protection!=0)return false;
  NativeRect r;
  return GetWindowRect(h,out r)&&r.r>r.l&&r.b>r.t;
 }

 [StructLayout(LayoutKind.Sequential)] struct NativeRect {
  public int l,t,r,b;
  public NativeRect(Rectangle a){l=a.Left;t=a.Top;r=a.Right;b=a.Bottom;}
  public Rectangle ToRectangle(){return Rectangle.FromLTRB(l,t,r,b);}
 }
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct MonitorInfo {
  public int cb;public NativeRect screen,work;public uint flags;
  [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string name;
 }
 [StructLayout(LayoutKind.Sequential)] struct NativeSize {public int w,h;}
 [StructLayout(LayoutKind.Sequential)] struct Thumbnail {
  public uint flags;public NativeRect dst,src;public byte opacity;public int visible,onlyClient;
 }
 delegate bool EachWindow(IntPtr h,IntPtr data);
 delegate bool EachMonitor(IntPtr h,IntPtr dc,IntPtr rect,IntPtr data);
 [DllImport("user32.dll")]static extern uint GetDpiForWindow(IntPtr h);
 [DllImport("user32.dll")]static extern bool EnumDisplayMonitors(IntPtr dc,IntPtr clip,EachMonitor method,IntPtr data);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern bool GetMonitorInfo(IntPtr h,ref MonitorInfo info);
 [DllImport("user32.dll")]static extern bool EnumWindows(EachWindow callback,IntPtr data);
 [DllImport("user32.dll")]static extern IntPtr GetWindow(IntPtr h,uint w);
 [DllImport("user32.dll")]static extern IntPtr GetShellWindow();
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetWindowText(IntPtr h,StringBuilder text,int count);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetClassName(IntPtr h,StringBuilder text,int count);
 [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]static extern IntPtr GetWindowLongPtr(IntPtr h,int index);
 [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
 [DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr h,out NativeRect r);
 [DllImport("user32.dll")]static extern bool IsWindow(IntPtr h);
 [DllImport("user32.dll")]static extern bool IsIconic(IntPtr h);
 [DllImport("user32.dll")]static extern bool IsWindowVisible(IntPtr h);
 [DllImport("user32.dll")]static extern bool GetWindowDisplayAffinity(IntPtr h,out uint affinity);
 [DllImport("uxtheme.dll",CharSet=CharSet.Unicode)]static extern int SetWindowTheme(IntPtr h,string app,string key);
 [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(IntPtr h,int key,ref int value,int cb);
 [DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(IntPtr h,int key,out int value,int cb);
 [DllImport("dwmapi.dll")]static extern int DwmRegisterThumbnail(IntPtr destination,IntPtr source,out IntPtr preview);
 [DllImport("dwmapi.dll")]static extern int DwmUnregisterThumbnail(IntPtr preview);
 [DllImport("dwmapi.dll")]static extern int DwmQueryThumbnailSourceSize(IntPtr preview,out NativeSize size);
 [DllImport("dwmapi.dll")]static extern int DwmUpdateThumbnailProperties(IntPtr preview,ref Thumbnail data);
#if PICKER_LAB
 internal void Mock(int width,int height,float dpi,int count,int chosen,string path){
  mock=true;ready=true;scale=dpi;ClearFonts();ClientSize=new Size(U(width),U(height));
  var data=new List<Source>();
  for(int i=0;i<count;i++){
   if(displays)data.Add(new Source{Number=i+1,Device="mock-monitor-"+i,Bounds=i==0?new Rectangle(0,0,2560,1440):i==1?new Rectangle(-1080,-220,1080,1920):new Rectangle(2560+1920*(i-2),100,1920,1080),Primary=i==0});
   else data.Add(new Source{Caption=new[]{"训练场 · 组队练习","游戏助手","未命名的演示文稿 · 测试超长的窗口标题","测试记事本","视频播放器","游戏设置"}[i%6],App=new[]{"Game","App","Notes"}[i%3]});
  }
  Fill(data,"");
  if(displays&&count==1&&(!cards[0].Item.OnlyDisplay||!cards[0].Item.Title.Contains("单显示器")))throw new Exception("single display");
  if(confirm.Enabled||SelectedDisplay!=null||SelectedWindow!=IntPtr.Zero)throw new Exception("pre-selected");
  if(chosen>=0)SelectCard(cards[chosen]);
  if(SelectedDisplay!=null||SelectedWindow!=IntPtr.Zero||confirm.Enabled!=(chosen>=0))throw new Exception("selection unexpectedly accepted");
  if(footer<list.Bottom||list.Top<=monitors.Bottom||confirm.Right>ClientSize.Width||cancel.Left<0)throw new Exception("layout");
  if(path==null)return;
  using(var b=new Bitmap(ClientSize.Width,ClientSize.Height))using(var g=Graphics.FromImage(b)){
   g.Clear(Bg);OnPaint(new PaintEventArgs(g,ClientRectangle));
   foreach(Choice c in new[]{monitors,windows,refresh,cancel,confirm})MockPaint(g,c,c.Location);
   g.SetClip(list.Bounds);foreach(var c in cards)MockPaint(g,c,new Point(list.Left+c.Left,list.Top+c.Top));
   b.Save(path,System.Drawing.Imaging.ImageFormat.Png);
  }
 }
 static void MockPaint(Graphics g,Choice c,Point pos){
  using(var b=new Bitmap(c.Width,c.Height))using(var cg=Graphics.FromImage(b)){
   cg.Clear(Bg);cg.SmoothingMode=SmoothingMode.AntiAlias;c.Render(cg,c);g.DrawImageUnscaled(b,pos);
  }
 }
#endif
}

