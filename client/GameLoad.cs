using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

// Reads system-wide timing only while the chosen share is active. No process
// enumeration, injection, process priority adjustment, or extra timer.
sealed class GameLoad {
 [DllImport("kernel32.dll",SetLastError=true)]
 static extern bool GetSystemTimes(out ulong idle,out ulong kernel,out ulong user);
 ulong idle0,kernel0,user0;
 long last;
 bool valid,hot;
 public void Reset(){valid=false;hot=false;}
 public bool Sample(){
  ulong i,k,u;
  if(!GetSystemTimes(out i,out k,out u)){Reset();return false;}
  return Observe(i,k,u,Stopwatch.GetTimestamp());
 }
 internal bool Observe(ulong idle,ulong kernel,ulong user,long now){
  if(valid&&now>=last&&now-last<Stopwatch.Frequency/2)return hot;
  bool usable=valid&&now>last&&now-last<8*Stopwatch.Frequency&&idle>=idle0&&kernel>=kernel0&&user>=user0;
  hot=false;
  if(usable){
   double total=(double)(kernel-kernel0)+(user-user0); // Kernel includes idle.
   double free=idle-idle0;
   hot=total>0&&free<=total*.10;
  }
  valid=true;idle0=idle;kernel0=kernel;user0=user;last=now;
  return hot;
 }
}

// The single capture thread reads the step. UI messages can only lower it
// within the selected profile, or restore the original cadence.
sealed class FrameCadence {
 readonly int ceiling;
 volatile int fps;
 public FrameCadence(int selected){fps=ceiling=selected==60?60:30;}
 public long Step{get{return Stopwatch.Frequency/fps;}}
 public int Fps{get{return fps;}}
 public bool Limit(int value){
  if(value==fps||value>ceiling||(value!=2&&value<10))return false;
  fps=value;return true;
 }
 public bool Due(long now,ref long next){
  long interval=Step;
  if(interval>=Stopwatch.Frequency/2){
   if(now<next-Stopwatch.Frequency/250)return false;
   next=now+interval;return true;
  }
  if(now<next-interval/5)return false;
  next=Math.Max(next+interval,now+interval/4);return true;
 }
}
